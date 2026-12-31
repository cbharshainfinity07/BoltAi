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

/** The quiet ball of dots behind everything. */
export function wall(canvas) {
  const dark = matchMedia("(prefers-color-scheme: dark)"), c = canvas.getContext("2d");
  let wide = 0, high = 0;
  const draw = () => {
    const w = innerWidth, h = Math.max(innerHeight, w === wide ? high : 0), k = Math.min(devicePixelRatio || 1, 2), night = dark.matches, step = 11, r = Math.max(w * 0.72, 240), cx = w * 0.68, cy = h * 0.905;
    wide = w; high = h;
    canvas.width = w * k; canvas.height = h * k; canvas.style.width = `${w}px`; canvas.style.height = `${h}px`;
    c.scale(k, k); c.fillStyle = night ? "#fff" : "#0a0a0a";
    for (let y = 5; y < h; y += step) for (let x = 4; x < w; x += step) {
      const a = (x - cx) / r, b = (y - cy) / r, q = a * a + b * b;
      let size = 0.7, see = night ? 0.16 : 0.13;
      if (q < 1) { const l = Math.max(0, -0.5 * a - 0.62 * b + 0.6 * Math.sqrt(1 - q)); size = 0.9 + (night ? 3.4 : 4.2) * Math.min(1, Math.max(0, night ? l : 1 - l)); see = night ? 0.42 : 0.34; }
      c.globalAlpha = see; c.beginPath(); c.arc(x, y, size, 0, 7); c.fill();
    }
  };
  draw();
  dark.addEventListener("change", draw);
  addEventListener("resize", () => { if (innerWidth !== wide || innerHeight > high) draw(); });      // not for the keyboard, which only makes the page shorter
}
