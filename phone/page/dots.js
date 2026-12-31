// Letters made of dots, 5 wide and 7 high, one number per column (the lowest bit is the top dot).
const FONT = " 0000000000!00005F0000%2313086462'0005030000(001C224100)0041221C00+08083E0808,0050300000-0808080808.0060600000/2010080402"
  + "03E5149453E100427F40002426151494632141454B3141814127F105274545453963C4A4949307017109050383649494936906494929" + "1E:0036360000?0201510906"
  + "A7E1111117EB7F49494936C3E41414122D7F4141221CE7F49494941F7F09090901G3E4149497AH7F0808087FI00417F4100J2040413F01K7F08142241L7F40404040M7F020C027FN7F0408107FO3E4141413E"
  + "P7F09090906Q3E4151215ER7F09192946S4649494931T01017F0101U3F4040403FV1F2040201FW3F4038403FX6314081463Y0708700807Z6151494543_4040404040"
  + "a2054545478b7F48444438c3844444420d384444487Fe3854545418f087E090102g0C5252523Eh7F08040478i00447D4000j2040443D00k7F10284400l00417F4000m7C04180478n7C08040478o3844444438"
  + "p7C14141408q081414187Cr7C08040408s4854545420t043F444020u3C4040207Cv1C2040201Cw3C4030403Cx4428102844y0C5050503Cz4464544C44";
const glyphs = {};
for (let i = 0; i < FONT.length; i += 11) glyphs[FONT[i]] = FONT.slice(i + 1, i + 11).match(/../g).map((h) => parseInt(h, 16));

const SVG = "http://www.w3.org/2000/svg";
export const svg = (name, set) => { const e = document.createElementNS(SVG, name); for (const k in set) e.setAttribute(k, set[k]); return e; };

/** Writes text into an element as dots; screen readers still get the words. A letter we don't have: the whole text in the normal font. */
export function dots(el, text) {
  if (el.dataset.dots === text) return;
  el.dataset.dots = text;
  if (!text || [...text].some((c) => !glyphs[c])) { el.textContent = text; el.classList.toggle("plain", !!text); return; }
  el.classList.remove("plain");
  let d = "", x = 0;
  for (const c of text) {
    const cols = glyphs[c], full = cols.map((v, i) => (v ? i : -1)).filter((i) => i >= 0), from = full[0] ?? 0, to = full.at(-1) ?? 1;      // narrow letters take less room
    for (let i = from; i <= to; i++) for (let y = 0; y < 7; y++) if (cols[i] >> y & 1) d += `M${x + i - from + 0.06} ${y + 0.5}a.44.44 0 1 0 .88 0a.44.44 0 1 0-.88 0`;
    x += to - from + 2;
  }
  const s = svg("svg", { viewBox: `0 0 ${x - 1} 7`, role: "img", "aria-label": text, fill: "currentColor" });
  s.append(svg("path", { d }));
  s.style.aspectRatio = `${x - 1} / 7`;
  el.replaceChildren(s);
}

// ---- the light of Bolt's ring on the PC: warm, peach, white, ice, cool
const LIGHT = [[0.16, 255, 166, 98], [0.37, 255, 216, 180], [0.5, 255, 253, 248], [0.63, 180, 216, 255], [0.84, 90, 155, 255]];
function light(t) {
  if (t <= LIGHT[0][0]) return LIGHT[0].slice(1);
  for (let i = 1; i < LIGHT.length; i++) if (t <= LIGHT[i][0]) { const a = LIGHT[i - 1], b = LIGHT[i], k = (t - a[0]) / (b[0] - a[0]); return [1, 2, 3].map((n) => Math.round(a[n] + k * (b[n] - a[n]))); }
  return LIGHT.at(-1).slice(1);
}

/** Bolt's ball: dots of light on black. Call the result with a function that says how loud it is (0 to 1), and it moves until that says null. */
export function ball(canvas) {
  const c = canvas.getContext("2d"), still = matchMedia("(prefers-reduced-motion: reduce)"), all = [];
  for (let y = -11; y <= 11; y++) for (let x = -11; x <= 11; x++) {
    const u = x / 11.4, v = y / 11.4, q = u * u + v * v;
    if (q <= 1) all.push({ x: x * 11.8, y: y * 11.8, far: Math.hypot(x, y), r: 1.1 + 4.1 * Math.max(0, 0.82 * Math.sqrt(1 - q) - 0.2 * u - 0.28 * v) ** 0.8, ink: `rgb(${light((u * 0.8 + v * 0.6 + 1) / 2)})` });
  }
  let size = 0, voice = null, loud = 0, moving = false;
  const draw = (time) => {
    const k = canvas.width / 292;
    c.setTransform(k, 0, 0, k, canvas.width / 2, canvas.height / 2); c.clearRect(-146, -146, 292, 292);
    c.fillStyle = "#09090a"; c.beginPath(); c.arc(0, 0, 145, 0, 7); c.fill();
    for (const d of all) { c.fillStyle = d.ink; c.beginPath(); c.arc(d.x, d.y, Math.max(0.8, d.r * (1 + loud * Math.sin(time / 165 - d.far * 0.75))), 0, 7); c.fill(); }
  };
  const frame = (time) => {
    const v = voice?.() ?? null;
    loud += ((v === null ? 0 : 0.22 + 0.5 * Math.min(1, v)) - loud) * 0.14;
    moving = v !== null || loud > 0.01;
    if (!moving) loud = 0;
    draw(time);
    if (moving) requestAnimationFrame(frame);
  };
  new ResizeObserver(([{ contentRect: b }]) => {
    const s = Math.floor(Math.min(b.width, b.height));
    if (!s || s === size) return;
    size = s; canvas.width = canvas.height = Math.round(s * Math.min(devicePixelRatio || 1, 2)); canvas.style.width = canvas.style.height = `${s}px`;
    draw(performance.now());
  }).observe(canvas.parentElement);
  return (level) => { voice = level; if (!moving && !still.matches) { moving = true; requestAnimationFrame(frame); } };
}

/** The lines behind everything: they spread out from the ball, and the glass bends them. Call the result with the middle of the ball and where they may begin. */
export function wall(canvas) {
  const dark = matchMedia("(prefers-color-scheme: dark)"), c = canvas.getContext("2d");
  let wide = 0, high = 0, middle = 0, top = 0;
  const draw = () => {
    const w = innerWidth, h = Math.max(innerHeight, w === wide ? high : 0), k = Math.min(devicePixelRatio || 1, 2), y = middle || h * 0.35, from = top || h * 0.62;
    wide = w; high = h;
    canvas.width = w * k; canvas.height = h * k; canvas.style.width = `${w}px`; canvas.style.height = `${h}px`;
    c.scale(k, k);
    const ink = c.createLinearGradient(0, 0, w, 0);      // on a light page the ring's own colours would be too pale to see
    (dark.matches ? ["#ffa662", "#fffdf8", "#5a9bff"] : ["#ee7f2f", "#a9a4a2", "#3f82f2"]).forEach((s, i) => ink.addColorStop(0.08 + 0.42 * i, s));
    c.strokeStyle = ink;
    for (let r = 170, i = 1; r < h; r += 25, i++) { c.lineWidth = 1.3 + Math.min(i, 16) * 0.17; c.globalAlpha = Math.max(0.42, 0.9 - i * 0.03); c.beginPath(); c.arc(w / 2, y, r, 0, 7); c.stroke(); }
    const fade = c.createLinearGradient(0, from, 0, from + 60);
    fade.addColorStop(0, "transparent"); fade.addColorStop(1, "#000");
    c.globalAlpha = 1; c.globalCompositeOperation = "destination-in"; c.fillStyle = fade; c.fillRect(0, 0, w, h); c.globalCompositeOperation = "source-over";
  };
  draw();
  dark.addEventListener("change", draw);
  addEventListener("resize", () => { if (innerWidth !== wide || innerHeight > high) draw(); });      // not for the keyboard, which only makes the page shorter
  return (y, from) => { if (Math.abs(y - middle) + Math.abs(from - top) > 2) { middle = y; top = from; draw(); } };
}
