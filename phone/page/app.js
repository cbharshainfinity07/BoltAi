import { Link, fromCode, lockKey, tidyCode, unb64 } from "./link.js";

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
  else if (s === "pc-off") { state("The PC is off, asleep or offline"); stopDoing(); if ($("lock").hidden) show("chat"); }
  else if (s === "open") { retry = 0; link.send({ t: "in" }); }
  else if (s === "closed") { state("Not connected"); stopDoing(); retryTimer = setTimeout(start, Math.min(30000, 1000 * 2 ** retry++)); }
}
document.addEventListener("visibilitychange", () => { if (!document.hidden && saved && link?.ws?.readyState !== 1) { retry = 0; start(); } });

$("pinform").onsubmit = (e) => { e.preventDefault(); $("pinerror").textContent = ""; link.send({ t: "pin", pin: $("pin").value }); $("pin").value = ""; };

async function got(m) {
  if (m.t === "pin?") {
    pinWanted = true;
    show("lock"); state("Connected", true);
    $("pinerror").textContent = m.left < 5 ? `Wrong PIN. ${m.left} ${m.left === 1 ? "try" : "tries"} left.` : "";
    $("pin").focus();
  }
  else if (m.t === "in") { pinWanted = false; show("chat"); state(m.locked ? "Connected · screen locked" : "Connected", true); }
  else if (m.t === "removed") { await forget("This phone was removed on the PC. Connect again to use it."); }
  else if (m.t === "doing") { if (m.id === asked) say("doing", m.text); }
  else if (m.t === "question") question(m);
  else if (m.t === "over") document.querySelector(`[data-q="${Number(m.q)}"] .answers`)?.remove();
  else if (m.t === "reply") { stopDoing(); say(m.ok ? "bolt" : "bolt bad", m.text); }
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
  for (const yes of [true, false]) {
    const k = document.createElement("button");
    k.textContent = yes ? "Yes" : "No"; k.className = yes ? "yes" : "";
    k.onclick = () => { row.remove(); link.send({ t: "answer", q: m.q, yes }); say("me", yes ? "Yes" : "No"); };
    row.append(k);
  }
  b.append(row); b.scrollIntoView({ block: "end" });
}
async function ask(text) {
  text = text.trim();
  if (!text) return;
  const id = Date.now();
  if (!(await link.send({ t: "ask", id, text }))) { say("bolt bad", "Not sent: your PC isn't connected right now."); return; }
  asked = id;
  $("tries").hidden = true;
  say("me", text); say("doing", "…");
}
$("askform").onsubmit = (e) => { e.preventDefault(); const t = $("ask").value; $("ask").value = ""; ask(t); };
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
