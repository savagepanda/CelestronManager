# OpenGoTo

[![CI](https://github.com/savagepanda/OpenGoTo/actions/workflows/ci.yml/badge.svg)](https://github.com/savagepanda/OpenGoTo/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/savagepanda/OpenGoTo?include_prereleases)](https://github.com/savagepanda/OpenGoTo/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

Free, open-source GoTo control for pointing a telescope at objects in the night sky: a **Celestron Evolution** (and other NexStar / AUX-bus Celestron mounts), or any mount with an **ASCOM** or **Alpaca** driver (Meade, Sky-Watcher, iOptron and others). Run the server next to the telescope (a Raspberry Pi works) and use it from a browser on any computer or tablet, or from your phone at the eyepiece.

**[Project page](https://savagepanda.github.io/OpenGoTo/) · [Try it in the browser](https://savagepanda.github.io/OpenGoTo/demo/) · [Help](https://savagepanda.github.io/OpenGoTo/help/) · [Download](#download)**

The [demo](https://savagepanda.github.io/OpenGoTo/demo/) is the browser page with a simulated telescope and a recorded sky (the real thing needs the server): GoTo, aligning, search, Tonight, the satellite passes, the weather and Info work; following, aircraft, the phone remote and changing the location don't.

![The OpenGoTo sky view: a model telescope shining its beam at Saturn, the telescope panel and slew pad, and a map in the corner](docs/screenshots/sky.webp)

> [!WARNING]
> **Not yet tested on a real telescope.** Everything has been run against the built-in simulators (see [Status](#status-what-has-been-verified)). On your first night, try a GoTo at low speed with a hand near the power switch. **Never point at the Sun without a proper full-aperture solar filter.**

*OpenGoTo was called Celestron Manager until December 2026. It is an independent project, not affiliated with or endorsed by Celestron or any other telescope maker. Upgrading keeps your settings: see [Renamed from Celestron Manager](#renamed-from-celestron-manager).*

## Download

Get the files from the **[latest release](https://github.com/savagepanda/OpenGoTo/releases/latest)**. Each one is self-contained, so nothing else (no .NET) needs installing.

| For | File | Then |
|---|---|---|
| Raspberry Pi 4/5 (64-bit OS) | `opengoto-server-linux-arm64.tar.gz` | Unpack, then `sudo ./install.sh` ([details](#installing-on-linux-or-a-raspberry-pi)). |
| Linux PC | `opengoto-server-linux-x64.tar.gz` | Same as the Pi. |
| Mac (Apple silicon) | `opengoto-server-osx-arm64.tar.gz` | Unpack and run `./opengoto-server` ([details](#windows-and-macos)). |
| Windows server | `opengoto-server-win-x64.zip` | Run `opengoto-server.exe`, or install it as a service ([details](#windows-and-macos)). |

The downloads aren't code-signed yet, so Windows SmartScreen ("Windows protected your PC" → **More info** → **Run anyway**) and macOS Gatekeeper warn the first time. To build from source instead, see [Running from source](#running-from-source) and [Building it](#building-it).

<table>
  <tr>
    <td><img src="docs/screenshots/tonight.webp" alt="The Tonight list"></td>
    <td><img src="docs/screenshots/satellites.webp" alt="Satellite passes that the mount can follow"></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/weather.webp" alt="The hourly weather forecast"></td>
    <td><img src="docs/screenshots/night.webp" alt="Red night mode"></td>
  </tr>
</table>

<p align="center">
  <img src="docs/screenshots/phone-scope.webp" width="230" alt="Phone remote: Scope">
  <img src="docs/screenshots/phone-tonight.webp" width="230" alt="Phone remote: Tonight">
  <img src="docs/screenshots/phone-find.webp" width="230" alt="Phone remote: Find">
</p>

## What it does

OpenGoTo is a server for Windows, **Linux (including a Raspberry Pi)** and **macOS**. It runs without a screen, next to the telescope, and you use it from a browser on any computer, tablet or phone on the same network. One server can drive several telescopes, each with its own page and key, for example at a star party. See [The server](#the-server-linux-raspberry-pi-macos-and-the-browser).

The page is the Sky view, always visible. A header bar holds the connection (its drop-down has the telescope connection and the phone remote), search, **Tonight**, **Alignment**, a **View** menu (what the sky shows, following the telescope, reset zoom), the time slider, **Night** mode and a ☰ menu for **Weather**, **Settings** and **Log**. Those pages open in a panel on the right, beside the sky (drag its edge to resize; open the same page again or press ✕ to close). The telescope panel on the left (position, tracking, alignment, the slew pad) folds away with its chevron. Picking an object in search, Tonight or Alignment turns the sky to it, and its details, GoTo and Align appear in a card at the top right of the sky.

- **Search**: search about 13,700 objects: all Messier, NGC and IC objects, about 285 bright stars, the planets and the Moon. Search by name or designation (`M 31`, `NGC 7000`, `Vega`, `Ring Nebula`, `Saturn`).
- **Tonight**: lists what is above your altitude limit right now, with magnitude, direction, rising or setting, when each object is highest, and how long it stays up. With **What my sky shows** (on by default) it lists what your telescope should show under your sky, easiest first, each rated **Easy**, **Good** or **Challenging**: the light pollution where you are (from the World Atlas of Artificial Night Sky Brightness, built in), the Moon and twilight at each object's place in the sky, the air it is seen through, its surface brightness and your telescope's aperture. Set your own sky as a Bortle class or Sky Quality Meter reading in Settings, or measure it from the phone, by counting stars or with its camera (experimental).
- **Sky view**: a 3D planetarium. You stand in a field behind a model of the telescope, which turns to where the mount points and shines a beam into the sky. The sky shows stars, planets, the Moon, Messier/NGC objects and the constellation figures with their names, and a dashed green line leads from the telescope to the selected object. Drag to look around, use the wheel to zoom, and click an object to select it. Right-click an object to slew to it, or to align (sync) on it once it is centred in the eyepiece; right-click empty sky to slew there. A time slider shows the sky up to 12 hours ahead or back. A small map in the corner shows where you are, with a cone in the direction the telescope points and a line towards the selected object (map tiles © OpenStreetMap contributors, kept on disk for use in the field; downloads can be turned off in Settings). Drag the map to move around and use the wheel to zoom; to correct your location, drag the blue dot (or double-click) to the exact spot, use the map's size button (it steps through small, large and very small, and is remembered) to make it large for precision, and press Set location.
- **Weather**: an hourly forecast from [Open-Meteo](https://open-meteo.com) (free, no account) for your location: cloud cover by layer, precipitation, temperature and dew point, humidity, wind and visibility, with an observing rating per hour and the best dark window in the next 24 hours. The Sky view draws the forecast clouds (low, mid and high decks, drifting with the wind), rain, snow and fog for the time on its slider, and dims the stars for haze and thin cloud. The clouds show how much of the sky is covered, not where real clouds are. Turn the download off in Settings; the location is sent rounded to about 1 km.
- **Eyepieces**: enter your telescope's aperture and focal length and your eyepieces in Settings, and the card suggests which eyepiece to use and why: one whose field holds the object, at the power its kind looks best at (low for big faint nebulae, high for planets and double stars). For a satellite or aircraft it suggests a wide eyepiece to find it, then the highest power whose field still holds it while following, and how big it looks.
- **GoTo / Align**: slew to the selected object, or correct the pointing on it once it is centred (asks first).
- **Manual slew**: hold the arrow buttons or arrow keys, with speeds 1–9. **Esc stops everything.**
- **Alignment**: bright alignment stars currently well placed, the objects you aligned on (with how far the model misses each), the model's numbers (azimuth zero, altitude index, tripod tilt and its direction, azimuth motor direction, RMS error), and **Fine-tune pointing** to nudge the alignment by hand.
- **Phone remote**: run the telescope from your phone while you stand at the eyepiece. Its tabs mirror the browser UI: **Scope** (the selected object with GoTo and Align, a hold-to-move arrow pad, tracking, where the telescope points, and connect/disconnect), **Find**, **Tonight**, **Align**, **Weather**, **Settings** and **Log**. On Align, point the phone at the sky to see which star is which; it picks alignment stars and aligns the telescope when you have one centred. On Find, **Point** labels what the phone points at; **GoTo here** sends the telescope to the middle of the screen even when nothing is catalogued there (a boat, a hilltop, down to 10° below the horizon), and holding it makes the telescope follow wherever you keep pointing, smoothly on an Evolution / AUX connection and by repeated GoTos with a hand controller. Settings can set the observing location from the phone's GPS, and its **Count stars** test measures how dark your sky is: you pick which of a series of charts of a star field high up matches what you see, and the faintest stars you see give the sky's brightness and Bortle class. **Measure with camera** (experimental) averages a few seconds of the camera's video and sends it to the laptop, which recognises the stars in the picture and measures the sky's glow against their light, so no camera calibration is needed.
- **Landmarks**: align by day, with no stars, on things on the ground far away (a mast, a chimney, a spire, a peak). Tap one on the phone's map (a dashed line shows which way the phone faces, to help find it); its direction is worked out from where it and you are, so it is far more exact than the phone's compass, and its ground height is looked up from [Open-Meteo](https://open-meteo.com)'s elevation service (or typed in). Centre it in the eyepiece and align, as with a star; landmarks and stars mix in one alignment. Needs the Evolution's WiFi or the AUX port. Each observing location keeps its own landmarks.
- **Skyline**: sweep the phone's camera along the treetops and roofs around you to record what blocks your view. The Sky view draws them as a silhouette (**View → Skyline** turns it off), Tonight and the alignment stars leave out what is behind them, and GoTo asks before slewing there. Each observing location keeps its own skyline.
- **Satellites and aircraft**: the passes of the ISS and about 160 other bright satellites over the next 24 hours, from [CelesTrak](https://celestrak.org) orbits (no location is sent), with when each is lit up against a dark sky. With aircraft turned on, the aircraft around you come from [adsb.lol](https://adsb.lol) (your location is sent, rounded to about 1 km) or from your own ADS-B receiver (dump1090, readsb or tar1090). For each one the app works out how fast the telescope would have to turn, and says whether it can follow it now, which ones are too close and fast, and which are too low or behind your skyline. The Sky view draws them where they are, as satellite and plane symbols coloured by that (green can follow, red too fast), with where they go next. Picking one shows it in the card at the top right: what it is (a space station, a spent rocket stage...), when it was launched and how high it orbits, its next pass, and **Follow**. An aircraft's card gives its model, airline and flight, and where it flies from and to, looked up at [adsbdb.com](https://www.adsbdb.com) (only its address and callsign are sent; turn it off in Settings). Routes go by callsign, which airlines reuse, so one the aircraft is well off is marked as possibly out of date. **Follow** points the telescope where the target will be, waits for it if needed, then turns with it; the arrow buttons move the aim if it isn't centred. Following needs the Evolution's WiFi or the AUX port, and a star alignment.
- **Info**: press **Info** on the card of an object, a satellite or an aircraft for a card of more about it from the web: a picture, the opening of its Wikipedia article and facts. Stars get their colour and kind from SIMBAD's spectral type, their distance and motion; satellites their launch, rocket, operator and maker from Wikidata and SatNOGS; aircraft a photo of that very aircraft from [Planespotters.net](https://www.planespotters.net). Looked up only when asked, sending only the object's name or number.
- **Night mode**: the whole page turns dim red to protect your dark adaptation. The phone remote and the server page do this by themselves once the Sun is down where the telescope is, and stay in ordinary colours by day.
- **Simulators**: built-in simulated mounts (an Evolution, a hand controller and an ASCOM equatorial mount), so you can try everything indoors.

## Running from source

Requires the .NET 10 SDK.

On Windows, double-click **Launch OpenGoTo Server.bat** in the project folder. It stops [the server](#the-server-linux-raspberry-pi-macos-and-the-browser) if it is already running, builds it and runs it in its window, which shows the server page's address with the admin key, and opens the server page in the browser; close the window to stop it.

Or from a terminal, on any platform:

```powershell
dotnet run --project src/OpenGoTo.Server
```

```powershell
dotnet test
```

On first start, open **Settings**, enter your latitude and longitude (longitude is **east-positive**, so the Americas are negative), and press **Save**. The time comes from the server computer's clock and time zone.

## The server: Linux, Raspberry Pi, macOS and the browser

The server (`opengoto-server`) runs without a window. It drives the telescope and serves:

- **The browser UI** at `/r/<telescope>/`: the full interface, with the 3D Sky view, map, telescope panel, slew pad (arrow keys and Esc too), Tonight, Alignment with fine-tuning, Weather, Settings and Log. Questions (GoTo to the Sun, aligning, clearing the skyline) appear as a dialog in the browser; one nobody answers within two minutes counts as *No*.
- **The phone remote** at `/r/<telescope>/phone`, with the star chart, skyline tracing and GPS location described below. Phones that open the browser UI's address are sent there.
- **The server page** at `/` (needs the admin key), where telescopes are added and removed and each one's link and QR code are shown.

The drawing happens in the browser, so a Raspberry Pi only does the talking to the telescope; the sky is drawn by the laptop, tablet or phone looking at it.

### Building it

One self-contained file per platform; nothing else (no .NET) is needed where it runs:

```powershell
./tools/publish-server.ps1
```

This makes `artifacts/server/<platform>/` for `linux-arm64` (Raspberry Pi 4 or 5 with a 64-bit OS), `linux-x64`, `osx-arm64` and `win-x64`, each with the install scripts. Build one with `-Runtime linux-arm64`. To try it from the source instead:

```powershell
dotnet run --project src/OpenGoTo.Server
```

### Installing on Linux or a Raspberry Pi

Copy the `linux-arm64` (Pi) or `linux-x64` folder to the machine, then in that folder:

```sh
sudo ./install.sh
```

It installs a systemd service (`opengoto`) that starts at boot, runs as its own user (in the `dialout` group, for USB serial cables) and keeps its files in `/var/lib/opengoto`. At the end it prints the server page's address with the admin key. `journalctl -u opengoto -f` shows the log; `sudo ./uninstall.sh` removes the service but keeps the settings. Running `install.sh` from a newer build updates it.

Or run it in a terminal: `./opengoto-server --data ~/opengoto`. The server prints the server page's address (with the admin key) when it starts.

### Windows and macOS

- **Windows service:** in an elevated PowerShell, in the `win-x64` folder, run `.\install-service.ps1`. It installs the service, keeps its files in `%ProgramData%\OpenGoTo`, opens the port in Windows Firewall for private networks and prints the addresses. You can also simply run `opengoto-server.exe`.
- **macOS:** run `./opengoto-server` in Terminal. The file is not signed, so the first time macOS may refuse it: run `xattr -d com.apple.quarantine opengoto-server` once.

### Updating

The server looks on GitHub for a newer release when it starts and then once a day, and the server page says when one is out. Click **Update now** there: the server downloads the new version, checks it (below), swaps it in and restarts if it runs as a service. Run by hand, it asks you to start it again. Your telescopes and settings are kept, and connected telescopes disconnect while it restarts. The previous version stays next to it as `opengoto-server.old` (`opengoto-server.exe.old` on Windows): to go back, stop the server and rename it back.

- **Linux service:** installs made before version 0.1.2 belong to root, so the service can't replace itself. Run `sudo ./install.sh` from a new download once; after that, **Update now** works.
- **Anything else** it can't update (no write access to its folder, or built from source) gets the manual way on the server page: install the new download as you installed this one. Changes to `install.sh` or the service files only arrive that way too.
- To stop the server looking, set `CheckForUpdates` to `false` in `server.json`. Builds from source are versioned `0.0.0-dev`, and they neither look nor update.

**How an update is checked.** Each release has a `manifest.json` listing every download's SHA-256, and `manifest.sig`, its signature by OpenGoTo's release key (ECDSA P-256). The server installs a download only if the signature checks out against a public key built into it ([UpdateKeys.cs](src/OpenGoTo.Server/UpdateKeys.cs)), the download matches the manifest, and the version is newer than its own. The private key is a GitHub Actions secret (`UPDATE_SIGNING_KEY`) used only by the release workflow; a spare key is kept offline in case it is ever lost or leaked.

### Using it

1. Open the server page from the address the server printed (it ends in `#admin=...`). The first telescope, **main**, already exists. The first time, it takes its location, connection and skyline from the old Windows desktop app's settings if this computer has them.
2. Open the telescope's link, or scan its QR code with a phone. The page remembers the key.
3. Set the location in Settings (or from the phone's GPS), connect and go.

Notes:

- Every telescope has its own key, which is in its link and QR code. Anyone with the link can move that telescope, and only that one; the admin key is needed to add or remove telescopes. Removing one moves its folder to `deleted/` in the data folder.
- Phones and other computers use HTTPS on port 8743. The server makes its own certificate, so browsers warn about it the first time: continue to the page, or install the server's certificate from `/ca.cer`. Port 8744 serves plain HTTP to the server computer itself.
- `server.json` in the data folder holds the ports, the admin key, `CheckForUpdates` (see [Updating](#updating)) and `HttpOnAllInterfaces`: set it to `true` to serve plain HTTP to other computers too. That avoids the certificate warning, but the keys then cross the network unencrypted, and phones need HTTPS for the compass, camera and GPS anyway.
- The data folder is `--data <folder>`, or `$OPENGOTO_DATA`, or by default `%AppData%\OpenGoTo\server` on Windows and `~/.config/OpenGoTo/server` on Linux. Each telescope has its own folder under `rigs/` with its `settings.json` and `horizon.json`.
- **Serial ports on Linux** are listed by their stable names (`/dev/serial/by-id/...`, which survive replugging) and as `/dev/ttyUSB0`, `/dev/ttyACM0` and so on. The user running the server must be in the `dialout` group (the service already is).
- **ASCOM drivers** are Windows programs, so that connection is only offered on Windows. **ASCOM Alpaca** works everywhere.
- Map tiles are kept by the server, so the map works in the field once an area has been seen.

### Several telescopes (a star party)

One server can drive several telescopes: add one per mount on the server page and give each owner their link or QR code. Each telescope has its own settings, skyline, alignment, phone remote and key.

**Share activity** (in the browser UI's **View** menu, off until each owner turns it on) lets the telescopes see each other. The telescopes that share it stand beside yours in the Sky view, each with its tube and beam in its own colour, and a ring in that colour marks where each one points, with its name and what it is on: *On M 31*, *Slewing to Saturn*, *Following ISS*, or the object it is near. A dashed ring means that telescope isn't aligned, so it may point elsewhere. Click a ring to select what it is on, or right-click to GoTo the same object (or exactly where it points), follow the same satellite, or look there. Only where a telescope points and what it is on are shared, never its key; a telescope that doesn't share is neither shown to the others nor shown them.

The server must be able to reach every mount, so:

- **Evolution WiFi:** out of the box (Celestron's **Direct Connect**) every Evolution makes its own `CELESTRON-xx` WiFi network at the same address (`1.2.3.4`), and a computer can only join one of them. Bring a travel router, put the server on it, and switch each mount onto it. Celestron calls this **Access Point mode**: the mount joins your access point.
  1. With the mount's recessed WiFi switch **up**, join the phone to `CELESTRON-xx`. Open SkyPortal and connect.
  2. In SkyPortal, go to **⚙ Settings → Communication → Configure Access Point**. Enter the router's network name and password and tap **Send Configuration**. Then tap **Use Access Point** if your version shows it.
  3. Push the WiFi switch **down** and restart the mount. It now joins the router, and remembers it. Push the switch up again to get `CELESTRON-xx` back.
  4. Find the mount's address in the router's client list, reserve it, and enter it (port `2000`) in that telescope's Connection settings.

  The server has a step-by-step guide with diagrams at `/help/wifi`, also linked from the server page and the connection panel.

  The router doesn't need internet. To give it some from a phone's mobile data (for updates, satellite orbits, maps and lookups), plug the phone into the router's USB port, turn on **USB tethering** (Android) or **Personal Hotspot** (iPhone), and pick tethering as the router's internet source. Everything else stays on the router's WiFi, so the mounts need no changes, and the phone can still join the router's WiFi as a remote. If the router can't tether, it can join the phone's hotspot in repeater (WISP) mode instead. That phone then can't be a remote, because it's outside the router's network. See `/help/wifi#internet`.
- **USB / serial:** every cable goes to the server's USB ports, which only suits telescopes close together.
- Otherwise, run one server (a Pi, say) per telescope: that always works, Direct Connect included.

## Connecting

| Option | When to use it | Pointing model |
|---|---|---|
| **Evolution WiFi (built-in)** | Join the mount's `CELESTRON-xx` WiFi network (Direct Connect, host `1.2.3.4`, port `2000`), or, with the mount on your router (Access Point mode), use the address the router gave it. Close SkyPortal first: the mount accepts only one app. | This app (see below) |
| **Hand controller USB / serial** | USB cable to the NexStar+ hand controller, 9600 baud. Align with the hand controller as usual (SkyAlign etc.). | Hand controller |
| **AUX / PC port on the mount** | Serial cable to the mount's AUX/PC port, 19200 baud. | This app |
| **NexStar protocol over TCP** | A serial-to-WiFi bridge on the hand controller, such as SkyFi (port 4030). | Hand controller |
| **ASCOM driver (other brands)** | Any mount with an ASCOM driver on this PC: Meade, Sky-Watcher, iOptron, Losmandy, OnStep, Celestron's own driver and so on. Needs the free [ASCOM Platform](https://ascom-standards.org) and the mount's driver. Pick the driver; **Settings** opens the driver's own window (serial port, mount model). | The mount / driver |
| **ASCOM Alpaca (network)** | A mount or program serving ASCOM Alpaca on the network (ASCOM Remote, OnStep, mounts with Alpaca built in). **Find** looks for one; otherwise enter its address, port (usually 11111) and device number. | The mount / driver |
| **Simulator – Evolution WiFi / hand controller / ASCOM equatorial mount** | Testing without a telescope. | – |

With an ASCOM mount, the app sends GoTo, sync (Align), arrow-pad moves and tracking; the mount or its driver does the alignment, so the Alignment page's model numbers and Fine-tune pointing aren't available. A parked mount is unparked when you first move it, and coordinates are converted if the driver works in J2000. On an equatorial mount the arrow pad turns the RA and Dec axes. The Sky view still draws the alt-az telescope model.

### Aligning in WiFi / AUX mode

Over WiFi the app talks straight to the motor controllers. They only know their own shaft angles, so the app builds its own pointing model:

1. Open **Alignment** (in the header) and pick a bright star from the list.
2. Use the arrow pad to centre it in the eyepiece. Use a high speed to get close, then speed 2–3 to centre it.
3. Press **Align on selected** and confirm. One star is enough to start GoTo; this assumes a level tripod.
4. Align on a 2nd and 3rd star, ideally 90° or more apart in azimuth. With 2 stars the model also corrects for tripod tilt. With 3 or more it fits all of them by least squares, detects which way the azimuth motor turns, and reports the RMS error.

Aligning again near an existing point (within 3°) replaces that point.

**Fine-tune pointing.** If a star is still off after aligning (say you aligned on the Moon, which is too big to centre precisely), go to it and use the ▲▼◀▶ buttons under **Fine-tune pointing** on the Alignment page. Each press moves the alignment, and with it the telescope, by one step (1′, 5′, 15′ or 1°; hold to repeat), so nudge until the star is centred. Later GoTos use the correction. While tracking, the telescope follows within a few seconds; with tracking off, a slow GoTo makes the move. The buttons follow the reverse-buttons settings, like the arrow pad. Aligning on another star resets the correction, since that star is measured directly; **Reset** removes it. After a GoTo or a manual slew the app tracks the target for an alt-az mount by updating the motor rates every second.

### Using your phone as a remote

The phone remote lets you do everything from the telescope instead of walking back to the computer. The server still talks to the telescope; the phone tells it what to do.

1. Open the connection drop-down (the status button at the left of the header). Its **Phone remote** section shows a QR code; the server page shows the same one for each telescope.
2. Scan it with the phone (see step 2 below for the certificate warning) and tap **Start**.

The tabs along the bottom of the phone:

- **Scope**: the object selected in the browser UI, with **GoTo**, **Align** (asks first) and **Chart** (shows it on the Align chart). Below are the arrow pad and speed, **Tracking**, where the telescope points, and **Connect** / **Disconnect** with the connection type.
- **Find**: search the catalogue. Tap a result to select it (in the browser UI too) and go to Scope to GoTo it.
- **Tonight**: the server's Tonight list, with the same filters. Changing them on the phone changes them in the browser UI too.
- **Align**: the star chart and step-by-step alignment (below), the alignment points, a list of alignment stars, and the skyline.
- **Weather**: the forecast, the best dark window and the hourly ratings.
- **Settings**: the observing location, GoTo limits and arrow directions, plus the server's weather download and the browser UI's night mode. **Use this phone's location** reads the phone's GPS for a few seconds, keeps the most accurate fix (usually a few metres outdoors) and, once you confirm, saves it on the server with the elevation. The Scope tab offers the same button while no location is set.
- **Log**: the server's log.

The phone never makes the browser UI ask a question, since nobody may be at it. It asks on the phone instead, or leaves things that need extra care (GoTo to the Sun, or near it in daylight) to the browser UI.

### Aligning with your phone

The Align tab lets you align from the eyepiece. Your phone shows the sky where you point it, so you can tell which star is which, and the server does the syncing.

1. Open the connection drop-down (the status button at the left of the header). Its **Phone remote** section shows a QR code.
2. Scan it with the phone's camera. The phone must be on the same network as the server. The first time, the phone warns that the connection is not private, because the server makes its own certificate: tap *Advanced* (*Show details* on iPhone) and continue to the page, or install the server's certificate from `/ca.cer`. If the page does not load at all, open TCP port 8743 in the server's firewall (the Windows service installer does this for private networks).
3. Tap **Start** (an iPhone then asks for motion access) and open the **Align** tab. Hold the phone up: the chart follows it. The assistant suggests a bright star that is easy to recognise. Turn until its ring is in the middle of the screen, then look past the phone to find it.
4. Tap **I can see it**. Move the telescope with the phone's arrows until the star is centred in the eyepiece, then tap **It's centred: align**.
5. Add a 2nd and 3rd star if you like. The assistant suggests stars far apart in azimuth, and once the telescope is aligned on one star it offers **GoTo** for the next.

Notes:

- The phone's compass is often 10–20° off, more near the metal mount, and it points to magnetic north. Drag the chart sideways to line it up with the real sky, or aim the middle of the screen at the suggested star and tap *Chart off?* to correct it. The correction is remembered.
- The arrows are hold-to-move. If the phone stops talking to the server while you hold one (screen locks, WiFi drops), the server stops that axis within a second. **STOP** on the phone stops everything.
- GoTo from the phone keeps to the Settings altitude limits, and refuses the Sun and anything near it in daylight. Use the browser UI for those.
- The page needs the pairing key in the QR code, so other people on the same network cannot move the telescope. The page is served over HTTPS on port 8743.
- In Evolution Direct Connect, the phone joins the telescope's `CELESTRON-xx` WiFi too. Whether the telescope's WiFi lets the phone reach the server has not been tested; a home network or a travel router also works.
- With a hand controller connection, the assistant syncs the hand controller, which refines its own alignment.
- The certificates are kept in the server's data folder. If the server is on more than one network, pick the address the phone can reach under the QR code.
- If you install the app's certificate on the phone (to skip the warning), it can only vouch for local network addresses (`192.168.x.x`, `10.x.x.x`, `172.16–31.x.x`, Tailscale's `100.64–127.x.x`) and names ending in `.local`, `.lan` or `.home.arpa`, never for a site on the internet, even if someone copied it off your server. Versions before December 2026 made one without that limit: when you update, the phone asks you to accept the new one once, and you can remove the old *Celestron Manager local certificate* from the phone's settings.

### Tracing your skyline

Trees and roofs hide part of the sky. Trace them once per observing location and the app knows what you can really see.

1. On the phone page, tap **Skyline**. The phone shows the camera picture with a dashed line across the middle (allow the camera when asked).
2. Stand at the telescope with the phone at eyepiece height: a tree 5 m away looks very different from 2 m to one side.
3. Put the dashed line on the treetops and roofs, hold **Hold and sweep** and turn slowly all the way round. The traced line is drawn over the picture; sweep again over any part to redo it. **Undo** takes back the last sweep.
4. Tap **Save on the server**.

It is easiest in daylight or twilight, when the skyline stands out. The compass error matters here too: before or after tracing, drag the picture sideways until the Sun or Moon marker sits on the real one, or aim the middle of the screen at it and tap *Compass off?*. The trace moves with the correction. If the traced line slides off the skyline as you turn, change **Picture width** to match your phone's camera.

The skyline is kept per location (within 300 m) in the telescope's `horizon.json` in the server's data folder. Directions you did not trace count as a clear horizon. Settings shows how much is traced and has **Clear skyline**.

## Safety

- GoTo refuses targets below the **Lowest GoTo altitude** setting (default 5°) or above the **Highest GoTo altitude** setting (default 85°). The upper limit keeps a diagonal or camera from hitting the mount near overhead. It does not stop an object that is already being tracked from rising past it, and the arrow buttons are not limited.
- Following a satellite or aircraft asks first if its path comes within 20° of the Sun. The fastest the mount is asked to turn while following is set in Settings (default 3°/s).
- GoTo to the **Sun** asks you to confirm that a full-aperture solar filter is fitted. GoTo to anything within 20° of the Sun in daytime also asks first. **Never look at the Sun without a proper solar filter.**
- Disconnecting stops the motors.
- Questions use the page's own dialog, which is red at night.

## Status: what has been verified

- Astronomy code is checked against worked examples in Meeus, *Astronomical Algorithms*: sidereal time, precession, alt-az conversion, and Sun / Moon / Venus positions.
- Both protocols are exercised end-to-end against the built-in simulators. That covers connect, sync on 3 stars with a tilted, offset mount, GoTo, tracking, manual slewing, and stop.
- The server runs its telescopes headless and is tested over its API: the event stream, the key checks, and questions answered in the browser. Its Linux x64 build has been run on Ubuntu (WSL) against the simulators, with the browser UI. The Raspberry Pi (linux-arm64) and macOS builds compile but have not been run on that hardware yet.
- Satellite positions (SGP4) match the reference implementation (python-sgp4) to 0.1 m, and look angles and pass times match Skyfield to 0.005° and 1 s. Following has been run on the simulator against real satellites and a real airliner from the adsb.lol feed; turning faster than about 2°/s has not been tried on a real mount.
- **Not yet tested on a real telescope.** The AUX command codes, the 24-bit position format, and the guide-rate units (1/1024 arcsec/s) follow the INDI `celestronaux` driver. On the first night, try a GoTo at low speed with a hand near the power switch. If the arrow buttons move the wrong way, use the *Reverse* options in Settings.

## Project layout

```
src/OpenGoTo.Core     Astronomy, catalogue, mount protocols, simulators, the app's logic (no UI)
  Session/                    TelescopeSession: everything the app does, without a UI; settings; prompts
  Astronomy/                  Time, precession, alt-az transforms, Sun/Moon/planets
  Catalog/                    Object catalogue, search, Tonight planner
  DarkSky/                    Light-pollution atlas, sky brightness (Moon, twilight), what shows, the star-count test
  Weather/                    Open-Meteo client, hourly forecast, observing rating
  Horizon/                    Skyline (horizon profile) and where it is kept per location
  Satellites/                 TLE parsing, SGP4, pass prediction, the CelesTrak download
  Aircraft/                   ADS-B feeds (adsb.lol, a local receiver) and aircraft as moving targets
  Tracking/                   Whether the mount can follow a moving target, and the loop that follows it
  Phone/                      Phone remote: its API (PhoneApi), web server, certificates, phone.html
  Help/                       Serves the help (docs/help, embedded) at /help/ on the server and the phone remote
  Mount/                      IMount, NexStarMount (hand controller), AuxMount (motors), AlignmentModel, transports
  Simulation/                 AuxSimulator, NexStarSimulator (TCP on localhost)
  Data/catalog.csv            Generated catalogue (embedded resource)
  Data/constellations.txt     Generated constellation figures and names (embedded resource)
  Data/skyglow.bin            Generated light-pollution map (embedded resource; CC BY-NC 4.0)
  Data/starfield.txt          Generated star list to magnitude 6.5 for the star-count charts (embedded resource)
src/OpenGoTo.Server   The server: telescopes (rigs), the browser UI's API (DeskApi), sharing between telescopes (StarParty), map tiles
  Pages/                      server.html, desk.html/.css/.js, sky.js (sky view), map.js (embedded)
deploy/                       systemd unit and install scripts (Linux), Windows service installer
tools/publish-server.ps1      Builds the server for each platform into artifacts/server
docs/                         The project page (GitHub Pages) and its screenshots
docs/help/                    The help: one page of articles, its clips (media/) and pictures (img/)
docs/demo/                    The demo: the browser page on a recorded sky (built by tools/demo)
.github/workflows/            CI (build and test on Windows and Linux) and the release build
tests/OpenGoTo.Tests  xUnit tests
tools/build_catalog.py        Rebuilds Data/catalog.csv from the raw catalogues
tools/build_constellations.py Rebuilds Data/constellations.txt from d3-celestial
tools/build_skyglow.py        Rebuilds Data/skyglow.bin from the World Atlas of light pollution
tools/build_starfield.py      Rebuilds Data/starfield.txt from the Bright Star Catalogue
tools/helpvideos/             Films the help clips on the simulator (see its README)
tools/demo/                   Records a server's answers for the demo (record.py) and builds docs/demo (build.py, demo.js)
```

### Rebuilding the catalogue

```powershell
mkdir data/raw
```

```powershell
curl.exe -L -o data/raw/NGC.csv https://raw.githubusercontent.com/mattiaverga/OpenNGC/master/database_files/NGC.csv
```

```powershell
curl.exe -L -o data/raw/addendum.csv https://raw.githubusercontent.com/mattiaverga/OpenNGC/master/database_files/addendum.csv
```

```powershell
curl.exe -g -L -o data/raw/bsc5.tsv "https://vizier.cfa.harvard.edu/viz-bin/asu-tsv?-source=V/50&-out=HR,Name,RAJ2000,DEJ2000,Vmag&Vmag=<3.5&-out.max=2000"
```

```powershell
python -I tools/build_catalog.py
```

### Rebuilding the constellation figures

```powershell
curl.exe -L -o data/raw/constellations.lines.json https://raw.githubusercontent.com/ofrohn/d3-celestial/master/data/constellations.lines.json
```

```powershell
curl.exe -L -o data/raw/constellations.json https://raw.githubusercontent.com/ofrohn/d3-celestial/master/data/constellations.json
```

```powershell
python -I tools/build_constellations.py
```

### Rebuilding the light-pollution map and the star field

The map needs the World Atlas (a 650 MB download, 3 GB unzipped) and numpy. Download `World_Atlas_2015.zip` from the [atlas's data page](https://doi.org/10.5880/GFZ.1.4.2016.001) and unzip `World_Atlas_2015.tif` into `data/raw/atlas`, then:

```powershell
python -P tools/build_skyglow.py
```

It keeps 2-arcminute cells (about 3.7 km) everywhere and the atlas's own 30-arcsecond cells (about 1 km) where 2-arcminute cells would get the sky wrong by more than 0.2 magnitudes, which is in and around towns: 5.8 MB in all. `--measure` prints the size for other limits (`DETAIL_MAG` in the script).

```powershell
mkdir data/raw/bsc_full
```

```powershell
curl.exe -g -L -o data/raw/bsc_full/bsc5_full.tsv "https://vizier.cfa.harvard.edu/viz-bin/asu-tsv?-source=V/50/catalog&-out=HR,Name,RAJ2000,DEJ2000,Vmag&-out.max=unlimited&Vmag=<6.6"
```

```powershell
python -I tools/build_starfield.py
```

### Rebuilding the demo

The demo on the project site (`docs/demo`) is the browser page with `tools/demo/demo.js` standing in for the server: it plays back answers recorded from a real server and runs a simulated telescope itself. After changing the page (`src/OpenGoTo.Server/Pages`), copy it into the demo:

```powershell
python tools/demo/build.py
```

To record a new sky, run `tools/demo/record.py` while it is dark at the demo site (Mitzpe Ramon, Israel: about 16:00-02:00 UTC in winter). The server words times in its own time zone, so on Windows publish it for Linux and record in WSL, then build:

```powershell
dotnet publish src/OpenGoTo.Server -c Release -r linux-x64 --self-contained -o artifacts/demo-server
```

```powershell
wsl python3 tools/demo/record.py --server artifacts/demo-server/opengoto-server
```

```powershell
python tools/demo/build.py
```

It uses an empty data folder, so none of your own settings or location are recorded. Pillow (`pip install pillow`) makes the Info cards' pictures smaller; without it in WSL, run `python tools/demo/record.py --shrink` afterwards.

## Data credits

- Deep-sky objects: [OpenNGC](https://github.com/mattiaverga/OpenNGC) by Mattia Verga, CC-BY-SA-4.0.
- Stars: Yale Bright Star Catalogue, 5th revised edition (Hoffleit & Warren 1991), via VizieR (V/50).
- Constellation figures and names: [d3-celestial](https://github.com/ofrohn/d3-celestial) by Olaf Frohn, BSD-3-Clause (Copyright (c) 2015, Olaf Frohn).
- Sun, Moon and planets: Paul Schlyter, *How to compute planetary positions*, accurate to about 1–2′.
- Light pollution: the World Atlas of Artificial Night Sky Brightness (Falchi et al. 2016, [doi:10.5880/GFZ.1.4.2016.001](https://doi.org/10.5880/GFZ.1.4.2016.001), [Science Advances](https://doi.org/10.1126/sciadv.1600377)), CC BY-NC 4.0: the map in the app may not be used commercially (see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)).
- AUX protocol details: the INDI `celestronaux` driver.
- Satellite orbits: [CelesTrak](https://celestrak.org). SGP4 after Vallado, Crawford, Hujsak & Kelso, *Revisiting Spacetrack Report #3* (2006). Satellite brightness and sizes: Mike McCants' [Quicksat](https://www.mmccants.org/) magnitude list.
- Aircraft positions: [adsb.lol](https://adsb.lol), ODbL. Aircraft models and flight routes: [adsbdb.com](https://www.adsbdb.com).
- Info cards: [Wikipedia](https://en.wikipedia.org) (text CC BY-SA), [SIMBAD](https://simbad.cds.unistra.fr) (CDS, Strasbourg), [Wikidata](https://www.wikidata.org), [SatNOGS DB](https://db.satnogs.org) and [Planespotters.net](https://www.planespotters.net) (photos © their photographers).

Full licences and attributions are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Renamed from Celestron Manager

The project was called Celestron Manager until December 2026. Updating keeps everything:

- **Server on Windows, Linux or macOS:** the first time OpenGoTo starts, it moves the old `CelestronManager` settings folder (`%AppData%` / `~/.config`) and cache folder (`%LocalAppData%` / `~/.local/share`) to `OpenGoTo`. Close the old version first. If an `OpenGoTo` folder with older settings is already there, it is renamed to `OpenGoTo.old-<date>` rather than deleted.
- **Linux service:** `sudo ./install.sh` from the new download removes the old `celestron-manager` service and moves `/var/lib/celestron-manager` to `/var/lib/opengoto`.
- **Windows service:** `install-service.ps1` removes the old *Celestron Manager* service and firewall rule and moves `%ProgramData%\CelestronManager` to `%ProgramData%\OpenGoTo`.
- `$CELESTRON_MANAGER_DATA` still works; the new name is `$OPENGOTO_DATA`.
- The phone has to accept the server's certificate once more (see [Using your phone as a remote](#using-your-phone-as-a-remote)).

## Contributing

Bug reports, especially from a night with a real mount, are very welcome: see [CONTRIBUTING.md](CONTRIBUTING.md). Please report security problems privately, as described in [SECURITY.md](SECURITY.md).

OpenGoTo is free. If it's useful to you, you can [buy me a coffee](https://buymeacoffee.com/stocktreemap) ☕

## License

OpenGoTo is under the [MIT License](LICENSE). The deep-sky data in `catalog.csv` comes from OpenNGC and stays under CC BY-SA 4.0; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Celestron, NexStar, SkyPortal and StarSense are trademarks of Celestron, LLC. Other names belong to their owners.
