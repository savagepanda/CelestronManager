"use strict";
// Placeholder for the browser sky view (the planetarium arrives in the next change). Same interface.
class SkyView {
  constructor(o) { Object.assign(this, o); this.resize(); }
  async load() { this.onLoaded && this.onLoaded(); this.draw(); }
  setState() {} setOptions() {} setTimeOffset() {} setHorizon() {} setWeather() {}
  lookAtObject() {} lookAt() {} resetCamera() {}
  resize() {
    const r = this.area.getBoundingClientRect(), dpr = devicePixelRatio || 1;
    this.back.width = r.width * dpr; this.back.height = r.height * dpr;
    this.draw();
  }
  draw() {
    const c = this.back.getContext("2d");
    c.fillStyle = "#04060d"; c.fillRect(0, 0, this.back.width, this.back.height);
    c.fillStyle = "#5d6b80"; c.font = `${14 * (devicePixelRatio || 1)}px Segoe UI, sans-serif`; c.textAlign = "center";
    c.fillText("The sky view is coming in the next update.", this.back.width / 2, this.back.height / 2);
  }
}
