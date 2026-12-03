"""Records what the OpenGoTo server answers, for the static demo on the project site (docs/demo).

Starts the server with an empty data folder (so none of your own settings or location are used),
sets the demo location, connects the built-in Evolution simulator, and saves the answers the browser
page asks for into docs/demo/data/. The demo page (tools/demo/demo.js) plays them back, with its
clock set to the moment they were recorded. Then run tools/demo/build.py to copy the pages.

    python3 tools/demo/record.py [--server <opengoto-server>] [--no-info] [--keep]

--server runs a published server instead of building it with `dotnet run`. --no-info skips the
Info cards (looked up on Wikipedia and others). --keep keeps the server's data folder and log.
--shrink only makes the Info cards' pictures smaller (it needs Pillow, which the recording uses if
it is installed).

The server words times in its own time zone, so run this where the time zone can be set to the demo
site's (Linux or macOS: it sets TZ for the server). On Windows, publish the server for Linux and
run this in WSL:

    dotnet publish src/OpenGoTo.Server -c Release -r linux-x64 --self-contained -o artifacts/demo-server
    wsl python3 tools/demo/record.py --server artifacts/demo-server/opengoto-server

Record when it is dark at the demo site, Mitzpe Ramon in Israel (roughly 16:00-02:00 UTC in winter,
18:00-01:00 UTC in summer): the demo shows the sky at the moment of recording.
"""

import json
import os
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timedelta, timezone

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "docs", "demo", "data")
PORT = 18744

# The Ramon Crater, Israel: a dark sky park, and dark in the evening European time.
SITE = {"latitude": 30.5975, "longitude": 34.7633, "elevation": "870", "name": "Demo telescope",
        "place": "Mitzpe Ramon, Israel", "timeZone": "Asia/Jerusalem"}


def call(path, body=None, key=None, timeout=60):
    data = None if body is None else json.dumps(body).encode()
    # 127.0.0.1, not localhost: the server listens on IPv4 only, and trying ::1 first costs seconds on Windows.
    req = urllib.request.Request(f"http://127.0.0.1:{PORT}{path}", data=data, method="GET" if body is None else "POST")
    req.add_header("Content-Type", "application/json")
    if key:
        req.add_header("X-Key", key)
    with urllib.request.urlopen(req, timeout=timeout) as r:
        text = r.read().decode("utf-8")
        return json.loads(text) if text else None


def save(name, value):
    path = os.path.join(OUT, name)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(value, f, ensure_ascii=False, separators=(",", ":"))


def wait_for(what, test, seconds):
    end = time.time() + seconds
    while time.time() < end:
        try:
            value = test()
            if value:
                return value
        except (urllib.error.URLError, ConnectionError, TimeoutError):
            pass
        time.sleep(1)
    raise SystemExit(f"Gave up waiting for {what}.")


def arg(name):
    return sys.argv[sys.argv.index(name) + 1] if name in sys.argv else None


def main():
    data = tempfile.mkdtemp(prefix="opengoto-demo-")
    # An empty telescope folder, so the server doesn't copy in this computer's own desktop settings.
    os.makedirs(os.path.join(data, "rigs", "main"))
    with open(os.path.join(data, "server.json"), "w") as f:
        json.dump({"HttpsPort": PORT - 1, "HttpPort": PORT, "HttpOnAllInterfaces": False, "AdminKey": "demo-recorder"}, f)

    binary = arg("--server")
    command = [os.path.abspath(binary)] if binary else \
        ["dotnet", "run", "--project", os.path.join(ROOT, "src", "OpenGoTo.Server"), "-c", "Release", "--"]
    if os.name == "nt":
        print("Warning: on Windows the server can't be given the demo site's time zone, so the times it words are this computer's.")
    print("Starting the server…" if binary else "Building and starting the server…")
    log = open(os.path.join(data, "server.log"), "w")
    server = subprocess.Popen(command + ["--data", data], cwd=ROOT, stdout=log, stderr=subprocess.STDOUT,
                              env={**os.environ, "TZ": SITE["timeZone"]}, start_new_session=os.name != "nt")
    try:
        rigs = wait_for("the server", lambda: call("/admin/api/rigs", key="demo-recorder"), 300)
        key = rigs["rigs"][0]["links"]["local"].split("#k=")[1]
        record(key)
    finally:
        stop(server)
        log.close()
        if "--keep" in sys.argv:
            print("Server data and log:", data)
        else:
            shutil.rmtree(data, ignore_errors=True)


def stop(server):
    """Stops the server, and with `dotnet run` the server it started too."""
    if os.name == "nt":
        subprocess.run(["taskkill", "/T", "/F", "/PID", str(server.pid)], capture_output=True)
    else:
        os.killpg(server.pid, signal.SIGTERM)
    try:
        server.wait(15)
    except subprocess.TimeoutExpired:
        server.kill()


def record(key):
    api = lambda path, body=None, **kw: call("/r/main/api/" + path, body, key, **kw)
    # A fresh recording, keeping the Info cards with --no-info.
    os.makedirs(OUT, exist_ok=True)
    for name in os.listdir(OUT):
        path = os.path.join(OUT, name)
        if os.path.isfile(path):
            os.remove(path)
        elif name != "info" or "--no-info" not in sys.argv:
            shutil.rmtree(path)

    api("desk/location", {"latitude": SITE["latitude"], "longitude": SITE["longitude"]})
    api("desk/set", {"elevation": SITE["elevation"], "name": SITE["name"], "satellitesEnabled": True,
                     "weatherEnabled": True, "mapTilesEnabled": False, "aircraftEnabled": False})
    api("desk/command", {"name": "saveSettings"})

    print("Waiting for the weather and satellite orbits…")
    wait_for("the weather", lambda: api("weather")["hours"], 60)
    wait_for("satellite passes", lambda: api("desk/satellites")["passes"], 180)
    api("desk/command", {"name": "refreshTonight"})
    time.sleep(2)

    recorded = datetime.now(timezone.utc)
    print("Recording at", recorded.isoformat(timespec="seconds"))
    save("state.json", api("desk/state"))
    catalog = api("desk/sky/catalog")
    save("catalog.json", catalog)
    save("skyweather.json", api("desk/sky/weather"))
    save("weather.json", api("weather"))
    save("satellites.json", api("desk/satellites"))
    save("alignment.json", api("alignment"))
    search = api("search?q=")
    save("search.json", search)

    # The planets and Moon move: where they are every 15 minutes, half a day either side (and a margin).
    bodies = []
    t = recorded - timedelta(hours=13)
    while t <= recorded + timedelta(hours=13, minutes=15):
        r = api("desk/sky/bodies?utc=" + t.strftime("%Y-%m-%dT%H:%M:%SZ"))
        bodies.append({"ms": int(t.timestamp() * 1000), "bodies": r["bodies"]})
        t += timedelta(minutes=15)
    save("bodies.json", bodies)

    # Tonight: the list as it first shows, and for the demo's own filtering, each kind of object on
    # its own (the server lists 400 at most), with the limit for the sky and to magnitude 15.
    default = api("tonight")
    save("tonight.json", default)
    groups = ("solarSystem", "stars", "galaxies", "clusters", "nebulae")
    lists = [default]
    for auto in (True, False):
        for group in groups:
            r = api("tonight", {"filters": {**default["filters"], **{g: g == group for g in groups}, "messierOnly": False,
                                            "minAltitude": -5, "magnitudeLimit": 15, "autoLimit": auto}})
            save(f"tonight-{'auto' if auto else 'mag'}-{group}.json", r)
            lists.append(r)
    messier = api("tonight", {"filters": {**default["filters"], **{g: True for g in groups}, "messierOnly": True,
                                          "minAltitude": -5, "magnitudeLimit": 15, "autoLimit": False}})
    save("tonight-messier.json", messier)
    lists.append(messier)
    api("tonight", {"filters": default["filters"]})

    # The selected object's card, for the objects the demo lists anyway and every Messier object.
    ids = []
    for rows in [l["rows"] for l in lists] + [api("alignment")["stars"], search]:
        for r in rows:
            if r["id"] not in ids:
                ids.append(r["id"])
    for row in catalog["objects"]:
        if row[6] and row[0] not in ids:
            ids.append(row[0])
    print(f"Recording {len(ids)} object cards…")
    cards = {}
    for i in ids:
        api("select", {"id": i})
        s = api("desk/state")["selected"]
        if s and s["id"] == i:
            cards[i] = {"title": s["title"], "details": s["details"]}
    api("desk/command", {"name": "clearSelection"})
    save("cards.json", cards)

    if "--no-info" not in sys.argv:
        info_ids = [i for i in ids if i in ("Moon", "Sun") or any(r[0] == i and (r[6] or r[7]) for r in catalog["objects"])
                    or i in [b["id"] for b in bodies[0]["bodies"]]]
        print(f"Looking up {len(info_ids)} Info cards on the web…")
        for i in info_ids:
            try:
                save(f"info/{safe(i)}.json", api("desk/object-info?id=" + urllib.parse.quote(i), timeout=90))
            except (urllib.error.URLError, TimeoutError) as e:
                print("  no info for", i, e)
            time.sleep(0.3)
        shrink_pictures()

    # Connected to the simulator, for the telescope panel's texts.
    api("desk/set", {"connection": "SimulatorAux"})
    api("desk/command", {"name": "connect"})
    wait_for("the simulator", lambda: api("desk/state")["telescope"]["connected"], 60)
    time.sleep(2)
    save("state-connected.json", api("desk/state"))
    api("desk/command", {"name": "disconnect"})
    save("log.json", api("log"))

    save("meta.json", {"recordedMs": int(recorded.timestamp() * 1000), "recordedUtc": recorded.isoformat(timespec="seconds"),
                       "place": SITE["place"], "timeZone": SITE["timeZone"], "windowsTime": os.name == "nt"})
    print("Saved to", OUT)


def shrink_pictures(width=360):
    """Makes the Info cards' pictures card-sized JPEGs (the server sends them large), with Pillow if it is installed."""
    try:
        from PIL import Image
    except ImportError:
        print("Pillow isn't installed, so the Info pictures stay full size: run `python tools/demo/record.py --shrink` where it is.")
        return
    import base64
    import io
    folder = os.path.join(OUT, "info")
    for name in sorted(os.listdir(folder)) if os.path.isdir(folder) else []:
        path = os.path.join(folder, name)
        with open(path, encoding="utf-8") as f:
            info = json.load(f)
        image = info.get("image")
        if not image or not image["dataUri"].startswith("data:image/"):
            continue
        picture = Image.open(io.BytesIO(base64.b64decode(image["dataUri"].split(",", 1)[1]))).convert("RGB")
        if picture.width > width:
            picture = picture.resize((width, round(picture.height * width / picture.width)), Image.LANCZOS)
        out = io.BytesIO()
        picture.save(out, "JPEG", quality=72, optimize=True)
        smaller = "data:image/jpeg;base64," + base64.b64encode(out.getvalue()).decode()
        if len(smaller) < len(image["dataUri"]):
            image["dataUri"] = smaller
            save(os.path.join("info", name), info)


def safe(object_id):
    return "".join(c if c.isalnum() else "_" for c in object_id)


if __name__ == "__main__":
    if "--shrink" in sys.argv:
        shrink_pictures()
    else:
        main()
