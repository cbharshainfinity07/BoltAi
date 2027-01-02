// A pretend phone against Bolt's real phone code: the page's own link.js, a relay, and tests/phone/host. It also tries to break in.
//   node tests/phone/phone_test.mjs [relay]      without a relay: starts tests/phone/local_relay.py (needs Python with aiohttp)
import { spawn } from "node:child_process";
import { mkdtempSync, readFileSync, readdirSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";
import { Link, b64, fromCode, lockKey, unb64 } from "../../phone/page/link.js";

const here = dirname(fileURLToPath(import.meta.url)), data = mkdtempSync(join(tmpdir(), "bolt-phone-"));
const local = !process.argv[2], web = process.argv[2] ?? "http://127.0.0.1:8791", relay = web.replace(/^http/, "ws");
const nap = (ms) => new Promise((r) => setTimeout(r, ms));
let good = 0, bad = 0, host, waiting = [];
function check(what, ok, more = "") { ok ? good++ : bad++; console.log(`${ok ? "  ok  " : "FAILED"} ${what}${ok ? "" : "  " + JSON.stringify(more)}`); }

const py = local ? spawn("python", [join(here, "local_relay.py"), "8791"], { stdio: "ignore" }) : null;
async function startHost() {
  host = spawn(join(here, "host/bin/Release/net10.0-windows10.0.22621.0/host.exe"), [web, data]);
  createInterface({ input: host.stdout }).on("line", (l) => waiting.shift()?.(JSON.parse(l)));
  host.stderr.on("data", (d) => console.log("host:", String(d)));
  await new Promise((r) => waiting.push(r));
}
const tell = (command) => new Promise((r) => { waiting.push(r); host.stdin.write(command + "\n"); });
async function until(what, ms = 8000) { const end = Date.now() + ms; for (;;) { const v = await what(); if (v || Date.now() > end) return v; await nap(60); } }

/** A phone that writes down everything that happens to it. */
function phone({ room, device, key }) {
  const p = { states: [], got: [], why: 0, pieces: [], drawn: 0, answer: true, far: 0, slow: 0, free: 0, late: 0 };      // far: how long an answer takes; slow: how long the line needs for each picture
  p.link = new Link({ relay, room, device, key, on: { state: (s, w) => { p.states.push(s); if (s === "closed") p.why = w; }, message: (m) => p.got.push(m),
    picture: (u) => { p.pieces.push(u); if (u[1] === 1) { p.drawn++; const n = u[2] * 256 + u[3]; if (p.answer) { p.free = Math.max(p.free, Date.now()) + p.slow; p.late = p.free - Date.now(); setTimeout(() => p.link.send({ t: "got", n }), p.far + p.late); } } } } });
  p.is = (s) => until(() => p.states.at(-1) === s);
  p.next = async (t, ms) => { const i = await until(() => p.got.findIndex((m) => m.t === t) + 1, ms); return i ? p.got.splice(i - 1, 1)[0] : null; };
  p.link.connect();
  return p;
}
async function pair(pin = "2580") {
  const { code } = await tell("pair"), p = phone({ ...(await fromCode(code)), device: "pair" });
  await p.is("open");
  await p.link.send({ t: "pair", name: "Test phone", pin });
  const m = await p.next("paired");
  p.link.close();
  return m && { room: m.room, device: m.id, key: await lockKey(unb64(m.key)), raw: m.key, pc: m.pc, code };
}

await until(() => fetch(web).then((r) => r.ok, () => false), 20000);
await startHost();
const to = async (a) => (await tell("relay " + a)).to;
check("without an address it's Bolt's own, another one is taken, a wrong one isn't", (await to("")) === "go.mybolt.workers.dev" && (await to("https://my.example.org")) === "my.example.org" && (await to("http://example.org")) == null && (await to("hello")) == null);
console.log("\nUsing it");
const me = await pair();
check("a phone connects with the code on the screen", me?.room?.length === 32 && me.pc.length > 0, me);
let p = phone(me);
await p.is("open"); await p.link.send({ t: "in" });
check("straight after pairing it's in", await p.next("in"));
await p.link.send({ t: "ask", id: 1, text: "what time is it, ನಮಸ್ಕಾರ 👋" });
let r = await p.next("reply");
check("a question gets its answer", r?.id === 1 && r.text === "You said: what time is it, ನಮಸ್ಕಾರ 👋", r);
await p.link.send({ t: "ask", id: 2, text: "delete test.txt" });
let q = await p.next("question");
check("something risky asks first", q?.text.includes("Delete"), q);
await p.link.send({ t: "answer", q: q.q - 1, yes: true });
check("a yes to an older question does nothing", (await p.next("reply", 700)) === null);
await p.link.send({ t: "answer", q: q.q, yes: true });
r = await p.next("reply");
check("yes goes ahead", r?.text === "Deleted", r);
await p.link.send({ t: "ask", id: 3, text: "delete test.txt" });
q = await p.next("question"); await p.link.send({ t: "answer", q: q.q, yes: false });
r = await p.next("reply");
check("no leaves it alone", r?.text.includes("left it alone"), r);
let slow = [];
for (let i = 0; i < 12; i++) { const a = performance.now(); await p.link.send({ t: "ask", id: 10 + i, text: "hi" }); await until(() => p.got.some((m) => m.t === "reply" && m.id === 10 + i)); slow.push(performance.now() - a); }
console.log(`       there and back: ${Math.round(slow.sort((a, b) => a - b)[6])} ms`);
p.link.close(); p = phone(me); await p.is("open"); await p.link.send({ t: "in" }); await p.next("in");      // a new line, a new minute
const piece = (i) => b64(new Uint8Array(4000).map((_, k) => (k * 7 + i * 31) & 255)), all = new Uint8Array(54 * 4000);
for (let i = 0; i < 54; i++) all.set(unb64(piece(i)), i * 4000);
for (let i = 0; i < 54; i++) p.link.send({ t: "talk", id: 100, b: piece(i) });      // 13.5 seconds of talk at once, as after a gap in the internet
p.link.send({ t: "end", id: 100 });
const words = `${all.length} bytes ${[...new Uint8Array(await crypto.subtle.digest("SHA-256", all))].map((b) => b.toString(16).padStart(2, "0")).join("").slice(0, 12)}`;
check("13 seconds of sound arrive complete and in order", (await p.next("stop"))?.id === 100 && (await p.next("heard"))?.text === words, words);
r = await p.next("reply");
const parts = await until(() => p.got.filter((m) => m.t === "sound").length === 6 && p.got.filter((m) => m.t === "sound"));
check("the answer comes back as words and as sound", r?.sound === true && parts?.map((m) => unb64(m.b)[0] + (m.last ? "!" : "")).join() === "0,1,2,3,4,5!" && unb64(parts[0].b).length === 16000, parts?.length);
await p.link.send({ t: "hush" });
check("“be quiet” reaches Bolt", await until(async () => (await tell("status")).Asked.includes("hush")));
p.got.length = 0;
for (let i = 0; i < 12; i++) await p.link.send({ t: "ask", id: 30 + i, text: "hi" });
for (let i = 0; i < 9; i++) await p.link.send({ t: "talk", id: 200 + i, b: "AAAA" });
check("talking counts as asking: not more than 20 in a minute", await until(() => p.got.some((m) => m.t === "reply" && m.id >= 200 && !m.ok)));
p.link.close(); p = phone(me); await p.is("open"); await p.link.send({ t: "in" }); await p.next("in"); p.got.length = 0;
for (let i = 0; i < 21; i++) await p.link.send({ t: "ask", id: 30 + i, text: "hi" });
await until(() => p.got.filter((m) => m.t === "reply").length === 21);
check("more than 20 requests in a minute are held back", p.got.some((m) => m.ok === false && m.text.includes("Wait a minute")));

console.log("\nThe home screen");
p.link.close(); p = phone(me); await p.is("open"); await p.link.send({ t: "in" }); await p.next("in"); p.got.length = 0;
const now = async () => { await p.link.send({ t: "pc" }); return p.next("pc"); };
r = await now();
check("it shows how the PC is", r?.battery === 64 && r.volume === 0.42 && r.title === "Morning mix" && r.playing === true && typeof r.locked === "boolean", r);
await p.link.send({ t: "do", what: "volume", v: 0.8 }); await p.link.send({ t: "do", what: "play" }); await p.link.send({ t: "do", what: "next" });
r = await now();
check("volume, pause and next work", r?.volume === 0.8 && r.playing === false && r.title === "Next song", r);
await p.link.send({ t: "do", what: "volume", v: 99 });
check("a volume above the top is the top", (await now())?.volume === 1);
await p.link.send({ t: "do", what: "shutdown", v: 1 }); await now();
check("a button that doesn't exist does nothing", !(await tell("status")).Asked.some((a) => a.includes("shutdown")));

console.log("\nThe PC's screen");
const hands = () => tell("hands"), over = async (why) => { const m = await p.next("screen", 3000); return m?.on === false && m.why === why; };
await p.link.send({ t: "black", on: true }); await p.link.send({ t: "watch" }); await p.link.send({ t: "watch", pin: "9999" }); await p.link.send({ t: "black", on: true }); await p.link.send({ t: "hand", e: [["c", 0], ["t", "x"]] });
r = await p.next("pin?");
check("being connected isn't enough: without the PIN no picture and no mouse", r?.watch === true && (await p.next("pin?"))?.left === 3 && p.pieces.length === 0 && (await hands()).Did.length === 0 && !(await hands()).Watching, r);
const offer = ["v=0", "o=- 1 2 IN IP4 127.0.0.1", "s=-", "t=0 0", "a=group:BUNDLE 0", "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "c=IN IP4 0.0.0.0", "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx",
  "a=fingerprint:sha-256 " + Array(32).fill("AB").join(":"), "a=setup:actpass", "a=mid:0", "a=sctp-port:5000", "a=max-message-size:262144", ""].join("\r\n");
await p.link.send({ t: "rtc", offer });
check("and no direct connection either", !(await p.next("rtc", 1200)));
check("and the PC's screen can't be turned off", !(await hands()).Black);
await p.link.send({ t: "watch", pin: "2580" });
check("with the PIN it starts, and the PC says who is looking", (await p.next("screen"))?.on === true && (await hands()).Watching === "Test phone");
await until(() => p.drawn >= 1);
const v = (u, at) => u[at] * 256 + u[at + 1], jpeg = (u) => u[0] === 1 && u[12] === 0xff && u[13] === 0xd8, area = p.pieces.reduce((n, u) => { let i = 14; while (u[i + 1] !== 0xc0 && u[i + 1] !== 0xc2) i += 2 + v(u, i + 2); return n + v(u, i + 5) * v(u, i + 7); }, 0);
check("the first picture is the whole screen, in JPEG pieces", p.pieces.every(jpeg) && v(p.pieces[0], 4) === 1280 && v(p.pieces[0], 6) === 720 && area === 1280 * 720, area);
await nap(500);
check("nothing changes: nothing is sent", p.drawn === 1, p.drawn);
p.pieces.length = 0; await tell("paint red"); await until(() => p.drawn >= 2);
check("a small change: only that part is sent", p.pieces.length <= 2 && p.pieces.every((u) => u.length < 9000), p.pieces.map((u) => u.length));
await p.link.send({ t: "hand", e: [["m", 0.25, 2], ["c", 0], ["c", 1], ["d", 0], ["m", 0.3, 0.4], ["u", 0], ["w", -1.5], ["t", "hej 👋"], ["k", "ctrl+c"]] });
r = await until(async () => { const h = await hands(); return h.Did.length >= 11 && h.Did; });
check("mouse, wheel and keys arrive, in order and inside the screen", r?.join() === "move 0.25 1.00,left down,left up,right down,right up,left down,move 0.30 0.40,left up,wheel -1.5,type hej 👋,key ctrl+c", r);
check("the phone hears where the mouse is", await until(() => p.got.some((m) => m.t === "cur" && m.x === 0.3 && m.y === 0.4)));
await p.link.send({ t: "view", sharp: true }); await until(() => v(p.pieces.at(-1), 4) === 1600);
check("zoomed in, the picture gets sharper", v(p.pieces.at(-1), 4) === 1600);
await until(async () => { const n = p.drawn; await nap(300); return n === p.drawn; });
p.answer = false; const drawn = p.drawn;
for (let i = 0; i < 8; i++) { await tell("paint " + (i % 2 ? "red" : "white")); await nap(150); }
check("a phone that stops answering gets a few pictures and no more", p.drawn - drawn >= 2 && p.drawn - drawn <= 6, p.drawn - drawn);
p.answer = true; await p.link.send({ t: "watch", pin: "2580" }); await p.next("screen"); await p.link.send({ t: "rtc", offer }); check("with the PIN the PC answers with where it is", (await p.next("rtc"))?.answer?.includes("a=fingerprint")); await nap(300); p.got.length = 0;
p.far = 250; await p.link.send({ t: "hand", e: [["m", 0.5, 0.5]] });
{
  let on = true; const paint = (async () => { for (let i = 0; on; i++) { await tell("paint " + (i % 2 ? "red" : "white")); await nap(25); } })();
  await nap(3000); const from = p.drawn; await nap(3000); const fps = (p.drawn - from) / 3;
  p.slow = 200; await nap(3500); let late = 0; for (let i = 0; i < 25; i++) { late = Math.max(late, p.late); await nap(60); } p.slow = 0; on = false; await paint;
  console.log(`       a phone 250 ms away: ${fps.toFixed(1)} pictures a second`);
  check("a phone far away still gets a smooth picture", fps >= 11, fps);
  console.log(`       a line that takes 5 pictures a second: at most ${late} ms behind`);
  check("a slow line gets fewer pictures, not old ones", late <= 850, late);
}
p.far = 0; await nap(600); p.got.length = 0;
await tell("paint dark");
check("a locked PC shows nothing", await p.next("dark")); await tell("paint white");
await p.link.send({ t: "hand", e: [["d", 0]] }); await until(async () => (await hands()).Did.at(-1) === "left down");
await tell("stop");
check("Stop on the PC ends it, and a button that was held is let go", await over("stopped") && await until(async () => (await hands()).Did.at(-1) === "left up") && !(await hands()).Watching);
let did = (await hands()).Did.length; p.pieces.length = 0;
await p.link.send({ t: "hand", e: [["c", 0]] }); await tell("paint red"); await nap(500);
check("after that nothing gets through until the PIN is typed again", (await hands()).Did.length === did && p.pieces.length === 0);
await p.link.send({ t: "watch", pin: "2580" }); await p.next("screen"); await tell("screen off");
check("switching it off in Settings ends it", await over("stopped")); await p.link.send({ t: "watch", pin: "2580" });
check("and it can't be started then", await over("off")); await tell("screen on");
await p.link.send({ t: "watch", pin: "2580" }); await p.next("screen"); p.link.close();
check("the phone is gone: it's over at once", await until(async () => !(await hands()).Watching, 3000));
p = phone(me); await p.is("open"); await p.link.send({ t: "in" }); await p.next("in"); await p.link.send({ t: "hand", e: [["c", 0]] }); await nap(200);
check("a new connection doesn't get it back without the PIN", (await hands()).Did.length === did && p.pieces.length === 0);
await tell("idle 700"); await p.link.send({ t: "watch", pin: "2580" }); await p.next("screen");
check("untouched for a while it ends by itself", await over("idle")); await tell("idle 300000");

console.log("\nComing back");
p.link.close(); host.stdin.write("quit\n"); await nap(800); await startHost();
p = phone(me);
await p.is("open"); await p.link.send({ t: "in" });
check("it asks for the PIN", (await p.next("pin?"))?.left === 5);
const before = (await tell("status")).Asked.length;
await p.link.send({ t: "ask", id: 4, text: "open my mail" }); await p.link.send({ t: "talk", id: 5, b: "AAAA" }); await p.link.send({ t: "end", id: 5 });
await p.link.send({ t: "do", what: "lock" }); await p.link.send({ t: "pc" }); await p.link.send({ t: "watch" });
check("without the PIN nothing reaches Bolt, and nothing about the PC gets out", (await p.next("pin?"))?.left === 5 && await p.next("pin?") && await p.next("pin?") && await p.next("pin?") && await p.next("pin?") && await p.next("pin?") && !p.got.some((m) => m.t === "pc") && (await tell("status")).Asked.length === before);
await p.link.send({ t: "pin", pin: "1111" });
check("a wrong PIN is refused and counted", (await p.next("pin?"))?.left === 4);
await p.link.send({ t: "pin", pin: "2580" });
check("the right PIN lets it in", await p.next("in"));
check("and the count starts again", (await tell("status")).wrong[0] === 0);

await p.link.send({ t: "ask", id: 6, text: "slow one" }); await nap(200); p.link.close(); await nap(2000);
p = phone(me); await p.is("open"); await p.link.send({ t: "in" });
check("an answer that came while the phone was away is there when it's back", (await p.next("reply"))?.text === "You said: slow one");
{
  const opened = () => p.states.filter((s) => s === "open").length, was = opened(), from = Date.now();
  await tell("wake");
  check("after the PC slept, the connection is back within seconds", await until(() => opened() > was, 8000), p.states.slice(-5)); console.log(`       back after ${Date.now() - from} ms`);
  await p.link.send({ t: "in" }); check("and the phone is in again", await p.next("in")); p.got.length = 0;
}
p.link.close(); p = phone(me); await p.is("open"); await p.link.send({ t: "in" }); await p.next("in");
check("and only once", (await p.next("reply", 500)) === null);

console.log("\nTrying to break in");
/** The relay itself as the attacker: raw messages, no key. */
async function raw(room, first) { const ws = new WebSocket(`${relay}/ws?room=${room}&side=phone`), got = []; let closed = 0; ws.onmessage = (e) => got.push(e.data); ws.onclose = (e) => { closed = e.code || 1; }; await until(() => got.length); if (first) ws.send(first); return { ws, got, closed: () => closed }; }
const spy = []; const send = WebSocket.prototype.send;
WebSocket.prototype.send = function (d) { spy.push(d); return send.call(this, d); };
p.link.close(); p = phone(me); await p.is("open"); await p.link.send({ t: "in" }); await p.next("in"); await p.link.send({ t: "ask", id: 5, text: "echo secret-word" }); await p.next("reply");
WebSocket.prototype.send = send;
const mine = spy.filter((d) => d !== "ping");
let count = (await tell("status")).Asked.length;
p.link.ws.send(mine.at(-1));
check("a message sent twice closes the connection", await p.is("closed") && (await tell("status")).Asked.length === count);
let x = await raw(me.room, mine[0]);
await until(() => x.got.length > 1); for (const d of mine.slice(1)) if (x.ws.readyState === 1) x.ws.send(d);
check("a whole recorded visit played again does nothing", (await until(x.closed)) && (await tell("status")).Asked.length === count);
p = phone(me); await p.is("open");
const lock = p.link.keys; p.link.keys = { ...lock, sent: 3 }; await p.link.send({ t: "in" });
check("a message out of order closes the connection", await p.is("closed"));
p = phone(me); await p.is("open"); spy.length = 0; WebSocket.prototype.send = function (d) { const m = JSON.parse(d); const b = unb64(m.x); b[3] ^= 1; m.x = btoa(String.fromCharCode(...b)); return send.call(this, JSON.stringify(m)); };
await p.link.send({ t: "in" }); WebSocket.prototype.send = send;
check("a changed message closes the connection", await p.is("closed"));
p = phone({ ...me, key: await lockKey(crypto.getRandomValues(new Uint8Array(32))) });
await p.is("open"); await p.link.send({ t: "in" });
check("the right room and name with a wrong key get nothing", await p.is("closed") && p.got.length === 0);
x = await raw(me.room, JSON.stringify({ t: "hi", d: "0123456789abcdef", e: "AAAA", n: "AAAA" }));
check("an unknown phone is sent away", await until(x.closed));
x = await raw(me.room, "{not json");
check("rubbish is sent away", await until(x.closed));
x = new WebSocket(`${relay}/ws?room=${me.room}&side=pc`); let in_ = null; x.onopen = () => { in_ = true; }; x.onerror = () => { in_ = false; };
await until(() => in_ !== null);
check("a phone can't pretend to be the PC", in_ === false);

const passed = async () => local ? (await (await fetch(web + "/test/seen")).json()) : [], junkFrom = (await passed()).length;
// hundreds of broken messages, first without a key, then from a phone that is let in but went mad; somebody else's line must not notice
const other = phone(me); await other.is("open"); await other.link.send({ t: "in" }); await other.next("in");
const calm = () => other.states.join() === "connecting,open", dice = (n) => Math.floor(Math.random() * n);
const odd = [null, 5, -1, 1e308, 0.5, true, "", "x", "x".repeat(20000), "AAAA", "%%%", "\u0000", "\ud800", [], [null], {}, [[["down", 1, 1]]], "2580\n"];
const hi = { t: "hi", d: me.device, e: b64(new Uint8Array(65).fill(4)), n: b64(new Uint8Array(16)) };
const first = ["null", "5", "[]", "\"hi\"", "{}", "|", " ", "\u0000", "[".repeat(5000), "{\"t\":".repeat(300), "{\"c\":1,\"x\":\"AAAA\"}", "{\"t\":null}", "{\"t\":{}}"];
for (const k of ["t", "d", "e", "n"]) for (const v of odd) first.push(JSON.stringify({ ...hi, [k]: v }));
for (const k of ["d", "e", "n"]) { const m = { ...hi }; delete m[k]; first.push(JSON.stringify(m)); }
for (let i = 0; i < 40; i++) { const m = [...JSON.stringify(hi)]; for (let k = 0; k <= dice(6); k++) m[dice(m.length)] = String.fromCharCode(32 + dice(95)); first.push(m.join("")); }
for (const f of first) { const y = await raw(me.room, f); if (y.ws.readyState === 1) { y.ws.send("{\"c\":0,\"x\":null}"); y.ws.close(); } }
await nap(300); check(`${first.length} broken greetings: nobody else's line is cut`, calm(), other.states);
let sent = 0, lines = 1, mad = phone(me); await mad.is("open"); await mad.link.send({ t: "in" });
for (const t of ["ask", "answer", "talk", "end", "stop", "hush", "do", "pc", "view", "hand", "got", "rtc", "black", "away", "in", "nonsense"])
  for (const k of ["id", "text", "q", "yes", "b", "what", "v", "e", "n", "on", "offer", "cand", "mid", "sharp", "t"]) for (const v of [odd[dice(odd.length)], null]) {
    if (mad.states.at(-1) !== "open") { mad.link.close(); mad = phone(me); lines++; await mad.is("open"); await mad.link.send({ t: "in" }); }
    await mad.link.send(k === "t" ? v : { t, id: 1, [k]: v }); sent++; if (sent % 8 === 0) await nap(70);
  }
console.log(`       ${lines} of its lines were ended`); mad.link.close();
await nap(500); check(`${sent} mad messages from a phone that is let in: nobody else's line is cut`, calm(), other.states);
await other.link.send({ t: "pc" }); check("and the other line still gets its answers", (await other.next("pc"))?.battery === 64); other.link.close();
const junkTo = (await passed()).length;
const wrong = readFileSync(join(data, readdirSync(data).find((f) => f.startsWith("host") && f.endsWith(".log"))), "utf8").split("\n").filter((l) => l.includes("[ERR]"));
check("none of it was an error Bolt didn't expect", wrong.length === 0, wrong.slice(0, 4));
p = phone(me); await p.is("open"); await p.link.send({ t: "in" });
check("after all that the real phone still works", await p.next("in"));

const used = phone({ ...(await fromCode(me.code)), device: "pair" });
check("a used code is dead", await used.is("pc-off")); used.link.close();
const { code } = await tell("pair"), pr = await fromCode(code);
for (let i = 0; i < 5; i++) { const g = phone({ room: pr.room, device: "pair", key: await lockKey(new Uint8Array(32).fill(i)) }); await g.is("open"); await g.link.send({ t: "pair", name: "x", pin: "0000" }); await g.is("closed"); g.link.close(); }
check("five wrong tries cancel a code", (await until(async () => (await tell("status")).code === null)) && (await tell("status")).phones === 1);

p.link.close(); host.stdin.write("quit\n"); await nap(800); await startHost();
for (let i = 0; i < 5; i++) { p = phone(me); await p.is("open"); await p.link.send({ t: "in" }); await p.next("pin?", 3000); await p.link.send({ t: "pin", pin: "000" + i }); r = i < 4 ? await p.next("pin?") : await p.next("removed"); if (i < 4) p.link.close(); }
check("five wrong PINs remove the phone, even with new connections in between", r?.t === "removed" && (await tell("status")).phones === 0, r);
p = phone(me);
check("then it can't come back", !(await until(() => p.states.includes("open"), 1500))); p.link.close();
const two = await pair("44444444"); p = phone(two); await p.is("open"); await p.link.send({ t: "in" }); await p.next("in");
await tell("remove");
check("“Remove” on the PC tells the phone and cuts it off", (await p.next("removed")) && await p.is("closed")); p.link.close();

if (local) {
  // short words turn up in scrambled text by chance, so: every message is only a greeting or a locked box, and long secrets are nowhere
  const seen = (await passed()).filter((_, i) => i < junkFrom || i >= junkTo).map((m) => m.replace(/^[0-9a-f]{12}\|/, "")).filter((m) => m && m !== "{not json");
  const shapes = new Set(seen.map((m) => Object.keys(JSON.parse(m)).sort().join()));
  check(`the relay saw only greetings and locked messages (${seen.length})`, seen.length > 100 && [...shapes].every((k) => ["c,x", "d,e,n,t", "e,n,t"].includes(k)) && !/secret-word|Test phone|You said/.test(seen) && !seen.join().includes(me.raw), [...shapes]);
}
console.log(`\n${good} of ${good + bad} right`);
host.stdin.write("quit\n"); py?.kill(); await nap(500);
rmSync(data, { recursive: true, force: true });
process.exit(bad ? 1 : 0);
