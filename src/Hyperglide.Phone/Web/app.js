"use strict";
const words = {
  pl: {
    loading: "Łączę…", pairTitle: "Połącz ten telefon", install: "Najpierw dodaj tę stronę do ekranu początkowego (Udostępnij → Do ekranu początkowego) i otwórz ją stamtąd. Kod wpisz dopiero tam.",
    code: "Kod z ekranu komputera", newPin: "Wymyśl PIN (co najmniej 6 cyfr)", repeatPin: "Powtórz PIN", pair: "Połącz", enterTitle: "Podaj PIN", pin: "PIN", enter: "Wejdź", leave: "Rozłącz",
    WrongCode: "Ten kod się nie zgadza.", NoCode: "Kod wygasł. Na komputerze wybierz „Pokaż nowy kod”.", WeakPin: "PIN musi mieć co najmniej 6 cyfr i nie może być prosty, jak 123456 lub 000000.",
    differ: "PIN-y się różnią.", WrongPin: "Zły PIN. Pozostało prób: {0}.", Locked: "Za dużo złych prób. Spróbuj ponownie za 15 minut.", NotPaired: "Ten telefon nie jest już połączony. Połącz go od nowa kodem z komputera.",
    noAnswer: "Komputer nie odpowiada. Sprawdź, czy Tailscale jest włączony w telefonie, a komputer działa.", connected: "Połączono z komputerem.",
    askTitle: "Potrzebuję Twojej zgody", yes: "Zgoda", no: "Odmów", talkOn: "Rozmawiaj", talkOff: "Zakończ rozmowę", placeholder: "Napisz polecenie", send: "Wyślij", stop: "Zatrzymaj zadanie", notify: "Włącz powiadomienia",
    listening: "Słucham.", working: "Pracuję…", noMicrophone: "Telefon nie udostępnił mikrofonu. Zezwól na niego w Ustawieniach telefonu.", noNotifications: "Powiadomienia są zablokowane w Ustawieniach telefonu.", failed: "Nie udało się. Spróbuj ponownie.", talkEnded: "Rozmowa zakończona.", again: "Połączenie przerwane. Łączę ponownie…", pinAgain: "Podaj PIN jeszcze raz.", hangup: "Komputer zakończył połączenie.", elsewhere: "Jarvis jest teraz otwarty w innym oknie tego telefonu.",
  },
  en: {
    loading: "Connecting…", pairTitle: "Pair this phone", install: "First add this page to the Home Screen (Share → Add to Home Screen) and open it from there. Enter the code there.",
    code: "Code from the PC’s screen", newPin: "Choose a PIN (at least 6 digits)", repeatPin: "Repeat the PIN", pair: "Pair", enterTitle: "Enter your PIN", pin: "PIN", enter: "Enter", leave: "Disconnect",
    WrongCode: "That code doesn’t match.", NoCode: "The code has expired. On the PC, choose “Show a new code”.", WeakPin: "The PIN needs at least 6 digits and can’t be simple, like 123456 or 000000.",
    differ: "The PINs differ.", WrongPin: "Wrong PIN. Tries left: {0}.", Locked: "Too many wrong tries. Try again in 15 minutes.", NotPaired: "This phone is no longer paired. Pair it again with a code from the PC.",
    noAnswer: "The PC doesn’t answer. Check that Tailscale is on in this phone and the PC is running.", connected: "Connected to the PC.",
    askTitle: "I need your approval", yes: "Approve", no: "Decline", talkOn: "Talk", talkOff: "End the talk", placeholder: "Type an instruction", send: "Send", stop: "Stop the task", notify: "Turn on notifications",
    listening: "Listening.", working: "Working…", noMicrophone: "The phone didn’t share its microphone. Allow it in the phone’s Settings.", noNotifications: "Notifications are blocked in the phone’s Settings.", failed: "That didn’t work. Try again.", talkEnded: "The talk has ended.", again: "The connection dropped. Reconnecting…", pinAgain: "Enter your PIN again.", hangup: "The PC ended the connection.", elsewhere: "Jarvis is now open in another window on this phone.",
  },
};
const language = (navigator.language || "en").toLowerCase().startsWith("pl") ? "pl" : "en";
const t = (key, value) => (words[language][key] ?? key).replace("{0}", value);
const $ = id => document.getElementById(id);
document.documentElement.lang = language;
for (const e of document.querySelectorAll("[data-t]")) e.textContent = t(e.dataset.t);

let session = null, line = null, retry = 0, retryTimer = 0;

function show(id) { for (const s of ["wait", "pair", "enter", "live"]) $(s).hidden = s !== id; }
function problem(text) { $("problem").textContent = text || ""; $("problem").hidden = !text; }

async function ask(path, body) {
  const r = await fetch(path, body ? { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) } : {});
  if (!r.ok) throw new Error(r.status);
  return r.json();
}
/** Runs a form's work once at a time. */
function onSubmit(id, work) {
  $(id).addEventListener("submit", async e => {
    e.preventDefault();
    const button = e.target.querySelector("button");
    button.disabled = true;
    problem();
    try { await work(); } catch { problem(t("noAnswer")); }
    button.disabled = false;
  });
}

async function start() {
  show("wait");
  try {
    const { paired } = await ask("/api/state");
    if (paired) { show("enter"); $("pin").focus(); return; }
    $("code").value = decodeURIComponent(location.hash.slice(1));
    // On an iPhone the Home Screen app keeps its pairing apart from Safari's.
    $("install").hidden = navigator.standalone !== false;
    show("pair");
  } catch { problem(t("noAnswer")); setTimeout(() => { problem(); start(); }, 5000); }
}

onSubmit("pair", async () => {
  if ($("pin1").value !== $("pin2").value) { problem(t("differ")); return; }
  const { result } = await ask("/api/pair", { code: $("code").value, pin: $("pin1").value });
  if (result !== "Paired") { problem(t(result)); return; }
  const pin = $("pin1").value;
  $("pair").reset();
  await enter(pin);
});
onSubmit("enter", async () => { const pin = $("pin").value; $("enter").reset(); await enter(pin); });

async function enter(pin) {
  const answer = await ask("/api/enter", { pin });
  if (answer.result === "Entered") { session = answer.session; connect(); return; }
  show(answer.result === "NotPaired" ? "pair" : "enter");
  problem(t(answer.result, answer.triesLeft));
}

function connect() {
  clearTimeout(retryTimer);
  show("live");
  const mine = line = new WebSocket(`wss://${location.host}/api/live`);
  mine.binaryType = "arraybuffer";
  mine.onopen = () => mine.send(JSON.stringify({ session }));
  mine.onmessage = e => {
    if (mine !== line) return;
    if (typeof e.data !== "string") { play(e.data); return; }
    const m = JSON.parse(e.data);
    switch (m.type) {
      case "hello":
        retry = 0; problem(); $("dot").className = "on"; $("status").textContent = t("connected");
        $("log").replaceChildren();
        for (const s of m.said) add(s.who, s.text);
        pushKey = m.push;
        offerNotifications(m.pushes);
        if (wantsTalk) send({ type: "talk", on: true }); // The line had dropped in the middle of it.
        break;
      case "state": showState(m); break;
      case "said": add(m.who, m.text); break;
      case "hush": hush(); break;
      case "pushes": offerNotifications(m.on); break;
    }
  };
  mine.onclose = e => {
    if (mine !== line) return;
    line = null;
    $("dot").className = "";
    $("ask").hidden = true;
    asked = null; // The same question must show again on the next line.
    talkConfirmed = false; // The PC knows nothing of the talk until the next line asks for it again.
    hush();
    if (["pin", "hangup", "elsewhere"].includes(e.reason)) endTalk();
    if (e.reason === "pin") { session = null; start().then(() => problem(t($("pair").hidden ? "pinAgain" : "NotPaired"))); return; }
    if (e.reason === "hangup" || e.reason === "elsewhere") { session = null; start().then(() => problem(t(e.reason))); return; }
    if (!session) return;
    $("status").textContent = t("again");
    retryTimer = setTimeout(connect, Math.min(1000 * 2 ** retry++, 15000));
  };
}

// ---- Words and approvals

function send(m) { if (line?.readyState === WebSocket.OPEN) line.send(JSON.stringify(m)); }
function add(who, text) {
  const p = document.createElement("p");
  p.textContent = text;
  if (who === "you") p.className = "you";
  $("log").append(p);
  while ($("log").childElementCount > 60) $("log").firstChild.remove();
  $("log").scrollTop = $("log").scrollHeight;
}
let asked = null, askedTimer = 0;
function showState(m) {
  $("stop").hidden = !m.busy;
  $("status").textContent = t(m.talking ? (m.busy ? "working" : "listening") : m.busy ? "working" : "connected");
  if (wantsTalk && !m.talking && talkConfirmed) { send({ type: "talk", on: false }); endTalk(); $("status").textContent = t("talkEnded"); }
  talkConfirmed = m.talking;
  if (m.asks?.id === asked) return;
  asked = m.asks?.id ?? null;
  $("ask").hidden = !asked;
  if (!asked) return;
  $("askText").textContent = m.asks.text;
  // A tap meant for something else must not approve what has just appeared.
  $("yes").disabled = $("no").disabled = true;
  clearTimeout(askedTimer);
  askedTimer = setTimeout(() => { $("yes").disabled = $("no").disabled = false; }, 700);
  $("ask").scrollIntoView({ block: "center" });
}
for (const id of ["yes", "no"]) $(id).addEventListener("click", () => { if (asked) send({ type: "answer", id: asked, yes: id === "yes" }); $("yes").disabled = $("no").disabled = true; });
$("text").placeholder = t("placeholder");
$("write").addEventListener("submit", e => { e.preventDefault(); const text = $("text").value.trim(); if (text && line) { send({ type: "text", text }); $("text").value = ""; } });
$("stop").addEventListener("click", () => send({ type: "stop" }));

// ---- Talking

const voiceRate = 24000;
let wantsTalk = false, talkConfirmed = false, sound = null, microphone = null, playAt = 0, playing = new Set(), awake = null, opening = 0;
function showTalk() { $("talk").textContent = t(wantsTalk ? "talkOff" : "talkOn"); $("talk").className = wantsTalk ? "on" : ""; }
showTalk();
// False when the talk ended, or the microphone was asked for again, while this one was being opened: nothing of it stays on.
async function openMicrophone() {
  const turn = ++opening;
  try { return await openFor(turn); }
  catch (e) { if (turn !== opening) return false; throw e; }
}
async function openFor(turn) {
  microphone?.getTracks().forEach(track => track.stop());
  const opened = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 } });
  if (turn !== opening) { opened.getTracks().forEach(track => track.stop()); return false; }
  microphone = opened;
  if (sound) await sound.close().catch(() => { });
  if (turn !== opening) return false;
  const mine = sound = new AudioContext();
  await mine.audioWorklet.addModule("/sound.js");
  if (turn !== opening) return false;
  const node = new AudioWorkletNode(mine, "microphone", { numberOfOutputs: 1 });
  node.port.onmessage = e => { if (wantsTalk && talkConfirmed && line?.readyState === WebSocket.OPEN && line.bufferedAmount < 64000) line.send(e.data); };
  mine.createMediaStreamSource(microphone).connect(node);
  node.connect(mine.destination); // Silent; without it Safari doesn't run it.
  await mine.resume();
  const lit = await navigator.wakeLock?.request("screen").catch(() => null);
  if (turn !== opening) { lit?.release().catch(() => { }); return false; }
  awake?.release().catch(() => { });
  awake = lit;
  playAt = 0;
  return true;
}
async function startTalk() {
  $("talk").disabled = true;
  problem();
  try {
    if (navigator.audioSession) navigator.audioSession.type = "play-and-record";
    wantsTalk = true;
    if (await openMicrophone()) send({ type: "talk", on: true });
  } catch (e) { send({ type: "talk", on: false }); endTalk(); problem(t(e.name === "NotAllowedError" ? "noMicrophone" : "failed")); }
  $("talk").disabled = false;
  showTalk();
}
function endTalk() {
  wantsTalk = talkConfirmed = false;
  opening++;
  hush();
  microphone?.getTracks().forEach(track => track.stop());
  microphone = null;
  sound?.close().catch(() => { });
  sound = null;
  awake?.release().catch(() => { });
  awake = null;
  if (navigator.audioSession) navigator.audioSession.type = "auto";
  showTalk();
}
$("talk").addEventListener("click", () => { if (!wantsTalk) startTalk(); else { send({ type: "talk", on: false }); endTalk(); } });
function play(data) {
  if (!sound || !wantsTalk) return;
  const pcm = new Int16Array(data), buffer = sound.createBuffer(1, pcm.length, voiceRate), x = buffer.getChannelData(0);
  for (let i = 0; i < x.length; i++) x[i] = pcm[i] / 32768;
  const source = sound.createBufferSource();
  source.buffer = buffer;
  source.connect(sound.destination);
  playAt = Math.max(playAt, sound.currentTime + 0.08);
  source.start(playAt);
  playAt += buffer.duration;
  playing.add(source);
  source.onended = () => playing.delete(source);
}
function hush() { for (const s of playing) try { s.stop(); } catch { } playing.clear(); playAt = 0; }

// ---- Notifications

let pushKey = "";
function offerNotifications(on) { $("notify").hidden = on || !("PushManager" in window) || !("serviceWorker" in navigator); }
$("notify").addEventListener("click", async () => {
  problem();
  try {
    if (await Notification.requestPermission() !== "granted") { problem(t("noNotifications")); return; }
    await navigator.serviceWorker.register("/worker.js");
    const worker = await navigator.serviceWorker.ready;
    await (await worker.pushManager.getSubscription())?.unsubscribe(); // It may belong to an earlier key.
    const key = Uint8Array.from(atob(pushKey.replace(/-/g, "+").replace(/_/g, "/")), c => c.charCodeAt(0));
    const subscription = await worker.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key });
    send({ type: "push", subscription: subscription.toJSON() });
  } catch { problem(t("failed")); }
});

$("leave").addEventListener("click", () => { endTalk(); session = null; const l = line; line = null; clearTimeout(retryTimer); l?.close(); $("dot").className = ""; start(); });
document.addEventListener("visibilitychange", async () => {
  if (document.hidden) return;
  if (session && !line) { retry = 0; connect(); }
  if (!wantsTalk) return;
  // The phone takes the microphone and the lit screen away while the page is hidden.
  try { if (await openMicrophone() && !talkConfirmed) send({ type: "talk", on: true }); } catch { send({ type: "talk", on: false }); endTalk(); }
});
start();
