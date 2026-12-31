import { Link, b64, fromCode, lockKey, tidyCode, unb64 } from "./link.js";
import * as voice from "./voice.js";
import { ball, dots, wall } from "./dots.js";
import { glass, watch } from "./glass.js";
import { control } from "./control.js";
import { direct } from "./direct.js";

const $ = (id) => document.getElementById(id);
const relay = location.origin.replace(/^http/, "ws");
let saved = null, link = null, retry = 0, retryTimer = 0, asked = 0, doing = null, pairing = null, pinWanted = false;

// ---- what this phone keeps: which PC, and a key that scripts can use but not read
const db = () => new Promise((ok, no) => { const r = indexedDB.open("bolt", 1); r.onupgradeneeded = () => r.result.createObjectStore("kept"); r.onsuccess = () => ok(r.result); r.onerror = () => no(r.error); });
const kept = async (mode, act) => { const d = await db(); return new Promise((ok, no) => { const r = act(d.transaction("kept", mode).objectStore("kept")); r.onsuccess = () => { d.close(); ok(r.result); }; r.onerror = () => { d.close(); no(r.error); }; }); };

let page = "";
function show(name) {
  page = name;
  for (const m of ["pair", "lock", "home", "control", "chat"]) $(m).hidden = m !== name;
  if (name !== "control") { hands.stop(); short.stop(); }
  if (name !== "lock") forControl = false;
  const over = name === "chat" || name === "control" || forControl;      // these lie on top of the home page
  $("forget").hidden = !saved || over; $("back").hidden = !over; $("end").hidden = name !== "control"; if (name !== "control") $("black").hidden = true;
  document.body.classList.toggle("control", name === "control");
  $("pinwhy").hidden = !forControl;
  if (name === "home") look(); else clearTimeout(lookTimer);
  if (name === "lock") { typed = ""; pinDots(); }
}
/** The talk page lies on top of the home page: the phone's own Back button closes it. */
function openChat() { if (page === "chat") return; if (history.state !== "chat") history.pushState("chat", ""); show("chat"); }
const goHome = () => { if (page === "control") link?.send({ t: "unwatch" }); hush(); show("home"); if (link?.keys) state("Connected", true); };
addEventListener("popstate", () => { if (page === "chat" || page === "control" || forControl) goHome(); });
$("back").onclick = $("end").onclick = () => { if (history.state) history.back(); else goHome(); };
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
  dots($("title"), saved.pc || "Bolt");
  link = new Link({ relay, room: saved.room, device: saved.device, key: saved.key, on: { state: linkState, message: got, picture: (u) => hands.piece(u) } });
  link.connect();
}

function linkState(s) {
  if (page === "control" && (s === "pc-off" || s === "closed")) { note("The connection to the PC stopped."); leave(); }
  if (s === "connecting") state("Connecting…");
  else if (s === "pc-off") { state("The PC is off, asleep or offline"); lostTalk(); stopDoing(); away(); if (page !== "chat") show("home"); }
  else if (s === "open") { retry = 0; link.send({ t: "in" }); }
  else if (s === "closed") { state("Not connected"); lostTalk(); stopDoing(); away(); retryTimer = setTimeout(start, Math.min(30000, 1000 * 2 ** retry++)); }
}
document.addEventListener("visibilitychange", () => { if (document.hidden) { hush(); clearTimeout(lookTimer); if (page === "control") { link?.send({ t: "unwatch" }); note("It ended because you left the page."); leave(); } } else if (saved && link?.ws?.readyState !== 1) { retry = 0; start(); } else look(); });

// ---- the PIN: 4 to 8 digits, so the last key says that it's complete
let typed = "";
function pinDots() {
  $("pindots").replaceChildren(...Array.from({ length: Math.max(4, typed.length) }, (_, i) => Object.assign(document.createElement("i"), { className: i < typed.length ? "on" : "" })));
  $("pindots").setAttribute("aria-label", `${typed.length} digits`);
  $("keys").lastChild.disabled = typed.length < 4;
}
function key(k) {
  if (k === "ok") { if (typed.length >= 4) { $("pinerror").textContent = ""; link?.send({ t: forControl ? "watch" : "pin", pin: typed }); typed = ""; } }
  else if (k === "del") typed = typed.slice(0, -1);
  else if (typed.length < 8) typed += k;
  pinDots();
}
for (const k of [1, 2, 3, 4, 5, 6, 7, 8, 9, "del", 0, "ok"]) {
  const b = document.createElement("button");
  b.className = "lg"; b.setAttribute("aria-label", k === "del" ? "Delete" : k === "ok" ? "Unlock" : k);
  if (typeof k === "number") dots(b, String(k)); else b.innerHTML = `<svg viewBox="0 0 24 24"><path d="${k === "ok" ? "M5 12.5l4.5 4.5L19 7.5" : "M9 6h11v12H9l-6-6zM12 10l5 4M17 10l-5 4"}"/></svg>`;
  b.onclick = () => { navigator.vibrate?.(8); key(k); };
  $("keys").append(b);
}
addEventListener("keydown", (e) => { if (page !== "lock") return; const k = /^\d$/.test(e.key) ? e.key : { Backspace: "del", Enter: "ok" }[e.key]; if (k) { e.preventDefault(); key(k); } });

// ---- the home screen: how the PC is right now, and buttons that work at once
let pc = null, lookTimer = 0, volumeAt = 0, sentAt = 0, sendTimer = 0;
/** Asks the PC while this page is on the screen, and only then. */
function look(soon = 0) {
  clearTimeout(lookTimer);
  if (page !== "home" || document.hidden) return;
  lookTimer = setTimeout(async () => { if (!pinWanted) await link?.send({ t: "pc" }); look(6000); }, soon);
}
let ready = false;      // connected and past the PIN; an older Bolt on the PC sends no "pc", but can still be talked to
function away() { pc = null; ready = false; home(); }
const move = ball($("ball")), move2 = ball($("ball2"));
function tip() { $("padtip").classList.toggle("talking", !!talk); $("tip").textContent = talk ? $("talkstate").textContent : noted ? noted : ready ? "Tap the ball to talk" : ""; $("talk").disabled = !ready; $("talk").setAttribute("aria-label", talk ? "Done talking" : "Talk to Bolt"); }
/** The ball and the light around the screen move while Bolt listens. */
function listening(on) { document.body.classList.toggle("listening", on); if (on) { (page === "control" ? move2 : move)(() => (talk ? Math.sqrt(levels.at(-1)) : null)); watch(); } tip(); }
function home() {
  const on = !!pc;
  $("control-pc").hidden = !on || typeof pc.screen !== "boolean";      // an older Bolt can't do it
  for (const id of ["lockpc", "mute"]) $(id).disabled = !on;
  dots($("battery"), !on ? "" : pc.battery === null ? "" : `${pc.battery}%`);
  $("battery").setAttribute("aria-label", "Battery"); $("charging").toggleAttribute("hidden", !pc?.charging || pc.battery === null);
  $("edge").style.setProperty("--b", !on ? 0 : pc.battery === null ? 1 : pc.battery / 100);
  $("lockpc").setAttribute("aria-label", pc?.locked ? "Locked" : "Lock PC");
  $("lockpc").classList.toggle("on", !!pc?.locked);
  const loud = pc?.volume ?? 0, sound = on && pc.volume !== null;
  $("mute").disabled = !sound; $("mute").setAttribute("aria-pressed", !!pc?.muted); $("mute").classList.toggle("on", !!pc?.muted);
  $("volume").classList.toggle("off", !sound); $("volume").style.setProperty("--v", loud); $("volume").setAttribute("aria-valuenow", Math.round(loud * 100)); $("volume").setAttribute("aria-disabled", !sound);
  $("music").hidden = $("play").disabled = $("next").disabled = !pc?.title;
  $("song").textContent = pc?.title ?? ""; $("artist").textContent = pc?.artist ?? "";
  $("play").setAttribute("aria-label", pc?.playing ? "Pause" : "Play"); $("play").querySelector("path").setAttribute("d", pc?.playing ? "M9 6v12M15 6v12" : "M8 5l11 7-11 7z");
  tip();
}
function press(what, v = 0) { link?.send({ t: "do", what, v }); look(600); }
$("lockpc").onclick = () => { press("lock"); look(3200); };
$("mute").onclick = () => { pc.muted = !pc.muted; home(); press("mute", pc.muted ? 1 : 0); };
$("play").onclick = () => { pc.playing = !pc.playing; home(); press("play"); };
$("next").onclick = () => press("next");
function volume(v) {      // at most six a second, and always the last one
  if (pc?.volume == null) return;
  pc.volume = Math.min(1, Math.max(0, v)); if (pc.volume > 0) pc.muted = false;
  volumeAt = Date.now(); home(); watch();
  clearTimeout(sendTimer);
  sendTimer = setTimeout(() => { sentAt = Date.now(); if (pc) link?.send({ t: "do", what: "volume", v: Math.round(pc.volume * 100) / 100 }); }, Math.max(0, sentAt + 160 - Date.now()));
}
{
  const bar = $("volume"), at = (e) => { const b = bar.querySelector(".lines").getBoundingClientRect(); volume((e.clientX - b.left) / b.width); };
  let down = false;
  bar.onpointerdown = (e) => { down = true; bar.setPointerCapture(e.pointerId); at(e); };
  bar.onpointermove = (e) => { if (down) at(e); };
  bar.onpointerup = bar.onpointercancel = () => { down = false; };
  bar.onkeydown = (e) => { const by = { ArrowLeft: -0.05, ArrowDown: -0.05, ArrowRight: 0.05, ArrowUp: 0.05 }[e.key]; if (by) { e.preventDefault(); volume((pc?.volume ?? 0) + by); } };
}
$("open").onclick = () => { openChat(); if (matchMedia("(pointer: fine)").matches) $("ask").focus(); };
$("talk").onclick = () => { if (talk) $("talkdone").onclick(); else if (voice.canTalk()) listen(open_); else { openChat(); $("ask").focus(); } };      // what was heard opens the talk page by itself

$("talk2").onclick = () => $("talk").onclick();

// ---- the PC's screen: the PIN is asked every time, and the PC checks it
const hands = control((m) => { if (!short.send(m)) link?.send(m); });
const short = direct((m) => link?.send(m), (u) => { if (u[0] === 1) hands.piece(u); else got(JSON.parse(new TextDecoder().decode(u))); }, (open) => { if (page === "control") state(open ? "Live, direct" : "Live", true); });
let forControl = false, noted = "", noteTimer = 0;
/** A line under the ball, for a while. */
function note(text) { noted = text; clearTimeout(noteTimer); noteTimer = setTimeout(() => { noted = ""; tip(); }, 9000); tip(); }
function leave() { show("home"); if (history.state === "control") history.back(); }
$("control-pc").onclick = () => {
  if (!pc?.screen) { note("On your PC, open Bolt Settings › Phone and let your phone see the screen."); return; }
  hush(); forControl = true; $("pinerror").textContent = ""; $("pinwhy").textContent = `to see and control ${saved.pc || "your PC"}`;
  history.pushState("control", ""); show("lock");
};
const WHY = { off: "On your PC, open Bolt Settings › Phone and let your phone see the screen.", busy: "Another phone is controlling the PC right now.", stopped: "It was stopped on the PC.",
  idle: "It ended because nothing was touched for five minutes.", error: "The PC couldn't show its screen. Try again." };
function screen(m) {
  if (m.on) { if (!forControl) { link.send({ t: "unwatch" }); return; } $("say").replaceChildren(); show("control"); hands.start(); state("Live", true); $("black").hidden = typeof m.black !== "boolean"; black(m.black); if (m.direct) short.start(); watch(); return; }
  if (page === "control" || forControl) { note(WHY[m.why] ?? "It's over."); leave(); state("Connected", true); }
}

/** The PC's own screen: black for whoever is there, while this phone still sees it. An older Bolt doesn't know it, then there is no button. */
function black(on) { const b = $("black"); b.disabled = false; b.classList.toggle("on", !!on); b.setAttribute("aria-pressed", !!on); }
$("black").onclick = () => { $("black").disabled = true; setTimeout(() => { $("black").disabled = false; }, 6000); navigator.vibrate?.(8); link?.send({ t: "black", on: !$("black").classList.contains("on") }); };
const NOT = { above: "The Start menu, Alt+Tab and notifications would show on the PC, so they stay hidden while its screen is off. Tell Bolt what to open instead.", locked: "The PC is locked, so its screen stays as it is.", nolock: "Locking is switched off on this PC, so Bolt won't hide the screen: anyone could use it.", cant: "This PC can't turn its screen off for others." };
function blackSaid(m) {
  const was = $("black").classList.contains("on"); black(m.on);
  if (page !== "control") return;
  if (m.why) say(m.why === "above" ? "bolt" : "bolt bad", NOT[m.why] ?? NOT.cant);
  else if (m.on && !was) say("bolt", "The PC's screen is off now, and its sound too. It stays off after you end this. A key or a click there locks the PC.");
  else if (!m.on && was) say("bolt", "The PC's screen is on again.");
}

async function got(m) {
  if (m.t === "screen") screen(m);
  else if (m.t === "black") blackSaid(m);
  else if (m.t === "rtc") short.heard(m);
  else if (m.t === "cur") hands.mouse(m);
  else if (m.t === "dark") hands.dark();
  else if (m.t === "pin?") {
    if (!m.watch) forControl = false;
    if (!m.watch) { pinWanted = true; ready = false; }
    if (m.watch && !forControl) return;
    hush();
    if (page !== "lock" || !m.watch) show("lock"); state("Connected", true);
    $("pinerror").textContent = m.left < 5 ? `Wrong PIN. ${m.left} ${m.left === 1 ? "try" : "tries"} left.` : "";
    if (m.left < 5) { navigator.vibrate?.([40, 60, 40]); $("pindots").classList.remove("no"); void $("pindots").offsetWidth; $("pindots").classList.add("no"); }
  }
  else if (m.t === "in") { pinWanted = false; ready = true; quietTo = 0; tip(); if (page === "control" || forControl) leave();
    show(page === "chat" || (page === "lock" && history.state === "chat") ? "chat" : "home"); state("Connected", true); watch(); }
  else if (m.t === "pc") { const mine = Date.now() - volumeAt < 1500 && pc ? pc.volume : null; pc = m; if (mine !== null) pc.volume = mine; home(); }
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
let sayTimer = 0;
function bubble(kind, text) {
  const b = document.createElement("div");
  if (page === "home") openChat();      // an answer or a question that came while the phone was away
  b.className = `b ${kind}`; b.textContent = text;
  if (page === "control") {      // over the touchpad, and only the newest
    $("say").replaceChildren(b); clearTimeout(sayTimer);
    if (!kind.includes("doing")) sayTimer = setTimeout(() => { if (!b.querySelector("button")) b.remove(); }, 9000);
    return b;
  }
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
  levels.fill(0); draw(); listening(true);
  $("ask").blur();
  try {
    if (again) voice.blip();
    const on = await voice.open({
      piece: (b) => { if (talk === mine) link.send({ t: "talk", id: mine.id, q, b: b64(b) }); },
      level: (v) => { if (talk !== mine) return; if (!mine.on) { mine.on = true; $("talkstate").textContent = q ? "Say yes or no" : "Listening…"; tip(); } levels.shift(); levels.push(v); draw(); },
    });
    if (on && !again) navigator.vibrate?.(15);
  } catch (e) {
    if (talk !== mine) return;
    endTalk();
    say("bolt bad", e?.name === "NotAllowedError" ? "Bolt can't use the microphone. Allow it for this page in your phone's browser settings, then try again."
      : e?.name === "NotFoundError" ? "This device has no microphone." : "The microphone didn't start. Close other apps that use it and try again.");
  }
}
function endTalk() { if (!talk) return; talk = null; voice.close(); $("talkbar").hidden = true; $("askform").hidden = false; listening(false); }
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
  bars.clearRect(0, 0, w, h); bars.fillStyle = getComputedStyle($("bars")).color;
  levels.forEach((v, i) => { const tall = Math.max(6, Math.sqrt(v) * h); bars.fillRect(i * step + 3, (h - tall) / 2, step - 6, tall); });
}
for (const b of $("tries").children) b.onclick = () => ask(b.textContent);

async function forget(why = "") {
  clearTimeout(retryTimer); link?.close(); link = null; saved = null;
  await kept("readwrite", (s) => s.delete("pc"));
  $("log").replaceChildren(); away(); $("pairerror").textContent = why;
  state(""); show("pair");
}
$("forget").onclick = async () => { if (confirm("Disconnect this phone from your PC?")) { await link?.send({ t: "bye" }); await forget(); } };

// the keyboard opens: keep the newest message and the box above it (an iPhone draws its keyboard over the page)
new ResizeObserver(() => { $("log").scrollTop = $("log").scrollHeight; }).observe($("log"));
// the whole screen, without Chrome's bars, from the first tap on; whoever leaves it is left alone until the next "Control my PC"
let wantsFull = true;
addEventListener("click", (e) => {
  if (e.target.closest("#control-pc")) wantsFull = true;
  if (!wantsFull || !saved || document.fullscreenElement || e.target.closest("input, textarea") || !matchMedia("(pointer: coarse)").matches || matchMedia("(display-mode: fullscreen)").matches) return;
  document.documentElement.requestFullscreen?.({ navigationUI: "hide" }).catch(() => {});
});
document.addEventListener("fullscreenchange", () => { if (!document.fullscreenElement && !document.hidden) wantsFull = false; });

window.visualViewport?.addEventListener("resize", () => { document.body.style.height = `${visualViewport.height}px`; scrollTo(0, 0); });

// ---- begin
const lines = wall($("wall"));
new ResizeObserver(() => { const b = $("talk").getBoundingClientRect(); if (b.height && !visualViewport?.offsetTop) lines(b.top + b.height / 2, $("open").getBoundingClientRect().top - 10); }).observe($("talk"));
for (const h of document.querySelectorAll("[data-say]")) dots(h, h.dataset.say);
home(); glass();
if (location.hash.length > 1) { $("code").value = decodeURIComponent(location.hash.slice(1)).slice(0, 20); history.replaceState(null, "", location.pathname); }
const iphone = /iPhone|iPad/.test(navigator.userAgent), app = navigator.standalone || matchMedia("(display-mode: standalone)").matches;
$("homefirst").hidden = !iphone || app;
saved = await kept("readonly", (s) => s.get("pc")).catch(() => null) ?? null;
if (saved) { show("home"); start(); } else show("pair");
