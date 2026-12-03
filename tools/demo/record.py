"""Records what the OpenGoTo server answers, for the static demo on the project site (docs/demo).

Starts the server from source with an empty data folder (so none of your own settings or location
are used), sets the demo location, connects the built-in Evolution simulator, and saves the
answers the browser page asks for into docs/demo/data/. The demo page (tools/demo/demo.js) plays
them back, with its clock set to the moment they were recorded.

    python tools/demo/record.py [--no-info]

Needs the .NET 10 SDK and internet (satellite orbits, the weather and, unless --no-info, the
Info cards from Wikipedia and others). Then run tools/demo/build.py to copy the pages.

Record when it is dark at the demo location (it is near Mitzpe Ramon, Israel, about 16:00-03:00 UTC
in winter and 18:00-01:00 UTC in summer): the demo shows the sky at the moment of recording.
"""

import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
from datetime import datetime, timedelta, timezone

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "docs", "demo", "data")
PORT = 18744

# The Ramon Crater dark sky park, Israel: dark skies, and dark in the evening European time.
SITE = {"latitude": 30.5975, "longitude": 34.7633, "elevation": "870", "name": "Demo telescope"}

DEFAULT_FILTERS = None  # filled from the server


def call(path, body=None, key=None, timeout=60):
    data = None if body is None else json.dumps(body).encode()
    req = urllib.request.Request(f"http://localhost:{PORT}{path}", data=data, method="GET" if body is None else "POST")
    req.add_header("Content-Type", "application/json")
    if key:
        req.add_header("X-Key", key)
    with urllib.request.urlopen(req, timeout=timeout) as r:
        text = r.read().decode("utf-8")
        return json.loads(text) if text else None


def save(name, value):
    os.makedirs(os.path.dirname(os.path.join(OUT, name)), exist_ok=True)
    with open(os.path.join(OUT, name), "w", encoding="utf-8", newline="\n") as f:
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


def main():
    with_info = "--no-info" not in sys.argv
    data = tempfile.mkdtemp(prefix="opengoto-demo-")
    # An empty telescope folder, so the server doesn't copy in this computer's own desktop settings.
    os.makedirs(os.path.join(data, "rigs", "main"))
    with open(os.path.join(data, "server.json"), "w") as f:
        json.dump({"HttpsPort": PORT - 1, "HttpPort": PORT, "HttpOnAllInterfaces": False, "AdminKey": "demo-recorder"}, f)

    print("Building and starting the server…")
    server = subprocess.Popen(
        ["dotnet", "run", "--project", os.path.join(ROOT, "src", "OpenGoTo.Server"), "-c", "Release", "--", "--data", data],
        cwd=ROOT, stdout=subprocess.DEVNULL, stderr=subprocess.STDOUT)
    try:
        rigs = wait_for("the server", lambda: call("/admin/api/rigs", key="demo-recorder"), 300)
        key = rigs["rigs"][0]["links"]["local"].split("#k=")[1]
        record(key, with_info)
    finally:
        server.terminate()
        try:
            server.wait(10)
        except subprocess.TimeoutExpired:
            server.kill()
        shutil.rmtree(data, ignore_errors=True)


def record(key, with_info):
    api = lambda path, body=None, **kw: call("/r/main/api/" + path, body, key, **kw)
    if os.path.isdir(OUT):
        shutil.rmtree(OUT)
    os.makedirs(OUT)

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
    state = api("desk/state")
    save("state.json", state)
    save("catalog.json", api("desk/sky/catalog"))
    save("skyweather.json", api("desk/sky/weather"))
    save("weather.json", api("weather"))
    save("satellites.json", api("desk/satellites"))
    save("movers.json", api("desk/sky/movers?aircraft=false"))
    save("alignment.json", api("alignment"))
    save("search.json", api("search?q="))

    # The planets and Moon move: where they are every 10 minutes, half a day either side (and a margin).
    bodies = []
    t = recorded - timedelta(hours=13)
    while t <= recorded + timedelta(hours=13):
        r = api("desk/sky/bodies?utc=" + t.strftime("%Y-%m-%dT%H:%M:%SZ"))
        bodies.append({"ms": int(t.timestamp() * 1000), "bodies": r["bodies"]})
        t += timedelta(minutes=10)
    save("bodies.json", bodies)

    # Tonight: the list as it first shows, and everything (all kinds, to magnitude 15, on or below the
    # horizon), which the demo filters itself.
    default = api("tonight")
    save("tonight.json", default)
    everything = api("tonight", {"filters": {**default["filters"], "solarSystem": True, "stars": True, "galaxies": True,
                                             "clusters": True, "nebulae": True, "messierOnly": False, "minAltitude": -90,
                                             "magnitudeLimit": 15, "autoLimit": False}})
    save("tonight-all.json", everything)
    api("tonight", {"filters": default["filters"]})

    # The selected object's card, for the objects the demo lists anyway.
    ids = []
    for rows in (everything["rows"], api("alignment")["stars"], api("search?q=")):
        for r in rows:
            if r["id"] not in ids:
                ids.append(r["id"])
    for row in api("desk/sky/catalog")["objects"]:
        if row[6] and row[0] not in ids:  # Messier
            ids.append(row[0])
    print(f"Recording {len(ids)} object cards…")
    cards = {}
    for i in ids:
        api("select", {"id": i})
        s = api("desk/state")["selected"]
        if s:
            cards[i] = {"title": s["title"], "details": s["details"]}
    api("desk/command", {"name": "clearSelection"})
    save("cards.json", cards)

    if with_info:
        info_ids = [i for i in ids if not i.startswith(("NGC", "IC"))][:160]
        print(f"Looking up {len(info_ids)} Info cards on the web…")
        for i in info_ids:
            try:
                save(f"info/{safe(i)}.json", api("desk/object-info?id=" + urllib.parse.quote(i), timeout=90))
            except (urllib.error.URLError, TimeoutError) as e:
                print("  no info for", i, e)
            time.sleep(0.3)

    # Connected to the simulator, for the telescope panel's texts.
    api("desk/set", {"connection": "SimulatorAux"})
    api("desk/command", {"name": "connect"})
    connected = wait_for("the simulator", lambda: (s := api("desk/state"))["telescope"]["connected"] and s, 60)
    time.sleep(2)
    save("state-connected.json", api("desk/state"))
    api("desk/command", {"name": "disconnect"})
    save("log.json", api("log"))

    save("meta.json", {"recordedMs": int(recorded.timestamp() * 1000), "recordedUtc": recorded.isoformat(timespec="seconds"),
                       "site": {"latitude": SITE["latitude"], "longitude": SITE["longitude"], "place": "Mitzpe Ramon, Israel"}})
    print("Saved to", OUT)


def safe(object_id):
    return "".join(c if c.isalnum() else "_" for c in object_id)


if __name__ == "__main__":
    import urllib.parse  # noqa: E402
    main()
