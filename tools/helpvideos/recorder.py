"""Films a help clip of OpenGoTo's browser UI: a drawn cursor that glides and clicks, a caption bar, H.264 out.

Playwright drives Edge headless and every frame is a screenshot stamped with its own film time, never a live
screencast, which drops frames whenever the browser is busy. Two ways of advancing film time:

  * stepped (glide, drag, step): one frame per 1/30 s of film however long the screenshot took. The cursor moves a
    step per frame, so its motion is smooth whatever the machine is doing.
  * live (live, hold): the page runs on its own clock (the browser reading a statement, a page loading) and
    each screenshot is stamped with the wall time it was taken at. Encoding repeats the latest shot for every frame
    slot until the next one, so a slow screenshot is a held frame, not a jump in time.

The cursor, click ripple and caption are drawn in the page itself, as an overlay that lets every pointer event through,
so they are in the screenshot and look like the site's own type.
"""
import math, pathlib, subprocess, time
import imageio_ffmpeg

FF = imageio_ffmpeg.get_ffmpeg_exe()
FPS = 30
# The page is laid out at 1120x630 CSS pixels and captured at twice that, then scaled to 1280x720: a little larger
# than life, so the controls are still legible when the clip plays inside a help card. A phone clip passes its own
# sizes (a 390x780 phone, out at 540x1080).
VIEW_W, VIEW_H, DPR = 1120, 630, 2
OUT_W, OUT_H = 1280, 720
PHONE_VIEW, PHONE_OUT = (390, 780), (540, 1080)

OVERLAY_JS = r"""
(() => {
  if (window.__help) return;
  const css = `
    #__help-root { position: fixed; inset: 0; pointer-events: none; z-index: 2147483647; }
    #__help-cursor { position: absolute; left: 0; top: 0; width: 26px; height: 26px; transform-origin: 0 0;
      filter: drop-shadow(0 2px 3px rgba(0,0,0,.35)); }
    #__help-ripple { position: absolute; width: 44px; height: 44px; margin: -22px 0 0 -22px; border-radius: 50%;
      border: 3px solid rgba(213, 43, 30, .9); background: rgba(213, 43, 30, .15); opacity: 0; }
    #__help-caption { position: absolute; left: 50%; bottom: 26px; transform: translateX(-50%); width: max-content; max-width: 82%;
      padding: 10px 20px; border-radius: 12px; background: rgba(15, 23, 42, .95); color: #fff;
      font: 600 19px/1.35 system-ui, "Segoe UI", Roboto, sans-serif; text-align: center; opacity: 0;
      box-shadow: 0 6px 24px rgba(0,0,0,.25); }
    #__help-root.night #__help-caption { background: rgba(20, 0, 0, .9); color: #ff5a4a; box-shadow: none; }
    #__help-root.night #__help-cursor path { fill: #ff5a4a; stroke: #300; }
    #__help-root.small #__help-caption { bottom: 76px; max-width: 88%; padding: 8px 14px; font-size: 15px; }
    #__help-caption small { display: block; margin-top: 4px; font: 500 14px/1.3 ui-monospace, Consolas, monospace;
      color: #93c5fd; }`;
  const cursor = `<svg id="__help-cursor" viewBox="0 0 26 26" xmlns="http://www.w3.org/2000/svg">
      <path d="M3 2 L3 21 L8.2 16.3 L11.6 24 L15 22.5 L11.7 15 L18.6 15 Z" fill="#fff" stroke="#111" stroke-width="1.6"
            stroke-linejoin="round"/></svg>`;
  const build = () => {
    let root = document.getElementById('__help-root');
    if (root) return root;
    if (!document.getElementById('__help-style')) {
      const s = document.createElement('style'); s.id = '__help-style'; s.textContent = css; document.head.appendChild(s);
    }
    root = document.createElement('div'); root.id = '__help-root';
    root.innerHTML = cursor + '<div id="__help-ripple"></div><div id="__help-caption"></div>';
    // On <html>, not <body>: night mode filters the body, which would dim the caption with it.
    document.documentElement.appendChild(root);
    return root;
  };
  window.__help = {
    // One call per frame with everything the overlay should show at that film time. Rebuilds the overlay if a
    // re-render took it out of the page.
    set(s) {
      const root = build();
      root.classList.toggle('night', !!s.night);
      root.classList.toggle('small', !!s.small);
      const c = document.getElementById('__help-cursor');
      c.style.display = s.cursor ? 'block' : 'none';
      if (s.cursor) c.style.transform = `translate(${s.cursor[0] - 3}px, ${s.cursor[1] - 2}px) scale(${s.press ? 0.88 : 1})`;
      const r = document.getElementById('__help-ripple');
      if (s.ripple) {
        r.style.left = s.ripple[0] + 'px'; r.style.top = s.ripple[1] + 'px';
        r.style.opacity = String(1 - s.ripple[2]); r.style.transform = `scale(${0.4 + s.ripple[2] * 0.9})`;
      } else r.style.opacity = '0';
      const cap = document.getElementById('__help-caption');
      if (s.caption) {
        const url = s.url ? `<small>${s.host || location.host}${location.pathname}${location.search}</small>` : '';
        const html = s.caption + url;
        if (cap.__html !== html) { cap.innerHTML = html; cap.__html = html; }
      }
      cap.style.opacity = String(s.captionOpacity);
    }
  };
})()
"""

WAIT_PAINT = '() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))'


def ease(k):
    return 0.5 - math.cos(math.pi * min(1.0, max(0.0, k))) / 2


class Clip:
    def __init__(self, page, name, out=(OUT_W, OUT_H), host='localhost:8744'):
        """`out` is the video's size in pixels; `host` is what an address in a caption shows."""
        self.page, self.name, self.host = page, name, host
        self.out = out
        self.night = False               # red caption and cursor, for clips filmed in night mode
        self.small = page.viewport_size['width'] < 600   # a phone: a smaller caption
        self.t = 0.0                     # film time of the next frame
        self.shots = []                  # (film time, jpeg)
        self.cursor = None               # (x, y) in CSS pixels, or None while hidden
        self.pressed = False
        self.ripple = None               # (x, y, film time of the click)
        self.caption = None              # (text, show the address, film time it was set)
        self.caption_prev = None         # the one fading out: (text, url, film time it was replaced)
        page.evaluate(OVERLAY_JS)

    # ── the overlay at a given film time ──────────────────────────────────────────────────────────────
    def _state(self, t):
        s = {'cursor': list(self.cursor) if self.cursor else None, 'press': self.pressed, 'ripple': None,
             'caption': None, 'url': False, 'captionOpacity': 0, 'host': self.host,
             'night': self.night, 'small': self.small}
        if self.ripple and t - self.ripple[2] < 0.45:
            s['ripple'] = [self.ripple[0], self.ripple[1], (t - self.ripple[2]) / 0.45]
        fade = 0.25
        if self.caption_prev and t - self.caption_prev[2] < fade:
            s['caption'], s['url'] = self.caption_prev[0], self.caption_prev[1]
            s['captionOpacity'] = 1 - (t - self.caption_prev[2]) / fade
        elif self.caption and self.caption[0]:
            text, url, since = self.caption
            s['caption'], s['url'] = text, url
            s['captionOpacity'] = min(1.0, max(0.0, (t - since - (fade if self.caption_prev else 0)) / fade))
        return s

    def _shoot(self, t):
        self.page.evaluate('s => window.__help.set(s)', self._state(t))
        self.page.evaluate(WAIT_PAINT)
        self.shots.append((t, self.page.screenshot(type='jpeg', quality=92)))

    # ── advancing film time ───────────────────────────────────────────────────────────────────────────
    def step(self, seconds, each=None):
        """`seconds` of film a frame at a time, calling each(k) with k from 0 to 1 before every frame."""
        n = max(1, round(seconds * FPS))
        for i in range(n):
            if each: each((i + 1) / n)
            self._shoot(self.t)
            self.t += 1 / FPS

    def live(self, seconds):
        """`seconds` of film as the page plays them out on its own: screenshots as fast as they come, each stamped
        with the moment it was taken."""
        t0, start = self.t, time.perf_counter()
        while (elapsed := time.perf_counter() - start) < seconds:
            self._shoot(t0 + elapsed)
        self.t = t0 + seconds

    hold = live

    # ── the cursor ────────────────────────────────────────────────────────────────────────────────────
    def show_cursor(self, at):
        self.cursor = tuple(at)
        self.page.mouse.move(*at)

    def glide(self, to, seconds=0.9):
        """Moves the cursor to `to` along a gentle arc, eased in and out. The real mouse follows, so hovers fire."""
        x0, y0 = self.cursor
        x1, y1 = to
        bow = min(60, math.hypot(x1 - x0, y1 - y0) * 0.12)

        def each(k):
            e = ease(k)
            # A slight bow sideways off the straight line, as a hand moves.
            nx, ny = -(y1 - y0), x1 - x0
            ln = math.hypot(nx, ny) or 1
            off = math.sin(math.pi * e) * bow
            self.cursor = (x0 + (x1 - x0) * e + nx / ln * off, y0 + (y1 - y0) * e + ny / ln * off)
            self.page.mouse.move(*self.cursor)
        self.step(seconds, each)

    def click(self, settle=0.35):
        self.pressed = True
        self.ripple = (*self.cursor, self.t)
        self.page.mouse.down()
        self.step(0.12)
        self.page.mouse.up()
        self.pressed = False
        self.step(settle)

    def drag(self, to, seconds=2.0):
        """Presses, carries the cursor to `to` eased in and out, and lets go."""
        x0, y0 = self.cursor
        self.pressed = True
        self.ripple = (x0, y0, self.t)
        self.page.mouse.down()
        self.step(0.15)

        def each(k):
            e = ease(k)
            self.cursor = (x0 + (to[0] - x0) * e, y0 + (to[1] - y0) * e)
            self.page.mouse.move(*self.cursor)
        self.step(seconds, each)
        self.page.mouse.up()
        self.pressed = False

    # ── captions ──────────────────────────────────────────────────────────────────────────────────────
    def say(self, text, url=False):
        """Shows `text` in the caption bar from now on (None clears it); with url, the page's address under it."""
        if self.caption and self.caption[0]:
            self.caption_prev = (self.caption[0], self.caption[1], self.t)
        self.caption = (text, url, self.t)

    # ── output ────────────────────────────────────────────────────────────────────────────────────────
    def encode(self, out_dir, crf=26, poster_at=None):
        """The clip as <out_dir>/<name>.mp4 (H.264, no sound, fast start) and a .webp poster frame."""
        out_dir = pathlib.Path(out_dir); out_dir.mkdir(parents=True, exist_ok=True)
        mp4, webp = out_dir / f'{self.name}.mp4', out_dir / f'{self.name}.webp'
        slots = round(self.t * FPS)
        proc = subprocess.Popen(
            [FF, '-y', '-loglevel', 'error', '-f', 'image2pipe', '-framerate', str(FPS), '-c:v', 'mjpeg', '-i', '-',
             '-vf', f'scale={self.out[0]}:{self.out[1]}:flags=lanczos,format=yuv420p', '-c:v', 'libx264', '-preset', 'slow',
             '-crf', str(crf), '-tune', 'stillimage', '-movflags', '+faststart', '-an', str(mp4)],
            stdin=subprocess.PIPE)
        j = 0
        for i in range(slots):
            # The latest shot taken at or before this frame's moment.
            while j + 1 < len(self.shots) and self.shots[j + 1][0] <= i / FPS + 1e-6:
                j += 1
            proc.stdin.write(self.shots[j][1])
        proc.stdin.close()
        if proc.wait() != 0:
            raise RuntimeError('ffmpeg failed encoding ' + self.name)
        at = poster_at if poster_at is not None else self.t / 2
        subprocess.run([FF, '-y', '-loglevel', 'error', '-ss', f'{at:.2f}', '-i', str(mp4), '-frames:v', '1',
                        '-c:v', 'libwebp', '-quality', '80', str(webp)], check=True)
        print(f'{self.name}: {self.t:.1f} s, {len(self.shots)} shots, '
              f'{mp4.stat().st_size / 1e6:.2f} MB, poster {webp.stat().st_size / 1e3:.0f} KB')
