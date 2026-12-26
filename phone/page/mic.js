// Runs in the phone's sound thread: turns the microphone into what Bolt expects, 16,000 samples a second in 8 bits (mu-law), a quarter second
// at a time. The posted "level" (0 to 1) moves the bars on the screen.
const RATE = 16000, PIECE = 4000, PHASES = 64;

class Mic extends AudioWorkletProcessor {
  constructor() {
    super();
    this.step = sampleRate / RATE;                                   // microphone samples for one of ours (3 at 48 kHz)
    const cut = Math.min(1, 1 / this.step) * 0.92;                   // sounds too high for 16 kHz must go, or they come back as noise
    this.half = Math.ceil(10 * Math.max(1, this.step));
    this.filters = Array.from({ length: PHASES }, (_, p) => {
      const f = new Float32Array(2 * this.half);
      let sum = 0;
      for (let i = 0; i < f.length; i++) {
        const t = i - this.half + 1 - p / PHASES, a = Math.PI * t * cut;
        sum += f[i] = Math.abs(t) >= this.half ? 0 : (a ? Math.sin(a) / a : 1) * (0.5 + 0.5 * Math.cos(Math.PI * t / this.half));
      }
      return f.map((v) => v / sum);
    });
    this.x = new Float32Array(this.half); this.at = this.half;       // starts with a little silence
    this.out = new Uint8Array(PIECE); this.n = 0; this.peak = 0; this.blocks = 0;
    this.port.onmessage = () => { this.over = true; };
  }

  process([input]) {
    if (this.over) return false;
    const chan = input[0];
    if (!chan) return true;
    const x = new Float32Array(this.x.length + chan.length);
    x.set(this.x); x.set(chan, this.x.length);
    for (; this.at + this.half + 1 < x.length; this.at += this.step) {
      const i = Math.floor(this.at), f = this.filters[Math.floor((this.at - i) * PHASES)], from = i - this.half + 1;
      let v = 0;
      for (let k = 0; k < f.length; k++) v += (x[from + k] ?? 0) * f[k];
      this.peak = Math.max(this.peak, Math.abs(v));
      this.out[this.n++] = ulaw(v);
      if (this.n === PIECE) { this.port.postMessage({ piece: this.out.slice() }); this.n = 0; }
    }
    const cut = Math.max(0, Math.floor(this.at) - this.half);
    this.x = x.slice(cut); this.at -= cut;
    if (++this.blocks % 12 === 0) { this.port.postMessage({ level: Math.min(1, this.peak * 1.6) }); this.peak = 0; }
    return true;
  }
}

function ulaw(v) {
  let s = Math.max(-32635, Math.min(32635, Math.round(v * 32767)));
  const sign = s < 0 ? 0x80 : 0;
  s = Math.abs(s) + 0x84;
  let e = 7;
  for (let m = 0x4000; e > 0 && !(s & m); m >>= 1) e--;
  return ~(sign | e << 4 | (s >> (e + 3)) & 15) & 0xff;
}

registerProcessor("mic", Mic);
