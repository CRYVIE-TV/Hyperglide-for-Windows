"use strict";
// The microphone as 16 kHz, 16 bit, in pieces of 40 ms. Runs on the sound thread.
class Microphone extends AudioWorkletProcessor {
  constructor() {
    super();
    this.step = sampleRate / 16000;
    // A windowed sinc below 7.2 kHz, so that nothing higher folds back.
    const cut = Math.min(7200 / sampleRate, 0.45) * 2, reach = Math.ceil(12 / cut);
    this.reach = reach;
    this.weights = i => { const a = Math.PI * i * cut; return Math.abs(i) >= reach ? 0 : cut * (Math.abs(a) < 1e-9 ? 1 : Math.sin(a) / a) * (0.5 + 0.5 * Math.cos(Math.PI * i / reach)); };
    this.table = new Float32Array(2 * reach * 32 + 1);
    for (let k = 0; k < this.table.length; k++) this.table[k] = this.weights(k / 32 - reach);
    this.input = [];
    this.at = reach;
    this.out = new Int16Array(640);
    this.count = 0;
  }
  process(inputs) {
    const x = inputs[0][0];
    if (!x) return true;
    for (const v of x) this.input.push(v);
    while (this.at + this.reach < this.input.length) {
      let sum = 0;
      for (let k = Math.ceil(this.at - this.reach); k < this.at + this.reach; k++) sum += this.input[k] * this.table[Math.round((k - this.at + this.reach) * 32)];
      this.out[this.count++] = Math.max(-1, Math.min(1, sum)) * 32767;
      if (this.count === this.out.length) { this.port.postMessage(this.out.buffer.slice(0)); this.count = 0; }
      this.at += this.step;
    }
    const spent = Math.floor(this.at - this.reach);
    if (spent > 0) { this.input.splice(0, spent); this.at -= spent; }
    return true;
  }
}
registerProcessor("microphone", Microphone);
