import { Link, b64, fromCode, lockKey, tidyCode, unb64 } from "./link.js";
import * as voice from "./voice.js";

const $ = (id) => document.getElementById(id);
const relay = location.origin.replace(/^http/, "ws");
let saved = null, link = null, retry = 0, retryTimer = 0, asked = 0, doing = null, pairing = null, pinWanted = false;

// ---- what this phone keeps: which PC, and a key that scripts can use but not read
const db = () => new Promise((ok, no) => { const r = indexedDB.open("bolt", 1); r.onupgradeneeded = () => r.result.createObjectStore("kept"); r.onsuccess = () => ok(r.result); r.onerror = () => no(r.error); });
const kept = async (mode, act) => { const d = await db(); return new Promise((ok, no) => { const r = act(d.transaction("kept", mode).objectStore("kept")); r.onsuccess = () => { d.close(); ok(r.result); }; r.onerror = () => { d.close(); no(r.error); }; }); };

function show(name) { for (const m of ["pair", "lock", "chat"]) $(m).hidden = m !== name; $("forget").hidden = !saved; }
function state(text, on = false) { $("state").textContent = text; $("dot").classList.toggle("on", on); }

// ---- pairing with the code on the PC's screen
$("pairform").onsubmit = async (e) => {
  e.preventDefault();
  const code = tidyCode($("code").value), pin = $("newpin").value, bad = $("pairerror");
  bad.textContent = "";
  if (code.length !== 12) { bad.textContent = "The code has 12 letters and numbers."; $("code").focus(); return; }
  if (!/^\d{4,8}$/.test(pin)) { bad.textContent = "Choose a PIN of 4 to 8 digits."; $("newpin").focus(); return; }
  $("pairgo").disabled = true;
  state("Connecting…");
  const done = (text) => { clearTimeout(timer); pairing?.close(); pairing = null; $("pairgo").disabled = false; if (text) { bad.textContent = text; state(""); } };
  const timer = setTimeout(() => done("Bolt didn't answer. Check the code, and that it's still on the PC's screen."), 15000);
  const { room, key } = await fromCode(code);
  pairing?.close();
  pairing = new Link({ relay, room, device: "pair", key, on: {
    state: (s, why) => {
      if (s === "open") pairing.send({ t: "pair", name: phoneName(), pin });
      else if (s === "pc-off") done("Bolt isn't waiting for this code. Click “Connect a phone” on the PC again.");
      else if (s === "closed" && pairing) done(why === 4003 || why === 4000 ? "That code didn't work. Check it, or get a new one on the PC." : "The connection stopped. Try again.");
    },
    message: async (m) => {
      if (m.t !== "paired") return;
      saved = { room: m.room, device: m.id, pc: m.pc, key: await lockKey(unb64(m.key)) };
      await kept("readwrite", (s) => s.put(saved, "pc"));
      $("newpin").value = $("code").value = "";
      done("");
      navigator.storage?.persist?.();
      start();
    },
  } });
  pairing.connect();
};

function phoneName() {
  const u = navigator.userAgent;
  return /iPhone/.test(u) ? "iPhone" : /iPad/.test(u) ? "iPad" : /Android/.test(u) ? "Android phone" : "Browser";
}

// ---- the connection to the PC
function start() {
  clearTimeout(retryTimer);
  link?.close();
  $("title").textContent = saved.pc || "Bolt";
  link = new Link({ relay, room: saved.room, device: saved.device, key: saved.key, on: { state: linkState, message: got } });
  link.connect();
}

function linkState(s) {
  if (s === "connecting") state("Connecting…");
  else if (s === "pc-off") { state("The PC is off, asleep or offline"); lostTalk(); stopDoing(); if ($("lock").hidden) show("chat"); }
  else if (s === "open") { retry = 0; link.send({ t: "in" }); }
  else if (s === "closed") { state("Not connected"); lostTalk(); stopDoing(); retryTimer = setTimeout(start, Math.min(30000, 1000 * 2 ** retry++)); }
}
document.addEventListener("visibilitychange", () => { if (document.hidden) hush(); else if (saved && link?.ws?.readyState !== 1) { retry = 0; start(); } });

$("pinform").onsubmit = (e) => { e.preventDefault(); $("pinerror").textContent = ""; link.send({ t: "pin", pin: $("pin").value }); $("pin").value = ""; };

async function got(m) {
  if (m.t === "pin?") {
    pinWanted = true; hush();
    show("lock"); state("Connected", true);
    $("pinerror").textContent = m.left < 5 ? `Wrong PIN. ${m.left} ${m.left === 1 ? "try" : "tries"} left.` : "";
    $("pin").focus();
  }
  else if (m.t === "in") { pinWanted = false; quietTo = 0; show("chat"); state(m.locked ? "Connected · screen locked" : "Connected", true); }
  else if (m.t === "removed") { await forget("This phone was removed on the PC. Connect again to use it."); }
  else if (m.t === "doing") { if (m.id === asked) say("doing", m.text); }
  else if (m.t === "question") { question(m); if (m.sound) next = { q: m.q }; }
  else if (m.t === "over") { document.querySelector(`[data-q="${Number(m.q)}"] .answers`)?.remove(); if (open_ === m.q) open_ = 0; if (talk?.q === m.q) hush(); if (next?.q === m.q) next = null; }
  else if (m.t === "reply") { stopDoing(); say(m.ok ? "bolt" : "bolt bad", m.text); next = m.sound && m.more ? { q: 0 } : null; }
  else if (m.t === "stop") { if (talk?.id === m.id) { endTalk(); say("doing", "…"); patience(m.id); } }
  else if (m.t === "heard") heard(m);
  else if (m.t === "sound") sound(m);
}

// ---- talking
function say(kind, text) {
  if (kind === "doing") { if (!doing) { doing = bubble("bolt doing", ""); } doing.textContent = text; }
  else return bubble(kind, text);
}
function stopDoing() { doing?.remove(); doing = null; }
function bubble(kind, text) {
  const b = document.createElement("div");
  b.className = `b ${kind}`; b.textContent = text;
  $("log").append(b); b.scrollIntoView({ block: "end" });
  while ($("log").children.length > 200) $("log").firstChild.remove();
  return b;
}
function question(m) {
  stopDoing();
  const b = say("bolt", m.detail ? `${m.text}\n${m.detail}` : m.text), row = document.createElement("div");
  b.dataset.q = Number(m.q);
  row.className = "answers";
  open_ = m.q;
  for (const yes of [true, false]) {
    const k = document.createElement("button");
    k.textContent = yes ? "Yes" : "No"; k.className = yes ? "yes" : "";
    k.onclick = () => { row.remove(); open_ = 0; hush(); link.send({ t: "answer", q: m.q, yes }); say("me", yes ? "Yes" : "No"); };
    row.append(k);
  }
  b.append(row); b.scrollIntoView({ block: "end" });
}
async function ask(text) {
  text = text.trim();
  if (!text) return;
  hush();
  const id = Date.now();
  if (!(await link.send({ t: "ask", id, text }))) { say("bolt bad", "Not sent: your PC isn't connected right now."); return; }
  asked = id;
  $("tries").hidden = true;
  say("me", text); say("doing", "…");
}
$("askform").onsubmit = (e) => { e.preventDefault(); const t = $("ask").value; $("ask").value = ""; which(); ask(t); };
const which = () => { const typed = $("ask").value.length > 0 || !voice.canTalk(); $("send").hidden = !typed; $("mic").hidden = typed; };
$("ask").oninput = which; which();

// ---- speaking instead of typing: the PC writes it down and notices when the sentence is over
// last: the newest thing said (with lastQ, the question it answers); open_: the yes/no question on the screen; next: listen again after the answer;
// quietTo: the newest spoken answer that is over or was stopped, so its late pieces stay silent
let talk = null, last = 0, lastQ = 0, answer = null, next = null, open_ = 0, waitTimer = 0, quietTo = 0;

$("mic").onclick = () => listen(open_);
$("talkdone").onclick = () => { if (!talk) return; const id = talk.id; endTalk(); link.send({ t: "end", id }); say("doing", "…"); patience(id); };
$("talkstop").onclick = () => hush();

async function listen(q = 0, again = false) {
  hush();
  if (!link?.keys || pinWanted) { say("bolt bad", "Your PC isn't connected right now."); return; }
  const mine = talk = { id: Math.max(Date.now(), last + 1), q };
  last = mine.id; lastQ = q;
  if (!q) asked = 0;                 // whatever was asked before may still finish, but quietly
  $("askform").hidden = true; $("talkbar").hidden = false; $("talkstate").textContent = "Starting…"; $("tries").hidden = true;
  levels.fill(0); draw();
  $("ask").blur();
  try {
    if (again) voice.blip();
    const on = await voice.open({
      piece: (b) => { if (talk === mine) link.send({ t: "talk", id: mine.id, q, b: b64(b) }); },
      level: (v) => { if (talk !== mine) return; if (!mine.on) { mine.on = true; $("talkstate").textContent = q ? "Say yes or no" : "Listening…"; } levels.shift(); levels.push(v); draw(); },
    });
    if (on && !again) navigator.vibrate?.(15);
  } catch (e) {
    if (talk !== mine) return;
    endTalk();
    say("bolt bad", e?.name === "NotAllowedError" ? "Bolt can't use the microphone. Allow it for this page in your phone's browser settings, then try again."
      : e?.name === "NotFoundError" ? "This device has no microphone." : "The microphone didn't start. Close other apps that use it and try again.");
  }
}
function endTalk() { if (!talk) return; talk = null; voice.close(); $("talkbar").hidden = true; $("askform").hidden = false; }
/** Quiet: stops listening and stops Bolt's voice. */
function hush() {
  clearTimeout(waitTimer); next = null;
  const spoke = voice.quiet() || answer;
  if (answer) quietTo = answer.part;
  answer = null;
  if (talk || spoke) link?.send({ t: "hush" });
  endTalk();
}
function lostTalk() { if (talk) say("bolt bad", "The connection stopped. Say it again when your PC is back."); clearTimeout(waitTimer); next = null; answer = null; voice.quiet(); endTalk(); }
function patience(id) { clearTimeout(waitTimer); waitTimer = setTimeout(() => { if (last === id) { stopDoing(); say("bolt bad", "Your PC didn't answer. Try again."); } }, 40000); }

function heard(m) {
  if (m.id !== last) return;
  clearTimeout(waitTimer); endTalk(); stopDoing();
  if (m.text) say("me", m.text);
  if (m.note) say("bolt", m.note);
  else if (m.text) { if (!lastQ) asked = m.id; say("doing", "…"); }
}
function sound(m) {
  if (m.id !== asked || talk || m.part <= quietTo) return;
  if (answer?.part !== m.part) {
    if (answer && m.part < answer.part) return;
    answer = new voice.Answer(() => { const n = next; answer = null; next = null; quietTo = m.part; if (n && !document.hidden) listen(n.q, true); });
    answer.part = m.part;
  }
  answer.add(unb64(m.b), m.rate || 16000, m.last);
}

const levels = new Array(40).fill(0), bars = $("bars").getContext("2d");
function draw() {
  const { width: w, height: h } = $("bars"), step = w / levels.length;
  bars.clearRect(0, 0, w, h); bars.fillStyle = "#0a84ff";
  levels.forEach((v, i) => { const tall = Math.max(6, Math.sqrt(v) * h); bars.fillRect(i * step + 3, (h - tall) / 2, step - 6, tall); });
}
for (const b of $("tries").children) b.onclick = () => ask(b.textContent);

async function forget(why = "") {
  clearTimeout(retryTimer); link?.close(); link = null; saved = null;
  await kept("readwrite", (s) => s.delete("pc"));
  $("log").replaceChildren(); $("title").textContent = "Bolt"; $("pairerror").textContent = why;
  state(""); show("pair");
}
$("forget").onclick = async () => { if (confirm("Disconnect this phone from your PC?")) { await link?.send({ t: "bye" }); await forget(); } };

// the keyboard opens: keep the newest message and the box above it (an iPhone draws its keyboard over the page)
new ResizeObserver(() => { $("log").scrollTop = $("log").scrollHeight; }).observe($("log"));
window.visualViewport?.addEventListener("resize", () => { document.body.style.height = `${visualViewport.height}px`; scrollTo(0, 0); });

// ---- begin
if (location.hash.length > 1) { $("code").value = decodeURIComponent(location.hash.slice(1)).slice(0, 20); history.replaceState(null, "", location.pathname); }
const iphone = /iPhone|iPad/.test(navigator.userAgent), app = navigator.standalone || matchMedia("(display-mode: standalone)").matches;
$("homefirst").hidden = !iphone || app;
saved = await kept("readonly", (s) => s.get("pc")).catch(() => null) ?? null;
if (saved) { show("chat"); start(); } else show("pair");
