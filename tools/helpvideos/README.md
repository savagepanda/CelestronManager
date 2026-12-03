# Help clips

The short silent clips and the pictures in the help (`docs/help`). They're filmed by script, so when the UI changes,
re-shooting a clip is one command. Playwright drives headless Edge. Each frame is a screenshot stamped with its own
film time rather than a live screencast, so nothing stutters (`recorder.py`).

You need Python with `playwright`, `imageio-ffmpeg` (a bundled ffmpeg with H.264) and `Pillow`, plus Edge.

## Filming

Film a copy of the server running on its own data folder and ports, so your own telescope and settings stay out of
it. Make a data folder with a `server.json` such as:

```json
{ "HttpsPort": 18743, "HttpPort": 18744, "HttpOnAllInterfaces": false, "AdminKey": "any-key-for-filming" }
```

Start the server on it once and stop it again: that creates the telescope `main`. Then, in its
`rigs/main/settings.json`, set a location that's dark when you film (the clips use Griffith Observatory: latitude
`34.1184`, longitude `-118.3004`). Build the server first, since it embeds the help it serves:

```
dotnet build src/OpenGoTo.Server
src/OpenGoTo.Server/bin/Debug/net10.0/opengoto-server --data <folder>
```

Then, in this folder:

```
set DATA=<folder>
python clips.py                      # every clip and the pictures
python clips.py goto,align           # the ones named, comma-separated
```

- **Film at night where the location is.** The clips align on Vega, go to M 13, follow a satellite pass that's under
  way, and find Saturn, so these need to be up. Vega and M 13 are in the evening sky from about June to December.
  Choose other objects in `clips.py` for other seasons.
- `SITE` is the server filmed (default `http://localhost:18744`). `DATA` is its data folder, which the script reads
  the keys from (or set `KEY` and `ADMIN_KEY`).
- The telescope's state lives in the server, so each clip first puts it where it starts (connected to the simulator,
  aligned or not), off camera. Clips that add or move things put them back afterwards.
- Output goes straight to `docs/help/media/<name>.mp4` plus a `.webp` poster, and the pictures to `docs/help/img`.
- **After re-recording, raise `MEDIA_VERSION` in `docs/help/help.js`**, or browsers keep the old files.
- `python sheet.py <name> [frames]` saves `sheet-<name>.png`, a contact sheet of a clip's frames, for checking a take
  without playing it. A clip that fails leaves `failed-<name>-*.png`, a screenshot of where it stopped. Neither is
  committed.

## Writing a clip

A clip is a function in `clips.py`, marked `@clip`. It opens a page, calls `ensure()` for the telescope state it
needs, and drives a `Clip` (`recorder.py`):

| Call | What it films |
|---|---|
| `show_cursor((x, y))` | puts the drawn cursor there (start it off anything that hovers) |
| `say(text)` | caption bar from now on, crossfaded; `None` clears it |
| `glide((x, y), s)` | the cursor moves there, eased, along a slight arc; the real mouse follows, so hovers fire |
| `click()` / `drag((x, y), s)` | a press with a ripple; drag carries the cursor and lets go |
| `step(s, each)` | `s` seconds, a frame at a time, calling `each(k)` before every frame |
| `live(s)` / `hold(s)` | `s` seconds in real time, while the app loads or the telescope moves |
| `night = True` | red caption and cursor, for pages in night mode (the phone and the server page are red) |
| `encode(out, poster_at=)` | the MP4 (1280x720, or the size given to `Clip`; CRF 26) and its poster |

`clips.py` adds `start`, `glide_click` (which first scrolls the target into view), `type_text`, `replace_text`,
`press_until` (hold a hold-to-move arrow until something is true), `wheel`, `scroll_into_view`, `finish` and `still`
(a picture) on top. Coordinates are CSS pixels in a 1120x630 window, or 390x780 for the phone. Aim at locators
(`centre_of`) rather than numbers. A native `<select>`'s list doesn't show in screenshots, so a clip clicks the select
and then sets it with `select_option`.
