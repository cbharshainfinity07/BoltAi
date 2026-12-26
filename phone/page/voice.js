// The phone's microphone and Bolt's voice on the phone. Sound is 8-bit mu-law both ways; app.js sends and gets it through the locked connection.
let ctx = null, mic = null, playing = null;

export const canTalk = () => !!(navigator.mediaDevices?.getUserMedia && window.AudioWorkletNode);

/** Must first be called by a tap: phones let a page make sound only after one. */
async function ready() {
  if (!ctx || ctx.state === "closed") {
    ctx = new AudioContext({ latencyHint: "interactive" });
    await ctx.audioWorklet.addModule("mic.js");
  }
  if (ctx.state !== "running") await ctx.resume();
}
const session = (type) => { try { if (navigator.audioSession) navigator.audioSession.type = type; } catch { /* only newer iPhones have it */ } };

/** Listens until close(). on.piece(Uint8Array) four times a second, on.level(0..1) for the bars. */
export async function open(on) {
  close();
  const mine = mic = { on };
  session("play-and-record");
  const [stream] = await Promise.all([navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } }), ready()])
    .catch((e) => { if (mic === mine) mic = null; throw e; });
  if (mic !== mine) { for (const t of stream.getTracks()) t.stop(); return false; }      // closed while the phone was asking for permission
  mine.stream = stream;
  mine.source = ctx.createMediaStreamSource(stream);
  mine.node = new AudioWorkletNode(ctx, "mic", { numberOfInputs: 1, numberOfOutputs: 1, channelCount: 1 });
  mine.node.port.onmessage = ({ data }) => { if (mic === mine) data.piece ? on.piece(data.piece) : on.level(data.level); };
  mine.source.connect(mine.node).connect(ctx.destination);      // it puts out silence; without a way out, some browsers don't run it
  return true;
}

export function close() {
  const m = mic; mic = null;
  if (!m?.stream) return;
  m.node.port.postMessage("stop"); m.source.disconnect(); m.node.disconnect();
  for (const t of m.stream.getTracks()) t.stop();      // the phone's "microphone in use" sign goes off
  session("playback");
}

/** One spoken answer: add() its pieces as they come; done() is called when all of it was heard. */
export class Answer {
  constructor(done) { quiet(); playing = this; this.done = done; this.at = 0; this.left = 0; this.nodes = new Set(); }
  add(bytes, rate, last) {
    if (playing !== this || !ctx) return;
    this.last ||= last;
    if (bytes.length) {
      const b = ctx.createBuffer(1, bytes.length, rate), x = b.getChannelData(0);
      for (let i = 0; i < x.length; i++) x[i] = fromUlaw(bytes[i]);
      const s = ctx.createBufferSource();
      s.buffer = b; s.connect(ctx.destination);
      this.at = Math.max(this.at, ctx.currentTime + 0.12);
      s.start(this.at); this.at += b.duration;
      this.nodes.add(s); s.onended = () => { this.nodes.delete(s); this.#over(); };
    }
    this.#over();
  }
  #over() { if (playing === this && this.last && !this.nodes.size) { playing = null; this.done?.(); } }
}
export function quiet() { const p = playing; playing = null; if (p) for (const s of p.nodes) { s.onended = null; s.stop(); } return !!p; }

/** A short sound: "your turn". */
export function blip() {
  if (ctx?.state !== "running") return;
  const o = ctx.createOscillator(), g = ctx.createGain(), t = ctx.currentTime;
  o.frequency.value = 880; g.gain.setValueAtTime(0.0001, t); g.gain.exponentialRampToValueAtTime(0.12, t + 0.015); g.gain.exponentialRampToValueAtTime(0.0001, t + 0.12);
  o.connect(g).connect(ctx.destination); o.start(t); o.stop(t + 0.13);
}

function fromUlaw(u) { u = ~u & 0xff; const t = (((u & 15) << 3) + 0x84) << ((u >> 4) & 7); return (u & 0x80 ? 0x84 - t : t - 0x84) / 32768; }
