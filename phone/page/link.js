// The locked connection between this phone and Bolt on the PC. The relay in the middle only sees scrambled messages.
//
// Every connection: both sides send a fresh ECDH P-256 key and a random number. The message keys come from that shared secret and the
// phone's own key (made when pairing), so a relay that swaps keys, replays old messages or guesses gets nowhere. AES-256-GCM, one key per
// direction, a counter as the nonce, and each message must be exactly the next one. src/Bolt.Shell/Remote/PhoneCrypto.cs is the other half.
const te = new TextEncoder(), td = new TextDecoder(), S = crypto.subtle, NAME = "bolt-phone-1";

export const b64 = (u) => btoa(String.fromCharCode(...new Uint8Array(u)));
export const unb64 = (s) => Uint8Array.from(atob(s), (c) => c.charCodeAt(0));
const hex = (u) => [...new Uint8Array(u)].map((b) => b.toString(16).padStart(2, "0")).join("");
const join = (...parts) => { const out = new Uint8Array(parts.reduce((n, p) => n + p.byteLength, 0)); let at = 0; for (const p of parts) { out.set(new Uint8Array(p.buffer ?? p, p.byteOffset ?? 0, p.byteLength), at); at += p.byteLength; } return out; };

/** The phone's key, kept so that no script can read it out again. */
export const lockKey = (raw) => S.importKey("raw", raw, { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);

export const tidyCode = (code) => code.toUpperCase().replace(/[^A-Z0-9]/g, "");

/** The code from the PC's screen gives both the meeting room and the key for pairing. Slow on purpose: nobody can try many codes. */
export async function fromCode(code) {
  const k = await S.importKey("raw", te.encode(tidyCode(code)), "PBKDF2", false, ["deriveBits"]);
  const bits = new Uint8Array(await S.deriveBits({ name: "PBKDF2", hash: "SHA-256", salt: te.encode(NAME + " pair"), iterations: 200000 }, k, 384));
  // the room's name is a hash: the relay lets only someone who knows what was hashed be "the PC" in it
  const room = hex(await S.digest("SHA-256", te.encode(hex(bits.slice(0, 16))))).slice(0, 32);
  return { room, key: await lockKey(bits.slice(16)) };
}

export class Link {
  /** on: { state(name), message(object) }; state is "connecting", "pc-off", "open" or "closed" (with a reason). */
  constructor({ relay, room, device, key, on }) { Object.assign(this, { relay, room, device, key, on, work: Promise.resolve(), out: Promise.resolve() }); }

  connect() {
    this.on.state("connecting");
    const ws = this.ws = new WebSocket(`${this.relay}/ws?room=${this.room}&side=phone`);
    ws.onmessage = (e) => { this.work = this.work.then(() => this.#got(ws, e.data)).catch((err) => { console.warn("link:", err?.name ?? err); ws.close(4000, "bad message"); }); };
    ws.onclose = (e) => {                                            // after what came before it: the last message may say why
      clearInterval(this.beat);
      this.work = this.work.then(() => { if (this.ws === ws) { this.keys = null; this.on.state("closed", e.code); } });
    };
    ws.onopen = () => { this.beat = setInterval(() => ws.readyState === 1 && ws.send("ping"), 40000); };
  }

  close() { const ws = this.ws; this.ws = null; this.keys = null; clearInterval(this.beat); ws?.close(1000); }

  async #got(ws, text) {
    if (this.ws !== ws || text === "pong") return;
    if (text === "pc:off") { this.keys = null; this.on.state("pc-off"); return; }
    if (text === "pc:on") return this.#hello(ws);
    const m = JSON.parse(text);
    if (m.t === "hi") return this.#agree(m);
    if (!this.keys) return;
    if (m.c !== this.keys.got) throw new Error("out of order");
    const plain = await S.decrypt({ name: "AES-GCM", iv: nonce(m.c) }, this.keys.in, unb64(m.x));
    this.keys.got++;
    const u = new Uint8Array(plain);
    if (u[0] === 1) this.on.picture?.(u); else this.on.message(JSON.parse(td.decode(u)));      // a piece of the PC's screen, or a message
  }

  async #hello(ws) {
    this.keys = null;
    this.mine = await S.generateKey({ name: "ECDH", namedCurve: "P-256" }, false, ["deriveBits"]);
    this.pub = new Uint8Array(await S.exportKey("raw", this.mine.publicKey));
    this.rnd = crypto.getRandomValues(new Uint8Array(16));
    ws.send(JSON.stringify({ t: "hi", d: this.device, e: b64(this.pub), n: b64(this.rnd) }));
  }

  async #agree(m) {
    if (!this.mine || this.keys) return;
    const theirPub = unb64(m.e), theirs = await S.importKey("raw", theirPub, { name: "ECDH", namedCurve: "P-256" }, false, []);
    const z = await S.deriveBits({ name: "ECDH", public: theirs }, this.mine.privateKey, 256);
    const both = await S.sign("HMAC", this.key, z);                // needs the secret of this connection and the phone's own key
    const salt = await S.digest("SHA-256", join(te.encode(NAME + "\n" + this.device + "\n"), this.pub, this.rnd, theirPub, unb64(m.n)));
    const h = await S.importKey("raw", both, "HKDF", false, ["deriveBits"]);
    const bits = new Uint8Array(await S.deriveBits({ name: "HKDF", hash: "SHA-256", salt, info: te.encode(NAME + " keys") }, h, 512));
    const aes = (raw, use) => S.importKey("raw", raw, "AES-GCM", false, [use]);
    this.mine = null;
    this.keys = { out: await aes(bits.slice(0, 32), "encrypt"), in: await aes(bits.slice(32), "decrypt"), sent: 0, got: 0 };
    this.on.state("open");
  }

  /** Sends one message; false when there is no locked connection right now. */
  send(object) { return this.out = this.out.then(() => this.#send(object)).catch(() => false); }      // one after the other: the PC wants them in order

  async #send(object) {
    const k = this.keys, ws = this.ws;
    if (!k || ws?.readyState !== 1) return false;
    const c = k.sent++;
    const x = await S.encrypt({ name: "AES-GCM", iv: nonce(c) }, k.out, te.encode(JSON.stringify(object)));
    if (this.keys !== k) return false;
    ws.send(JSON.stringify({ c, x: b64(x) }));
    return true;
  }
}

function nonce(counter) { const iv = new Uint8Array(12); new DataView(iv.buffer).setUint32(8, counter); return iv; }
