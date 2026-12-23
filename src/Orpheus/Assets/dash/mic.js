// Runs on the audio thread: gathers a tenth of a second at a time (16 kHz) as 16-bit samples, with how loud it was.
class Mic extends AudioWorkletProcessor {
  constructor() { super(); this.b = new Int16Array(1600); this.n = 0; this.s = 0; }
  process(inputs) {
    for (const x of inputs[0]?.[0] || []) {
      this.b[this.n++] = Math.max(-1, Math.min(1, x)) * 32767; this.s += x * x;
      if (this.n === this.b.length) { this.port.postMessage({ pcm: this.b.buffer, level: Math.sqrt(this.s / this.n) }, [this.b.buffer]); this.b = new Int16Array(1600); this.n = 0; this.s = 0; }
    }
    return true;
  }
}
registerProcessor('mic', Mic);
