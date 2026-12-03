"use strict";
// The Sky view's map: where you are, a cone where the telescope points, and a line towards the
// selected object. Drag to pan, wheel or +/- to zoom. Drag the blue dot (or double-click) to move the
// location marker, then Set location. OpenStreetMap tiles come through the server, which keeps them.
// The phone uses it to pick landmarks: with onTap, a tap marks a place (no Set location button), and
// with fill the map takes the width of its box. state.landmarks are drawn as diamonds, and
// state.heading as a dashed line from the site (which way the phone faces).

class MiniMap {
  static sizes = { VerySmall: [180, 135], Small: [240, 180], Large: [560, 420] };
  static next = { Small: "Large", Large: "VerySmall", VerySmall: "Small" };
  static TILE = 256;

  constructor(el, canvas, { tileUrl, onSize, onPick, onTap = null, fill = false, fromText = "from the saved location" }) {
    Object.assign(this, { el, canvas, tileUrl, onSize, onPick, onTap, fill, fromText });
    this.ctx = canvas.getContext("2d");
    this.zoom = 15;
    this.pan = null;          // global pixel centre when panned away from the site, else null
    this.pending = null;      // { lat, lon } while the marker has been moved
    this.tiles = new Map();   // "z/x/y" -> { img, ok, failedAt }
    this.state = null;
    this.size = "Small";
    this.buttons = [];
    this.wire();
    this.resizer = new ResizeObserver(() => this.layout());
    this.resizer.observe(el.parentElement);
  }

  // --- projection ----------------------------------------------------------------------------------

  static worldSize(z) { return MiniMap.TILE * 2 ** z; }
  static toPixel(lat, lon, z) {
    const size = MiniMap.worldSize(z), l = Math.max(-85.05112878, Math.min(85.05112878, lat)) * Math.PI / 180;
    return [(lon + 180) / 360 * size, (1 - Math.log(Math.tan(l) + 1 / Math.cos(l)) / Math.PI) / 2 * size];
  }
  static fromPixel(x, y, z) {
    const size = MiniMap.worldSize(z);
    let lon = x / size * 360 - 180;
    lon = ((lon + 180) % 360 + 360) % 360 - 180;
    return [Math.atan(Math.sinh(Math.PI * (1 - 2 * y / size))) * 180 / Math.PI, lon];
  }
  static distanceM(lat1, lon1, lat2, lon2) {
    const r = 6371008.8, d = Math.PI / 180, a = Math.sin((lat2 - lat1) * d / 2) ** 2 +
      Math.cos(lat1 * d) * Math.cos(lat2 * d) * Math.sin((lon2 - lon1) * d / 2) ** 2;
    return 2 * r * Math.asin(Math.min(1, Math.sqrt(a)));
  }
  static formatDistance(m) { return m >= 1000 ? (m / 1000).toFixed(1) + " km" : Math.round(m) + " m"; }

  centre() { return this.pan || (this.state ? MiniMap.toPixel(this.state.lat, this.state.lon, this.zoom) : [0, 0]); }
  toScreen(lat, lon) {
    const [cx, cy] = this.centre(), [x, y] = MiniMap.toPixel(lat, lon, this.zoom), world = MiniMap.worldSize(this.zoom);
    let dx = x - cx;
    if (dx > world / 2) dx -= world; else if (dx < -world / 2) dx += world;
    return [this.w / 2 + dx, this.h / 2 + y - cy];
  }
  fromScreen(px, py) { const [cx, cy] = this.centre(); return MiniMap.fromPixel(cx + px - this.w / 2, cy + py - this.h / 2, this.zoom); }

  // --- state and layout ------------------------------------------------------------------------------

  setState(s) {
    const moved = !this.state || this.state.lat !== s.lat || this.state.lon !== s.lon;
    this.state = s;
    if (moved) { this.pan = null; this.pending = null; }
    if (s.size && s.size !== this.size) { this.size = s.size; this.layout(); }
    this.draw();
  }
  refresh() { for (const [k, t] of this.tiles) if (!t.ok) this.tiles.delete(k); this.draw(); }
  clearPending() { this.pending = null; this.draw(); }

  layout() {
    if (!this.el.isConnected) { this.resizer.disconnect(); return; } // taken off the page (a closed dialog)
    let [w, h] = MiniMap.sizes[this.size] || MiniMap.sizes.Small;
    if (this.fill) {
      const host = this.el.parentElement, cs = getComputedStyle(host);
      w = Math.max(200, Math.floor(host.clientWidth - parseFloat(cs.paddingLeft) - parseFloat(cs.paddingRight)));
      h = Math.round(Math.min(w * 0.8, 380));
    } else if (this.size === "Large") {
      const host = this.el.parentElement;
      w = Math.max(240, Math.min(w, host.clientWidth - 16));
      h = Math.max(180, Math.min(h, host.clientHeight - 110));
    }
    this.el.style.width = w + "px";
    this.el.style.height = h + "px";
    const dpr = devicePixelRatio || 1;
    this.w = w; this.h = h;
    this.canvas.width = Math.round(w * dpr);
    this.canvas.height = Math.round(h * dpr);
    this.ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    this.draw();
  }

  // --- drawing -----------------------------------------------------------------------------------------

  draw() {
    if (!this.w || !this.state || this.el.hidden) return;
    if (this.frame) return;
    this.frame = requestAnimationFrame(() => { this.frame = 0; this.paint(); });
  }

  tile(z, x, y) {
    const key = `${z}/${x}/${y}`;
    let t = this.tiles.get(key);
    if (t && !t.ok && t.failedAt && Date.now() - t.failedAt > 120000) { this.tiles.delete(key); t = null; }
    if (!t) {
      t = { img: new Image(), ok: false, failedAt: 0 };
      t.img.onload = () => { t.ok = true; this.draw(); };
      t.img.onerror = () => { t.failedAt = Date.now(); };
      t.img.src = this.tileUrl(z, x, y);
      this.tiles.set(key, t);
      if (this.tiles.size > 600) for (const k of [...this.tiles.keys()].slice(0, 200)) this.tiles.delete(k);
    }
    return t.ok ? t.img : null;
  }

  paint() {
    const c = this.ctx, w = this.w, h = this.h, s = this.state, z = this.zoom, T = MiniMap.TILE, n = 2 ** z;
    c.fillStyle = "#1c232b";
    c.fillRect(0, 0, w, h);
    const [cx, cy] = this.centre();
    const x0 = Math.floor((cx - w / 2) / T), x1 = Math.floor((cx + w / 2) / T), y0 = Math.floor((cy - h / 2) / T), y1 = Math.floor((cy + h / 2) / T);
    let drawn = 0;
    for (let ty = Math.max(0, y0); ty <= Math.min(n - 1, y1); ty++) {
      for (let tx = x0; tx <= x1; tx++) {
        const img = this.tile(z, ((tx % n) + n) % n, ty);
        if (!img) continue;
        c.drawImage(img, Math.round(w / 2 + tx * T - cx), Math.round(h / 2 + ty * T - cy), T, T);
        drawn++;
      }
    }
    // Dim the map so the sky stays the brightest thing on screen.
    c.fillStyle = "rgba(10,14,20,0.35)";
    c.fillRect(0, 0, w, h);
    if (!drawn) {
      c.fillStyle = "#8796aa"; c.font = "12px Segoe UI, sans-serif"; c.textAlign = "center";
      c.fillText("No map here yet", w / 2, h / 2 - 30);
    }

    const [sx, sy] = this.toScreen(s.lat, s.lon);
    const reach = Math.min(w, h) * 0.42;
    if (s.selected && s.selected.alt > 0) {
      const a = s.selected.az * Math.PI / 180;
      c.strokeStyle = "#50e68c"; c.lineWidth = 2; c.setLineDash([5, 4]);
      c.beginPath(); c.moveTo(sx, sy); c.lineTo(sx + Math.sin(a) * reach * 1.4, sy - Math.cos(a) * reach * 1.4); c.stroke();
      c.setLineDash([]);
    }
    if (s.scope) this.cone(sx, sy, s.scope, reach);
    if (s.heading != null) {
      const a = s.heading * Math.PI / 180;
      c.strokeStyle = "#7fb0ff"; c.lineWidth = 2; c.setLineDash([7, 5]);
      c.beginPath(); c.moveTo(sx, sy); c.lineTo(sx + Math.sin(a) * (w + h), sy - Math.cos(a) * (w + h)); c.stroke();
      c.setLineDash([]);
    }
    for (const m of s.landmarks || []) {
      const [mx, my] = this.toScreen(m.lat, m.lon);
      if (mx < -60 || mx > w + 60 || my < -20 || my > h + 20) continue;
      c.fillStyle = m.selected ? "#50e68c" : "#ffd257"; c.strokeStyle = "#1c232b"; c.lineWidth = 1.5;
      c.beginPath(); c.moveTo(mx, my - 7); c.lineTo(mx + 6, my); c.lineTo(mx, my + 7); c.lineTo(mx - 6, my); c.closePath(); c.fill(); c.stroke();
      c.font = "bold 11px Segoe UI, sans-serif"; c.textAlign = "left";
      c.lineWidth = 3; c.strokeStyle = "rgba(12,16,22,.85)"; c.strokeText(m.name, mx + 9, my + 4);
      c.fillStyle = "#fff"; c.fillText(m.name, mx + 9, my + 4);
    }

    // The site.
    c.fillStyle = "#3d82f6"; c.strokeStyle = "#fff"; c.lineWidth = 2;
    c.beginPath(); c.arc(sx, sy, 6, 0, Math.PI * 2); c.fill(); c.stroke();
    if (this.pending) {
      const [px, py] = this.toScreen(this.pending.lat, this.pending.lon);
      c.strokeStyle = "#ffd257"; c.lineWidth = 2.5;
      c.beginPath(); c.arc(px, py, 8, 0, Math.PI * 2); c.stroke();
      c.beginPath(); c.moveTo(px - 13, py); c.lineTo(px + 13, py); c.moveTo(px, py - 13); c.lineTo(px, py + 13); c.stroke();
    }

    this.north();
    this.scaleBar(s.lat);
    c.font = "10px Segoe UI, sans-serif"; c.textAlign = "right"; c.fillStyle = "rgba(220,226,235,.8)";
    c.fillText(w < 220 ? "© OpenStreetMap" : "© OpenStreetMap contributors", w - 5, h - 5);
    this.controls();
  }

  cone(x, y, scope, reach) {
    const c = this.ctx, len = reach * (0.3 + 0.7 * Math.max(Math.cos(scope.alt * Math.PI / 180), 0)), half = 22 * Math.PI / 180, a = scope.az * Math.PI / 180;
    const col = scope.slewing ? "255,205,100" : "255,159,67";
    const g = c.createRadialGradient(x, y, 0, x, y, len);
    g.addColorStop(0, `rgba(${col},.85)`); g.addColorStop(.6, `rgba(${col},.47)`); g.addColorStop(1, `rgba(${col},0)`);
    c.fillStyle = g;
    c.beginPath(); c.moveTo(x, y); c.arc(x, y, len, a - half - Math.PI / 2, a + half - Math.PI / 2); c.closePath(); c.fill();
    c.strokeStyle = `rgb(${col})`; c.lineWidth = 2;
    c.beginPath(); c.moveTo(x + Math.sin(a) * 8, y - Math.cos(a) * 8); c.lineTo(x + Math.sin(a) * len, y - Math.cos(a) * len); c.stroke();
    c.font = "bold 10.5px Segoe UI, sans-serif"; c.textAlign = "center"; c.fillStyle = `rgb(${col})`;
    const tx = Math.max(24, Math.min(this.w - 24, x + Math.sin(a) * (len + 10))), ty = Math.max(12, Math.min(this.h - 18, y - Math.cos(a) * (len + 10)));
    c.fillText(`${Math.round(scope.alt)}° up`, tx, ty + 4);
  }

  north() {
    const c = this.ctx;
    c.fillStyle = "rgba(12,16,22,.8)"; c.strokeStyle = "rgba(120,135,155,.6)"; c.lineWidth = 1;
    this.round(6, 6, 22, 30, 4); c.fill(); c.stroke();
    c.fillStyle = "#dbe3ee";
    c.beginPath(); c.moveTo(17, 10); c.lineTo(22, 20); c.lineTo(17, 17.5); c.lineTo(12, 20); c.closePath(); c.fill();
    c.font = "bold 10px Segoe UI, sans-serif"; c.textAlign = "center"; c.fillText("N", 17, 31);
  }

  scaleBar(lat) {
    const mpp = 40075016.686 * Math.cos(lat * Math.PI / 180) / MiniMap.worldSize(this.zoom);
    const target = 70 * mpp, pow = 10 ** Math.floor(Math.log10(target));
    const nice = [1, 2, 5, 10].map(k => k * pow).filter(v => v <= target).pop() || pow;
    const px = nice / mpp, c = this.ctx, y = this.h - 8;
    c.strokeStyle = "#dbe3ee"; c.lineWidth = 2;
    c.beginPath(); c.moveTo(8, y - 4); c.lineTo(8, y); c.lineTo(8 + px, y); c.lineTo(8 + px, y - 4); c.stroke();
    c.font = "10px Segoe UI, sans-serif"; c.textAlign = "left"; c.fillStyle = "#dbe3ee";
    c.fillText(nice >= 1000 ? nice / 1000 + " km" : nice + " m", 10, y - 6);
  }

  controls() {
    const c = this.ctx, w = this.w;
    this.buttons = [];
    const button = (x, y, bw, label, action, primary) => {
      c.fillStyle = primary ? "#3d82f6" : "rgba(12,16,22,.85)"; c.strokeStyle = primary ? "#3d82f6" : "rgba(120,135,155,.6)"; c.lineWidth = 1;
      this.round(x, y, bw, 22, 4); c.fill(); c.stroke();
      c.fillStyle = "#fff"; c.font = (primary ? "bold " : "") + "11.5px Segoe UI, sans-serif"; c.textAlign = "center";
      c.fillText(label, x + bw / 2, y + 15);
      this.buttons.push({ x, y, w: bw, h: 22, action });
    };
    button(w - 28, 6, 22, "+", () => this.setZoom(this.zoom + 1));
    button(w - 28, 32, 22, "−", () => this.setZoom(this.zoom - 1));
    if (!this.fill) button(w - 28, 58, 22, "⛶", () => { this.size = MiniMap.next[this.size]; this.layout(); this.onSize(this.size); });
    if (this.pan) button(w - 28, this.fill ? 58 : 84, 22, "⌖", () => { this.pan = null; this.draw(); });
    if (this.pending) {
      const p = this.pending, d = MiniMap.distanceM(this.state.lat, this.state.lon, p.lat, p.lon);
      const t1 = `${p.lat.toFixed(6)}, ${p.lon.toFixed(6)}`, t2 = `${MiniMap.formatDistance(d)} ${this.fromText}`;
      c.font = "11px Segoe UI, sans-serif";
      const bw = Math.max(c.measureText(t1).width, c.measureText(t2).width) + 14, bx = Math.max(32, (w - bw) / 2);
      c.fillStyle = "rgba(12,16,22,.9)"; this.round(bx, 6, bw, 34, 4); c.fill();
      c.fillStyle = "#dbe3ee"; c.textAlign = "left"; c.fillText(t1, bx + 7, 19); c.fillStyle = "#8796aa"; c.fillText(t2, bx + 7, 33);
      if (this.onTap) return;
      const y = this.h - 50;
      button(w / 2 - 92, y, 100, "Set location", () => this.onPick(p.lat, p.lon), true);
      button(w / 2 + 14, y, 70, "Cancel", () => this.clearPending());
    }
  }

  round(x, y, w, h, r) {
    const c = this.ctx;
    c.beginPath(); c.moveTo(x + r, y); c.arcTo(x + w, y, x + w, y + h, r); c.arcTo(x + w, y + h, x, y + h, r);
    c.arcTo(x, y + h, x, y, r); c.arcTo(x, y, x + w, y, r); c.closePath();
  }

  /** Marks a place (as a tap would), without telling onTap. */
  mark(lat, lon) { this.pending = { lat, lon }; this.draw(); }

  setZoom(z) {
    z = Math.max(2, Math.min(19, z));
    if (z === this.zoom) return;
    if (this.pan) { const k = 2 ** (z - this.zoom); this.pan = [this.pan[0] * k, this.pan[1] * k]; }
    this.zoom = z;
    this.draw();
  }

  // --- mouse --------------------------------------------------------------------------------------------

  wire() {
    const cv = this.canvas;
    const pos = e => { const r = cv.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
    let drag = null;
    cv.addEventListener("pointerdown", e => {
      if (e.button !== 0) return;
      const [x, y] = pos(e);
      const b = this.buttons.find(b => x >= b.x && x <= b.x + b.w && y >= b.y && y <= b.y + b.h);
      if (b) { b.action(); e.preventDefault(); return; }
      const at = this.pending ? this.toScreen(this.pending.lat, this.pending.lon) : this.toScreen(this.state.lat, this.state.lon);
      const onDot = !this.onTap && Math.hypot(x - at[0], y - at[1]) < 12;
      drag = { onDot, x, y, centre: this.centre(), moved: false };
      cv.setPointerCapture(e.pointerId);
      this.el.classList.add("dragging");
    });
    cv.addEventListener("pointermove", e => {
      if (!drag) return;
      const [x, y] = pos(e);
      if (Math.hypot(x - drag.x, y - drag.y) > 3) drag.moved = true;
      if (!drag.moved) return;
      if (drag.onDot) {
        const [lat, lon] = this.fromScreen(x, y);
        this.pending = { lat, lon };
      } else {
        this.pan = [drag.centre[0] - (x - drag.x), drag.centre[1] - (y - drag.y)];
      }
      this.draw();
    });
    const end = () => { drag = null; this.el.classList.remove("dragging"); };
    cv.addEventListener("pointerup", e => {
      if (drag && !drag.moved && this.onTap) {
        const [x, y] = pos(e), [lat, lon] = this.fromScreen(x, y);
        this.pending = { lat, lon };
        this.onTap(lat, lon);
        this.draw();
      }
      end();
    });
    cv.addEventListener("pointercancel", end);
    cv.addEventListener("dblclick", e => {
      const [x, y] = pos(e);
      if (this.buttons.some(b => x >= b.x && x <= b.x + b.w && y >= b.y && y <= b.y + b.h)) return;
      const [lat, lon] = this.fromScreen(x, y);
      this.pending = { lat, lon };
      this.draw();
    });
    cv.addEventListener("wheel", e => { e.preventDefault(); this.setZoom(this.zoom + (e.deltaY < 0 ? 1 : -1)); }, { passive: false });
    cv.addEventListener("contextmenu", e => e.preventDefault());
  }
}
