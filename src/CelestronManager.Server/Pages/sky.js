"use strict";
// The browser's Sky view, a port of the desktop app's SkyView: you stand in a field behind the
// telescope and look at the sky. Three layers, as on the desktop:
//   back  (2D canvas) - the sky: stars, planets, Moon, deep-sky objects, grids, constellations, clouds, skyline;
//   gl    (WebGL)     - the ground and a model of the telescope, turned to where the mount points, with its beam
//                       (and, at a star party, the other telescopes that share their activity, beside it);
//   front (2D canvas) - rain, snow and fog, then labels and the read-outs.
// The sky layers use the same pinhole camera as the 3D scene, so they line up exactly.
// Drag to look around, wheel to zoom (Ctrl+wheel moves the camera), click an object to select it,
// double-click to look there, right-click for a menu.

(() => {
const D2R = Math.PI / 180, R2D = 180 / Math.PI;
const sinD = d => Math.sin(d * D2R), cosD = d => Math.cos(d * D2R), tanD = d => Math.tan(d * D2R);
const norm360 = a => ((a % 360) + 360) % 360;
const norm180 = a => { a = norm360(a); return a > 180 ? a - 360 : a; };
const clamp = (x, lo, hi) => Math.max(lo, Math.min(hi, x));

// --- vectors ------------------------------------------------------------------------------------------
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const add = (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const mul = (a, k) => [a[0] * k, a[1] * k, a[2] * k];
const len = a => Math.hypot(a[0], a[1], a[2]);
const unit = a => { const l = len(a) || 1; return [a[0] / l, a[1] / l, a[2] / l]; };

// --- astronomy (as Core's Transforms and SkyVectors) --------------------------------------------------
function gmstDeg(ms) {
  const jd = ms / 86400000 + 2440587.5, d = jd - 2451545.0, t = d / 36525;
  return norm360(280.46061837 + 360.98564736629 * d + 0.000387933 * t * t - t * t * t / 38710000);
}
const eqVector = (raH, dec) => { const a = raH * 15 * D2R, d = dec * D2R; return [Math.cos(d) * Math.cos(a), Math.cos(d) * Math.sin(a), Math.sin(d)]; };
/** Rotation from equatorial-of-date vectors to horizontal (east, north, up) vectors. */
function eqToHz(lat, lon, ms) {
  const lst = norm360(gmstDeg(ms) + lon), sl = sinD(lst), cl = cosD(lst), sp = sinD(lat), cp = cosD(lat);
  return [[-sl, cl, 0], [-sp * cl, -sp * sl, cp], [cp * cl, cp * sl, sp]];
}
const apply = (m, v) => [dot(m[0], v), dot(m[1], v), dot(m[2], v)];
const applyT = (m, v) => [m[0][0] * v[0] + m[1][0] * v[1] + m[2][0] * v[2], m[0][1] * v[0] + m[1][1] * v[1] + m[2][1] * v[2], m[0][2] * v[0] + m[1][2] * v[1] + m[2][2] * v[2]];
const hzVector = (alt, az) => [cosD(alt) * sinD(az), cosD(alt) * cosD(az), sinD(alt)];
const altAz = h => { const u = unit(h); return { alt: Math.asin(clamp(u[2], -1, 1)) * R2D, az: norm360(Math.atan2(u[0], u[1]) * R2D) }; };
const raDec = e => { const u = unit(e); return { ra: norm360(Math.atan2(u[1], u[0]) * R2D) / 15, dec: Math.asin(clamp(u[2], -1, 1)) * R2D }; };
// Scene axes: +X east, +Y up, -Z north.
const toScene = h => [h[0], h[2], -h[1]];
const fromScene = s => [s[0], -s[2], s[1]];
const sceneAltAz = (alt, az) => toScene(hzVector(alt, az));
function eclipticPoint(lonDeg) { const e = 23.4393; return [cosD(lonDeg), sinD(lonDeg) * cosD(e), sinD(lonDeg) * sinD(e)]; }
const separation = (a, b) => Math.acos(clamp(dot(hzVector(a.alt, a.az), hzVector(b.alt, b.az)), -1, 1)) * R2D;
const compass = az => ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"][Math.round(norm360(az) / 22.5) % 16];

const kindLabels = { DoubleStar: "Double star", OpenCluster: "Open cluster", GlobularCluster: "Globular cluster", ClusterNebula: "Cluster + nebula",
  PlanetaryNebula: "Planetary nebula", SupernovaRemnant: "Supernova remnant", DarkNebula: "Dark nebula", StarCloud: "Star cloud/association" };
const kindLabel = k => kindLabels[k] || k;

// --- satellites and aircraft ---------------------------------------------------------------------------
// Whether the telescope can follow one now: green can, red too fast, orange too high, grey too low or hidden.
const issueColors = { None: [80, 230, 140], TooFast: [240, 90, 80], TooHigh: [240, 160, 75], BehindSkyline: [150, 155, 165],
  TooLow: [150, 155, 165], BelowHorizon: [120, 125, 135], Unknown: [120, 125, 135] };
const issueLabels = { None: "Telescope can follow it", TooFast: "Too fast for the telescope now", TooHigh: "Above the highest GoTo altitude",
  BehindSkyline: "Behind your skyline", TooLow: "Below the lowest GoTo altitude", BelowHorizon: "Below the horizon", Unknown: "No position" };
/** A plane from above, nose along +x: fuselage, swept wings and tailplane. */
const PLANE = [[8, 0], [6, -1.3], [1.5, -1.3], [-2, -7.5], [-3.8, -7.5], [-1.8, -1.3], [-5, -1.3], [-6.6, -3.8], [-7.8, -3.8], [-6.8, 0],
  [-7.8, 3.8], [-6.6, 3.8], [-5, 1.3], [-1.8, 1.3], [-3.8, 7.5], [-2, 7.5], [1.5, 1.3], [6, 1.3]];
/** Where a satellite or aircraft is at a time, along the path the server sent ({ ms, alt, az } points), or null outside it. */
function moverAt(m, ms) {
  const p = m.path;
  if (!p.length || ms < p[0].ms || ms > p[p.length - 1].ms) return null;
  let i = 1;
  while (i < p.length - 1 && p[i].ms < ms) i++;
  const a = p[i - 1], b = p[i], t = b.ms > a.ms ? clamp((ms - a.ms) / (b.ms - a.ms), 0, 1) : 0;
  // Between path points by direction (not by angles), so the zenith and north are crossed smoothly.
  return altAz(add(mul(hzVector(a.alt, a.az), 1 - t), mul(hzVector(b.alt, b.az), t)));
}

// --- camera (as SkyCamera: the same pinhole as the 3D scene's perspective camera) --------------------
class Camera {
  set(pos, fwd, fov, w, h) {
    fwd = unit(fwd);
    let right = cross(fwd, [0, 1, 0]);
    if (len(right) < 1e-6) right = [1, 0, 0];
    right = unit(right);
    Object.assign(this, { pos, fwd, right, up: cross(right, fwd), fov, w, h });
  }
  get focal() { return this.w / 2 / tanD(this.fov / 2); }
  /** A direction (a point at infinity) on screen, or null if behind the camera. */
  project(d) {
    const z = dot(d, this.fwd);
    if (z < 1e-3 * len(d)) return null;
    const f = this.focal;
    return [this.w / 2 + f * dot(d, this.right) / z, this.h / 2 - f * dot(d, this.up) / z];
  }
  unproject(x, y) {
    const f = this.focal;
    return unit(add(add(this.fwd, mul(this.right, (x - this.w / 2) / f)), mul(this.up, (this.h / 2 - y) / f)));
  }
}

// --- colours ------------------------------------------------------------------------------------------
const rgba = (c, a = 1) => `rgba(${c[0] | 0},${c[1] | 0},${c[2] | 0},${a})`;
const lerpC = (a, b, t) => { t = clamp(t, 0, 1); return [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t]; };
const smooth = (e0, e1, x) => { const t = clamp((x - e0) / (e1 - e0), 0, 1); return t * t * (3 - 2 * t); };
function skyColor(sunAlt) {
  const stops = [[-18, [4, 6, 13]], [-12, [8, 13, 30]], [-6, [16, 30, 62]], [0, [34, 58, 102]], [10, [46, 84, 140]]];
  if (sunAlt <= stops[0][0]) return stops[0][1];
  for (let i = 1; i < stops.length; i++) {
    if (sunAlt > stops[i][0]) continue;
    return lerpC(stops[i - 1][1], stops[i][1], (sunAlt - stops[i - 1][0]) / (stops[i][0] - stops[i - 1][0]));
  }
  return stops[stops.length - 1][1];
}
const C = {
  horizon: "rgb(96,120,90)", altAz: "rgba(70,110,160,.27)", eq: "rgba(70,170,170,.24)", equator: "rgba(70,170,170,.47)", ecliptic: "rgba(220,180,80,.43)",
  constellation: "rgba(120,150,215,.37)", constellationLabel: "rgba(130,155,210,.65)", cardinal: "rgb(230,180,90)", star: "rgb(235,240,255)",
  starLabel: "rgb(170,185,210)", dsoLabel: "rgb(150,170,150)", planetLabel: "rgb(240,210,150)", galaxy: "rgba(235,120,110,.86)",
  cluster: "rgba(235,215,110,.86)", nebula: "rgba(110,220,150,.86)", other: "rgba(170,170,190,.7)", scope: "rgb(255,159,67)", sel: "rgb(80,230,140)",
  hud: "rgb(200,210,225)", hudBg: "rgba(10,14,22,.75)", infoBorder: "rgba(90,110,140,.63)", moonDark: "rgb(45,48,55)", moonLit: "rgb(235,230,215)",
};
const bodyColors = { Sun: [255, 230, 120], Moon: [235, 230, 215], Mercury: [190, 175, 160], Venus: [255, 245, 210], Mars: [255, 120, 80],
  Jupiter: [240, 215, 170], Saturn: [235, 210, 140], Uranus: [160, 230, 235], Neptune: [130, 160, 255] };
const FONT = '"Segoe UI", -apple-system, Roboto, sans-serif';
/** Colours for the other telescopes at a star party (each keeps its colour for everyone, as far as they go round). */
const OTHER_COLORS = [[90, 200, 255], [240, 120, 220], [170, 235, 90], [255, 225, 80], [160, 150, 255], [255, 130, 120], [90, 235, 200], [255, 175, 90]];
const hashId = id => { let h = 2166136261; for (const ch of id) h = Math.imul(h ^ ch.charCodeAt(0), 16777619); return h >>> 0; };

// --- weather (as WeatherPainter) ------------------------------------------------------------------------
function rng(seed) { return () => { seed |= 0; seed = seed + 0x6D2B79F5 | 0; let t = Math.imul(seed ^ seed >>> 15, 1 | seed); t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t; return ((t ^ t >>> 14) >>> 0) / 4294967296; }; }
const TILE = 64;
function buildPuffs(seed, clusters, per, spread, radius, stretch, streaky) {
  const r = rng(seed), puffs = [];
  for (let c = 0; c < clusters; c++) {
    const cx = r() * TILE, cy = r() * TILE, threshold = r(), angle = r() * Math.PI, n = per[0] + Math.floor(r() * (per[1] - per[0] + 1));
    for (let i = 0; i < n; i++) {
      let dx, dy;
      if (streaky) {
        const along = (r() - .5) * spread * 2.5, across = (r() - .5) * spread * .4;
        dx = along * Math.cos(angle) - across * Math.sin(angle); dy = along * Math.sin(angle) + across * Math.cos(angle);
      } else {
        const a = r() * 2 * Math.PI, d = Math.sqrt(r()) * spread;
        dx = d * Math.cos(a); dy = d * Math.sin(a);
      }
      puffs.push({ e: cx + dx, n: cy + dy, radius: radius[0] + r() * (radius[1] - radius[0]), threshold: clamp(threshold + (r() - .5) * .1, .005, .995),
        shade: Math.floor(r() * 3), angle: angle + (r() - .5) * .3, stretch: stretch[0] + r() * (stretch[1] - stretch[0]) });
    }
  }
  return puffs.sort((a, b) => b.radius - a.radius);
}
const HIGH = { name: "high", heightKm: 9, wind: 3.0, opacity: .42, thickness: 0, puffs: buildPuffs(31, 42, [3, 6], 3.5, [1.4, 3.0], [2.5, 4.5], true) };
const MID = { name: "mid", heightKm: 4, wind: 2.2, opacity: .72, thickness: .25, puffs: buildPuffs(17, 62, [3, 7], 2.0, [.9, 1.9], [1.0, 1.4], false) };
const LOW = { name: "low", heightKm: 1.5, wind: 1.6, opacity: .9, thickness: .5, puffs: buildPuffs(5, 60, [4, 8], 2.4, [1.1, 2.5], [1.0, 1.3], false) };

function cloudColor(light, deck) {
  let c = [light.sky[0] + 32, light.sky[1] + 33, light.sky[2] + 36].map(v => Math.min(255, v));
  c = lerpC(c, [118, 122, 132], clamp(light.moon, 0, 1) * .55);
  const day = smooth(-12, 6, light.sunAlt);
  c = lerpC(c, [178, 184, 196], day);
  if (deck !== LOW) c = lerpC(c, [225, 140, 115], Math.max(0, 1 - Math.abs(light.sunAlt + 1) / 7) * (deck === HIGH ? .75 : .5));
  if (deck === LOW) c = mul(c, 1 - .18 * day);
  return c;
}
const extinction = wx => clamp(wx.high / 100, 0, 1) * 1.2 + (wx.visibility < 20000 ? (20000 - Math.max(wx.visibility, 0)) / 20000 * 2.5 : 0) + (wx.humidity > 85 ? (wx.humidity - 85) / 15 * .6 : 0);
const coverOf = wx => clamp(Math.max(wx.cover, wx.low, wx.mid) / 100, 0, 1);
const wrap = x => { x %= TILE; if (x < 0) x += TILE; return x - TILE / 2; };

function drawDeck(ctx, cam, deck, cover, drift, light, w, h, dpr) {
  if (cover < .02) return;
  cover = Math.min(cover, 1);
  const color = cloudColor(light, deck);
  const sheet = smooth(.55, 1, cover) * deck.opacity * .88;
  if (sheet > .01) { ctx.fillStyle = rgba(color, sheet); ctx.fillRect(0, 0, w, h); }
  const grads = [.62, .8, 1].map(k => {
    const g = ctx.createRadialGradient(0, 0, 0, 0, 0, 1), o = deck.opacity * k;
    g.addColorStop(0, rgba(color, o)); g.addColorStop(.45, rgba(color, o * .85)); g.addColorStop(.8, rgba(color, o * .35)); g.addColorStop(1, rgba(color, 0));
    return g;
  });
  const offE = drift.e * deck.wind / deck.heightKm, offN = drift.n * deck.wind / deck.heightKm, margin = Math.max(w, h);
  for (const p of deck.puffs) {
    if (p.threshold > cover) continue;
    const e = wrap(p.e + offE), n = wrap(p.n + offN), centre = [e, 1, -n];
    const c = cam.project(centre);
    if (!c || c[0] < -margin || c[1] < -margin || c[0] > w + margin || c[1] > h + margin) continue;
    const dist = Math.hypot(e, n), angle = deck === HIGH || dist < 1e-6 ? p.angle : Math.atan2(n, e);
    const along = mul([Math.cos(angle), 0, -Math.sin(angle)], p.radius * p.stretch), across = mul([-Math.sin(angle), 0, -Math.cos(angle)], p.radius);
    const a = cam.project(add(centre, along)), b = cam.project(add(centre, across));
    if (!a || !b) continue;
    let a1 = [a[0] - c[0], a[1] - c[1]], a2 = [b[0] - c[0], b[1] - c[1]];
    if (deck.thickness > 0) {
      const u = cam.project(add(centre, [0, p.radius * deck.thickness, 0]));
      if (u) { const v = [u[0] - c[0], u[1] - c[1]]; a2 = a2[0] * v[0] + a2[1] * v[1] > 0 ? [a2[0] + v[0], a2[1] + v[1]] : [a2[0] - v[0], a2[1] - v[1]]; }
    }
    const reach = Math.hypot(...a1) + Math.hypot(...a2);
    if (reach < .4 || reach > margin * 4) continue;
    if (c[0] + reach < 0 || c[1] + reach < 0 || c[0] - reach > w || c[1] - reach > h) continue;
    ctx.setTransform(a1[0] * dpr, a1[1] * dpr, a2[0] * dpr, a2[1] * dpr, c[0] * dpr, c[1] * dpr);
    ctx.fillStyle = grads[p.shade];
    ctx.beginPath(); ctx.arc(0, 0, 1, 0, Math.PI * 2); ctx.fill();
  }
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
}

function drawPrecipitation(ctx, wx, seconds, fog, w, h) {
  const veil = wx.foggy ? .55 : wx.visibility < 8000 ? (8000 - wx.visibility) / 8000 * .4 : 0;
  if (veil > .01) {
    const g = ctx.createLinearGradient(0, 0, 0, h);
    g.addColorStop(0, rgba(fog, veil * .67)); g.addColorStop(1, rgba(fog, veil));
    ctx.fillStyle = g; ctx.fillRect(0, 0, w, h);
  }
  if (!wx.precipitating) return;
  const intensity = clamp(Math.max(wx.precipMm / 3, wx.precipProb / 300), .12, 1);
  const slant = clamp(-Math.sin(wx.windDir * D2R) * wx.windKmh / 60, -.6, .6);
  const r = rng(7), frac = x => x - Math.floor(x);
  if (wx.kind === "Snow") {
    ctx.fillStyle = "rgba(235,240,250,.8)";
    for (let i = 0, n = 70 + 260 * intensity; i < n; i++) {
      const fx = r(), fy = r(), speed = .05 + r() * .05, rad = 1 + r() * 1.8;
      const y = frac(fy + seconds * speed) * (h + 10) - 5, x = frac(fx + slant * y / Math.max(w, 1) * .6) * w + Math.sin(seconds * 1.3 + i) * 6;
      ctx.beginPath(); ctx.arc(x, y, rad, 0, Math.PI * 2); ctx.fill();
    }
    return;
  }
  const drizzle = wx.kind === "Drizzle";
  ctx.strokeStyle = `rgba(175,190,215,${drizzle ? .35 : .5})`; ctx.lineWidth = drizzle ? .8 : 1.1;
  ctx.beginPath();
  for (let i = 0, n = (drizzle ? 120 : 80) + (drizzle ? 160 : 320) * intensity; i < n; i++) {
    const fx = r(), fy = r(), speed = .9 + r() * .6, l = (drizzle ? 6 : 14) + r() * (drizzle ? 5 : 12);
    const y = frac(fy + seconds * speed * (drizzle ? .5 : 1)) * (h + l) - l, x = frac(fx + slant * y / Math.max(w, 1)) * w;
    ctx.moveTo(x, y); ctx.lineTo(x - slant * l, y + l);
  }
  ctx.stroke();
  if (wx.kind === "Thunderstorm") {
    const period = 6.5, beat = Math.floor(seconds / period), phase = seconds - beat * period;
    if (rng(beat)() > .35 && (phase < .08 || (phase > .16 && phase < .22))) { ctx.fillStyle = "rgba(225,230,255,.28)"; ctx.fillRect(0, 0, w, h); }
  }
}

/** The forecast at a moment, interpolated between hours (as WeatherForecast.At); null outside it. */
function weatherAt(f, ms) {
  if (!f || !f.hours || !f.hours.length) return null;
  const H = f.hours, t0 = H[0].ms, t1 = H[H.length - 1].ms;
  if (ms < t0 - 3600e3 || ms > t1 + 3600e3) return null;
  let i = H.findIndex(x => x.ms > ms) - 1;
  if (i === -2) i = H.length - 1;
  if (i < 0) return { ...H[0], drift: driftAt(f, ms) };
  if (i >= H.length - 1) return { ...H[H.length - 1], drift: driftAt(f, ms) };
  const a = H[i], b = H[i + 1], t = (ms - a.ms) / (b.ms - a.ms), L = k => a[k] + (b[k] - a[k]) * t, near = t < .5 ? a : b;
  const wa = windVec(a), wb = windVec(b), e = wa[0] + (wb[0] - wa[0]) * t, n = wa[1] + (wb[1] - wa[1]) * t;
  return { ...near, cover: L("cover"), low: L("low"), mid: L("mid"), high: L("high"), visibility: L("visibility"), humidity: L("humidity"),
    precipProb: L("precipProb"), precipMm: L("precipMm"), windKmh: L("windKmh"), windDir: e === 0 && n === 0 ? a.windDir : norm360(Math.atan2(-e, -n) * R2D),
    drift: driftAt(f, ms) };
}
const windVec = s => [-s.windKmh * sinD(s.windDir), -s.windKmh * cosD(s.windDir)];
function driftAt(f, ms) {
  const H = f.hours;
  let i = H.findIndex(x => x.ms > ms) - 1;
  if (i === -2) i = H.length - 1;
  if (i < 0) { const w = windVec(H[0]), hrs = (ms - H[0].ms) / 3600e3; return { e: w[0] * hrs, n: w[1] * hrs }; }
  if (i >= H.length - 1) { const l = H[H.length - 1], w = windVec(l), hrs = (ms - l.ms) / 3600e3; return { e: l.driftE + w[0] * hrs, n: l.driftN + w[1] * hrs }; }
  const a = H[i], b = H[i + 1], t = (ms - a.ms) / (b.ms - a.ms);
  return { e: a.driftE + (b.driftE - a.driftE) * t, n: a.driftN + (b.driftN - a.driftN) * t };
}

// --- 3D scene (as TelescopeModel and MeshBuilder) -----------------------------------------------------
const PIVOT_Y = 1.45, PIVOT = [0, PIVOT_Y, 0];
class Mesh {
  constructor() { this.p = []; this.n = []; this.v = []; this.i = []; }
  vertex(p, n, v = 0) { this.p.push(...p); this.n.push(...n); this.v.push(v); return this.p.length / 3 - 1; }
  tri(a, b, c) { this.i.push(a, b, c); }
  static perp(axis) {
    axis = unit(axis);
    const r = Math.abs(axis[1]) < .9 ? [0, 1, 0] : [1, 0, 0], u = unit(cross(axis, r));
    return [u, unit(cross(axis, u))];
  }
  cone(p0, p1, r0, r1, seg = 32, caps = true) {
    const axis = sub(p1, p0), [u, v] = Mesh.perp(axis), start = this.p.length / 3;
    for (let i = 0; i <= seg; i++) {
      const t = 2 * Math.PI * i / seg, d = add(mul(u, Math.cos(t)), mul(v, Math.sin(t)));
      this.vertex(add(p0, mul(d, r0)), d, 0); this.vertex(add(p1, mul(d, r1)), d, 1);
    }
    for (let i = 0; i < seg; i++) { const b0 = start + 2 * i; this.tri(b0, b0 + 2, b0 + 1); this.tri(b0 + 2, b0 + 3, b0 + 1); }
    if (caps) { if (r0 > 0) this.disc(p0, mul(unit(axis), -1), r0, seg); if (r1 > 0) this.disc(p1, unit(axis), r1, seg); }
    return this;
  }
  cylinder(p0, p1, r, seg = 32, caps = true) { return this.cone(p0, p1, r, r, seg, caps); }
  disc(c, normal, r, seg = 32) {
    const [u, v] = Mesh.perp(normal), nn = unit(normal), ci = this.vertex(c, nn), first = this.p.length / 3;
    for (let i = 0; i <= seg; i++) { const t = 2 * Math.PI * i / seg; this.vertex(add(c, mul(add(mul(u, Math.cos(t)), mul(v, Math.sin(t))), r)), nn); }
    for (let i = 0; i < seg; i++) this.tri(ci, first + i, first + i + 1);
    return this;
  }
  box(min, max) {
    const P = (x, y, z) => [x ? max[0] : min[0], y ? max[1] : min[1], z ? max[2] : min[2]];
    const face = (n, a, b, c, d) => { const i0 = this.vertex(a, n), i1 = this.vertex(b, n), i2 = this.vertex(c, n), i3 = this.vertex(d, n); this.tri(i0, i1, i2); this.tri(i0, i2, i3); };
    face([-1, 0, 0], P(0, 0, 0), P(0, 1, 0), P(0, 1, 1), P(0, 0, 1)); face([1, 0, 0], P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1));
    face([0, -1, 0], P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1)); face([0, 1, 0], P(0, 1, 0), P(1, 1, 0), P(1, 1, 1), P(0, 1, 1));
    face([0, 0, -1], P(0, 0, 0), P(1, 0, 0), P(1, 1, 0), P(0, 1, 0)); face([0, 0, 1], P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1));
    return this;
  }
  /** A thin tube along points on a sphere around centre (rings on the ground). */
  ring(points, centre, r, seg = 6) {
    const start = this.p.length / 3;
    points.forEach((pt, i) => {
      const tangent = unit(sub(points[Math.min(i + 1, points.length - 1)], points[Math.max(i - 1, 0)])), radial = unit(sub(pt, centre)), bin = cross(tangent, radial);
      for (let s = 0; s < seg; s++) { const t = 2 * Math.PI * s / seg, d = add(mul(radial, Math.cos(t)), mul(bin, Math.sin(t))); this.vertex(add(pt, mul(d, r)), d); }
    });
    for (let i = 0; i < points.length - 1; i++) for (let s = 0; s < seg; s++) {
      const a = start + i * seg + s, b = start + i * seg + (s + 1) % seg; this.tri(a, b, a + seg); this.tri(b, b + seg, a + seg);
    }
    return this;
  }
}

const VERT = `attribute vec3 aPos; attribute vec3 aNrm; attribute float aV;
uniform mat4 uModel, uViewProj; varying vec3 vN, vW; varying float vV;
void main() { vec4 w = uModel * vec4(aPos, 1.0); vW = w.xyz; vN = mat3(uModel) * aNrm; vV = aV; gl_Position = uViewProj * w; }`;
const FRAG = `precision mediump float;
uniform vec3 uColor, uCam; uniform int uMode; uniform float uSpecPower, uSpec; varying vec3 vN, vW; varying float vV;
vec3 dirLight(vec3 n, vec3 v, vec3 dir, vec3 col) {
  vec3 l = normalize(-dir); float d = max(dot(n, l), 0.0); vec3 c = col * d * uColor;
  if (uSpecPower > 0.0 && d > 0.0) c += col * uSpec * pow(max(dot(n, normalize(l + v)), 0.0), uSpecPower);
  return c;
}
void main() {
  if (uMode == 1) { gl_FragColor = vec4(uColor, 1.0); return; }
  if (uMode == 2) { // the beam: bright at the telescope, fading with distance (added to what is behind)
    float k = vV < 0.1 ? mix(0.45, 0.18, vV / 0.1) : mix(0.18, 0.0, (vV - 0.1) / 0.9);
    gl_FragColor = vec4(uColor * k, 1.0); return;
  }
  vec3 v = normalize(uCam - vW), n = normalize(vN); if (dot(n, v) < 0.0) n = -n;
  vec3 c = vec3(70.0, 76.0, 92.0) / 255.0 * uColor;
  c += dirLight(n, v, vec3(-0.45, -1.0, -0.55), vec3(215.0, 218.0, 230.0) / 255.0);
  c += dirLight(n, v, vec3(0.7, -0.25, 0.6), vec3(80.0, 90.0, 115.0) / 255.0);
  gl_FragColor = vec4(min(c, 1.0), 1.0);
}`;

const M4 = {
  mul(a, b) { const o = new Float32Array(16); for (let c = 0; c < 4; c++) for (let r = 0; r < 4; r++) { let s = 0; for (let k = 0; k < 4; k++) s += a[k * 4 + r] * b[c * 4 + k]; o[c * 4 + r] = s; } return o; },
  ident() { const o = new Float32Array(16); o[0] = o[5] = o[10] = o[15] = 1; return o; },
  rotY(deg) { const c = cosD(deg), s = sinD(deg), o = M4.ident(); o[0] = c; o[8] = s; o[2] = -s; o[10] = c; return o; },
  rotX(deg) { const c = cosD(deg), s = sinD(deg), o = M4.ident(); o[5] = c; o[9] = -s; o[6] = s; o[10] = c; return o; },
  trans(x, y, z) { const o = M4.ident(); o[12] = x; o[13] = y; o[14] = z; return o; },
  perspective(fovH, aspect, near, far) {
    const fx = 1 / tanD(fovH / 2), fy = fx * aspect, o = new Float32Array(16);
    o[0] = fx; o[5] = fy; o[10] = (far + near) / (near - far); o[11] = -1; o[14] = 2 * far * near / (near - far); return o;
  },
  lookAt(eye, fwd) {
    const z = mul(unit(fwd), -1), x = unit(cross([0, 1, 0], z)), y = cross(z, x), o = M4.ident();
    o[0] = x[0]; o[4] = x[1]; o[8] = x[2]; o[1] = y[0]; o[5] = y[1]; o[9] = y[2]; o[2] = z[0]; o[6] = z[1]; o[10] = z[2];
    o[12] = -dot(x, eye); o[13] = -dot(y, eye); o[14] = -dot(z, eye); return o;
  },
};

class Scene {
  constructor(canvas) {
    const gl = this.gl = canvas.getContext("webgl", { alpha: true, antialias: true, premultipliedAlpha: true });
    if (!gl) return;
    const sh = (type, src) => { const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s); if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s)); return s; };
    const prog = this.prog = gl.createProgram();
    gl.attachShader(prog, sh(gl.VERTEX_SHADER, VERT)); gl.attachShader(prog, sh(gl.FRAGMENT_SHADER, FRAG)); gl.linkProgram(prog);
    gl.getExtension("OES_element_index_uint");
    this.loc = Object.fromEntries(["aPos", "aNrm", "aV"].map(a => [a, gl.getAttribLocation(prog, a)]));
    this.uni = Object.fromEntries(["uModel", "uViewProj", "uColor", "uCam", "uMode", "uSpecPower", "uSpec"].map(u => [u, gl.getUniformLocation(prog, u)]));
    this.items = [];
    this.build();
  }

  upload(mesh) {
    const gl = this.gl, buf = data => { const b = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, b); gl.bufferData(gl.ARRAY_BUFFER, data, gl.STATIC_DRAW); return b; };
    const ib = gl.createBuffer(); gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, ib); gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, new Uint32Array(mesh.i), gl.STATIC_DRAW);
    return { p: buf(new Float32Array(mesh.p)), n: buf(new Float32Array(mesh.n)), v: buf(new Float32Array(mesh.v)), i: ib, count: mesh.i.length };
  }
  /** scope: part of the telescope (drawn again for the other telescopes); tint: takes another telescope's colour. */
  add(mesh, color, { part = "world", mode = 0, specPower = 0, spec = 60, scope = true, tint = false } = {}) {
    this.items.push({ g: this.upload(mesh), color: color.map(c => c / 255), part, mode, specPower, spec: spec / 255, scope, tint });
  }

  build() {
    // Ground: a wide field with range rings and spokes around the tripod; north in red.
    this.add(new Mesh().disc([0, 0, 0], [0, 1, 0], 3000, 128), [24, 33, 27], { scope: false });
    const lines = new Mesh(), north = new Mesh();
    for (const r of [1.5, 3, 6, 12, 24]) {
      const ring = Array.from({ length: 145 }, (_, i) => [r * Math.sin(i * Math.PI / 72), .004, -r * Math.cos(i * Math.PI / 72)]);
      lines.ring(ring, [0, .004, 0], .006 * Math.max(1, r / 3));
    }
    for (let az = 0; az < 360; az += 30) (az === 0 ? north : lines).cylinder([.8 * sinD(az), .004, -.8 * cosD(az)], [24 * sinD(az), .004, -24 * cosD(az)], az % 90 === 0 ? .012 : .007, 6, false);
    this.add(lines, [48, 66, 56], { mode: 1, scope: false }); this.add(north, [170, 60, 50], { mode: 1, scope: false });
    // Tripod.
    const legs = new Mesh(), tray = new Mesh();
    for (let i = 0; i < 3; i++) {
      const a = (i * 120 + 30) * D2R, top = [.12 * Math.sin(a), .97, -.12 * Math.cos(a)], foot = [.68 * Math.sin(a), 0, -.68 * Math.cos(a)];
      legs.cylinder(top, foot, .022, 12);
      const mid = add(top, mul(sub(foot, top), .55));
      tray.cylinder([0, mid[1], 0], mid, .008, 6);
    }
    tray.cylinder([0, .40, 0], [0, .43, 0], .16, 24);
    this.add(legs, [170, 175, 185], { specPower: 40, spec: 120 });
    this.add(tray, [40, 42, 48], { specPower: 20 });
    this.add(new Mesh().cylinder([0, .94, 0], [0, 1.0, 0], .19, 32), [40, 42, 48], { specPower: 20 });
    // Fork (turns in azimuth).
    const y = PIVOT_Y;
    this.add(new Mesh().cylinder([0, 1.0, 0], [0, 1.11, 0], .17, 40).box([.14, 1.08, -.09], [.235, 1.52, .09]).cylinder([.14, y, 0], [.235, y, 0], .09, 32),
      [48, 52, 60], { part: "az", specPower: 30, spec: 70 });
    this.add(new Mesh().cylinder([0, 1.11, 0], [0, 1.125, 0], .165, 40).cylinder([.235, y, 0], [.25, y, 0], .05, 24).cylinder([.125, y, 0], [.14, y, 0], .065, 24),
      [150, 155, 165], { part: "az", specPower: 40, spec: 120 });
    // Tube (tilts in altitude). At altitude 0 / azimuth 0 it points north (-Z).
    this.add(new Mesh().cylinder([0, y, .22], [0, y, -.22], .115, 48), [38, 56, 92], { part: "alt", specPower: 60, spec: 110, tint: true });
    this.add(new Mesh().cylinder([0, y, -.22], [0, y, -.27], .122, 48).cylinder([0, y, .22], [0, y, .255], .108, 40), [175, 180, 190], { part: "alt", specPower: 50, spec: 150 });
    this.add(new Mesh().disc([0, y, -.2705], [0, 0, -1], .108, 48), [14, 24, 44], { part: "alt", specPower: 90, spec: 220 });
    this.add(new Mesh().cylinder([0, y, -.27], [0, y, -.285], .036, 24).cylinder([0, y, .255], [0, y, .30], .032, 20).box([-.03, y - .03, .30], [.03, y + .03, .36])
      .cylinder([0, y + .03, .33], [0, y + .11, .33], .022, 20).cylinder([-.07, y + .145, .06], [-.07, y + .145, -.12], .022, 20).box([-.08, y + .105, -.04], [-.06, y + .13, 0]),
      [22, 22, 26], { part: "alt", specPower: 30, spec: 60 });
    this.add(new Mesh().box([.105, y - .035, -.19], [.128, y + .035, .19]), [120, 125, 135], { part: "alt", specPower: 30, spec: 90 });
    this.beam = this.upload(new Mesh().cone([0, y, -.29], [0, y, -120], .04, .35, 20, false));
    this.guide = null;
  }

  /** The dashed green line from the telescope towards the selected object (a scene direction), or none. */
  setGuide(dir) {
    const gl = this.gl;
    if (!gl) return;
    if (this.guide) { [this.guide.p, this.guide.n, this.guide.v].forEach(b => gl.deleteBuffer(b)); gl.deleteBuffer(this.guide.i); this.guide = null; }
    if (!dir) return;
    const m = new Mesh();
    // Run it out as far as the beam (120). Dashes, gaps and thickness grow with distance so it keeps looking
    // dashed in perspective, instead of turning into a dense hairline far away.
    for (let t = .4; t < 120;) {
      const step = .3 + .12 * t;
      m.cylinder(add(PIVOT, mul(dir, t)), add(PIVOT, mul(dir, t + step / 2)), .007 + .0025 * t, 6, false);
      t += step;
    }
    this.guide = this.upload(m);
  }

  /**
   * others: the other telescopes, [{ pos (on the ground), alt, az, color (0-255), beam }], drawn as this one
   * with their tubes in their colours.
   */
  render(cam, w, h, dpr, az, alt, beam, others = []) {
    const gl = this.gl;
    if (!gl) return;
    const W = Math.round(w * dpr), Hh = Math.round(h * dpr);
    if (gl.canvas.width !== W || gl.canvas.height !== Hh) { gl.canvas.width = W; gl.canvas.height = Hh; }
    gl.viewport(0, 0, W, Hh);
    gl.clearColor(0, 0, 0, 0); gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    gl.enable(gl.DEPTH_TEST); gl.disable(gl.CULL_FACE); gl.disable(gl.BLEND); gl.depthMask(true);
    gl.useProgram(this.prog);
    const vp = M4.mul(M4.perspective(cam.fov, w / h, .05, 8000), M4.lookAt(cam.pos, cam.fwd));
    gl.uniformMatrix4fv(this.uni.uViewProj, false, vp);
    gl.uniform3fv(this.uni.uCam, cam.pos);
    const modelsAt = (base, az, alt) => {
      const azM = M4.mul(base, M4.rotY(-az)), altM = M4.mul(M4.trans(0, PIVOT_Y, 0), M4.mul(M4.rotX(alt), M4.trans(0, -PIVOT_Y, 0)));
      return { world: base, az: azM, alt: M4.mul(azM, altM) };
    };
    const models = modelsAt(M4.ident(), az, alt);
    const draw = (g, model, color, mode, specPower = 0, spec = 0) => {
      gl.uniformMatrix4fv(this.uni.uModel, false, model);
      gl.uniform3fv(this.uni.uColor, color); gl.uniform1i(this.uni.uMode, mode);
      gl.uniform1f(this.uni.uSpecPower, specPower); gl.uniform1f(this.uni.uSpec, spec);
      const attr = (loc, b, size) => { if (loc < 0) return; gl.bindBuffer(gl.ARRAY_BUFFER, b); gl.enableVertexAttribArray(loc); gl.vertexAttribPointer(loc, size, gl.FLOAT, false, 0, 0); };
      attr(this.loc.aPos, g.p, 3); attr(this.loc.aNrm, g.n, 3); attr(this.loc.aV, g.v, 1);
      gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, g.i);
      gl.drawElements(gl.TRIANGLES, g.count, gl.UNSIGNED_INT, 0);
    };
    for (const it of this.items) draw(it.g, models[it.part], it.color, it.mode, it.specPower, it.spec);
    const otherModels = others.map(o => modelsAt(M4.trans(o.pos[0], o.pos[1], o.pos[2]), o.az, o.alt));
    others.forEach((o, i) => {
      const tube = o.color.map(c => c / 255 * .55);
      for (const it of this.items) if (it.scope) draw(it.g, otherModels[i][it.part], it.tint ? tube : it.color, it.mode, it.specPower, it.spec);
    });
    if (this.guide) draw(this.guide, models.world, [70 / 255, 210 / 255, 125 / 255], 1);
    if (beam || others.some(o => o.beam)) {
      gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE); gl.depthMask(false);
      if (beam) draw(this.beam, models.alt, beam.map(c => c / 255), 2);
      others.forEach((o, i) => { if (o.beam) draw(this.beam, otherModels[i].alt, o.color.map(c => c / 255 * .8), 2); });
      gl.depthMask(true); gl.disable(gl.BLEND);
    }
  }
}

// --- the view ----------------------------------------------------------------------------------------------
class SkyView {
  constructor({ back, gl, front, area, api, onLoaded, onSelect, onContext, onFollowChanged }) {
    Object.assign(this, { backCanvas: back, glCanvas: gl, frontCanvas: front, area, api, onLoaded, onSelect, onContext, onFollowChanged });
    this.back = back.getContext("2d");
    this.front = front.getContext("2d");
    try { this.scene = new Scene(gl); } catch (e) { console.warn("No 3D telescope:", e); this.scene = null; }
    this.cam = new Camera();
    Object.assign(this, { viewAz: 180, viewAlt: 6, fov: 90, distance: 5, shownAz: 0, shownAlt: 0, timeOffset: 0 });
    this.opts = {}; this.site = null; this.telescope = null; this.selected = null;
    this.objects = []; this.byId = new Map(); this.lines = []; this.conLabels = [];
    this.bodies = null; this.bodiesMs = 0; this.bodiesPending = false;
    this.horizon = null; this.weather = null;
    this.movers = []; this.moverClock = 0; this.followId = null; this.moverSel = null; this.lastMoverFrame = 0;
    this.others = []; // the other telescopes at a star party, see setOthers
    this.hits = []; this.labels = []; this.mouse = null; this.dragging = false;
    this.dirty = this.frontDirty = true;
    this.wire();
    this.resize();
    setInterval(() => { this.rebuildGuide(); this.invalidate(); }, 2000);
  }

  get chartMs() { return Date.now() + this.timeOffset * 3600e3; }
  invalidate() { this.dirty = this.frontDirty = true; }

  async load() {
    const cat = await this.api("desk/sky/catalog");
    this.objects = cat.objects.map(([id, name, kind, ra, dec, mag, messier, starName]) => ({
      id, name, kind, ra, dec, mag, messier, starName, isStar: kind === "Star" || kind === "DoubleStar", v: eqVector(ra, dec),
      sortMag: mag ?? 99,
    })).sort((a, b) => b.sortMag - a.sortMag); // faint first, so bright objects are drawn on top
    for (const o of this.objects) this.byId.set(o.id, o);
    // Constellation lines with points every couple of degrees, so a line running behind the camera is cut where it leaves the view.
    this.lines = cat.constellations.lines.map(flat => {
      const pts = [];
      for (let i = 0; i < flat.length; i += 2) {
        const b = eqVector(flat[i], flat[i + 1]);
        if (pts.length) {
          const a = pts[pts.length - 1], steps = Math.max(1, Math.ceil(Math.acos(clamp(dot(a, b), -1, 1)) * R2D / 2));
          for (let k = 1; k <= steps; k++) pts.push(unit(add(mul(a, 1 - k / steps), mul(b, k / steps))));
        } else pts.push(b);
      }
      return pts;
    });
    this.conLabels = cat.constellations.labels.map(([name, ra, dec]) => ({ name, v: eqVector(ra, dec) }));
    await this.fetchBodies();
    this.onLoaded && this.onLoaded();
    this.invalidate();
    requestAnimationFrame(t => this.frame(t));
  }

  async fetchBodies() {
    if (this.bodiesPending) return;
    this.bodiesPending = true;
    const ms = this.chartMs;
    try {
      const r = await this.api("desk/sky/bodies?utc=" + encodeURIComponent(new Date(ms).toISOString()));
      this.bodies = r.bodies.map(b => ({ ...b, v: eqVector(b.ra, b.dec) }));
      this.bodiesMs = ms;
      this.invalidate();
    } catch (e) { /* try again on the next frame that needs it */ }
    finally { this.bodiesPending = false; }
  }

  // --- inputs from the page ---------------------------------------------------------------------------------

  setState({ site, telescope, selected }) {
    const siteChanged = !this.site || site.latitudeDeg !== this.site.latitudeDeg || site.longitudeDeg !== this.site.longitudeDeg;
    this.site = site;
    if (siteChanged) { this.bodiesMs = 0; }
    this.telescope = telescope;
    const selChanged = (this.selected && this.selected.id) !== (selected && selected.id);
    this.selected = selected;
    if (selChanged || siteChanged) this.rebuildGuide();
    this.invalidate();
  }
  setOptions(o) { this.opts = { ...o }; this.invalidate(); }
  setTimeOffset(h) { this.timeOffset = h; this.rebuildGuide(); this.invalidate(); }
  setHorizon(alts) { this.horizon = alts && alts.some(a => a != null) ? alts : null; this.invalidate(); }
  setWeather(w) {
    this.weather = w && w.hours ? { hours: w.hours.map(h => ({ ...h, ms: Date.parse(h.t) })) } : null;
    this.invalidate();
  }
  /** Satellites and aircraft now, from the server: { now (its clock, ms), movers: [{ id, name, kind, lit, issue, path }] }. */
  setMovers(r) {
    this.moverClock = r ? r.now - Date.now() : 0;
    this.movers = r ? r.movers : [];
    this.invalidate();
  }
  /** What the telescope is following (an id such as "sat:25544"), and the satellite or aircraft picked in the sky. */
  setFollow(followId, selectedId) { if (this.followId !== followId || this.moverSel !== selectedId) { this.followId = followId; this.moverSel = selectedId; this.invalidate(); } }
  get showsNow() { return Math.abs(this.timeOffset) < 1e-6; }
  /**
   * The other telescopes on the server that share their activity, from the server:
   * [{ id, name, connected, aligned, raHours, decDeg, slewing, state, onId, onName, doing }].
   * Each gets a colour (from its id, so it is the same one for everyone unless two clash) and keeps
   * where it was shown, so it eases to where it points now.
   */
  setOthers(list) {
    const before = new Map(this.others.map(o => [o.id, o])), used = new Set();
    this.others = (list || []).slice().sort((a, b) => a.id < b.id ? -1 : 1).map(o => {
      let c = hashId(o.id) % OTHER_COLORS.length;
      for (let k = 0; k < OTHER_COLORS.length && used.has(c); k++) c = (c + 1) % OTHER_COLORS.length;
      used.add(c);
      const old = before.get(o.id);
      return { ...o, color: OTHER_COLORS[c], shownAlt: old ? old.shownAlt : null, shownAz: old ? old.shownAz : null };
    });
    this.invalidate();
  }
  /** Where another telescope points now, as { alt, az } on this observer's sky, or null if not connected. */
  otherNow(o) {
    return o.connected && o.raHours != null && this.site ? altAz(apply(this.matrix(Date.now()), eqVector(o.raHours, o.decDeg))) : null;
  }
  lookAtOther(id) {
    const o = this.others.find(x => x.id === id), p = o && this.otherNow(o);
    if (!p) return false;
    if (this.opts.follow) { this.opts.follow = false; this.onFollowChanged && this.onFollowChanged(false); }
    this.lookAt(p.alt, p.az, 40);
    return true;
  }
  /**
   * Where the other telescopes stand: in a row either side of this one, a little further out than it
   * as seen from the camera, so they are always in view next to it (up to 3 a side; the rest only in the sky).
   */
  otherPlaces() {
    const right = [cosD(this.viewAz), 0, sinD(this.viewAz)], ahead = [sinD(this.viewAz), 0, -cosD(this.viewAz)];
    return this.others.filter(o => o.shownAlt != null).slice(0, 6).map((o, i) => {
      const side = i % 2 ? -1 : 1, k = Math.floor(i / 2) + 1;
      return { o, pos: add(mul(right, side * 2.4 * k), mul(ahead, .6 * k)) };
    });
  }
  /** Where a satellite or aircraft is now, as { alt, az }, or null if it isn't in the list (or the sky shows another time). */
  moverNow(id) {
    const m = this.movers.find(x => x.id === id);
    return m && this.showsNow ? moverAt(m, Date.now() + this.moverClock) : null;
  }
  lookAtMover(id) {
    const p = this.moverNow(id);
    if (!p) return false;
    if (this.opts.follow) { this.opts.follow = false; this.onFollowChanged && this.onFollowChanged(false); }
    this.lookAt(p.alt, p.az, 60);
    return true;
  }
  resetCamera() { this.fov = 90; this.distance = 5; this.invalidate(); }
  resize() {
    const r = this.area.getBoundingClientRect(), dpr = devicePixelRatio || 1;
    this.w = Math.max(1, r.width); this.h = Math.max(1, r.height); this.dpr = dpr;
    for (const c of [this.backCanvas, this.frontCanvas]) { c.width = Math.round(this.w * dpr); c.height = Math.round(this.h * dpr); }
    this.invalidate();
  }

  // --- positions ----------------------------------------------------------------------------------------

  matrix(ms) { return eqToHz(this.site.latitudeDeg, this.site.longitudeDeg, ms); }
  body(id) { return this.bodies && this.bodies.find(b => b.id === id); }
  /** Where an object (catalogue or solar system) is at a time, as { alt, az }, or null. */
  objectAltAz(id, ms, ra, dec) {
    const o = this.byId.get(id) || this.body(id);
    const v = o ? o.v : ra != null ? eqVector(ra, dec) : null;
    return v && this.site ? altAz(apply(this.matrix(ms), v)) : null;
  }
  lookAt(alt, az, maxFov) {
    this.viewAz = norm360(az); this.viewAlt = clamp(alt, -10, 89.5);
    if (maxFov) this.fov = Math.min(this.fov, maxFov);
    this.invalidate();
  }
  lookAtObject(id, ra, dec) {
    const p = this.objectAltAz(id, this.chartMs, ra, dec);
    if (!p) return;
    if (this.opts.follow) { this.opts.follow = false; this.onFollowChanged && this.onFollowChanged(false); }
    this.lookAt(p.alt, p.az, 50);
  }
  rebuildGuide() {
    if (!this.scene) return;
    const sel = this.selected, p = sel && this.site ? this.objectAltAz(sel.id, this.chartMs, sel.ra, sel.dec) : null;
    this.scene.setGuide(p && p.alt >= 0 ? sceneAltAz(p.alt, p.az) : null);
  }

  // --- frame loop ----------------------------------------------------------------------------------------

  frame(t) {
    requestAnimationFrame(tt => this.frame(tt));
    const dt = this.lastFrame ? Math.min((t - this.lastFrame) / 1000, 1) : 10;
    this.lastFrame = t;
    if (!this.site) return;
    // Ease the telescope towards the reported position (the mount is polled once a second).
    const target = this.telescope || { alt: 0, az: 0 }, k = 1 - Math.exp(-dt * 3.5);
    const dAz = norm180(target.az - this.shownAz), dAlt = target.alt - this.shownAlt;
    if (Math.abs(dAz) > 1e-4 || Math.abs(dAlt) > 1e-4) { this.shownAz = norm360(this.shownAz + dAz * k); this.shownAlt += dAlt * k; this.invalidate(); }
    for (const o of this.others) {
      const p = this.otherNow(o);
      if (!p) { if (o.shownAlt != null) { o.shownAlt = o.shownAz = null; this.invalidate(); } continue; }
      if (o.shownAlt == null) { o.shownAlt = p.alt; o.shownAz = p.az; this.invalidate(); continue; }
      const dz = norm180(p.az - o.shownAz), da = p.alt - o.shownAlt;
      if (Math.abs(dz) > 1e-4 || Math.abs(da) > 1e-4) { o.shownAz = norm360(o.shownAz + dz * k); o.shownAlt += da * k; this.invalidate(); }
    }
    if (this.opts.follow && this.telescope) {
      const alt = this.followAltitude(this.shownAlt);
      if (Math.abs(norm180(this.viewAz - this.shownAz)) > 1e-4 || Math.abs(this.viewAlt - alt) > 1e-4) { this.viewAz = this.shownAz; this.viewAlt = alt; this.invalidate(); }
    }
    if (Math.abs(this.chartMs - this.bodiesMs) > 60000) this.fetchBodies();
    if (this.movers.length && this.showsNow && (this.opts.satellites || this.opts.aircraft) && t - this.lastMoverFrame > 100) { this.lastMoverFrame = t; this.invalidate(); }
    const wx = this.opts.weather ? weatherAt(this.weather, this.chartMs) : null;
    const animated = wx && (wx.precipitating);
    if (this.dirty) {
      this.dirty = false;
      this.updateCamera();
      this.renderBack(wx);
      if (this.scene) this.scene.render(this.cam, this.w, this.h, this.dpr, this.shownAz, this.shownAlt,
        this.telescope ? (this.telescope.slewing ? [255, 205, 100] : [255, 150, 50]) : null,
        this.otherPlaces().map(({ o, pos }) => ({ pos, alt: o.shownAlt, az: o.shownAz, color: o.color, beam: true })));
    }
    if (this.frontDirty || animated) { this.frontDirty = false; this.renderFront(wx, t / 1000); }
  }

  followAltitude(targetAlt) {
    const aspect = this.h / this.w, half = Math.atan(tanD(this.fov / 2) * aspect) * R2D, scopeAlt = -Math.atan(.15) * R2D;
    const highest = scopeAlt + half - 11, lowest = targetAlt - half + 4;
    return clamp(highest >= lowest ? Math.min(targetAlt, highest) : targetAlt, -10, 89.5);
  }

  /** Third-person camera: behind and a little above the telescope, a three-quarter view, looking where you look. */
  updateCamera() {
    const look = sceneAltAz(this.viewAlt, this.viewAz), behind = this.viewAz + 22;
    const pos = add(add(PIVOT, mul([-sinD(behind), 0, cosD(behind)], this.distance)), [0, .15 * this.distance, 0]);
    this.cam.set(pos, look, this.fov, this.w, this.h);
  }

  // --- back layer: the sky ----------------------------------------------------------------------------------

  curve(ctx, dirs) {
    const limit = (this.w + this.h) * 20;
    ctx.beginPath();
    let open = false;
    for (const d of dirs) {
      const p = this.cam.project(d);
      if (!p || Math.abs(p[0]) > limit || Math.abs(p[1]) > limit) { open = false; continue; }
      if (!open) { ctx.moveTo(p[0], p[1]); open = true; } else ctx.lineTo(p[0], p[1]);
    }
    ctx.stroke();
  }

  renderBack(wx) {
    const ctx = this.back, w = this.w, h = this.h, cam = this.cam, dpr = this.dpr;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    this.hits = []; this.labels = []; this.scopeScreen = this.selScreen = null; this.otherScreens = [];
    const ms = this.chartMs, m = this.matrix(ms), zoom = Math.log2(60 / this.fov), pxPerDeg = cam.focal * D2R;
    const sun = this.body("Sun"), sunHz = sun ? apply(m, sun.v) : [0, 0, -1], sunAlt = Math.asin(clamp(sunHz[2], -1, 1)) * R2D;
    let sky = skyColor(sunAlt);
    if (wx) { const g = (sky[0] + sky[1] + sky[2]) / 3 + 6; sky = lerpC(sky, [g, g, Math.min(255, g + 6)], coverOf(wx) * .6); }
    this.skyRgb = sky;
    ctx.fillStyle = rgba(sky); ctx.fillRect(0, 0, w, h);
    this.horizonGlow(ctx, sky);

    const S = h => toScene(h);
    if (this.opts.eqGrid) {
      const E = (ra, dec) => S(apply(m, eqVector(ra, dec)));
      ctx.lineWidth = .8;
      for (let dec = -75; dec <= 75; dec += 15) { ctx.strokeStyle = dec === 0 ? C.equator : C.eq; ctx.lineWidth = dec === 0 ? 1.1 : .8; this.curve(ctx, Array.from({ length: 145 }, (_, i) => E(i / 6, dec))); }
      ctx.strokeStyle = C.eq; ctx.lineWidth = .8;
      for (let ra = 0; ra < 24; ra++) this.curve(ctx, Array.from({ length: 69 }, (_, i) => E(ra, -85 + i * 2.5)));
      ctx.strokeStyle = C.ecliptic; ctx.lineWidth = 1.1; ctx.setLineDash([4, 4]);
      this.curve(ctx, Array.from({ length: 181 }, (_, i) => S(apply(m, eclipticPoint(i * 2)))));
      ctx.setLineDash([]);
    }
    if (this.opts.altAzGrid) {
      ctx.strokeStyle = C.altAz; ctx.lineWidth = .8;
      for (let alt = 15; alt < 90; alt += 15) this.curve(ctx, Array.from({ length: 145 }, (_, i) => sceneAltAz(alt, i * 2.5)));
      for (let az = 0; az < 360; az += 30) this.curve(ctx, Array.from({ length: 31 }, (_, i) => sceneAltAz(i * 2.9, az)));
    }
    if (this.opts.constellations) {
      ctx.strokeStyle = C.constellation; ctx.lineWidth = 1;
      for (const line of this.lines) this.curve(ctx, line.map(v => S(apply(m, v))));
      if (this.fov >= 12) for (const l of this.conLabels) {
        const hz = apply(m, l.v);
        if (hz[2] < .03) continue;
        const p = cam.project(S(hz));
        if (p && p[0] >= 0 && p[1] >= 0 && p[0] <= w && p[1] <= h) this.labels.push({ text: l.name, x: p[0], y: p[1], offset: 0, color: C.constellationLabel, size: 10.5, priority: 1, centred: true });
      }
    }
    ctx.strokeStyle = C.horizon; ctx.lineWidth = 1.4;
    this.curve(ctx, Array.from({ length: 181 }, (_, i) => sceneAltAz(0, i * 2)));

    // Stars and deep-sky objects; fainter ones appear as you zoom in. Haze and thin cloud make everything fainter.
    const ext = wx ? extinction(wx) : 0;
    const starLimit = 4.8 + 2.2 * zoom - ext, starLabelLimit = 2.6 + 1.8 * zoom, dsoLimit = 7.0 + 2.6 * zoom - ext * 1.3, dsoLabelLimit = 4 + 2.6 * zoom;
    const unknownMagDso = this.fov < 8, margin = 20;
    for (const o of this.objects) {
      const messier = !!o.messier;
      if (o.isStar) { if (o.mag == null || o.mag > starLimit) continue; }
      else if (!this.opts.deepSky || !(messier || (o.mag != null ? o.mag <= dsoLimit : unknownMagDso))) continue;
      const hz = apply(m, o.v);
      if (hz[2] < -.01) continue;
      const p = cam.project(S(hz));
      if (!p || p[0] < -margin || p[1] < -margin || p[0] > w + margin || p[1] > h + margin) continue;
      if (o.isStar) {
        const r = clamp(.7 + (starLimit - o.mag) * .55, .6, 6.5);
        if (o.mag < 1) this.glow(ctx, p, r * 3.2, [200, 215, 255], .35);
        ctx.fillStyle = C.star; ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, Math.PI * 2); ctx.fill();
        this.hits.push({ x: p[0], y: p[1], r, o, mag: o.mag });
        if (o.starName && o.mag <= starLabelLimit) this.labels.push({ text: o.starName, x: p[0], y: p[1], offset: r + 3, color: C.starLabel, size: 11.5, priority: 10 - o.mag });
      } else {
        const r = clamp(4 + zoom * 1.2, 3.5, 9);
        this.dso(ctx, o.kind, p[0], p[1], r);
        this.hits.push({ x: p[0], y: p[1], r, o, mag: o.sortMag });
        if (messier || o.sortMag <= dsoLabelLimit) {
          let text = messier ? o.messier : o.id;
          if (messier && this.fov < 30 && o.name !== o.id && !o.name.startsWith("M ")) text += " " + o.name;
          this.labels.push({ text, x: p[0], y: p[1], offset: r + 2, color: C.dsoLabel, size: 10.5, priority: messier ? 6 : 2 - o.sortMag * .1 });
        }
      }
    }

    // Sun, Moon and planets.
    let moonLight = 0;
    const glows = [];
    const sunDir = S(sunHz);
    for (const b of this.bodies || []) {
      const hz = apply(m, b.v);
      if (b.body === "Moon" && hz[2] > 0) moonLight = b.illum * clamp(hz[2] * 4, 0, 1);
      if (hz[2] < -.02) continue;
      const dir = S(hz), p = cam.project(dir);
      if (!p || p[0] < -80 || p[1] < -80 || p[0] > w + 80 || p[1] > h + 80) continue;
      let r;
      if (b.body === "Sun") {
        r = Math.max(7, pxPerDeg * .2666);
        this.glow(ctx, p, r * 3.5, [255, 220, 120], .47);
        ctx.fillStyle = rgba(bodyColors.Sun); ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, Math.PI * 2); ctx.fill();
        glows.push({ p, r: Math.max(60, pxPerDeg * 14), c: [255, 245, 225], s: .75 });
      } else if (b.body === "Moon") {
        r = Math.max(7, pxPerDeg * .259);
        this.moon(ctx, p, r, b.illum, dir, sunDir);
        glows.push({ p, r: Math.max(45, pxPerDeg * 9), c: [225, 228, 235], s: .55 * b.illum });
      } else {
        r = clamp(2.6 + (1.5 - b.mag) * .7, 2.6, 6.5);
        if (b.mag < -1) this.glow(ctx, p, r * 2.6, [200, 215, 255], .35);
        ctx.fillStyle = rgba(bodyColors[b.body]); ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, Math.PI * 2); ctx.fill();
        if (b.body === "Saturn") { ctx.strokeStyle = rgba(bodyColors.Saturn); ctx.lineWidth = 1; ctx.beginPath(); ctx.ellipse(p[0], p[1], r * 2.1, r * .8, 0, 0, Math.PI * 2); ctx.stroke(); }
      }
      const obj = { id: b.id, name: b.name, kind: b.body === "Sun" ? "Sun" : b.body === "Moon" ? "Moon" : "Planet", body: true, v: b.v };
      this.hits.push({ x: p[0], y: p[1], r, o: obj, mag: b.mag - 10 }); // planets win ties
      this.labels.push({ text: b.name, x: p[0], y: p[1], offset: r + 3, color: C.planetLabel, size: 12.5, priority: 100 });
    }

    // Clouds; the Sun and Moon light up the clouds in front of them.
    if (wx) {
      const light = { sky, sunAlt, moon: moonLight };
      for (const [deck, pct] of [[HIGH, wx.high], [MID, wx.mid], [LOW, wx.low]]) drawDeck(ctx, cam, deck, pct / 100, wx.drift, light, w, h, dpr);
      const cover = coverOf(wx);
      if (cover >= .05) for (const g of glows) this.glow(ctx, g.p, g.r, g.c, Math.min(1, g.s * cover));
      this.fogColor = cloudColor(light, wx.low >= wx.mid ? LOW : MID);
    }

    if (this.horizon && this.opts.skyline !== false) this.skyline(ctx, sky);
    if (this.showsNow && (this.opts.satellites || this.opts.aircraft)) this.drawMovers(ctx);

    // Selected object: corner brackets.
    if (this.selected) {
      const sp = this.objectAltAz(this.selected.id, ms, this.selected.ra, this.selected.dec);
      const p = sp && cam.project(sceneAltAz(sp.alt, sp.az));
      if (p && p[0] > -40 && p[1] > -40 && p[0] < w + 40 && p[1] < h + 40) {
        ctx.strokeStyle = C.sel; ctx.lineWidth = 2; ctx.beginPath();
        for (const [dx, dy] of [[-1, -1], [1, -1], [1, 1], [-1, 1]]) {
          const cx = p[0] + dx * 13, cy = p[1] + dy * 13;
          ctx.moveTo(cx - dx * 5, cy); ctx.lineTo(cx, cy); ctx.lineTo(cx, cy - dy * 5);
        }
        ctx.stroke();
        this.selScreen = p;
      }
    }
    if (this.showsNow) this.drawOthers(ctx, pxPerDeg);
    // Where the telescope points: the end of the beam, at the model's (smoothed) direction.
    if (this.telescope) {
      const p = cam.project(sceneAltAz(this.shownAlt, this.shownAz));
      if (p && p[0] > -40 && p[1] > -40 && p[0] < w + 40 && p[1] < h + 40) {
        const r = Math.max(16, pxPerDeg);
        ctx.strokeStyle = C.scope; ctx.lineWidth = 2; ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, Math.PI * 2); ctx.stroke();
        ctx.lineWidth = 1; ctx.beginPath(); ctx.arc(p[0], p[1], r * .3, 0, Math.PI * 2); ctx.stroke();
        ctx.lineWidth = 2; ctx.beginPath();
        for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) { ctx.moveTo(p[0] + dx * (r - 5), p[1] + dy * (r - 5)); ctx.lineTo(p[0] + dx * (r + 8), p[1] + dy * (r + 8)); }
        ctx.stroke();
        this.scopeScreen = [p[0] + r, p[1] - r];
      }
    }
  }

  /** Where the other telescopes point: a smaller ring in each one's colour (dashed if it isn't aligned, so it may be off). */
  drawOthers(ctx, pxPerDeg) {
    const cam = this.cam, w = this.w, h = this.h;
    for (const o of this.others) {
      if (o.shownAlt == null) continue;
      const p = cam.project(sceneAltAz(o.shownAlt, o.shownAz));
      if (!p || p[0] < -40 || p[1] < -40 || p[0] > w + 40 || p[1] > h + 40) continue;
      const r = Math.max(11, pxPerDeg * .7);
      ctx.save();
      ctx.strokeStyle = "rgba(0,0,0,.55)"; ctx.lineWidth = 4;
      ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, Math.PI * 2); ctx.stroke();
      ctx.strokeStyle = rgba(o.color); ctx.lineWidth = 2;
      if (!o.aligned) ctx.setLineDash([4, 4]);
      ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, Math.PI * 2); ctx.stroke();
      ctx.setLineDash([]);
      ctx.beginPath();
      for (const [dx, dy] of [[1, 1], [-1, 1], [1, -1], [-1, -1]]) { const a = r * .72; ctx.moveTo(p[0] + dx * a, p[1] + dy * a); ctx.lineTo(p[0] + dx * (r + 6) * .72, p[1] + dy * (r + 6) * .72); }
      ctx.stroke();
      ctx.restore();
      this.otherScreens.push({ o, x: p[0], y: p[1], r });
      this.hits.push({ x: p[0], y: p[1], r, o: { id: "scope:" + o.id, name: o.name, kind: "Telescope", other: o }, mag: -30 });
    }
  }

  /** Satellites and aircraft where they are now, with a faint line along where they go in the next minute. */
  drawMovers(ctx) {
    const cam = this.cam, w = this.w, h = this.h, ms = Date.now() + this.moverClock;
    for (const m of this.movers) {
      const plane = m.kind === "aircraft";
      if (plane ? !this.opts.aircraft : !this.opts.satellites) continue;
      const now = moverAt(m, ms);
      if (!now || now.alt < -0.5) continue;
      const p = cam.project(sceneAltAz(now.alt, now.az));
      if (!p || p[0] < -30 || p[1] < -30 || p[0] > w + 30 || p[1] > h + 30) continue;
      const c = issueColors[m.issue] || issueColors.Unknown, a = plane || m.lit ? 1 : .5, followed = m.id === this.followId;
      // The next minute.
      const ahead = [];
      for (let s = 0; s <= 60; s += 2) { const q = moverAt(m, ms + s * 1000); if (q) ahead.push(sceneAltAz(q.alt, q.az)); }
      ctx.strokeStyle = rgba(c, .35 * a); ctx.lineWidth = 1.2; ctx.setLineDash([3, 4]); this.curve(ctx, ahead); ctx.setLineDash([]);
      ctx.fillStyle = rgba(c, a); ctx.strokeStyle = "rgba(0,0,0,.6)"; ctx.lineWidth = 1;
      if (plane) {
        // A plane seen from above, its nose pointing the way it flies (on screen).
        const q = moverAt(m, ms + 3000), pq = q && cam.project(sceneAltAz(q.alt, q.az));
        const ang = pq && Math.hypot(pq[0] - p[0], pq[1] - p[1]) > .5 ? Math.atan2(pq[1] - p[1], pq[0] - p[0]) : -Math.PI / 2;
        ctx.save(); ctx.translate(p[0], p[1]); ctx.rotate(ang);
        ctx.beginPath(); PLANE.forEach(([x, y], i) => i ? ctx.lineTo(x, y) : ctx.moveTo(x, y)); ctx.closePath(); ctx.fill(); ctx.stroke();
        ctx.restore();
      } else {
        // A satellite: a body between two solar panels, tilted like the usual symbol.
        ctx.save(); ctx.translate(p[0], p[1]); ctx.rotate(-Math.PI / 4);
        ctx.strokeStyle = rgba(c, a); ctx.lineWidth = 1.2;
        ctx.beginPath(); ctx.moveTo(-3.5, 0); ctx.lineTo(3.5, 0); ctx.stroke();
        ctx.strokeStyle = "rgba(0,0,0,.6)"; ctx.lineWidth = 1;
        for (const r of [[-2.2, -2.2, 4.4, 4.4], [-9, -2.8, 5, 5.6], [4, -2.8, 5, 5.6]]) { ctx.beginPath(); ctx.rect(...r); ctx.fill(); ctx.stroke(); }
        ctx.restore();
      }
      if (followed || m.id === this.moverSel) {
        ctx.strokeStyle = followed ? C.scope : C.sel; ctx.lineWidth = 2;
        ctx.beginPath(); ctx.arc(p[0], p[1], 11, 0, Math.PI * 2); ctx.stroke();
      }
      const o = { id: m.id, name: m.name, kind: plane ? "Aircraft" : "Satellite", mover: m };
      this.hits.push({ x: p[0], y: p[1], r: 9, o, mag: -20 });
      if (plane || m.lit || followed || /\bISS\b|ZARYA/.test(m.name))
        this.labels.push({ text: m.name, x: p[0], y: p[1], offset: 9, color: rgba(c, a), size: 11.5, priority: followed ? 200 : 60 });
    }
  }

  glow(ctx, p, r, c, a) {
    const g = ctx.createRadialGradient(p[0], p[1], 0, p[0], p[1], r);
    g.addColorStop(0, rgba(c, a)); g.addColorStop(1, rgba(c, 0));
    ctx.fillStyle = g; ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, Math.PI * 2); ctx.fill();
  }

  /** A soft glow above the horizon, which is a straight line in a perspective view. */
  horizonGlow(ctx, sky) {
    const cam = this.cam, a = cam.project(sceneAltAz(0, this.viewAz)), b = cam.project(sceneAltAz(0, this.viewAz + 40)), above = cam.project(sceneAltAz(8, this.viewAz));
    if (!a || !b || !above) return;
    let along = [b[0] - a[0], b[1] - a[1]];
    const l = Math.hypot(...along);
    if (l < 1e-6) return;
    along = [along[0] / l, along[1] / l];
    let normal = [-along[1], along[0]];
    if ((above[0] - a[0]) * normal[0] + (above[1] - a[1]) * normal[1] < 0) normal = [-normal[0], -normal[1]];
    const height = clamp(Math.hypot(above[0] - a[0], above[1] - a[1]) * 1.3, 40, 400), far = (this.w + this.h) * 4;
    const glow = [Math.min(255, sky[0] + 30), Math.min(255, sky[1] + 38), Math.min(255, sky[2] + 45)];
    const g = ctx.createLinearGradient(a[0], a[1], a[0] + normal[0] * height, a[1] + normal[1] * height);
    g.addColorStop(0, rgba(glow, .59)); g.addColorStop(1, rgba(glow, 0));
    ctx.fillStyle = g;
    const P = (s, t) => [a[0] + along[0] * s + normal[0] * t, a[1] + along[1] * s + normal[1] * t];
    ctx.beginPath();
    for (const [s, t] of [[-far, -4], [far, -4], [far, height], [-far, height]]) { const q = P(s, t); ctx.lineTo(q[0], q[1]); }
    ctx.fill();
  }

  /** Diagonal hatching for the skyline, made once. */
  skylineHatch(ctx) {
    if (!this._hatch) {
      const n = 9, c = document.createElement("canvas");
      c.width = c.height = n;
      const g = c.getContext("2d");
      g.strokeStyle = "rgba(235,175,95,.55)"; g.lineWidth = 1.5;
      g.beginPath();
      for (const o of [-n, 0, n]) { g.moveTo(o, n); g.lineTo(o + n, 0); }
      g.stroke();
      this._hatch = ctx.createPattern(c, "repeat");
    }
    return this._hatch;
  }

  /** The skyline as a hatched silhouette with a bright edge: along its top, then back along a line just below the horizon (which the 3D ground covers). */
  skyline(ctx, sky) {
    const at = az => {
      az = norm360(az);
      const i = Math.floor(az) % 360, j = (i + 1) % 360, t = az - Math.floor(az), a = this.horizon[i], b = this.horizon[j];
      return a != null && b != null ? a + (b - a) * t : a != null ? (t < .5 ? a : 0) : b != null ? (t >= .5 ? b : 0) : 0;
    };
    const limit = (this.w + this.h) * 20;
    const proj = (alt, az) => { const p = this.cam.project(sceneAltAz(alt, az)); return p && Math.abs(p[0]) < limit && Math.abs(p[1]) < limit ? p : null; };
    const dark = rgba([sky[0] * .25 + 4, sky[1] * .25 + 7, sky[2] * .22 + 5]), hatch = this.skylineHatch(ctx);
    ctx.save();
    ctx.lineJoin = "round";
    let top = [], bottom = [];
    const flush = () => {
      if (top.length >= 2) {
        ctx.beginPath(); top.forEach(p => ctx.lineTo(p[0], p[1])); bottom.slice().reverse().forEach(p => ctx.lineTo(p[0], p[1])); ctx.closePath();
        ctx.fillStyle = dark; ctx.fill();
        ctx.fillStyle = hatch; ctx.fill();
        ctx.beginPath(); top.forEach(p => ctx.lineTo(p[0], p[1]));
        ctx.strokeStyle = "rgba(0,0,0,.55)"; ctx.lineWidth = 4; ctx.stroke();
        ctx.strokeStyle = "rgba(240,180,95,.95)"; ctx.lineWidth = 1.8; ctx.stroke();
      }
      top = []; bottom = [];
    };
    for (let az = 0; az <= 360; az += .5) {
      const t = proj(at(az), az), b = proj(-2, az);
      if (t && b) { top.push(t); bottom.push(b); } else flush();
    }
    flush();
    ctx.restore();
  }

  dso(ctx, kind, x, y, r) {
    ctx.lineWidth = 1.1; ctx.setLineDash([]);
    switch (kind) {
      case "Galaxy":
        ctx.strokeStyle = C.galaxy; ctx.beginPath(); ctx.ellipse(x, y, r * 1.25, r * .6, -30 * D2R, 0, Math.PI * 2); ctx.stroke(); break;
      case "OpenCluster": case "StarCloud":
        ctx.strokeStyle = C.cluster; ctx.setLineDash([1.1, 2.2]); ctx.beginPath(); ctx.arc(x, y, r, 0, Math.PI * 2); ctx.stroke(); ctx.setLineDash([]); break;
      case "GlobularCluster":
        ctx.strokeStyle = C.cluster; ctx.beginPath(); ctx.arc(x, y, r, 0, Math.PI * 2); ctx.moveTo(x - r, y); ctx.lineTo(x + r, y); ctx.moveTo(x, y - r); ctx.lineTo(x, y + r); ctx.stroke(); break;
      case "PlanetaryNebula":
        ctx.strokeStyle = C.nebula; ctx.beginPath(); ctx.arc(x, y, r * .6, 0, Math.PI * 2);
        ctx.moveTo(x - r, y); ctx.lineTo(x - r * .6, y); ctx.moveTo(x + r * .6, y); ctx.lineTo(x + r, y);
        ctx.moveTo(x, y - r); ctx.lineTo(x, y - r * .6); ctx.moveTo(x, y + r * .6); ctx.lineTo(x, y + r); ctx.stroke(); break;
      case "Nebula": case "SupernovaRemnant": case "DarkNebula":
        ctx.strokeStyle = C.nebula; ctx.strokeRect(x - r * .85, y - r * .85, r * 1.7, r * 1.7); break;
      case "ClusterNebula":
        ctx.strokeStyle = C.nebula; ctx.strokeRect(x - r * .85, y - r * .85, r * 1.7, r * 1.7);
        ctx.strokeStyle = C.cluster; ctx.setLineDash([1.1, 2.2]); ctx.beginPath(); ctx.arc(x, y, r * .6, 0, Math.PI * 2); ctx.stroke(); ctx.setLineDash([]); break;
      default:
        ctx.strokeStyle = C.other; ctx.lineWidth = 1; ctx.beginPath(); ctx.moveTo(x, y - r * .7); ctx.lineTo(x + r * .7, y); ctx.lineTo(x, y + r * .7); ctx.lineTo(x - r * .7, y); ctx.closePath(); ctx.stroke();
    }
  }

  /** The Moon's phase, with the lit side facing the Sun. */
  moon(ctx, c, r, k, moon, sun) {
    ctx.fillStyle = C.moonDark; ctx.beginPath(); ctx.arc(c[0], c[1], r, 0, Math.PI * 2); ctx.fill();
    let tangent = sub(sun, mul(moon, dot(moon, sun)));
    if (len(tangent) < 1e-9) return;
    tangent = unit(tangent);
    const t = this.cam.project(add(moon, mul(tangent, .01)));
    const angle = t ? Math.atan2(t[1] - c[1], t[0] - c[0]) : 0, rx = r * Math.abs(2 * k - 1);
    ctx.save();
    ctx.translate(c[0], c[1]); ctx.rotate(angle);
    ctx.fillStyle = C.moonLit; ctx.beginPath();
    ctx.arc(0, 0, r, -Math.PI / 2, Math.PI / 2, false); // the lit half, towards the Sun (+x)
    if (k >= .5) ctx.ellipse(0, 0, rx, r, 0, Math.PI / 2, Math.PI * 1.5, false); // gibbous: back round the far side
    else ctx.ellipse(0, 0, rx, r, 0, Math.PI / 2, -Math.PI / 2, true);           // crescent: back along the terminator
    ctx.fill();
    ctx.restore();
  }

  // --- front layer: weather veil, labels and read-outs ----------------------------------------------------------

  renderFront(wx, seconds) {
    const ctx = this.front, w = this.w, h = this.h, dpr = this.dpr, cam = this.cam;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);
    if (!this.site) return;
    if (wx) drawPrecipitation(ctx, wx, seconds, this.fogColor || [60, 64, 72], w, h);
    const ms = this.chartMs;

    // Compass points on the horizon.
    ["N", "NE", "E", "SE", "S", "SW", "W", "NW"].forEach((n, i) => {
      const p = cam.project(sceneAltAz(0, i * 45));
      if (!p || p[0] < -30 || p[0] > w + 30 || p[1] < -30 || p[1] > h + 30) return;
      const main = i % 2 === 0;
      ctx.font = `${main ? "600 17px" : "12.5px"} ${FONT}`; ctx.fillStyle = C.cardinal; ctx.textAlign = "center"; ctx.textBaseline = "top";
      ctx.fillText(n, p[0], p[1] + 4);
    });

    const placed = [], text = (s, size, color, bold) => {
      const font = `${bold ? "600 " : ""}${size}px ${FONT}`;
      ctx.font = font;
      return { s, w: ctx.measureText(s).width, h: size * 1.33, color, font };
    };
    const put = (t, x, y) => { ctx.font = t.font; ctx.fillStyle = t.color; ctx.textAlign = "left"; ctx.textBaseline = "top"; ctx.fillText(t.s, x, y); };
    if (this.selScreen && this.selected) {
      const name = (this.byId.get(this.selected.id) || this.body(this.selected.id) || {}).name || this.selected.title, t = text(name, 12.5, C.sel, true);
      const r = { x: this.selScreen[0] - t.w / 2, y: this.selScreen[1] + 16, w: t.w, h: t.h };
      placed.push(r); put(t, r.x, r.y);
    }
    if (this.scopeScreen) {
      const t = text("Telescope", 11.5, C.scope, true), r = { x: Math.min(this.scopeScreen[0] + 4, w - t.w - 4), y: Math.max(this.scopeScreen[1] - t.h, 2), w: t.w, h: t.h };
      placed.push(r); put(t, r.x, r.y);
    }
    // The other telescopes: their names, and what they are on (when that fits).
    for (const s of this.otherScreens || []) {
      const name = text(s.o.name, 11.5, rgba(s.o.color), true), doing = s.o.doing ? text(s.o.doing, 11, rgba(s.o.color), false) : null;
      const bw = Math.max(name.w, doing ? doing.w : 0), bh = name.h + (doing ? doing.h : 0);
      const x = s.x + s.r * .75 + 6 + bw <= w ? s.x + s.r * .75 + 6 : s.x - s.r * .75 - 6 - bw; // right of the ring, or left if it doesn't fit
      const y = Math.min(s.y + s.r * .5, h - bh);
      const box = { x, y, w: bw, h: bh };
      if (box.x < 0 || box.y < 0) continue;
      if (placed.some(p => p.x < box.x + box.w && box.x < p.x + p.w && p.y < box.y + box.h && box.y < p.y + p.h)) continue;
      placed.push(box);
      ctx.save(); ctx.shadowColor = "rgba(0,0,0,.85)"; ctx.shadowBlur = 3;
      put(name, x, y); if (doing) put(doing, x, y + name.h); // both left-aligned in the box
      ctx.restore();
    }
    if (this.opts.labels) {
      const sorted = this.labels.sort((a, b) => b.priority - a.priority).slice(0, 250);
      for (const l of sorted) {
        const t = text(l.text, l.size, l.color, false);
        const r = { x: l.centred ? l.x - t.w / 2 : l.x + l.offset, y: l.y - t.h / 2 - 1, w: t.w, h: t.h };
        if (r.x < 0 || r.y < 0 || r.x + r.w > w || r.y + r.h > h) continue;
        if (placed.some(p => p.x < r.x + r.w && r.x < p.x + p.w && p.y < r.y + r.h && r.y < p.y + p.h)) continue;
        placed.push(r); put(t, r.x, r.y);
      }
    }

    // Hover info.
    if (this.mouse && !this.dragging) {
      const hit = this.nearest(this.mouse[0], this.mouse[1], 10);
      if (hit && hit.o.other) {
        const o = hit.o.other, p = this.otherNow(o) || { alt: 0, az: 0 };
        this.infoBox(ctx, hit.x + 14, hit.y + 10, [o.name, o.doing || o.state, `Alt ${p.alt.toFixed(1)}°  Az ${p.az.toFixed(1)}° ${compass(p.az)}`,
          ...(o.aligned ? [] : ["Not aligned: it may point somewhere else"])]);
      } else if (hit && hit.o.mover) {
        const m = hit.o.mover, p = moverAt(m, Date.now() + this.moverClock) || { alt: 0, az: 0 };
        this.infoBox(ctx, hit.x + 14, hit.y + 10, [m.name, (m.info ? m.info.what : m.about && m.about.model ? `Aircraft: ${m.about.model}` : hit.o.kind) + (m.kind === "satellite" && !m.lit ? " (not lit up now)" : ""),
          ...(m.about && m.about.route ? [m.about.route + (m.about.routeDoubtful ? " (?)" : "")] : []),
          issueLabels[m.issue] || "", `Alt ${p.alt.toFixed(1)}°  Az ${p.az.toFixed(1)}° ${compass(p.az)}`]);
      } else if (hit) {
        const p = altAz(apply(this.matrix(ms), hit.o.v)), mag = hit.o.body ? (this.body(hit.o.id) || {}).mag : hit.o.mag;
        this.infoBox(ctx, hit.x + 14, hit.y + 10, [displayName(hit.o), kindLabel(hit.o.kind) + (mag != null && mag < 30 ? `, mag ${mag.toFixed(1)}` : ""),
          `Alt ${p.alt.toFixed(1)}°  Az ${p.az.toFixed(1)}° ${compass(p.az)}`]);
      }
    }

    // Read-outs: time and field (top left), cursor (bottom left), telescope (bottom right).
    const d = new Date(ms), now = Math.abs(this.timeOffset) < 1e-6;
    const when = d.toLocaleDateString(undefined, { weekday: "short", day: "numeric", month: "short" }) + "  " + d.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit", hour12: false }) +
      (now ? "  (now)" : `  (${this.timeOffset > 0 ? "+" : ""}${this.timeOffset} h)`);
    const lst = norm360(gmstDeg(ms) + this.site.longitudeDeg) / 15, lstText = `${String(Math.floor(lst)).padStart(2, "0")}:${String(Math.floor(lst % 1 * 60)).padStart(2, "0")}`;
    let top = `${when}   Sidereal ${lstText}     Field ${Math.round(this.fov)}°`;
    if (this.opts.weather && this.weather) top += "\n" + (wx ? wx.line : "No weather forecast for this time");
    this.hud(ctx, top, 6, 6, false, false);
    if (this.mouse) {
      const dir = fromScene(cam.unproject(this.mouse[0], this.mouse[1])), p = altAz(dir), e = raDec(applyT(this.matrix(ms), dir));
      this.hud(ctx, `Alt ${p.alt.toFixed(1)}°  Az ${p.az.toFixed(1)}°   RA ${fmtH(e.ra)}  Dec ${fmtD(e.dec)}`, 6, h - 6, false, true);
    }
    let scope;
    if (this.telescope) {
      scope = `Telescope  Alt ${this.telescope.alt.toFixed(1)}°  Az ${this.telescope.az.toFixed(1)}° ${compass(this.telescope.az)}` + (this.telescope.slewing ? "  - slewing" : "");
      if (this.selected) {
        const t = this.objectAltAz(this.selected.id, Date.now(), this.selected.ra, this.selected.dec);
        const name = (this.byId.get(this.selected.id) || this.body(this.selected.id) || {}).name || this.selected.title;
        if (t) { const sep = separation(this.telescope, t); scope += "\n" + (sep < .5 ? `On target: ${name}` : `${name} is ${sep.toFixed(1)}° away`); }
      }
    } else scope = "Not connected - the telescope is shown in its home position";
    this.hud(ctx, scope, w - 6, h - 6, true, true);
  }

  hud(ctx, text, x, y, right, bottom) {
    const lines = text.split("\n");
    ctx.font = `12px ${FONT}`;
    const bw = Math.max(...lines.map(l => ctx.measureText(l).width)) + 14, lh = 16, bh = lines.length * lh + 8;
    const bx = right ? x - bw : x, by = bottom ? y - bh : y;
    ctx.fillStyle = C.hudBg; this.roundRect(ctx, bx, by, bw, bh, 4); ctx.fill();
    ctx.fillStyle = C.hud; ctx.textAlign = "left"; ctx.textBaseline = "top";
    lines.forEach((l, i) => ctx.fillText(l, bx + 7, by + 5 + i * lh));
  }

  infoBox(ctx, x, y, lines) {
    const sizes = lines.map((_, i) => i === 0 ? "600 12.5px" : "11.5px");
    const widths = lines.map((l, i) => { ctx.font = `${sizes[i]} ${FONT}`; return ctx.measureText(l).width; });
    const bw = Math.max(...widths) + 16, bh = lines.length * 16 + 10;
    x = Math.min(x, this.w - bw - 4); y = Math.min(y, this.h - bh - 4);
    ctx.fillStyle = C.hudBg; ctx.strokeStyle = C.infoBorder; ctx.lineWidth = 1; this.roundRect(ctx, x, y, bw, bh, 5); ctx.fill(); ctx.stroke();
    ctx.fillStyle = C.hud; ctx.textAlign = "left"; ctx.textBaseline = "top";
    lines.forEach((l, i) => { ctx.font = `${sizes[i]} ${FONT}`; ctx.fillText(l, x + 8, y + 5 + i * 16); });
  }

  roundRect(ctx, x, y, w, h, r) {
    ctx.beginPath(); ctx.moveTo(x + r, y); ctx.arcTo(x + w, y, x + w, y + h, r); ctx.arcTo(x + w, y + h, x, y + h, r); ctx.arcTo(x, y + h, x, y, r); ctx.arcTo(x, y, x + w, y, r); ctx.closePath();
  }

  nearest(x, y, tolerance) {
    let best = null, bestScore = Infinity;
    for (const hit of this.hits) {
      const d = Math.hypot(hit.x - x, hit.y - y) - hit.r;
      if (d > tolerance) continue;
      const score = Math.max(d, 0) + hit.mag * .4; // prefer brighter objects when close
      if (score < bestScore) { bestScore = score; best = hit; }
    }
    return best;
  }

  // --- mouse ------------------------------------------------------------------------------------------------------

  wire() {
    const el = this.backCanvas, pos = e => { const r = el.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
    let start = null;
    el.addEventListener("pointerdown", e => {
      if (e.button !== 0) return;
      start = { p: pos(e), az: this.viewAz, alt: this.viewAlt };
      this.dragging = false;
      el.setPointerCapture(e.pointerId);
    });
    el.addEventListener("pointermove", e => {
      this.mouse = pos(e); this.frontDirty = true;
      if (!start) return;
      const dx = this.mouse[0] - start.p[0], dy = this.mouse[1] - start.p[1];
      if (!this.dragging && Math.hypot(dx, dy) > 4) {
        this.dragging = true;
        if (this.opts.follow) { this.opts.follow = false; this.onFollowChanged && this.onFollowChanged(false); }
      }
      if (!this.dragging) return;
      const degPerPx = R2D / this.cam.focal; // the sky follows the mouse
      this.viewAz = norm360(start.az - dx * degPerPx / Math.max(cosD(start.alt), .3));
      this.viewAlt = clamp(start.alt + dy * degPerPx, -10, 89.5);
      this.invalidate();
    });
    el.addEventListener("pointerup", e => {
      if (!start) return;
      const p = pos(e);
      if (!this.dragging) { const hit = this.nearest(p[0], p[1], 12); if (hit) this.onSelect && this.onSelect(hit.o.id); }
      start = null; this.dragging = false; this.frontDirty = true;
    });
    el.addEventListener("pointerleave", () => { this.mouse = null; this.frontDirty = true; });
    el.addEventListener("dblclick", e => {
      const p = pos(e), a = altAz(fromScene(this.cam.unproject(p[0], p[1])));
      if (this.opts.follow) { this.opts.follow = false; this.onFollowChanged && this.onFollowChanged(false); }
      this.lookAt(a.alt, a.az);
    });
    el.addEventListener("contextmenu", e => {
      e.preventDefault();
      if (!this.site) return;
      const p = pos(e), dir = fromScene(this.cam.unproject(p[0], p[1])), sky = altAz(dir);
      // The point among the stars at the time shown, so a slew there finds the same stars now.
      const eq = raDec(applyT(this.matrix(this.chartMs), dir));
      const hit = this.nearest(p[0], p[1], 12);
      if (hit && hit.o.other) {
        const o = hit.o.other, at = this.otherNow(o) || sky;
        this.onContext && this.onContext({ other: o, alt: at.alt, az: at.az, altNow: at.alt, azNow: at.az, ra: o.raHours, dec: o.decDeg, clientX: e.clientX, clientY: e.clientY });
        return;
      }
      if (hit && hit.o.mover) {
        const m = hit.o.mover, at = moverAt(m, Date.now() + this.moverClock) || sky;
        this.onContext && this.onContext({ mover: m, alt: at.alt, az: at.az, altNow: at.alt, azNow: at.az, ra: eq.ra, dec: eq.dec, clientX: e.clientX, clientY: e.clientY });
        return;
      }
      const v = hit ? hit.o.v : eqVector(eq.ra, eq.dec), now = altAz(apply(this.matrix(Date.now()), v));
      this.onContext && this.onContext({
        object: hit ? { id: hit.o.id, name: displayName(hit.o), shortName: hit.o.name || hit.o.id, type: kindLabel(hit.o.kind) } : null,
        alt: sky.alt, az: sky.az, ra: eq.ra, dec: eq.dec, altNow: now.alt, azNow: now.az, clientX: e.clientX, clientY: e.clientY,
      });
    });
    el.addEventListener("wheel", e => {
      e.preventDefault();
      const zoomIn = e.deltaY < 0;
      if (e.ctrlKey) this.distance = clamp(this.distance * (zoomIn ? 1 / 1.15 : 1.15), 1.5, 15);
      else {
        const fov = clamp(this.fov * (zoomIn ? 1 / 1.2 : 1.2), 1, 120);
        if (zoomIn && !this.opts.follow) { // zoom towards the cursor
          const p = pos(e), target = altAz(fromScene(this.cam.unproject(p[0], p[1]))), t = 1 - fov / this.fov;
          this.viewAz = norm360(this.viewAz + norm180(target.az - this.viewAz) * t);
          this.viewAlt = clamp(this.viewAlt + (target.alt - this.viewAlt) * t, -10, 89.5);
        }
        this.fov = fov;
      }
      this.invalidate();
    }, { passive: false });
  }
}

const displayName = o => !o.name || o.name === o.id ? o.id : `${o.name} (${o.id})`;
function fmtH(h) { h = norm360(h * 15) / 15; const t = Math.round(h * 3600), a = Math.floor(t / 3600), b = Math.floor(t % 3600 / 60), c = t % 60; return `${String(a).padStart(2, "0")}h ${String(b).padStart(2, "0")}m ${String(c).padStart(2, "0")}s`; }
function fmtD(d) { const s = d < 0 ? "-" : "+", t = Math.round(Math.abs(d) * 3600), a = Math.floor(t / 3600), b = Math.floor(t % 3600 / 60), c = t % 60; return `${s}${String(a).padStart(2, "0")}° ${String(b).padStart(2, "0")}′ ${String(c).padStart(2, "0")}″`; }

window.SkyView = SkyView;
})();
