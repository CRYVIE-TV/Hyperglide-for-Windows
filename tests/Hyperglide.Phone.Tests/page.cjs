// Runs the real app.js with a stand-in page, microphone and line: node page.cjs app.js scenario. No network, no sound.
const fs = require("fs"), vm = require("vm"), assert = require("assert");
const code = fs.readFileSync(process.argv[2], "utf8");
const nap = ms => new Promise(r => setTimeout(r, ms));

function page() {
  const els = {}, docEvents = {}, sockets = [], tracks = [], lights = [];
  let slow = 0, fails = false;
  const el = id => els[id] ??= { id, hidden: false, disabled: false, textContent: "", value: "", className: "", events: {}, childElementCount: 0, scrollHeight: 0,
    addEventListener(n, f) { this.events[n] = f; }, append() { }, replaceChildren() { }, scrollIntoView() { }, reset() { }, focus() { }, querySelectorAll: () => [], querySelector: () => el("x"), setAttribute() { }, style: {}, dataset: {} };
  class Line { static OPEN = 1; constructor() { this.readyState = 1; this.sent = []; this.bufferedAmount = 0; sockets.push(this); } send(d) { this.sent.push(typeof d === "string" ? JSON.parse(d) : "sound"); } close() { this.readyState = 3; } }
  const ctx = {
    console, setTimeout: (f, ms) => setTimeout(f, ms / 20), clearTimeout, URL, TextEncoder, Uint8Array, Int16Array, Math, JSON, Promise, atob, crypto,
    WebSocket: Line, location: { host: "pc.example", hash: "", pathname: "/" }, history: { replaceState() { } },
    document: { hidden: false, getElementById: el, createElement: () => el("new" + Math.random()), querySelectorAll: () => [], querySelector: el, documentElement: { lang: "en" }, addEventListener(n, f) { docEvents[n] = f; }, title: "" },
    navigator: {
      language: "en", languages: ["en"],
      mediaDevices: { getUserMedia: async () => { await nap(slow); if (fails) throw new Error("no microphone"); const t = { live: true, stop() { this.live = false; } }; tracks.push(t); return { getTracks: () => [t] }; } },
      wakeLock: { request: async () => { const l = { on: true, release: async () => { l.on = false; } }; lights.push(l); return l; } },
    },
    AudioContext: class { constructor() { this.audioWorklet = { addModule: async () => { } }; this.currentTime = 0; } async close() { } async resume() { } createMediaStreamSource() { return { connect() { } }; } },
    AudioWorkletNode: class { constructor() { this.port = {}; } connect() { } },
    fetch: async () => ({ ok: true, status: 200, json: async () => ({ paired: true, isPaired: true, result: "Entered", session: "s" }) }),
    addEventListener() { },
  };
  ctx.window = ctx.self = ctx.globalThis = ctx;
  vm.createContext(ctx);
  vm.runInContext(code, ctx);
  return {
    el, sockets, docEvents, set: v => { slow = v.slow ?? 0; fails = v.fails ?? false; }, js: s => vm.runInContext(s, ctx),
    live: () => tracks.filter(t => t.live).length, lit: () => lights.filter(l => l.on).length,
    talks: s => s.sent.filter(m => m.type === "talk").map(m => m.on),
  };
}
const tell = (s, m) => s.onmessage({ data: JSON.stringify(m) });
const state = (s, talking) => tell(s, { type: "state", busy: false, talking, asks: null });
const hello = s => { tell(s, { type: "hello", push: "", pushes: true, said: [] }); state(s, false); }; // The order of PhoneDesk.Take.
async function open() { const p = page(); await nap(20); p.js("session = 's'; connect()"); hello(p.sockets.at(-1)); return p; }
async function talk() { const p = await open(); p.el("talk").events.click(); await nap(20); state(p.sockets.at(-1), true); assert.deepEqual([p.live(), p.lit(), p.talks(p.sockets.at(-1))], [1, 1, [true]]); return p; }

const scenarios = {
  // The line drops in the middle of a talk and comes back: the talk goes on, at both ends.
  async drop() {
    const p = await talk();
    p.sockets.at(-1).onclose({ reason: "" }); await nap(150);
    const s = p.sockets.at(-1);
    assert.equal(p.sockets.length, 2);
    hello(s);
    assert.deepEqual([p.talks(s), p.js("wantsTalk"), p.live()], [[true], true, 1]);
    state(s, true); state(s, false); // Jarvis ends it.
    assert.deepEqual([p.js("wantsTalk"), p.live(), p.lit(), p.talks(s).at(-1)], [false, 0, 0, false]);
  },
  // The page is left while the microphone is still being opened.
  async leave() {
    const p = await open();
    p.set({ slow: 50 }); p.el("talk").events.click(); await nap(10);
    p.el("leave").events.click(); await nap(120);
    assert.deepEqual([p.js("wantsTalk || !!microphone || !!sound"), p.live(), p.lit(), p.talks(p.sockets.at(-1))], [false, 0, 0, []]);
    assert.equal(p.el("talk").disabled, false);
  },
  // The talk is ended while the page, shown again, reopens the microphone.
  async reopen() {
    const p = await talk();
    p.set({ slow: 50 }); p.docEvents.visibilitychange(); await nap(10);
    p.el("talk").events.click(); await nap(120);
    assert.deepEqual([p.js("wantsTalk || !!microphone || !!sound"), p.live(), p.lit(), p.talks(p.sockets.at(-1)).at(-1)], [false, 0, 0, false]);
  },
  // Shown again it goes on with one microphone and one lit screen.
  async shown() {
    const p = await talk();
    p.docEvents.visibilitychange(); await nap(30);
    assert.deepEqual([p.js("wantsTalk"), p.live(), p.lit(), p.talks(p.sockets.at(-1))], [true, 1, 1, [true]]);
  },
  // Hidden and shown while the microphone is opened the first time: the talk still begins, once.
  async twice() {
    const p = await open();
    p.set({ slow: 40 }); p.el("talk").events.click(); await nap(10);
    p.docEvents.visibilitychange(); await nap(150);
    assert.deepEqual([p.js("wantsTalk"), p.live(), p.lit(), p.talks(p.sockets.at(-1))], [true, 1, 1, [true]]);
  },
  // No microphone, and the line came back meanwhile: the PC mustn't stay in the talk.
  async fails() {
    const p = await open();
    p.set({ slow: 40, fails: true }); p.el("talk").events.click(); await nap(5);
    hello(p.sockets.at(-1)); await nap(100);
    assert.deepEqual([p.js("wantsTalk"), p.talks(p.sockets.at(-1))], [false, [true, false]]);
  },
};
scenarios[process.argv[3]]().then(() => process.exit(0), e => { console.error(e.message); process.exit(1); });