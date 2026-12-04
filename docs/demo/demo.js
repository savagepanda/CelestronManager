"use strict";
// The OpenGoTo demo on the project site: the real browser page (desk.html, desk.js, sky.js, map.js)
// with this script standing in for the server. It answers the page's api/ calls from what
// tools/demo/record.py recorded from a real server (data/), runs a simulated telescope itself, and
// sets the page's clock to the moment of recording, so the sky, Tonight and the satellite passes agree.
// Loaded before the page's own scripts; window.DEMO (written by tools/demo/build.py) says when and where.

(() => {
  const DEMO = window.DEMO;
  const D2R = Math.PI / 180, R2D = 180 / Math.PI;

  // --- the clock: the recorded moment, running on from when the page opened ------------------------

  const RealDate = Date, realNow = () => RealDate.now();
  const offset = DEMO.recordedMs - realNow();
  class DemoDate extends RealDate {
    constructor(...args) { if (args.length === 0) super(realNow() + offset); else super(...args); }
    static now() { return realNow() + offset; }
  }
  window.Date = DemoDate;
  const now = () => realNow() + offset;

  // Times in the demo site's time zone, as the server there would show them.
  for (const name of ["toLocaleTimeString", "toLocaleDateString", "toLocaleString"]) {
    const original = RealDate.prototype[name];
    RealDate.prototype[name] = function (locales, options) {
      return original.call(this, locales, { timeZone: DEMO.timeZone, ...(options || {}) });
    };
  }
  const siteClock = (ms, seconds) => new RealDate(ms).toLocaleTimeString("en-GB",
    { hour: "2-digit", minute: "2-digit", second: seconds ? "2-digit" : undefined, hour12: false });

  // The page's key, so it doesn't ask for one.
  localStorage.setItem("cmKey:" + location.pathname, "demo");

  // --- recorded data -----------------------------------------------------------------------------

  const realFetch = window.fetch.bind(window);
  const files = new Map();
  const load = name => {
    if (!files.has(name)) files.set(name, realFetch("data/" + name).then(r => r.ok ? r.json() : Promise.reject(new Error(name))));
    return files.get(name);
  };
  const safe = id => id.replace(/[^A-Za-z0-9]/g, "_");

  let S, template, catalog, byId, cards, bodies, constellations = new Map(), log = [];
  const ready = (async () => {
    [S, template, catalog, cards, bodies] = await Promise.all(
      ["state.json", "state-connected.json", "catalog.json", "cards.json", "bodies.json"].map(load));
    byId = new Map(catalog.objects.map(r => [r[0], { id: r[0], name: r[1], kind: r[2], ra: r[3], dec: r[4], mag: r[5], messier: r[6], starName: r[7] }]));
    for (const [id, card] of Object.entries(cards)) {
      const m = /^[^\n]* in ([A-Z][a-z]{2})\b/.exec(card.details); // "Galaxy in And, magnitude 3.4"
      if (m) constellations.set(id, m[1]);
    }
    log = (await load("log.json")).filter(l => /^Loaded/.test(l.message)).reverse(); // not the recorder's own steps
    S.settings.mapTilesEnabled = true; // straight from openstreetmap.org
    S.connection = { mountsFound: [], mountsFoundIndex: -1, mountsNote: "", findingMounts: false, ...S.connection }; // recorded before Find mounts
    S.connection.kind = "SimulatorAux";
    S.lastMessage = "";
    addLog(`Demo: the sky over ${DEMO.place} as it was on ${new RealDate(DEMO.recordedMs).toLocaleDateString("en-GB", { day: "numeric", month: "long", year: "numeric" })}, with a simulated telescope.`);
  })();

  // --- sky positions -----------------------------------------------------------------------------

  const norm360 = d => ((d % 360) + 360) % 360;
  function gmstDeg(ms) {
    const d = ms / 86400000 + 2440587.5 - 2451545.0;
    return norm360(280.46061837 + 360.98564736629 * d);
  }
  /** RA/Dec of date to altitude and azimuth (degrees) at the demo site. */
  function altAz(raHours, decDeg, ms) {
    const lat = S.site.latitudeDeg * D2R, ha = (gmstDeg(ms) + S.site.longitudeDeg - raHours * 15) * D2R, dec = decDeg * D2R;
    const alt = Math.asin(Math.sin(lat) * Math.sin(dec) + Math.cos(lat) * Math.cos(dec) * Math.cos(ha));
    const az = Math.atan2(-Math.cos(dec) * Math.sin(ha), Math.sin(dec) * Math.cos(lat) - Math.cos(dec) * Math.sin(lat) * Math.cos(ha));
    return { alt: alt * R2D, az: norm360(az * R2D) };
  }
  function raDec(altDeg, azDeg, ms) {
    const lat = S.site.latitudeDeg * D2R, alt = altDeg * D2R, az = azDeg * D2R;
    const dec = Math.asin(Math.sin(alt) * Math.sin(lat) + Math.cos(alt) * Math.cos(lat) * Math.cos(az));
    const ha = Math.atan2(-Math.sin(az) * Math.cos(alt), Math.sin(alt) * Math.cos(lat) - Math.cos(alt) * Math.sin(lat) * Math.cos(az));
    return { ra: norm360(gmstDeg(ms) + S.site.longitudeDeg - ha * R2D) / 15, dec: dec * R2D };
  }
  /** The Sun, Moon and planets at a time, between the recorded samples. */
  function bodiesAt(ms) {
    let i = 1;
    while (i < bodies.length - 1 && bodies[i].ms < ms) i++;
    const a = bodies[i - 1], b = bodies[i], t = Math.min(1, Math.max(0, (ms - a.ms) / (b.ms - a.ms)));
    return a.bodies.map((x, k) => {
      const y = b.bodies[k];
      let dra = y.ra - x.ra;
      if (dra > 12) dra -= 24; else if (dra < -12) dra += 24;
      return { ...x, ra: ((x.ra + dra * t) % 24 + 24) % 24, dec: x.dec + (y.dec - x.dec) * t };
    });
  }
  /** Where an object is now, by id: { ra, dec, name, kind, mag }. */
  function find(id) {
    const o = byId.get(id);
    if (o) return o;
    const b = bodiesAt(now()).find(x => x.id === id);
    return b && { id, name: b.name, kind: b.body === "Moon" ? "Moon" : b.body === "Sun" ? "Sun" : "Planet", ra: b.ra, dec: b.dec, mag: b.mag };
  }
  const typeText = kind => ({ DoubleStar: "Double star", PlanetaryNebula: "Planetary nebula", OpenCluster: "Open cluster", GlobularCluster: "Globular cluster",
    SupernovaRemnant: "Supernova remnant", GalaxyCluster: "Galaxy cluster" }[kind] || kind.replace(/([a-z])([A-Z])/g, "$1 $2").replace(/ [A-Z]/g, s => s.toLowerCase()));
  const compass = az => ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"][Math.round(norm360(az) / 22.5) % 16];

  // --- formatting like the server ----------------------------------------------------------------

  const pad = (n, w = 2) => String(n).padStart(w, "0");
  function hms(hours) {
    const s = Math.round(norm360(hours * 15) / 15 * 3600) % 86400;
    return `${pad(Math.floor(s / 3600))}h ${pad(Math.floor(s / 60) % 60)}m ${pad(s % 60)}s`;
  }
  function dms(deg, plus = true) {
    const s = Math.round(Math.abs(deg) * 3600);
    return `${deg < 0 ? "-" : plus ? "+" : ""}${pad(Math.floor(s / 3600))}° ${pad(Math.floor(s / 60) % 60)}' ${pad(s % 60)}"`;
  }

  // --- the simulated telescope -------------------------------------------------------------------

  const SLEW_DEG_PER_SEC = 4;
  const RATES = [0, 2, 4, 8, 16, 32, 0.3 / 0.0042, 1 / 0.0042, 2 / 0.0042, 4 / 0.0042]; // ×sidereal (0.0042°/s), 1-9
  const scope = { alt: 0, az: 0, target: null, targetName: null, onArrive: null, eq: null, moves: { alt: 0, az: 0 }, moveAt: { alt: 0, az: 0 } };
  const aligned = [];
  let changed = true;

  function addLog(message, isError) {
    log.push({ time: siteClock(now(), true), message, isError: !!isError });
    if (log.length > 300) log.shift();
    S.lastMessage = message;
    S.logSeq++;
    changed = true;
  }
  const ok = (message = "") => ({ ok: true, message });
  const no = message => ({ ok: false, message });

  function connect() {
    const kind = S.connection.kind;
    if (!/^Simulator/.test(kind)) {
      addLog("This demo can't reach a telescope. Pick one of the simulators (Simulator - Evolution WiFi) and connect again.", true);
      return;
    }
    S.telescope.busy = true;
    S.telescope.connectionStatus = "Connecting…";
    changed = true;
    setTimeout(() => {
      const t = template.telescope;
      Object.assign(S.telescope, t, { busy: false, canConnect: false, rate: S.telescope.rate, slewing: false, following: false,
        followUnsupported: "Following satellites isn't in this demo: download OpenGoTo and try it with the simulator." });
      scope.alt = t.altDeg ?? 0; scope.az = t.azDeg ?? 0;
      scope.eq = S.telescope.tracking ? raDec(scope.alt, scope.az, now()) : null;
      S.alignment = { ...template.alignment, points: aligned.map(a => a.text) };
      if (aligned.length) S.telescope.alignmentInfo = S.alignment.info = alignedText();
      addLog(`Connected: ${S.connection.options.find(o => o.kind === kind).label}.`);
      if (!aligned.length) addLog(template.lastMessage);
    }, 1200);
  }
  function disconnect() {
    Object.assign(S.telescope, { connected: false, busy: false, canConnect: true, connectionStatus: "Not connected", state: "-", tracking: false, slewing: false,
      ra: "-", dec: "-", alt: "-", az: "-", altDeg: null, azDeg: null, alignmentInfo: "" });
    scope.target = null; scope.moves = { alt: 0, az: 0 };
    addLog("Disconnected.");
  }
  function needConnected() {
    if (S.telescope.connected) return null;
    return no("Connect to the telescope first (the demo has simulators: Connect in the top left).");
  }
  function gotoTarget(name, eq) {
    const hz = altAz(eq.ra, eq.dec, now());
    const problem = limitProblem(hz.alt);
    if (problem) { addLog(`${name} is ${problem}.`, true); return no(`${name} is ${problem}.`); }
    scope.target = eq; scope.targetName = name; scope.moves = { alt: 0, az: 0 };
    S.telescope.slewing = true; S.telescope.state = "Slewing";
    addLog(`Slewing to ${name}.`);
    return ok();
  }
  function limitProblem(alt) {
    if (alt < S.settings.minGotoAltitude) return `below the lowest GoTo altitude (${S.settings.minGotoAltitude}°)`;
    if (alt > S.settings.maxGotoAltitude) return `above the highest GoTo altitude (${S.settings.maxGotoAltitude}°)`;
    return null;
  }
  function stopAll(message) {
    const moving = scope.target || scope.moves.alt || scope.moves.az;
    scope.target = null; scope.moves = { alt: 0, az: 0 };
    if (S.telescope.connected) {
      S.telescope.slewing = false;
      S.telescope.state = S.telescope.tracking ? "Tracking" : "Stopped";
      scope.eq = S.telescope.tracking ? raDec(scope.alt, scope.az, now()) : null;
    }
    if (moving && message) addLog(message);
    changed = true;
  }
  function align(id) {
    const o = find(id);
    if (!o) return no("Unknown object.");
    const hz = altAz(o.ra, o.dec, now());
    if (hz.alt <= 0) return no(`${o.name} is below the horizon.`);
    let daz = norm360(hz.az - scope.az);
    if (daz > 180) daz -= 360;
    const miss = Math.hypot(hz.alt - scope.alt, daz * Math.cos(hz.alt * D2R));
    if (miss > 8) return no(`The telescope points ${Math.round(miss)}° from ${o.name}. GoTo it first, centre it with the arrows, then align on it.`);
    aligned.push({ id, text: `${o.name} (corrected by ${miss < 1 ? (miss * 60).toFixed(1) + "′" : miss.toFixed(2) + "°"})` });
    scope.alt = hz.alt; scope.az = hz.az; scope.eq = { ra: o.ra, dec: o.dec };
    S.alignment.points = aligned.map(a => a.text);
    S.telescope.alignmentInfo = S.alignment.info = alignedText();
    addLog(`Aligned on ${o.name}.`);
    return ok(S.lastMessage);
  }
  const alignedText = () => `Aligned on ${aligned.length} object${aligned.length > 1 ? "s" : ""}.`;

  let lastTick = realNow();
  function tick() {
    const t = realNow(), dt = Math.min(1, (t - lastTick) / 1000);
    lastTick = t;
    if (!S || !S.telescope.connected) return;
    const ms = now(), tel = S.telescope;
    if (scope.target) {
      // Until it is aligned, the simulated mount misses by a couple of degrees, as a real one does.
      const want = altAz(scope.target.ra, scope.target.dec, ms), step = SLEW_DEG_PER_SEC * dt;
      if (!aligned.length) { want.alt += 1.1; want.az -= 1.8; }
      let daz = norm360(want.az - scope.az);
      if (daz > 180) daz -= 360;
      const dalt = want.alt - scope.alt;
      scope.alt += Math.sign(dalt) * Math.min(Math.abs(dalt), step);
      scope.az = norm360(scope.az + Math.sign(daz) * Math.min(Math.abs(daz), step));
      if (Math.abs(dalt) <= step && Math.abs(daz) <= step) {
        scope.alt = want.alt; scope.az = norm360(want.az);
        scope.eq = raDec(scope.alt, scope.az, ms); scope.target = null;
        tel.slewing = false; tel.tracking = true; tel.state = "Tracking";
        addLog(aligned.length ? `Arrived at ${scope.targetName}.`
          : `Arrived near ${scope.targetName}. Not aligned yet, so it is off centre: centre it with the arrows, then press Align.`);
      }
      changed = true;
    } else if (scope.moves.alt || scope.moves.az) {
      for (const axis of ["alt", "az"]) {
        if (scope.moves[axis] && t - scope.moveAt[axis] > 1000) scope.moves[axis] = 0; // the page stopped repeating
        scope[axis] += scope.moves[axis] * dt;
      }
      scope.alt = Math.max(-10, Math.min(90, scope.alt)); scope.az = norm360(scope.az);
      scope.eq = tel.tracking ? raDec(scope.alt, scope.az, ms) : null;
      tel.slewing = !!(scope.moves.alt || scope.moves.az);
      tel.state = tel.slewing ? "Moving" : tel.tracking ? "Tracking" : "Stopped";
      changed = true;
    } else if (tel.tracking && scope.eq) {
      const hz = altAz(scope.eq.ra, scope.eq.dec, ms);
      scope.alt = hz.alt; scope.az = hz.az;
    }
    const eq = raDec(scope.alt, scope.az, ms);
    const fields = { ra: hms(eq.ra), dec: dms(eq.dec), alt: dms(scope.alt), az: `${dms(scope.az, false)} ${compass(scope.az)}`, altDeg: scope.alt, azDeg: scope.az };
    if (fields.ra !== tel.ra || fields.alt !== tel.alt || fields.az !== tel.az) { Object.assign(tel, fields); changed = true; }
  }

  // --- selection ---------------------------------------------------------------------------------

  function select(id) {
    const o = find(id);
    if (!o) return no("Unknown object.");
    const card = cards[id];
    S.selected = {
      id, title: card ? card.title : o.name === id ? id : `${o.name} (${id})`,
      details: card ? card.details : `${typeText(o.kind)}${constellations.get(id) ? " in " + constellations.get(id) : ""}` +
        (o.mag != null ? `, magnitude ${o.mag.toFixed(1)}` : "") + `\nRA ${hms(o.ra)}  Dec ${dms(o.dec)}`,
    };
    S.selectionSeq++;
    refreshSelected();
    return ok();
  }
  function refreshSelected() {
    if (!S.selected) return;
    const o = find(S.selected.id);
    const hz = altAz(o.ra, o.dec, now());
    Object.assign(S.selected, { altDeg: hz.alt, azDeg: hz.az, raHours: o.ra, decDeg: o.dec, gotoProblem: limitProblem(hz.alt) });
  }

  // --- search and Tonight ------------------------------------------------------------------------

  const squash = s => String(s || "").toLowerCase().replace(/[\s\-_.']/g, "");
  function row(o, ms) {
    const hz = altAz(o.ra, o.dec, ms), later = altAz(o.ra, o.dec, ms + 600000);
    return { id: o.id, name: o.name, type: typeText(o.kind), mag: o.mag, constellation: constellations.get(o.id) || "", alt: hz.alt, az: hz.az,
      altText: `${Math.round(hz.alt)}°`, azText: `${Math.round(hz.az)}° ${compass(hz.az)}`,
      trend: hz.alt < 0 ? "Below horizon" : later.alt > hz.alt ? "Rising" : "Setting" };
  }
  async function search(q) {
    if (!q.trim()) return load("search.json");
    const want = squash(q), ms = now(), found = [];
    const all = [...bodiesAt(ms).map(b => find(b.id)), ...byId.values()];
    for (const o of all) {
      const keys = [o.id, o.name, o.messier, o.starName].filter(Boolean).map(squash);
      const score = keys.some(k => k === want) ? 0 : keys.some(k => k.startsWith(want)) ? 1 : keys.some(k => k.includes(want)) ? 2 : -1;
      if (score >= 0) found.push({ o, score });
    }
    found.sort((a, b) => a.score - b.score || (a.o.mag ?? 99) - (b.o.mag ?? 99));
    return found.slice(0, 100).map(f => row(f.o, ms));
  }

  // Tonight: the recorded list as it first shows, or the recorded lists of each kind of object, filtered.
  let tonightFilters = null;
  const GROUPS = ["solarSystem", "stars", "galaxies", "clusters", "nebulae"];
  const EASE = { Easy: 0, Good: 1, Challenging: 2 };
  function groupOf(id) {
    const kind = byId.get(id)?.kind;
    return !kind ? "solarSystem" : kind === "Star" || kind === "DoubleStar" ? "stars" : /Galax/.test(kind) ? "galaxies" : /Cluster/.test(kind) ? "clusters" : "nebulae";
  }
  async function tonight(filters) {
    const first = await load("tonight.json");
    tonightFilters = filters || tonightFilters || first.filters;
    const f = tonightFilters;
    if (JSON.stringify(f) === JSON.stringify(first.filters)) return first;
    const sources = f.messierOnly ? [await load("tonight-messier.json")]
      : await Promise.all(GROUPS.filter(g => f[g]).map(g => load(`tonight-${f.autoLimit ? "auto" : "mag"}-${g}.json`)));
    let rows = sources.flatMap(s => s.rows.map((r, i) => ({ r, i }))).filter(({ r }) => f[groupOf(r.id)] && r.alt >= f.minAltitude &&
      (f.autoLimit ? r.visibility in EASE : r.mag == null || r.mag <= f.magnitudeLimit));
    rows.sort(f.autoLimit ? (a, b) => EASE[a.r.visibility] - EASE[b.r.visibility] || a.i - b.i : (a, b) => b.r.alt - a.r.alt);
    rows = rows.slice(0, 400).map(x => x.r);
    const scope = f.autoLimit ? ` that your ${Math.round(S.settings.apertureMm)} mm telescope should show` : ` and brighter than magnitude ${f.magnitudeLimit}`;
    return { filters: f, rows, summary: `${rows.length} objects above ${f.minAltitude}°${scope} at ${siteClock(now())}${f.autoLimit ? ", easiest first" : ""}.` };
  }

  // --- satellites ----------------------------------------------------------------------------------

  const utcMs = s => RealDate.parse(/[zZ]|[+-]\d\d:\d\d$/.test(s) ? s : s + "Z");
  async function movers() {
    const sats = await load("satellites.json"), ms = now(), list = [];
    for (const p of sats.passes) {
      const start = utcMs(p.startUtc), peak = utcMs(p.peakUtc), end = utcMs(p.endUtc);
      if (ms < start - 60000 || ms > end + 60000) continue;
      const path = [{ ms: start, alt: start === peak ? p.peakAltDeg : 0, az: p.startAzDeg }];
      if (peak > start && peak < end) path.push({ ms: peak, alt: p.peakAltDeg, az: p.peakAzDeg });
      path.push({ ms: end, alt: 0, az: p.endAzDeg });
      const lit = p.visible && ms >= utcMs(p.visibleFromUtc) && ms <= utcMs(p.visibleToUtc);
      list.push({ id: p.id, name: p.name, kind: "satellite", lit, issue: p.fullyFollowable ? "None" : "TooFast", path, info: p.info, about: null,
        magnitude: lit ? p.peakMagnitude : null, magnitudeEstimated: p.magnitudeEstimated, eyepiece: p.eyepiece });
    }
    return { now: ms, movers: list };
  }

  // --- the API -----------------------------------------------------------------------------------

  async function handle(path, body) {
    await ready;
    const [route, query = ""] = path.split("?");
    const q = new URLSearchParams(query);
    switch (route) {
      case "desk/state": return S;
      case "desk/sky/catalog": return catalog;
      case "desk/sky/bodies": return { utc: q.get("utc"), bodies: bodiesAt(RealDate.parse(q.get("utc")) || now()) };
      case "desk/sky/weather": return load("skyweather.json");
      case "desk/sky/movers": return movers();
      case "desk/sky/others": return { sharing: false, others: 0, telescopes: [] };
      case "desk/horizon": return { altitudes: null };
      case "desk/satellites": {
        const sats = await load("satellites.json");
        return { ...sats, passes: sats.passes.filter(p => utcMs(p.endUtc) > now()) };
      }
      case "desk/satellites/refresh": return ok("The demo's satellite passes were recorded with it.");
      case "desk/aircraft": return { aircraft: [], status: "Aircraft come from adsb.lol or your own ADS-B receiver, live: not in this demo." };
      case "desk/follow": return no("Following satellites and aircraft isn't in this demo: download OpenGoTo and try it with the simulator.");
      case "desk/follow/stop": return ok();
      case "desk/object-info": {
        const id = q.get("id") || "";
        try { return await load(`info/${safe(id)}.json`); }
        catch { return { found: false, message: "This demo has Info for the planets, the Moon, the Messier objects and named stars. OpenGoTo looks up any object on the web.", facts: [], sources: [] }; }
      }
      case "desk/location": return no(`The demo stays at ${DEMO.place}: its sky was recorded there.`);
      case "desk/goto-object": {
        const r = select(body.id);
        return r.ok ? needConnected() || gotoTarget(S.selected.title, find(body.id)) : r;
      }
      case "desk/align-on": return needConnected() || (select(body.id), align(body.id));
      case "desk/slew-to": return needConnected() || gotoTarget(`RA ${hms(body.raHours)}, Dec ${dms(body.decDeg)}`, { ra: body.raHours, dec: body.decDeg });
      case "desk/command": return command(body.name, body.arg);
      case "desk/set": return set(body);
      case "search": return search(q.get("q") || "");
      case "select": return select(body.id);
      case "tonight": return tonight(body && body.filters);
      case "alignment": return load("alignment.json");
      case "weather": case "weather/refresh": return load("weather.json");
      case "log": return log.slice().reverse();
      case "move": {
        const blocked = needConnected();
        if (blocked) return blocked;
        if (scope.target) stopAll();
        const rate = RATES[S.telescope.rate] * 0.0042;
        scope.moves[body.axis] = body.dir * rate;
        scope.moveAt[body.axis] = realNow();
        if (!body.dir && !scope.moves.alt && !scope.moves.az) stopAll();
        changed = true;
        return ok();
      }
      case "stop": stopAll("Stopped."); return ok();
      case "prompt": return ok();
      default: return null; // answered 404, like a server without it
    }
  }

  function command(name, arg) {
    switch (name) {
      case "connect": connect(); return ok();
      case "disconnect": disconnect(); return ok();
      case "abort": stopAll("Stopped."); return ok();
      case "goto": return needConnected() || (S.selected ? gotoTarget(S.selected.title, find(S.selected.id)) : no("Select an object first."));
      case "sync": return needConnected() || (S.selected ? align(S.selected.id) : no("Select an object first."));
      case "clearAlignment":
        aligned.length = 0; S.alignment.points = [];
        S.telescope.alignmentInfo = S.alignment.info = template.telescope.alignmentInfo;
        addLog("Alignment cleared.");
        return ok();
      case "clearSelection": S.selected = null; S.selectionSeq++; changed = true; return ok();
      case "findMounts": return no("Finding mounts on your network isn't in this demo: the server does it.");
      case "saveSettings": addLog("Settings saved (in this demo, until the page is closed)."); return ok();
      case "nudge": case "resetCorrection": return no("Fine-tuning the pointing isn't in this demo.");
      default: return ok();
    }
  }

  const SETTINGS = { minGotoAltitude: "minGotoAltitude", maxGotoAltitude: "maxGotoAltitude", reverseAzimuthButtons: "reverseAzimuthButtons",
    reverseAltitudeButtons: "reverseAltitudeButtons", nightMode: "nightMode", weatherEnabled: "weatherEnabled", mapTilesEnabled: "mapTilesEnabled",
    mapSize: "mapSize", sunProtection: "sunProtection", stopAtAltitudeLimits: "stopAtAltitudeLimits", checkAlignmentStars: "checkAlignmentStars",
    apertureMm: "apertureMm", focalLengthMm: "focalLengthMm", eyepieces: "eyepieces", skyInput: "skyInput" };
  function set(values) {
    for (const [name, v] of Object.entries(values)) {
      if (name in SETTINGS) S.settings[SETTINGS[name]] = v;
      else if (name === "connection") S.connection.kind = v;
      else if (name === "slewRate") S.telescope.rate = Math.max(1, Math.min(9, v));
      else if (name === "tracking") { S.telescope.tracking = v; scope.eq = v ? raDec(scope.alt, scope.az, now()) : null; if (!scope.target) S.telescope.state = v ? "Tracking" : "Stopped"; }
      else if (name === "name") S.name = String(v).trim() || S.name;
      else if (name === "satellitesEnabled") S.movers.satellitesEnabled = v;
      else if (name === "aircraftEnabled") { if (v) return no("Aircraft come live from adsb.lol or your own receiver: not in this demo."); }
      else if (["latitude", "longitude", "elevation"].includes(name)) {
        if (String(v) !== String(S.settings[name])) return no(`The demo stays at ${DEMO.place}: its sky was recorded there.`);
      }
      else if (name === "shareActivity") { if (v) return no("Sharing with other telescopes on the server isn't in this demo."); }
    }
    changed = true;
    return ok();
  }

  window.fetch = async (input, init) => {
    const url = typeof input === "string" ? input : input.url;
    if (!/^api\//.test(url)) return realFetch(input, init);
    const body = init && init.body ? JSON.parse(init.body) : undefined;
    const result = await handle(url.slice(4), body);
    if (result === null) return new Response("Not in this demo.", { status: 404 });
    return new Response(JSON.stringify(result), { headers: { "content-type": "application/json" } });
  };

  // --- the pushed state (the page's EventSource) -------------------------------------------------

  class DemoEventSource {
    static CLOSED = 2;
    constructor() {
      this.readyState = 1;
      this.listeners = [];
      ready.then(() => {
        const send = () => {
          tick();
          refreshSelected();
          if (!changed) return;
          changed = false;
          const e = { data: JSON.stringify(S) };
          this.listeners.forEach(f => f(e));
        };
        send();
        setInterval(send, 200);
        setInterval(() => { changed = true; }, 2000); // the selected object's altitude, the GoTo limits
      });
    }
    addEventListener(type, f) { if (type === "state") this.listeners.push(f); }
    close() { this.readyState = 2; }
  }
  window.EventSource = DemoEventSource;
})();
