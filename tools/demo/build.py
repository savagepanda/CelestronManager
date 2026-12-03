"""Builds the demo on the project site (docs/demo) from the browser page the server serves.

Copies src/OpenGoTo.Server/Pages into docs/demo, with tools/demo/demo.js standing in for the server
and a few changes for a static site (no phone page, help and map tiles from elsewhere). The answers
it plays back are in docs/demo/data, recorded with tools/demo/record.py. Run this after changing the
page or the recording:

    python tools/demo/build.py
"""

import json
import os
import shutil
from datetime import datetime
from zoneinfo import ZoneInfo

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
PAGES = os.path.join(ROOT, "src", "OpenGoTo.Server", "Pages")
OUT = os.path.join(ROOT, "docs", "demo")


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def write(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)


def replace(text, old, new, where):
    """Replaces text that must be there exactly once, so a change to the page doesn't go unnoticed."""
    count = text.count(old)
    if count != 1:
        raise SystemExit(f"{where}: expected {old!r} once, found it {count} times. Update tools/demo/build.py.")
    return text.replace(old, new)


def main():
    meta = json.loads(read(os.path.join(OUT, "data", "meta.json")))
    when = datetime.fromtimestamp(meta["recordedMs"] / 1000, ZoneInfo(meta["timeZone"]))
    when_text = f"{when.day} {when:%B %Y}, {when:%H:%M}"

    html = read(os.path.join(PAGES, "desk.html"))
    html = replace(html, '  if (matchMedia("(max-width: 700px)").matches && !location.search.includes("desk")) location.replace("phone" + location.hash);\n', "",
                   "desk.html")
    html = replace(html, "  // Phones get the phone page, which is made for a small touch screen.\n", "", "desk.html")
    html = replace(html, "<title>OpenGoTo</title>", "<title>OpenGoTo demo</title>\n"
                   '<meta name="description" content="Try OpenGoTo in the browser: its sky view, Tonight list and a simulated telescope.">', "desk.html")
    html = replace(html, '<link rel="stylesheet" href="assets/desk.css">',
                   f'<script>window.DEMO = {json.dumps(meta)};</script>\n<script src="demo.js"></script>\n'
                   '<link rel="stylesheet" href="assets/desk.css">\n<link rel="stylesheet" href="demo.css">', "desk.html")
    html = replace(html, 'href="/help/wifi"', 'href="../help/wifi.html"', "desk.html")
    html = replace(html, 'href="/ca.cer"', 'href="../help/"', "desk.html")
    html = replace(html, "</body>",
                   '<div id="demoBanner">\n'
                   f'  <span><b>Demo</b>: the sky over {meta["place"]} on {when_text} (local time), recorded from a real server,'
                   ' with a simulated telescope: press <b>Connect</b>.'
                   '<span class="phone"> This is the page for a computer; on a phone, OpenGoTo has its own.</span></span>\n'
                   '  <a href="../#download">Get OpenGoTo</a>\n'
                   '  <button class="x" title="Hide" onclick="this.parentNode.hidden = true">✕</button>\n'
                   "</div>\n</body>", "desk.html")
    write(os.path.join(OUT, "index.html"), html)

    js = read(os.path.join(PAGES, "desk.js"))
    js = replace(js, "window.open(`/help/${night}", "window.open(`../help/${night}", "desk.js")
    js = replace(js, "tileUrl: (z, x, y) => `api/desk/tiles/${z}/${x}/${y}?k=${encodeURIComponent(KEY)}`",
                 "tileUrl: (z, x, y) => `https://tile.openstreetmap.org/${z}/${x}/${y}.png`", "desk.js")
    write(os.path.join(OUT, "assets", "desk.js"), js)
    for name in ("sky.js", "map.js", "desk.css"):
        shutil.copyfile(os.path.join(PAGES, name), os.path.join(OUT, "assets", name))
    for name in ("demo.js", "demo.css"):
        shutil.copyfile(os.path.join(ROOT, "tools", "demo", name), os.path.join(OUT, name))
    print("Built", OUT)


if __name__ == "__main__":
    main()
