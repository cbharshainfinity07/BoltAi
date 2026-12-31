// The PC's live screen on the phone, with a touchpad, a wheel and a keyboard. The PC sends the parts that changed (src/Bolt.Shell/Remote/PhoneScreen.cs).
const $ = (id) => document.getElementById(id), START = "\u200b";      // something to delete, or an empty box wouldn't notice the delete key
const clamp = (v) => Math.min(1, Math.max(0, v));

/** send(message) goes to the PC. */
export function control(send) {
  const view = $("pcview"), c = view.getContext("2d"), box = $("screenbox"), pic = document.createElement("canvas"), p = pic.getContext("2d", { alpha: false });
  let on = false, at = { x: 0.5, y: 0.5 }, zoom = 1, seen = false, moved = 0, way = 0, work = Promise.resolve(), wanted = false, events = [], timer = 0, sent = 0, awake = null, held = [];

  // ---- the picture
  function size() {
    const shape = (pic.width || 16) / (pic.height || 9), w = box.clientWidth, h = box.clientHeight, k = Math.min(devicePixelRatio || 1, 3);
    if (!w || !h) return;
    const wide = Math.min(w, h * shape), high = wide / shape;
    view.style.width = `${wide}px`; view.style.height = `${high}px`;
    view.width = Math.round(wide * k); view.height = Math.round(high * k);
    paint();
  }
  function paint() { if (!wanted) { wanted = true; requestAnimationFrame(now); } }
  function now() {
    wanted = false;
    if (!on) return;
    const W = view.width, H = view.height, w = pic.width / zoom, h = pic.height / zoom;
    c.fillStyle = "#101012"; c.fillRect(0, 0, W, H);
    if (!seen) return;
    const x = Math.min(pic.width - w, Math.max(0, at.x * pic.width - w / 2)), y = Math.min(pic.height - h, Math.max(0, at.y * pic.height - h / 2));
    c.imageSmoothingQuality = "high";
    c.drawImage(pic, x, y, w, h, 0, 0, W, H);
    const k = Math.min(devicePixelRatio || 1, 3) * 0.95;      // the mouse, always big enough to see
    c.setTransform(k, 0, 0, k, (at.x * pic.width - x) / w * W, (at.y * pic.height - y) / h * H);
    c.beginPath(); for (const [i, j] of [[0, 0], [0, 17], [4, 13], [7, 20], [10, 19], [7, 12], [13, 12]]) c.lineTo(i, j);
    c.closePath(); c.fillStyle = "#fff"; c.strokeStyle = "#111"; c.lineWidth = 1.3; c.fill(); c.stroke(); c.setTransform(1, 0, 0, 1, 0, 0);
  }
  /** One piece: 1, whether it's the last, then the picture's number, its size and the piece's place (two bytes each), then a JPEG. */
  function piece(u) {
    if (!on || u[0] !== 1) return;
    const newer = (u[1] >> 1) - way & 127;      // it changed between the direct connection and the relay: what is late on the old way is out of date
    if (newer > 63) return;
    way = u[1] >> 1;
    const d = new DataView(u.buffer, u.byteOffset), [n, w, h, x, y] = [2, 4, 6, 8, 10].map((i) => d.getUint16(i));
    const image = createImageBitmap(new Blob([u.subarray(12)], { type: "image/jpeg" })).catch(() => null);
    work = work.then(async () => {
      const b = await image;
      if (!on) return;
      if (b) {
        if (pic.width !== w || pic.height !== h) { pic.width = w; pic.height = h; size(); }
        p.drawImage(b, x, y); b.close();
      }
      if (!(u[1] & 1)) return;
      seen = true; $("dark").hidden = true; paint(); send({ t: "got", n });
    });
  }

  // ---- what the finger does, thirty times a second at most
  function hand(...e) {
    if (e[0] === "m" && events.at(-1)?.[0] === "m") events.pop();
    if (e[0] === "w" && events.at(-1)?.[0] === "w") e[1] += events.pop()[1];
    events.push(e);
    if (!timer) timer = setTimeout(flush, Math.max(0, sent + 33 - performance.now()));      // the first one goes at once
  }
  function flush() { clearTimeout(timer); timer = 0; sent = performance.now(); while (events.length) send({ t: "hand", e: events.splice(0, 50) }); }
  function move(dx, dy, ms) {
    const fast = 1 + Math.min(2, Math.hypot(dx, dy) / Math.max(4, ms) * 0.9), k = fast / zoom;      // a quick finger goes further
    at = { x: clamp(at.x + dx * k / view.clientWidth), y: clamp(at.y + dy * k / view.clientHeight) };
    moved = Date.now();
    hand("m", +at.x.toFixed(4), +at.y.toFixed(4)); paint();
  }
  const click = (right = 0) => { navigator.vibrate?.(8); hand("c", right); };
  const wheel = (dy) => { hand("w", +(dy / 26).toFixed(3)); turned += dy; $("wheel").style.setProperty("--w", `${turned % 11}px`); };
  let turned = 0;

  /** One finger moves the mouse and taps to click; held still first, it drags. Two fingers scroll, or tap for a right click. */
  function touchpad(el) {
    const fingers = new Map(); let far = 0, most = 0, since = 0, hold = 0, drag = false;
    const up = (e) => {
      if (!fingers.delete(e.pointerId) || fingers.size) return;
      clearTimeout(hold);
      if (drag) hand("u", 0);
      else if (far < 9 && e.type === "pointerup" && Date.now() - since < 350) click(most > 1 ? 1 : 0);
      drag = false; flush();
    };
    el.addEventListener("pointerdown", (e) => {
      if (e.target.closest("button")) return;
      el.setPointerCapture(e.pointerId);
      if (!fingers.size) { far = most = 0; since = Date.now(); hold = setTimeout(() => { if (far < 9 && fingers.size === 1) { drag = true; navigator.vibrate?.(25); hand("d", 0); } }, 420); }
      fingers.set(e.pointerId, { x: e.clientX, y: e.clientY, t: e.timeStamp }); most = Math.max(most, fingers.size);
    });
    el.addEventListener("pointermove", (e) => {
      const f = fingers.get(e.pointerId);
      if (!f) return;
      const dx = e.clientX - f.x, dy = e.clientY - f.y, ms = e.timeStamp - f.t;
      f.x = e.clientX; f.y = e.clientY; f.t = e.timeStamp; far += Math.hypot(dx, dy);
      if (far < 3) return;
      if (fingers.size > 1) wheel(dy / fingers.size); else if (most === 1) move(dx, dy, ms);
    });
    el.addEventListener("pointerup", up); el.addEventListener("pointercancel", up);
    el.addEventListener("keydown", (e) => {
      const by = { ArrowLeft: [-12, 0], ArrowRight: [12, 0], ArrowUp: [0, -12], ArrowDown: [0, 12] }[e.key];
      if (by) { e.preventDefault(); move(...by, 16); } else if (e.key === "Enter" && e.target === el) click();
    });
  }
  touchpad($("pad")); touchpad(box);
  // the browser's own gestures stay out of it: after a quick swipe it would swallow the next tap, and a long press would open its menu
  for (const el of [$("pad"), box, $("wheel")]) el.addEventListener("touchstart", (e) => { if (!e.target.closest("button")) e.preventDefault(); }, { passive: false });
  {
    let y = null; const w = $("wheel");
    w.onpointerdown = (e) => { y = e.clientY; w.setPointerCapture(e.pointerId); };
    w.onpointermove = (e) => { if (y !== null) { wheel(e.clientY - y); y = e.clientY; } };
    w.onpointerup = w.onpointercancel = () => { y = null; };
    w.onkeydown = (e) => { const by = { ArrowUp: 26, ArrowDown: -26 }[e.key]; if (by) { e.preventDefault(); wheel(by); } };
  }
  $("click").onclick = () => click(); $("right").onclick = () => click(1);
  $("zoom").onclick = () => { zoom = zoom > 1 ? 1 : 2; $("zoom").classList.toggle("on", zoom > 1); send({ t: "view", sharp: zoom > 1 }); paint(); };

  // ---- typing: what changed in the box is typed on the PC, so the phone's own corrections work too
  const input = $("keysin"); let was = START;
  const clear = () => { input.value = was = START; };
  // an iPhone writes “curly” quotes and long dashes by itself; a PC's password box or command line needs the plain ones
  const plain = (s) => s.replace(/[\u2018\u2019]/g, "'").replace(/[\u201c\u201d]/g, '"').replace(/\u2014/g, "--").replace(/\u2026/g, "...");
  function typed() {
    const a = [...was], b = [...input.value]; let same = 0;
    while (same < a.length && same < b.length && a[same] === b[same]) same++;
    const added = b.slice(same).join("").replaceAll(START, "");
    was = input.value;
    if (held.length && added) { for (const l of added.toLowerCase()) if (/[a-z0-9]/.test(l)) hand("k", [...held, l].join("+")); release(); clear(); return; }
    for (let i = same; i < a.length; i++) hand("k", "backspace");
    if (added) hand("t", plain(added));
    if (!input.value) clear();
  }
  const release = () => { held = []; for (const b of document.querySelectorAll("#keyrow .on")) b.classList.remove("on"); };
  input.oninput = typed;
  $("typebar").onsubmit = (e) => { e.preventDefault(); hand("k", "enter"); clear(); };
  for (const b of document.querySelectorAll("#keyrow button")) {
    b.onpointerdown = (e) => e.preventDefault();      // the phone's keyboard stays open
    b.onclick = () => {
      const k = b.dataset.key;
      if (k === "ctrl" || k === "alt") { b.classList.toggle("on"); held = [...document.querySelectorAll("#keyrow .on")].map((x) => x.dataset.key); return; }
      hand("k", [...held, k].join("+")); release();
    };
  }
  $("keyboard").onclick = () => { const open = $("typebar").hidden; $("typebar").hidden = !open; $("keyboard").classList.toggle("on", open); if (open) { clear(); input.focus(); } else input.blur(); };

  new ResizeObserver(size).observe(box);
  return {
    get on() { return on; },
    start() { on = true; seen = false; way = 0; zoom = 1; events = []; $("zoom").classList.remove("on"); $("dark").hidden = false; $("dark").textContent = "Getting the picture…"; navigator.wakeLock?.request("screen").then((l) => { if (on) awake = l; else l.release(); }, () => {}); size(); },
    stop() { if (!on) return; on = false; clearTimeout(timer); timer = 0; events = []; $("typebar").hidden = true; $("keyboard").classList.remove("on"); release(); input.blur(); awake?.release(); awake = null; pic.width = pic.height = 1; seen = false; },      // nothing of the PC stays on the phone
    piece,
    mouse(m) { if (Date.now() - moved > 350) { at = { x: m.x, y: m.y }; paint(); } },      // while a finger moves it, the phone knows best
    dark() { seen = false; $("dark").textContent = "Windows shows nothing right now. The PC is locked, or asks for an administrator. That only works on the PC itself."; $("dark").hidden = false; paint(); },
  };
}
