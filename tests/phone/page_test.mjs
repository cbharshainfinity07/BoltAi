// The phone page itself, in Chrome as an Android phone, connected to Bolt's real phone code: taps, drags, the PIN, the Back button.
//   node tests/phone/page_test.mjs [folder for pictures]      needs Chrome, Python with aiohttp, and tests/phone/host built (Release)
import { spawn } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url)), data = mkdtempSync(join(tmpdir(), "bolt-page-")), out = process.argv[2], web = "http://127.0.0.1:8792";
if (out) mkdirSync(out, { recursive: true });
const nap = (ms) => new Promise((r) => setTimeout(r, ms));
async function until(what, ms = 8000) { const end = Date.now() + ms; for (;;) { const v = await what(); if (v || Date.now() > end) return v; await nap(60); } }
let good = 0, bad = 0, host, waiting = [];
function check(what, ok, more = "") { ok ? good++ : bad++; console.log(`${ok ? "  ok  " : "FAILED"} ${what}${ok ? "" : "  " + JSON.stringify(more)}`); }

const py = spawn("python", [join(here, "local_relay.py"), "8792"], { stdio: "ignore" });
async function startHost() {
  host = spawn(join(here, "host/bin/Release/net10.0-windows10.0.22621.0/host.exe"), [web, join(data, "pc")]);
  createInterface({ input: host.stdout }).on("line", (l) => waiting.shift()?.(JSON.parse(l)));
  await new Promise((r) => waiting.push(r));
}
const tell = (command) => new Promise((r) => { waiting.push(r); host.stdin.write(command + "\n"); });
const asked = async () => (await tell("status")).Asked;

const exe = [process.env.CHROME, "C:/Program Files/Google/Chrome/Application/chrome.exe", "C:/Program Files (x86)/Google/Chrome/Application/chrome.exe"].find((f) => f && existsSync(f));
const chrome = spawn(exe, ["--headless=new", "--remote-debugging-port=9402", `--user-data-dir=${join(data, "chrome")}`, "--no-first-run", "--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream", "about:blank"], { stdio: "ignore" });
const tab = await until(() => fetch("http://127.0.0.1:9402/json").then((r) => r.json()).then((l) => l.find((t) => t.type === "page"), () => null), 20000);
const ws = new WebSocket(tab.webSocketDebuggerUrl), calls = new Map(), errors = [];
await new Promise((r) => { ws.onopen = r; });
let n = 0;
ws.onmessage = ({ data }) => { const m = JSON.parse(data); if (m.id) { calls.get(m.id)(m.result ?? m); calls.delete(m.id); }
  else if (m.method === "Runtime.exceptionThrown") errors.push(m.params.exceptionDetails.exception?.description ?? m.params.exceptionDetails.text);
  else if (m.method === "Log.entryAdded" && m.params.entry.level === "error") errors.push(m.params.entry.text); };
const cdp = (method, params = {}) => new Promise((r) => { calls.set(++n, r); ws.send(JSON.stringify({ id: n, method, params })); });
const js = async (expression) => (await cdp("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true })).result?.value;
const shown = (id) => js(`(()=>{const e=document.querySelector(${JSON.stringify(id)});return !!e&&!!e.offsetParent})()`);
const box = (sel) => js(`(()=>{const b=document.querySelector(${JSON.stringify(sel)}).getBoundingClientRect();return{x:b.x+b.width/2,y:b.y+b.height/2,w:b.width,l:b.x}})()`);
const touch = (type, x, y) => cdp("Input.dispatchTouchEvent", { type, touchPoints: type === "touchEnd" ? [] : [{ x, y }] });
async function tap(sel) { const b = await box(sel); await touch("touchStart", b.x, b.y); await touch("touchEnd"); await nap(120); }
const keyOf = (k) => `#keys button[aria-label="${k}"]`;
async function pin(p) { for (const k of p) await tap(keyOf(k)); await tap(keyOf("Unlock")); }
async function look(name) { if (!out) return; for (const mode of ["light", "dark"]) { await cdp("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: mode }] }); await nap(700); writeFileSync(join(out, `${name}-${mode}.png`), Buffer.from((await cdp("Page.captureScreenshot")).data, "base64")); } }

try {
  for (const d of ["Page", "Runtime", "Log"]) await cdp(d + ".enable");
  const { userAgent } = await cdp("Browser.getVersion"), version = userAgent.match(/Chrome\/\d+/)[0];
  await cdp("Emulation.setUserAgentOverride", { userAgent: `Mozilla/5.0 (Linux; Android 16; K) AppleWebKit/537.36 (KHTML, like Gecko) ${version}.0.0.0 Mobile Safari/537.36` });
  await cdp("Emulation.setDeviceMetricsOverride", { width: 412, height: 860, deviceScaleFactor: 2, mobile: true });
  await cdp("Emulation.setTouchEmulationEnabled", { enabled: true });
  await until(() => fetch(web).then((r) => r.ok, () => false), 20000);
  await startHost();

  const { code } = await tell("pair");
  await cdp("Page.navigate", { url: `${web}/#${code}` });
  check("the code from the QR is filled in", await until(async () => (await shown("#pair")) && (await js("code.value")) === code));
  await look("1-connect");
  await js("newpin.value='2580';pairgo.click()");
  check("after connecting: the home screen", await until(() => shown("#home")));
  check("it shows the PC's battery, music and volume", await until(async () => (await js("battery.dataset.dots")) === "64%" && (await js("song.textContent")) === "Morning mix" && (await js("volume.getAttribute('aria-valuenow')")) === "42"));
  await look("2-home");
  check("the light around the screen goes as far as the battery", (await js("edge.style.getPropertyValue('--b')")) === "0.64");
  check("the glass really bends (an SVG lens on every piece)", await js("[...document.querySelectorAll('.lg')].filter(e=>e.offsetParent).every(e=>e.style.backdropFilter.includes('lens-'))"));
  check("nothing sticks out sideways, and it fits without scrolling", await js("document.documentElement.scrollWidth<=innerWidth&&home.scrollHeight<=home.clientHeight"), await js("[home.scrollHeight,home.clientHeight]"));
  check("every button is big enough for a finger", await js("[...document.querySelectorAll('button')].filter(e=>e.offsetParent).every(e=>e.offsetHeight>=44)"));

  await cdp("Emulation.setDeviceMetricsOverride", { width: 360, height: 600, deviceScaleFactor: 2, mobile: true }); await nap(300);
  check("it fits on a small phone too", await js("document.documentElement.scrollWidth<=innerWidth&&home.scrollHeight<=home.clientHeight&&ball.offsetHeight>=110"), await js("[home.scrollHeight,home.clientHeight,ball.offsetHeight]"));
  await look("2-home-small");
  await cdp("Emulation.setDeviceMetricsOverride", { width: 412, height: 860, deviceScaleFactor: 2, mobile: true }); await nap(300);

  const v = await box("#volume .lines");
  await touch("touchStart", v.l + v.w * 0.42, v.y);
  for (let i = 1; i <= 12; i++) { await touch("touchMove", v.l + v.w * (0.42 + 0.03 * i), v.y); await nap(30); }
  await touch("touchEnd");
  await nap(400);
  const vols = (await asked()).filter((a) => a.startsWith("do volume"));
  check("dragging the drop changes the volume, a few times and then for good", vols.length >= 2 && vols.length <= 6 && vols.at(-1) === "do volume 0.78", vols);
  await tap("#mute"); await tap("#play"); await tap("#next"); await tap("#lockpc"); await nap(900);
  const did = (await asked()).filter((a) => /^do (mute|play|next|lock)/.test(a)).map((a) => a.split(" ")[1]).join();
  check("mute, pause, next and lock reach the PC", did === "mute,play,next,lock", did);
  check("and the screen shows what the PC says", await until(async () => (await js("song.textContent")) === "Next song" && (await js("play.getAttribute('aria-label')")) === "Play"));

  await tap("#talk");
  check("tapping the ball listens, on the same page", await until(async () => (await js("tip.textContent")) === "Listening…" && (await shown("#home")) && (await js("document.body.classList.contains('listening')"))), await js("[tip.textContent,document.body.className]"));
  await look("2-listening");
  await tap("#talk");
  check("tapping it again ends it, and the talk page opens", await until(async () => (await shown("#chat")) && !(await js("document.body.classList.contains('listening')"))));
  await js("history.back()"); await until(() => shown("#home"));
  await tap("#open");
  check("“Type to Bolt” opens the talk page", await shown("#chat"));
  await js("ask.value='delete test.txt';ask.dispatchEvent(new Event('input'))"); await tap("#send");
  check("something risky asks first", await until(() => shown(".answers .yes")));
  await look("3-ask");
  await tap(".answers .yes");
  check("yes goes ahead", await until(async () => (await js("log.lastChild.textContent")) === "Deleted"));
  await js("history.back()");
  check("the phone's Back button goes home", await until(() => shown("#home")));

  host.stdin.write("quit\n"); await nap(600);
  check("without the PC: it says so and the buttons are off", await until(async () => (await js("state.textContent")).includes("off, asleep") && (await js("lockpc.disabled&&mute.disabled&&music.hidden"))), await js("state.textContent"));
  await look("4-off");
  await startHost();
  check("coming back it asks for the PIN", await until(() => shown("#lock"), 15000));
  await tap(keyOf(2)); await tap(keyOf(5)); await look("5-pin"); await tap(keyOf("Delete")); await tap(keyOf("Delete"));
  await pin("1111");
  check("a wrong PIN is counted", await until(async () => (await js("pinerror.textContent")) === "Wrong PIN. 4 tries left."));
  await pin("2580");
  check("the right one opens it", await until(() => shown("#home")));
  check("no errors in the page", errors.filter((e) => !/WebSocket/.test(e)).length === 0, errors);

  // pictures a second while a finger drags the volume, also with a slower processor; that slows only the page's own work, not the graphics chip,
  // so it says nothing yet about the glass on a cheap phone
  for (const slow of [1, 4, 6]) {
    await cdp("Emulation.setCPUThrottlingRate", { rate: slow });
    const ms = js("new Promise(r=>{const t=[];let b=0;const f=(n)=>{if(b)t.push(n-b);b=n;t.length<60?requestAnimationFrame(f):r(t.sort((x,y)=>x-y)[30])};requestAnimationFrame(f)})");
    await touch("touchStart", v.l + v.w * 0.2, v.y);
    let going = true; ms.then(() => { going = false; });
    for (let i = 0; going && i < 400; i++) { await touch("touchMove", v.l + v.w * (0.5 + 0.3 * Math.sin(i / 8)), v.y); await nap(10); }
    await touch("touchEnd");
    console.log(`       processor ${slow}x slower: ${Math.round(1000 / await ms)} pictures a second, glass ${await js("localStorage.getItem('glass')||'bending'")}`);
  }
} catch (e) { check("the test ran to its end", false, String(e)); }
console.log(`\n${good} of ${good + bad} right`);
host?.stdin.write("quit\n"); py.kill(); await cdp("Browser.close"); await nap(900);
try { rmSync(data, { recursive: true, force: true }); } catch { /* Chrome may still hold a file */ }
process.exit(bad ? 1 : 0);
