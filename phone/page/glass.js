// Liquid glass: every element with class "lg" bends what is behind it, strongest at its edge, like a drop of water. Chrome on Android can do that
// (an SVG filter as backdrop); other browsers, and phones on which it turns out slow, keep the frosted glass from style.css.
import { svg } from "./dots.js";

const can = /Chrom(e|ium)\//.test(navigator.userAgent) && !matchMedia("(prefers-reduced-transparency: reduce)").matches;
const made = new Set(), defs = svg("svg", { width: 0, height: 0, "aria-hidden": "true", class: "defs" });
let on = can && localStorage.getItem("glass") !== "plain";
if (can) document.body.append(defs);

/** The map says for each point how far the light is bent: red sideways, green up and down, 128 is not at all. */
function lens(id, w, h, r, clear) {
  const canvas = document.createElement("canvas"); canvas.width = w; canvas.height = h;
  const c = canvas.getContext("2d"), image = c.createImageData(w, h), px = image.data, rim = Math.min(30, Math.min(w, h) * 0.46);
  for (let j = 0; j < h; j++) for (let i = 0; i < w; i++) {
    const x = i + 0.5 - w / 2, y = j + 0.5 - h / 2, qx = Math.abs(x) - w / 2 + r, qy = Math.abs(y) - h / 2 + r, far = Math.hypot(Math.max(qx, 0), Math.max(qy, 0));
    const deep = r - far - Math.min(Math.max(qx, qy), 0), t = Math.min(1, Math.max(0, 1 - deep / rim)), much = clear ? t * t : 1 - Math.sqrt(1 - t * t), at = (j * w + i) * 4;
    const nx = qx > 0 && qy > 0 ? qx / far : qx > qy ? 1 : 0, ny = qx > 0 && qy > 0 ? qy / far : qx > qy ? 0 : 1;
    px[at] = 127.5 - 127.5 * much * nx * Math.sign(x); px[at + 1] = 127.5 - 127.5 * much * ny * Math.sign(y); px[at + 2] = 128; px[at + 3] = 255;
  }
  c.putImageData(image, 0, 0);
  const f = svg("filter", { id, x: 0, y: 0, width: w, height: h, filterUnits: "userSpaceOnUse", "color-interpolation-filters": "sRGB" }), bend = Math.min(70, Math.min(w, h) * (clear ? 0.2 : 0.85));      // more than this and the picture folds over itself, which looks broken
  f.append(svg("feImage", { href: canvas.toDataURL(), x: 0, y: 0, width: w, height: h, preserveAspectRatio: "none", result: "map" }),
    svg("feGaussianBlur", { in: "SourceGraphic", stdDeviation: clear ? 0.25 : w * h > 30000 ? 2.4 : 0.8, result: "soft" }));
  if (clear) { f.append(svg("feDisplacementMap", { in: "soft", in2: "map", scale: bend, xChannelSelector: "R", yChannelSelector: "G" })); defs.append(f); return; }
  [["r", 1.02, "1 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 1 0"], ["g", 1, "0 0 0 0 0 0 1 0 0 0 0 0 0 0 0 0 0 0 1 0"], ["b", 0.98, "0 0 0 0 0 0 0 0 0 0 0 0 1 0 0 0 0 0 1 0"]].forEach(([n, k, only]) =>      // red bends a little more than blue
    f.append(svg("feDisplacementMap", { in: "soft", in2: "map", scale: bend * k, xChannelSelector: "R", yChannelSelector: "G", result: n + "0" }), svg("feColorMatrix", { in: n + "0", values: only, result: n })));
  f.append(svg("feBlend", { in: "r", in2: "g", mode: "screen", result: "rg" }), svg("feBlend", { in: "rg", in2: "b", mode: "screen" }));
  defs.append(f);
}

function bend(el) {
  const w = el.offsetWidth, h = el.offsetHeight;
  if (!on || !w || !h) return;
  const r = Math.min(parseFloat(getComputedStyle(el).borderTopLeftRadius) || 0, w / 2, h / 2), clear = el.classList.contains("clear"), id = `lens-${w}-${h}-${Math.round(r)}${clear ? "-clear" : ""}`;
  if (!made.has(id)) {
    if (made.size > 40) { made.clear(); defs.replaceChildren(); for (const o of document.querySelectorAll(".lg")) if (o !== el) requestAnimationFrame(() => bend(o)); }
    made.add(id); lens(id, w, h, r, clear);
  }
  el.style.backdropFilter = `url(#${id})`;
}
const sizes = new ResizeObserver((all) => { for (const { target } of all) bend(target); });
export const glass = (root = document) => { if (on) for (const el of root.querySelectorAll(".lg")) sizes.observe(el); };

/** Call it while something moves. When the phone can't keep up, it gets the frosted glass, now and next time. */
let watching = false;
export function watch() {
  if (!on || watching) return;
  watching = true;
  const took = []; let before = 0;
  const frame = (now) => {
    if (before) took.push(now - before);
    before = now;
    if (took.length < 40) { requestAnimationFrame(frame); return; }
    watching = false;
    if (document.hidden || took.sort((a, b) => a - b)[20] < 42) return;      // half of the pictures took longer: under 24 a second
    on = false; localStorage.setItem("glass", "plain"); sizes.disconnect();
    for (const el of document.querySelectorAll(".lg")) el.style.backdropFilter = "";
  };
  requestAnimationFrame(frame);
}
