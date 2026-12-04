"use strict";
// OpenGoTo in the browser: the header, telescope panel, pages and sky,
// driving one telescope on the server through its API (api/...) with the telescope's key.

const $ = id => document.getElementById(id);
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

// --- key and API ---------------------------------------------------------------------------------

const KEY_NAME = "cmKey:" + location.pathname;
const hashKey = new URLSearchParams(location.hash.slice(1)).get("k");
if (hashKey) localStorage.setItem(KEY_NAME, hashKey);
const KEY = hashKey || localStorage.getItem(KEY_NAME) || "";

class AuthError extends Error {}

async function api(path, body, method) {
  const r = await fetch("api/" + path, {
    method: method || (body === undefined ? "GET" : "POST"),
    headers: { "X-Key": KEY, "Content-Type": "application/json" },
    body: body === undefined ? undefined : JSON.stringify(body),
    cache: "no-store",
  });
  if (r.status === 401) { $("auth").hidden = false; throw new AuthError(); }
  if (!r.ok) throw new Error("The server answered " + r.status + ".");
  return (r.headers.get("content-type") || "").includes("json") ? r.json() : null;
}

function report(result) {
  if (result && result.ok === false && result.message) toast(result.message, true);
  return result;
}
const command = (name, arg) => api("desk/command", { name, arg }).then(report).catch(fail);
const setValues = values => api("desk/set", values).then(report).catch(fail);
function fail(e) { if (!(e instanceof AuthError)) toast(e.message || String(e), true); }

let toastTimer = 0;
function toast(text, error) {
  if (!text) return;
  const t = $("toast");
  t.textContent = text;
  t.className = error ? "err" : "";
  t.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { t.hidden = true; }, error ? 6000 : 3500);
}

// --- state from the server ---------------------------------------------------------------------

let S = null;            // DeskState
let lastMessage = null;  // to toast new log messages
let lastLogSeq = -1, lastSelectionSeq = -1, lastHorizonSeq = -1, lastWeatherStatus = null;

function connectEvents() {
  const es = new EventSource("api/desk/events?k=" + encodeURIComponent(KEY));
  es.addEventListener("state", e => {
    S = JSON.parse(e.data);
    render();
  });
  es.onerror = () => {
    if (es.readyState === EventSource.CLOSED) {
      // Refused (wrong key) or the server went away: find out which, then try again.
      api("desk/state").then(() => setTimeout(connectEvents, 1000), err => { if (!(err instanceof AuthError)) setTimeout(connectEvents, 3000); });
    }
    $("connDot").className = "dot lost";
    $("connText").textContent = "Server not reachable…";
  };
}

const setText = (id, v) => { const el = $(id); const s = String(v ?? ""); if (el.textContent !== s) el.textContent = s; };
const setVal = (el, v) => { if (document.activeElement !== el && el.value !== String(v ?? "")) el.value = v ?? ""; };
const setCheck = (el, v) => { if (el.checked !== !!v) el.checked = !!v; };

function render() {
  if (!S) return;
  const t = S.telescope;
  document.title = S.name + " - OpenGoTo";
  document.documentElement.classList.toggle("night", S.settings.nightMode);
  $("nightBtn").classList.toggle("on", S.settings.nightMode);

  // Header
  $("connDot").className = "dot " + (t.connected ? (t.connectionStatus === "Connected" ? "on" : "lost") : t.busy ? "busy" : "");
  setText("connText", t.connected ? `${S.name}: ${t.state}` : `${S.name}: ${t.connectionStatus}`);
  const quick = $("connectQuick");
  quick.textContent = t.connected ? "Disconnect" : t.busy ? "Connecting…" : "Connect";
  quick.className = t.connected ? "" : "primary";
  quick.disabled = t.busy;

  // Telescope panel
  setText("tRa", t.ra); setText("tDec", t.dec); setText("tAlt", t.alt); setText("tAz", t.az);
  setText("tState", t.state);
  setText("tAlign", t.connected ? t.alignmentInfo : "");
  $("followBox").hidden = !t.following;
  setText("followText", t.followText);
  setCheck($("tracking"), t.tracking);
  $("tracking").disabled = !t.connected;
  setVal($("rate"), t.rate); setText("rateText", t.rate);
  document.querySelectorAll("#pad .pad").forEach(b => {
    b.disabled = !t.connected;
    b.title = { "alt1": t.padUp, "alt-1": t.padDown, "az-1": t.padLeft, "az1": t.padRight }[b.dataset.axis + b.dataset.dir];
  });

  // Selected object
  // One card at the top right: a picked satellite or aircraft shows instead of the selected object.
  const sel = S.selected;
  $("selCard").hidden = !sel || !!selectedMover;
  if (sel) {
    setText("selTitle", sel.title);
    setText("selDetails", sel.details);
    $("selGoto").disabled = !t.connected || !!sel.gotoProblem;
    $("selGoto").title = !t.connected ? "Connect to the telescope first" : sel.gotoProblem ? cap(sel.gotoProblem) : "Slew the telescope to it";
    $("selAlign").disabled = !t.connected;
  }
  if (S.selectionSeq !== lastSelectionSeq) {
    if (lastSelectionSeq >= 0 && sel) { sky.lookAtObject(sel.id, sel.raHours, sel.decDeg); closeMoverCard(); }
    lastSelectionSeq = S.selectionSeq;
    markSelected();
  }
  syncInfo();

  // Message line
  if (S.lastMessage !== lastMessage) {
    if (lastMessage !== null && S.lastMessage) toast(S.lastMessage);
    lastMessage = S.lastMessage;
  }
  if (S.logSeq !== lastLogSeq) {
    lastLogSeq = S.logSeq;
    if (openPage === "log") loadLog();
  }
  if (S.horizonSeq !== lastHorizonSeq) {
    lastHorizonSeq = S.horizonSeq;
    api("desk/horizon").then(h => sky.setHorizon(h.altitudes)).catch(() => {});
    if (openPage === "tonight") loadTonight(false);
  }
  if (S.weather.status !== lastWeatherStatus) {
    lastWeatherStatus = S.weather.status;
    loadSkyWeather();
    if (openPage === "weather") loadWeather(false);
  }

  renderMovers();
  renderAlignment();
  renderConnection();
  if (openPage === "settings") renderSettings(false);
  setText("horizonStatus", S.horizonStatus);
  // Skyline: only to turn on or off once there is one.
  $("optSkyline").disabled = !S.hasHorizon;
  $("optSkylineRow").classList.toggle("disabled", !S.hasHorizon);
  $("optSkylineRow").title = S.hasHorizon ? "Show the skyline (trees and roofs) traced with the phone"
    : "No skyline yet: the phone hasn't sent one. Trace it on the phone page with Skyline.";
  setCheck($("shareActivity"), S.settings.shareActivity);
  if (S.settings.shareActivity !== lastSharing) { lastSharing = S.settings.shareActivity; loadOthers(); }
  $("clearHorizon").disabled = !S.hasHorizon;
  renderPrompt();

  sky.setState({
    site: S.site,
    telescope: t.connected && t.altDeg != null ? { alt: t.altDeg, az: t.azDeg, slewing: t.slewing } : null,
    selected: sel ? { id: sel.id, ra: sel.raHours, dec: sel.decDeg, title: sel.title } : null,
  });
  map.setState({
    lat: S.site.latitudeDeg, lon: S.site.longitudeDeg, elevation: S.site.elevationM,
    scope: t.connected && t.altDeg != null ? { alt: t.altDeg, az: t.azDeg, slewing: t.slewing } : null,
    selected: sel ? { alt: sel.altDeg, az: sel.azDeg } : null,
    size: S.settings.mapSize,
    connected: t.connected,
  });
}

const cap = s => s ? s[0].toUpperCase() + s.slice(1) : s;

// --- prompts (questions from the server) ---------------------------------------------------------

let shownPrompt = null;
function renderPrompt() {
  const p = S.prompts && S.prompts[0];
  if (!p) { $("modal").hidden = true; shownPrompt = null; return; }
  if (shownPrompt === p.id) return;
  shownPrompt = p.id;
  $("modal").querySelector(".dialog").className = "dialog " + p.style;
  setText("mTitle", p.title);
  setText("mText", p.message);
  const buttons = $("mButtons");
  buttons.innerHTML = "";
  const answer = yes => api("prompt", { id: p.id, yes }).then(report).catch(fail);
  if (p.question) {
    const yes = Object.assign(document.createElement("button"), { textContent: "Yes", className: "primary" });
    const no = Object.assign(document.createElement("button"), { textContent: "No" });
    yes.onclick = () => { $("modal").hidden = true; answer(true); };
    no.onclick = () => { $("modal").hidden = true; answer(false); };
    buttons.append(yes, no);
    $("modal").hidden = false;
    no.focus(); // the safe answer
  } else {
    const ok = Object.assign(document.createElement("button"), { textContent: "OK", className: "primary" });
    ok.onclick = () => { $("modal").hidden = true; answer(true); };
    buttons.append(ok);
    $("modal").hidden = false;
    ok.focus();
  }
}

// --- header: connection, search, pages, view, time, night ---------------------------------------

$("connectQuick").onclick = () => S && command(S.telescope.connected ? "disconnect" : "connect");
$("nightBtn").onclick = () => S && setValues({ nightMode: !S.settings.nightMode });

let flyoutOpen = null;
function toggleFlyout(id, anchor, right) {
  const fly = $(id);
  if (flyoutOpen && flyoutOpen !== fly) flyoutOpen.hidden = true;
  if (!fly.hidden) { fly.hidden = true; flyoutOpen = null; return false; }
  const r = anchor.getBoundingClientRect();
  fly.hidden = false;
  fly.style.top = (r.bottom + 6) + "px";
  if (right) { fly.style.right = (innerWidth - r.right) + "px"; fly.style.left = "auto"; }
  else { fly.style.left = Math.min(r.left, innerWidth - fly.offsetWidth - 8) + "px"; fly.style.right = "auto"; }
  flyoutOpen = fly;
  return true;
}
function closeFlyouts() { if (flyoutOpen) flyoutOpen.hidden = true; flyoutOpen = null; }
document.addEventListener("pointerdown", e => {
  if (flyoutOpen && !flyoutOpen.contains(e.target) && !e.target.closest("#bar button, #search")) closeFlyouts();
  if (!$("ctx").hidden && !$("ctx").contains(e.target)) $("ctx").hidden = true;
});

$("connBtn").onclick = () => { if (toggleFlyout("connFly", $("connBtn"))) { renderConnection(true); loadLinks(); } };
$("viewBtn").onclick = () => toggleFlyout("viewFly", $("viewBtn"));
$("menuBtn").onclick = () => toggleFlyout("menuFly", $("menuBtn"), true);

// Connection flyout
function renderConnection(force) {
  if (!S || ($("connFly").hidden && !force)) return;
  const c = S.connection;
  const kind = $("cKind");
  if (kind.options.length !== c.options.length) {
    kind.innerHTML = c.options.map(o => `<option value="${esc(o.kind)}" ${o.available ? "" : "disabled"}>${esc(o.label)}</option>`).join("");
  }
  setVal(kind, c.kind);
  const opt = c.options.find(o => o.kind === c.kind) || c.options[0];
  setText("cHelp", opt.help);
  $("cWifiHelp").hidden = opt.kind !== "WifiAux";
  $("cNet").hidden = !opt.usesNetwork;
  $("cAlpaca").hidden = !opt.usesAlpaca;
  $("cMounts").hidden = opt.kind !== "WifiAux";
  $("cAscom").hidden = !opt.usesAscomDriver;
  $("cSerial").hidden = !opt.usesSerial;
  setVal($("cHost"), c.host); setVal($("cPort"), c.port); setVal($("cDevice"), c.alpacaDevice);
  const drivers = $("cDriver");
  const driverHtml = c.ascomDrivers.map(d => `<option value="${esc(d.progId)}">${esc(d.name)}</option>`).join("");
  if (drivers.dataset.html !== driverHtml) { drivers.innerHTML = driverHtml; drivers.dataset.html = driverHtml; }
  setVal(drivers, c.ascomDriver || "");
  setText("cAscomNote", c.ascomNote);
  const found = $("cFound");
  const foundHtml = c.alpacaFound.map((f, i) => `<option value="${i}">${esc(f)}</option>`).join("");
  if (found.dataset.html !== foundHtml) { found.innerHTML = foundHtml; found.dataset.html = foundHtml; }
  found.hidden = c.alpacaFound.length === 0;
  setVal(found, c.alpacaFoundIndex);
  setText("cAlpacaNote", c.alpacaNote);
  $("cFind").disabled = c.findingAlpaca;
  const mounts = $("cMountList"), mountsFound = c.mountsFound || [];
  const mountsHtml = mountsFound.map((m, i) => `<option value="${i}">${esc(m)}</option>`).join("");
  if (mounts.dataset.html !== mountsHtml) { mounts.innerHTML = mountsHtml; mounts.dataset.html = mountsHtml; }
  mounts.hidden = mountsFound.length === 0;
  setVal(mounts, c.mountsFoundIndex);
  setText("cMountsNote", c.mountsNote || "");
  $("cFindMounts").disabled = c.findingMounts || S.telescope.connected || S.telescope.busy;
  $("cFindMounts").textContent = c.findingMounts ? "Looking…" : "Find mounts";
  const ports = $("cSerialPort");
  const portList = c.serialPorts.includes(c.serialPort) || !c.serialPort ? c.serialPorts : [c.serialPort, ...c.serialPorts];
  const portHtml = portList.map(p => `<option>${esc(p)}</option>`).join("") || "<option value=''>(no serial ports)</option>";
  if (ports.dataset.html !== portHtml) { ports.innerHTML = portHtml; ports.dataset.html = portHtml; }
  setVal(ports, c.serialPort);
  $("cConnect").disabled = !S.telescope.canConnect;
  $("cDisconnect").disabled = !S.telescope.connected;
  [kind, $("cHost"), $("cPort"), $("cDevice"), drivers, ports, mounts].forEach(el => el.disabled = S.telescope.connected || S.telescope.busy);
}
$("cKind").onchange = e => setValues({ connection: e.target.value });
$("cHost").onchange = e => setValues({ host: e.target.value });
$("cPort").onchange = e => setValues({ port: e.target.value });
$("cDevice").onchange = e => setValues({ alpacaDevice: e.target.value });
$("cDriver").onchange = e => setValues({ ascomDriver: e.target.value });
$("cFound").onchange = e => setValues({ alpacaFound: +e.target.value });
$("cSerialPort").onchange = e => setValues({ serialPort: e.target.value });
$("cFind").onclick = () => command("findAlpaca");
$("cFindMounts").onclick = () => command("findMounts");
$("cMountList").onchange = e => setValues({ mountFound: +e.target.value });
$("cDriverRefresh").onclick = () => command("refreshAscomDrivers");
$("cSerialRefresh").onclick = () => command("refreshSerialPorts");
$("cConnect").onclick = async () => {
  await setValues({ host: $("cHost").value, port: $("cPort").value, alpacaDevice: $("cDevice").value });
  command("connect");
};
$("cDisconnect").onclick = () => command("disconnect");

let links = null;
async function loadLinks() {
  try {
    links = await api("links");
    const sel = $("qrAddr");
    sel.innerHTML = links.links.phone.map((u, i) => `<option value="${i}">${esc(new URL(u).host)}</option>`).join("");
    sel.hidden = links.links.phone.length < 2;
    showQr(0);
  } catch (e) { setText("qrLink", "The phone remote needs the server (this page is not being served by it)."); }
}
function showQr(i) {
  if (!links || !links.links.phone.length) { $("qr").innerHTML = ""; setText("qrLink", "This server has no network address a phone can reach."); return; }
  $("qr").innerHTML = links.qr[i];
  const link = $("qrLink");
  link.href = links.links.phone[i];
  link.textContent = links.links.phone[i].replace(/#k=.*/, "");
}
$("qrAddr").onchange = e => showQr(+e.target.value);

// Search
let searchTimer = 0, searchRows = [];
$("search").addEventListener("focus", () => { if ($("searchFly").hidden) toggleFlyout("searchFly", $("search")); runSearch(); });
$("search").addEventListener("input", () => { clearTimeout(searchTimer); searchTimer = setTimeout(runSearch, 150); });
$("search").addEventListener("keydown", e => {
  if (e.key === "Enter" && searchRows.length) { pickObject(searchRows[0].id); closeFlyouts(); $("search").blur(); }
  if (e.key === "Escape") { closeFlyouts(); $("search").blur(); }
});
async function runSearch() {
  try {
    searchRows = await api("search?q=" + encodeURIComponent($("search").value));
    fillObjects($("searchTable"), searchRows, r => [r.name, r.id, r.type, mag(r.mag), r.constellation, r.altText, r.azText, r.trend]);
  } catch (e) { fail(e); }
}
const mag = m => m == null ? "" : m.toFixed(1);

function fillObjects(table, rows, cells) {
  const body = table.tBodies[0];
  body.innerHTML = rows.map(r => `<tr data-id="${esc(r.id)}" class="${r.alt < 0 || r.trend === "Behind skyline" ? "low" : ""}">${cells(r).map((c, i) =>
    `<td class="${i === 3 ? "num" : ""}">${esc(c)}</td>`).join("")}</tr>`).join("");
  markSelected();
}
function markSelected() {
  const id = S && S.selected ? S.selected.id : null;
  document.querySelectorAll("table.objects tbody tr").forEach(tr => tr.classList.toggle("sel", tr.dataset.id === id));
}
document.addEventListener("click", e => {
  const tr = e.target.closest("table.objects tbody tr");
  if (!tr) return;
  pickObject(tr.dataset.id);
  if (tr.closest("#searchFly")) closeFlyouts();
});

async function pickObject(id) {
  closeMoverCard();
  sky.lookAtObject(id);
  try { report(await api("select", { id })); } catch (e) { fail(e); }
}

// View options
const defaults = { constellations: true, labels: true, deepSky: true, altAzGrid: true, eqGrid: false, weather: true, skyline: true, map: true, satellites: true, aircraft: true, follow: false };
const opts = Object.assign({}, defaults, JSON.parse(localStorage.getItem("cmSkyOptions") || "{}"));
function applyOptions() {
  localStorage.setItem("cmSkyOptions", JSON.stringify(opts));
  document.querySelectorAll("#viewFly [data-opt]").forEach(cb => cb.checked = !!opts[cb.dataset.opt]);
  $("map").hidden = !opts.map;
  sky.setOptions(opts);
  if (S) { lastMoverOptions = null; renderMovers(); }
}
document.querySelectorAll("#viewFly [data-opt]").forEach(cb => cb.onchange = () => { opts[cb.dataset.opt] = cb.checked; applyOptions(); });
$("resetZoom").onclick = () => sky.resetCamera();

// Time
function updateTime() {
  const h = +$("timeSlider").value;
  setText("timeLabel", h === 0 ? "now" : (h > 0 ? "+" : "") + h + " h");
  sky.setTimeOffset(h);
}
$("timeSlider").oninput = updateTime;
$("timeNow").onclick = () => { $("timeSlider").value = 0; updateTime(); };

// --- telescope panel ------------------------------------------------------------------------------

$("tracking").onchange = e => setValues({ tracking: e.target.checked });
$("rate").oninput = e => setText("rateText", e.target.value);
$("rate").onchange = e => setValues({ slewRate: +e.target.value });
$("stopBtn").onclick = () => api("stop", {}).then(report).catch(fail);

// Hold-to-move: the server stops the axis if the repeats stop (page closed, network gone).
const held = {};
function startMove(axis, dir, button) {
  if (held[axis]) return;
  const send = d => api("move", { axis, dir: d }).catch(fail);
  send(dir);
  held[axis] = { dir, button, timer: setInterval(() => send(dir), 250) };
  button && button.classList.add("held");
}
function stopMove(axis) {
  const h = held[axis];
  if (!h) return;
  clearInterval(h.timer);
  delete held[axis];
  h.button && h.button.classList.remove("held");
  api("move", { axis, dir: 0 }).catch(fail);
}
document.querySelectorAll("#pad .pad").forEach(b => {
  b.addEventListener("pointerdown", e => { b.setPointerCapture(e.pointerId); startMove(b.dataset.axis, +b.dataset.dir, b); });
  ["pointerup", "pointercancel", "lostpointercapture"].forEach(ev => b.addEventListener(ev, () => stopMove(b.dataset.axis)));
});
const keyMoves = { ArrowUp: ["alt", 1], ArrowDown: ["alt", -1], ArrowLeft: ["az", -1], ArrowRight: ["az", 1] };
const typing = () => /^(INPUT|SELECT|TEXTAREA)$/.test(document.activeElement?.tagName) && document.activeElement.type !== "range" && document.activeElement.type !== "checkbox";
document.addEventListener("keydown", e => {
  if (e.key === "Escape") {
    if (!$("ctx").hidden) { $("ctx").hidden = true; return; }
    if (flyoutOpen) { closeFlyouts(); return; }
    api("stop", {}).catch(fail);
    return;
  }
  if (typing() || !S || !S.telescope.connected) return;
  const m = keyMoves[e.key];
  if (!m) return;
  e.preventDefault();
  if (!e.repeat) startMove(m[0], m[1], document.querySelector(`#pad .pad[data-axis="${m[0]}"][data-dir="${m[1]}"]`));
});
document.addEventListener("keyup", e => { const m = keyMoves[e.key]; if (m) stopMove(m[0]); });
window.addEventListener("blur", () => Object.keys(held).forEach(stopMove));

function setLeftCollapsed(c) {
  $("left").classList.toggle("collapsed", c);
  $("leftShow").hidden = !c;
  localStorage.setItem("cmLeftCollapsed", c ? "1" : "");
  sky.resize();
}
$("leftToggle").onclick = () => setLeftCollapsed(true);
$("leftShow").onclick = () => setLeftCollapsed(false);

// Selected card
$("selClose").onclick = () => command("clearSelection");
$("selGoto").onclick = () => command("goto");
$("selAlign").onclick = () => command("sync");

// --- pages (drawer) ------------------------------------------------------------------------------

let openPage = null;
const pageTitles = { tonight: "Tonight", alignment: "Alignment", satellites: "Satellites", aircraft: "Aircraft", weather: "Weather", settings: "Settings", log: "Log" };
function showPage(name) {
  closeFlyouts();
  if (openPage === name || !name) { $("drawer").hidden = true; openPage = null; }
  else {
    openPage = name;
    $("drawer").hidden = false;
    setText("drawerTitle", pageTitles[name]);
    document.querySelectorAll(".page").forEach(p => p.classList.toggle("active", p.dataset.page === name));
    ({ tonight: () => loadTonight(false), alignment: loadAlignment, satellites: loadSatellites, aircraft: loadAircraft,
       weather: () => loadWeather(false), settings: () => renderSettings(true), log: loadLog })[name]();
  }
  document.querySelectorAll("#bar .page-btn").forEach(b => b.classList.toggle("on", b.dataset.page === openPage));
  sky.resize();
}
document.querySelectorAll(".page-btn").forEach(b => b.onclick = () => showPage(b.dataset.page));

// Help: the article for the open page (or for getting started), in a new tab, red at night. The server
// serves the help itself, so it works in the field without internet.
const helpArticles = { tonight: "tonight", alignment: "aligning", satellites: "satellites", aircraft: "aircraft",
  weather: "weather", settings: "settings", log: "troubleshooting" };
function openHelp() {
  closeFlyouts();
  const night = document.documentElement.classList.contains("night") ? "?night=1" : "?night=0";
  window.open(`/help/${night}#${helpArticles[openPage] || "getting-started"}`, "opengoto-help");
}
$("helpBtn").onclick = openHelp;
$("helpMenu").onclick = openHelp;
$("drawerClose").onclick = () => showPage(null);

// Drag the drawer's edge to resize it.
(() => {
  const saved = +localStorage.getItem("cmDrawerWidth");
  if (saved) $("drawer").style.width = saved + "px";
  $("drawerGrip").addEventListener("pointerdown", e => {
    const grip = e.target, startX = e.clientX, startW = $("drawer").offsetWidth;
    grip.setPointerCapture(e.pointerId);
    const move = ev => { $("drawer").style.width = Math.max(320, startW + startX - ev.clientX) + "px"; sky.resize(); };
    const up = () => {
      grip.removeEventListener("pointermove", move);
      localStorage.setItem("cmDrawerWidth", $("drawer").offsetWidth);
    };
    grip.addEventListener("pointermove", move);
    grip.addEventListener("pointerup", up, { once: true });
  });
})();

// Tonight
let tonightLoaded = false;
async function loadTonight(refresh) {
  try {
    const filters = {
      solarSystem: $("fSolar").checked, stars: $("fStars").checked, galaxies: $("fGalaxies").checked, clusters: $("fClusters").checked,
      nebulae: $("fNebulae").checked, messierOnly: $("fMessier").checked, minAltitude: +$("fMinAlt").value, magnitudeLimit: +$("fMag").value,
      autoLimit: $("fAuto").checked,
    };
    // Refresh rebuilds the list (with the filters shown, once they have been loaded from the server).
    const t = refresh ? await api("tonight", { filters: tonightLoaded ? filters : null }) : await api("tonight");
    const f = t.filters;
    setCheck($("fSolar"), f.solarSystem); setCheck($("fStars"), f.stars); setCheck($("fGalaxies"), f.galaxies);
    setCheck($("fClusters"), f.clusters); setCheck($("fNebulae"), f.nebulae); setCheck($("fMessier"), f.messierOnly);
    setVal($("fMinAlt"), f.minAltitude); setVal($("fMag"), f.magnitudeLimit); setCheck($("fAuto"), f.autoLimit);
    $("fMag").disabled = f.autoLimit;
    tonightLoaded = true;
    setText("tonightSummary", t.summary);
    fillObjects($("tonightTable"), t.rows, r => [r.name, r.id, r.type, mag(r.mag), r.visibility, r.altText, r.azText, r.trend, r.highest, r.timeLeft]);
  } catch (e) { fail(e); }
}
$("tonightRefresh").onclick = () => loadTonight(true);
document.querySelectorAll("#fSolar, #fStars, #fGalaxies, #fClusters, #fNebulae, #fMessier, #fMinAlt, #fMag, #fAuto").forEach(el => el.onchange = () => loadTonight(true));

// Alignment
async function loadAlignment() {
  try {
    const a = await api("alignment");
    fillObjects($("starsTable"), a.stars, r => [r.name, r.type, mag(r.mag), r.altText, r.azText, r.trend]);
  } catch (e) { fail(e); }
}
function renderAlignment() {
  const a = S.alignment;
  setText("alignInfo", S.telescope.connected ? a.info : "Not connected.");
  $("alignPoints").innerHTML = a.points.length ? a.points.map(p => `<li>${esc(p)}</li>`).join("") : '<li class="muted">None yet.</li>';
  $("alignModel").innerHTML = a.values.map(v => `<dt>${esc(v.name)}</dt><dd>${esc(v.value)}</dd>`).join("");
  $("alignModelEmpty").hidden = a.values.length > 0;
  $("fineTune").hidden = !a.canFineTune;
  $("fineTuneOff").hidden = a.canFineTune;
  setText("altCorr", a.altCorrection); setText("azCorr", a.azCorrection);
  const step = $("corrStep");
  if (step.options.length !== a.stepLabels.length) step.innerHTML = a.stepLabels.map((l, i) => `<option value="${i}">${esc(l)}</option>`).join("");
  setVal(step, a.stepIndex);
  $("corrReset").disabled = a.altCorrection === "0′" && a.azCorrection === "0′";
  $("alignSelected").disabled = !S.telescope.connected || !S.selected;
  $("alignClear").disabled = !S.telescope.connected;
}
$("alignSelected").onclick = () => command("sync");
$("alignClear").onclick = () => command("clearAlignment");
$("corrStep").onchange = e => setValues({ correctionStepIndex: +e.target.value });
$("corrReset").onclick = () => command("resetCorrection");
document.querySelectorAll(".nudge").forEach(b => {
  let timer = 0;
  b.addEventListener("pointerdown", e => {
    b.setPointerCapture(e.pointerId);
    command("nudge", b.dataset.dir);
    timer = setInterval(() => command("nudge", b.dataset.dir), 350);
  });
  ["pointerup", "pointercancel", "lostpointercapture"].forEach(ev => b.addEventListener(ev, () => clearInterval(timer)));
});
setInterval(() => { if (openPage === "alignment") loadAlignment(); }, 60000);

// Weather
async function loadWeather(refresh) {
  try {
    const w = await api(refresh ? "weather/refresh" : "weather", refresh ? {} : undefined);
    setText("wxOutlook", w.enabled ? w.outlook : "");
    setText("wxStatus", w.status);
    $("wxRefresh").disabled = !w.enabled || w.fetching;
    $("wxTable").tBodies[0].innerHTML = w.hours.map(h => `<tr class="${h.dark ? "dark" : ""}">
      <td>${esc(h.time)}</td><td class="muted">${h.dark ? "dark" : ""}</td><td>${esc(h.conditions)}</td>
      <td class="rating-${esc(h.rating)}">${esc(h.rating)} (${h.score})</td><td class="num">${esc(h.cloud)}</td><td>${esc(h.layers)}</td>
      <td>${esc(h.precipitation)}</td><td>${esc(h.temperatureAndDewPoint)}</td><td class="num">${esc(h.humidity)}</td><td>${esc(h.wind)}</td></tr>`).join("");
  } catch (e) { fail(e); }
}
$("wxRefresh").onclick = () => loadWeather(true);
async function loadSkyWeather() {
  try { sky.setWeather(await api("desk/sky/weather")); } catch (e) { /* the sky simply shows no weather */ }
}

// Settings
function renderSettings(fill) {
  const s = S.settings;
  if (fill) {
    $("sName").value = S.name;
    $("sLat").value = s.latitude; $("sLon").value = s.longitude; $("sElev").value = s.elevation;
    $("sMinGoto").value = s.minGotoAltitude; $("sMaxGoto").value = s.maxGotoAltitude;
    $("sRevAz").checked = s.reverseAzimuthButtons; $("sRevAlt").checked = s.reverseAltitudeButtons;
  }
  setVal($("sAperture"), s.apertureMm);
  setVal($("sFocal"), s.focalLengthMm);
  setVal($("sEyepieces"), s.eyepieces);
  setText("opticsSummary", s.opticsSummary);
  setText("skyQuality", s.skyQuality);
  setVal($("sSky"), s.skyInput);
  setCheck($("sWeather"), s.weatherEnabled);
  setCheck($("sTiles"), s.mapTilesEnabled);
  setCheck($("sSun"), s.sunProtection);
  setCheck($("sLimitStops"), s.stopAtAltitudeLimits);
  setCheck($("sAlignCheck"), s.checkAlignmentStars);
  const m = S.movers;
  setCheck($("sSatellites"), m.satellitesEnabled);
  setCheck($("sAircraft"), m.aircraftEnabled);
  setVal($("sAcSource"), m.aircraftSource);
  setVal($("sAcUrl"), m.aircraftReceiverUrl);
  setVal($("sAcRadius"), m.aircraftRadiusKm);
  setCheck($("sAcLookups"), m.aircraftLookupsEnabled);
  setVal($("sFollowRate"), m.followMaxRate);
  $("sAcUrl").disabled = m.aircraftSource !== "LocalReceiver";
}
$("saveSettings").onclick = async () => {
  const min = +$("sMinGoto").value, max = +$("sMaxGoto").value;
  const r = await setValues({
    latitude: $("sLat").value.trim(), longitude: $("sLon").value.trim(), elevation: $("sElev").value.trim(),
    minGotoAltitude: isFinite(min) ? min : 0, maxGotoAltitude: isFinite(max) ? max : 90,
    reverseAzimuthButtons: $("sRevAz").checked, reverseAltitudeButtons: $("sRevAlt").checked,
  });
  if (r && r.ok) {
    if ($("sName").value.trim() !== S.name) await setValues({ name: $("sName").value });
    command("saveSettings");
  }
};
$("sWeather").onchange = e => setValues({ weatherEnabled: e.target.checked });
$("sAperture").onchange = e => { if (isFinite(+e.target.value) && +e.target.value > 0) setValues({ apertureMm: +e.target.value }); };
$("sFocal").onchange = e => { if (isFinite(+e.target.value) && +e.target.value > 0) setValues({ focalLengthMm: +e.target.value }); };
$("sEyepieces").onchange = e => setValues({ eyepieces: e.target.value });
$("sSky").onchange = e => setValues({ skyInput: e.target.value });
$("useAtlasSky").onclick = () => command("useAtlasSky");
// Unticking Sun protection asks for a solar filter first, so the box shows the server's answer, not the click.
$("sSun").onchange = e => { const on = e.target.checked; e.target.checked = S.settings.sunProtection; setValues({ sunProtection: on }); };
$("sLimitStops").onchange = e => setValues({ stopAtAltitudeLimits: e.target.checked });
$("sAlignCheck").onchange = e => setValues({ checkAlignmentStars: e.target.checked });
$("sTiles").onchange = e => { setValues({ mapTilesEnabled: e.target.checked }); map.refresh(); };
$("clearHorizon").onclick = () => command("clearHorizon");
$("sSatellites").onchange = e => setValues({ satellitesEnabled: e.target.checked });
$("sAircraft").onchange = e => setValues({ aircraftEnabled: e.target.checked });
$("sAcSource").onchange = e => setValues({ aircraftSource: e.target.value });
$("sAcUrl").onchange = e => setValues({ aircraftReceiverUrl: e.target.value });
$("sAcLookups").onchange = e => setValues({ aircraftLookupsEnabled: e.target.checked });
$("sAcRadius").onchange = e => { const v = +e.target.value; if (isFinite(v)) setValues({ aircraftRadiusKm: v }); };
$("sFollowRate").onchange = e => { const v = +e.target.value; if (isFinite(v)) setValues({ followMaxRate: v }); };

// Log
async function loadLog() {
  try {
    const log = await api("log");
    $("logList").innerHTML = log.map(l => `<li class="${l.isError ? "err" : ""}"><span class="t mono">${esc(l.time)}</span><span>${esc(l.message)}</span></li>`).join("");
  } catch (e) { fail(e); }
}

// --- satellites and aircraft ---------------------------------------------------------------------

const utc = s => s ? new Date(/[zZ]|[+-]\d\d:\d\d$/.test(s) ? s : s + "Z") : null;
const clock = d => d.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit", second: "2-digit", hour12: false });
const clockShort = d => d.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit", hour12: false });
function inTime(ms) {
  const s = Math.round(ms / 1000);
  if (s < 60) return `${s} s`;
  const m = Math.round(s / 60);
  return m < 90 ? `${m} min` : `${Math.floor(m / 60)} h ${String(m % 60).padStart(2, "0")}`;
}
/** Satellite passes can be followed from 30 minutes before they start (the telescope goes to meet it and waits). */
const FOLLOW_AHEAD_MS = 30 * 60000;

/** Why Follow can't be pressed now, or null. */
function followBlock() {
  if (!S || !S.telescope.connected) return "Connect to the telescope first";
  if (S.telescope.followUnsupported) return S.telescope.followUnsupported;
  return null;
}
function followButton(id, extraBlock) {
  const following = S && S.telescope.following && S.telescope.followTargetId === id;
  if (following) return `<button data-stop="1" title="Stop following and go back to tracking the stars">Stop</button>`;
  const why = extraBlock || followBlock();
  return `<button data-follow="${esc(id)}" ${why ? "disabled" : ""} title="${esc(why || "Point the telescope at it and follow it")}">Follow</button>`;
}
function follow(id) {
  api("desk/follow", { id }).then(report).catch(fail);
}
function stopFollowing() { api("desk/follow/stop", {}).then(report).catch(fail); }
$("followStop").onclick = stopFollowing;
document.addEventListener("click", e => {
  const b = e.target.closest("button[data-follow], button[data-stop]");
  if (b) { e.stopPropagation(); if (b.dataset.stop) stopFollowing(); else follow(b.dataset.follow); return; }
  const tr = e.target.closest("table.movers tbody tr[data-id]");
  if (tr) pickMover(tr.dataset.id, tr.dataset.name);
}, true);

let lastPassesSeq = null, lastFollowing = null, lastMoverOptions = null;
function renderMovers() {
  const m = S.movers, t = S.telescope;
  setText("satStatus", m.satelliteStatus);
  if (m.satellitePassesSeq !== lastPassesSeq) { lastPassesSeq = m.satellitePassesSeq; if (openPage === "satellites") loadSatellites(); }
  $("acOff").hidden = m.aircraftEnabled;
  $("acOn").hidden = !m.aircraftEnabled;
  setText("acStatus", m.aircraftStatus);
  const followKey = t.following + "|" + t.followTargetId + "|" + t.connected + "|" + t.followUnsupported;
  if (followKey !== lastFollowing) {
    lastFollowing = followKey;
    if (openPage === "satellites") renderSatellites();
    if (openPage === "aircraft") renderAircraft();
    renderMoverCard();
  }
  const moverOptions = opts.satellites + "|" + (opts.aircraft && m.aircraftEnabled);
  if (moverOptions !== lastMoverOptions) { lastMoverOptions = moverOptions; loadSkyMovers(); }
  sky.setFollow(t.following ? t.followTargetId : null, selectedMover && selectedMover.id);
}

// Satellites page
let passes = [];
async function loadSatellites() {
  try {
    const r = await api("desk/satellites");
    passes = r.passes;
    setText("satStatus", r.status);
    renderSatellites();
  } catch (e) { fail(e); }
}
/** "−3.4" or "~2.1" (a guess from its size or kind). */
const fmtMag = (m, estimated) => (estimated ? "~" : "") + m.toFixed(1).replace("-", "−");
/** How a satellite of this magnitude looks to the eye under a reasonably dark sky. */
const magHint = m => m <= 1 ? "bright, easy to see" : m <= 3.5 ? "easy to see by eye" : m <= 5 ? "faint: needs a dark sky" : m <= 7 ? "binoculars" : "telescope only";
function renderSatellites() {
  const now = Date.now(), visibleOnly = $("satVisible").checked, followableOnly = $("satFollowable").checked;
  const minAlt = +$("satMinAlt").value || 0, name = $("satName").value.trim().toLowerCase();
  const rows = passes.filter(p => (!visibleOnly || p.visible) && (!followableOnly || p.followable) && p.peakAltDeg >= minAlt &&
    (!name || p.name.toLowerCase().includes(name) || (p.info && p.info.what.toLowerCase().includes(name)))).slice(0, 300);
  const following = S && S.telescope.following ? S.telescope.followTargetId : null;
  $("satTable").tBodies[0].innerHTML = rows.map(p => {
    const start = utc(p.startUtc), peak = utc(p.peakUtc), end = utc(p.endUtc), up = start <= now;
    const starts = up ? `<b>now</b><br><span class="muted">until ${clockShort(end)}</span>` : `${clockShort(start)}<br><span class="muted">in ${inTime(start - now)}</span>`;
    const vis = p.visible ? `${clockShort(utc(p.visibleFromUtc))}-${clockShort(utc(p.visibleToUtc))}` : "-";
    const mag = p.visible && p.peakMagnitude != null
      ? `<br><span class="muted" title="Brightest magnitude on this pass (smaller is brighter): ${magHint(p.peakMagnitude)}${p.magnitudeEstimated ? ". A rough guess: its brightness isn't in the magnitude list" : ""}">mag ${fmtMag(p.peakMagnitude, p.magnitudeEstimated)}</span>` : "";
    const issue = p.fullyFollowable ? "None" : p.followable ? "Partly" : "TooFast";
    const tooEarly = start - now > FOLLOW_AHEAD_MS ? `It starts in ${inTime(start - now)}: Follow becomes available 30 minutes before` : null;
    return `<tr data-id="${esc(p.id)}" data-name="${esc(p.name)}" class="${p.id === following && start - now < FOLLOW_AHEAD_MS && !passes.some(q => q.id === p.id && q.startUtc < p.startUtc && utc(q.endUtc) > now) ? "following" : ""}">
      <td class="sat" title="${esc(p.info ? p.info.launch + "\n" + p.info.orbit : "")}">${esc(p.name)}${p.info ? `<br><span class="muted small">${esc(p.info.what)}</span>` : ""}</td><td>${starts}</td>
      <td title="Rises in the ${compassPoint(p.startAzDeg)}, highest at ${clockShort(peak)}, sets in the ${compassPoint(p.endAzDeg)}">${p.peakAltDeg.toFixed(0)}° ${compassPoint(p.peakAzDeg)}<br><span class="muted">${compassPoint(p.startAzDeg)} → ${compassPoint(p.endAzDeg)}</span></td>
      <td>${esc(vis)}${mag}</td>
      <td class="why issue-${issue}">${esc(p.followText)}</td><td>${p.followable ? followButton(p.id, tooEarly) : ""}</td></tr>`;
  }).join("") || `<tr><td colspan="6" class="muted">${passes.length ? "No passes match." : "No passes yet."}</td></tr>`;
}
["satVisible", "satFollowable", "satMinAlt", "satName"].forEach(id => $(id).addEventListener("input", renderSatellites));
$("satRefresh").onclick = () => api("desk/satellites/refresh", {}).then(report).catch(fail);
setInterval(() => { if (openPage === "satellites") renderSatellites(); }, 15000);
setInterval(() => { if (openPage === "satellites") loadSatellites(); }, 120000);

// Aircraft page
let aircraft = [];
async function loadAircraft() {
  try {
    const r = await api("desk/aircraft");
    aircraft = r.aircraft;
    setText("acStatus", r.status);
    renderAircraft();
    renderMoverCard();
  } catch (e) { fail(e); }
}
const feet = m => Math.round(m / 0.3048 / 100) * 100;
function renderAircraft() {
  const followableOnly = $("acFollowable").checked, low = $("acLow").checked;
  const following = S && S.telescope.following ? S.telescope.followTargetId : null;
  const rows = aircraft.filter(a => a.id === following || (followableOnly ? a.canFollowNow : low || !["TooLow", "BelowHorizon", "BehindSkyline"].includes(a.issueNow)));
  $("acTable").tBodies[0].innerHTML = rows.map(a => `<tr data-id="${esc(a.id)}" data-name="${esc(a.name)}" class="${a.id === following ? "following" : a.altDeg < 0 ? "low" : ""}">
      <td class="sat" title="${esc(a.about ? aircraftLines(a.about, a.type).join("\n") : "")}">${esc(a.name)}${a.about && (a.about.route || a.about.flight) ? `<br><span class="muted small">${esc(a.about.route ? a.about.route + (a.about.routeDoubtful ? " (?)" : "") : a.about.flight)}</span>` : ""}</td>
      <td title="${esc(a.type || "")}">${esc((a.about && a.about.model) || a.type || "")}</td><td class="num">${a.rangeKm.toFixed(1)} km</td>
      <td class="num" title="${a.heightIsGps ? "GPS height" : "Pressure altitude (less exact)"}">${feet(a.heightM).toLocaleString()} ft</td>
      <td class="num">${a.altDeg.toFixed(1)}°</td><td class="num">${a.azDeg.toFixed(0)}° ${compassPoint(a.azDeg)}</td>
      <td class="num issue-${esc(a.issueNow === "TooFast" ? "TooFast" : "x")}">${a.rateNowDegPerSec.toFixed(2)}°/s</td>
      <td class="why issue-${esc(a.issueNow)}">${esc(a.followText)}</td><td>${a.canFollowNow || a.id === following ? followButton(a.id) : ""}</td></tr>`).join("")
    || `<tr><td colspan="9" class="muted">${aircraft.length ? "None match: try Low ones too." : "No aircraft around yet."}</td></tr>`;
}
["acFollowable", "acLow"].forEach(id => $(id).addEventListener("input", renderAircraft));
$("acEnable").onclick = async () => {
  await setValues({ aircraftEnabled: true });
  if (!opts.aircraft) { opts.aircraft = true; applyOptions(); }
  setTimeout(loadAircraft, 2500);
};
setInterval(() => { if (openPage === "aircraft" && S && S.movers.aircraftEnabled) loadAircraft(); }, 3000);

// The sky: satellites above the horizon and the aircraft around, every few seconds.
async function loadSkyMovers() {
  if (!S || !(opts.satellites || (opts.aircraft && S.movers.aircraftEnabled))) { sky.setMovers(null); return; }
  try { sky.setMovers(await api("desk/sky/movers?aircraft=" + !!(opts.aircraft && S.movers.aircraftEnabled))); }
  catch (e) { /* the sky simply shows none */ }
}
setInterval(loadSkyMovers, 5000);

// Star party: the other telescopes on this server that share their activity, while this one shares too.
let lastSharing = null;
async function loadOthers() {
  if (!S) return;
  let r;
  try { r = await api("desk/sky/others"); } catch (e) { return; }
  sky.setOthers(r.sharing ? r.telescopes : null);
  const names = r.telescopes.map(t => t.name);
  setText("shareNote", !r.sharing ? (r.others ? `${r.others} other telescope${r.others > 1 ? "s" : ""} on this server. Turn this on to see the ones that share, and be seen by them.`
      : "Telescopes added to this server can see each other while they all share.")
    : !r.others ? "No other telescopes on this server yet."
    : names.length ? `Sharing with ${names.join(", ")}.` : `None of the ${r.others} other telescope${r.others > 1 ? "s" : ""} here share yet.`);
}
$("shareActivity").onchange = e => setValues({ shareActivity: e.target.checked }).then(loadOthers);
setInterval(loadOthers, 1500);

/** Another telescope picked in the sky: what it is on (to GoTo it too), or where it points. */
function pickOther(id) {
  const o = sky.others.find(x => x.id === id);
  if (!o) return;
  if (o.onId && /^(sat|ac):/.test(o.onId)) pickMover(o.onId, o.onName);
  else if (o.onId) pickObject(o.onId);
  else sky.lookAtOther(id);
}

// A satellite or aircraft picked in the sky or a list: a card with Follow.
let selectedMover = null;
function pickMover(id, name) {
  selectedMover = { id, name: name || id };
  const p = passes.find(x => x.id === id);
  if (!sky.lookAtMover(id) && p) {
    // Not up now: look where it rises.
    opts.follow = false; applyOptions(); sky.lookAt(10, p.startAzDeg);
  }
  renderMoverCard();
  sky.setFollow(S && S.telescope.following ? S.telescope.followTargetId : null, id);
}
/** What an aircraft is and where it flies (from adsbdb, when looked up): "Aircraft: Airbus A320neo", the flight, the route. */
function aircraftLines(about, typeCode) {
  const model = about && about.model ? about.model + (typeCode && !about.model.includes(typeCode) ? ` (${typeCode})` : "") : typeCode;
  return [model ? `Aircraft: ${model}` : "Aircraft", about && about.flight, about && about.operator && `Registered to ${about.operator}`,
    about && about.route && `${about.route}${about.routeDoubtful ? " (may be out of date: it is off this route)" : ""}`].filter(Boolean);
}
function renderMoverCard() {
  const card = $("moverCard");
  $("selCard").hidden = !!selectedMover || !(S && S.selected);
  syncInfo();
  if (!selectedMover) { card.hidden = true; return; }
  const id = selectedMover.id, mover = (sky.movers || []).find(m => m.id === id), now = sky.moverNow(id);
  const ac = aircraft.find(a => a.id === id), nowMs = Date.now();
  const pass = passes.find(p => p.id === id && utc(p.endUtc) > nowMs);
  const info = (mover && mover.info) || (pass && pass.info);
  const about = (ac && ac.about) || (mover && mover.about);
  const lines = [];
  if (info) lines.push(info.what);
  else if (ac || (mover && mover.kind === "aircraft")) lines.push(...aircraftLines(about, ac && ac.type));
  if (now) lines.push(`Alt ${now.alt.toFixed(1)}°  Az ${now.az.toFixed(1)}° ${compassPoint(now.az)}`);
  if (now && mover && mover.magnitude != null) lines.push(`Now mag ${fmtMag(mover.magnitude, mover.magnitudeEstimated)}: ${magHint(mover.magnitude)}`);
  if (ac) {
    lines.push(`${ac.rangeKm.toFixed(1)} km away, ${feet(ac.heightM).toLocaleString()} ft, ${Math.round(ac.speedKmh)} km/h`);
    lines.push(ac.followText);
  } else if (pass) {
    const start = utc(pass.startUtc);
    lines.push(start <= nowMs ? `Pass now, until ${clockShort(utc(pass.endUtc))}; highest ${pass.peakAltDeg.toFixed(0)}° at ${clockShort(utc(pass.peakUtc))}`
      : `Next pass ${clock(start)} (in ${inTime(start - nowMs)}), highest ${pass.peakAltDeg.toFixed(0)}° in the ${compassPoint(pass.peakAzDeg)}`);
    lines.push(pass.visible ? `Visible ${clockShort(utc(pass.visibleFromUtc))}-${clockShort(utc(pass.visibleToUtc))}` +
      (pass.peakMagnitude != null ? `, up to mag ${fmtMag(pass.peakMagnitude, pass.magnitudeEstimated)} (${magHint(pass.peakMagnitude)})` : "")
      : "Not lit up against a dark sky on this pass.");
    lines.push(pass.followText);
  } else if (mover) {
    lines.push({ None: "The telescope can follow it now.", TooFast: "Too fast for the telescope now." }[mover.issue] || "");
  }
  // Which eyepiece: for where it is now if up, else for the highest point of its next pass.
  const eyepiece = (now && mover && mover.eyepiece) || (ac && ac.eyepiece) || (pass && pass.eyepiece && `At its highest: ${pass.eyepiece}`);
  if (eyepiece) lines.push(`Eyepiece: ${eyepiece}`);
  if (info) lines.push(info.launch, info.orbit);
  const following = S && S.telescope.following && S.telescope.followTargetId === id;
  const tooEarly = !now && pass && utc(pass.startUtc) - nowMs > FOLLOW_AHEAD_MS ? "Follow becomes available 30 minutes before the pass" : null;
  const gone = !now && !pass && !ac ? "No longer listed" : null;
  const why = following ? null : gone || tooEarly || followBlock();
  card.hidden = false;
  setText("moverTitle", (mover && mover.name) || (ac && ac.name) || (pass && pass.name) || selectedMover.name);
  setText("moverDetails", lines.filter(Boolean).join("\n"));
  const b = $("moverFollow");
  b.textContent = following ? "Stop following" : "Follow";
  b.disabled = !!why;
  b.title = why || (following ? "Stop following and go back to tracking the stars" : "Point the telescope at it and follow it");
}
$("moverFollow").onclick = () => {
  if (!selectedMover) return;
  if (S.telescope.following && S.telescope.followTargetId === selectedMover.id) stopFollowing(); else follow(selectedMover.id);
};
function closeMoverCard() {
  if (!selectedMover) return;
  selectedMover = null;
  renderMoverCard();
  sky.setFollow(S && S.telescope.following ? S.telescope.followTargetId : null, null);
}
$("moverClose").onclick = closeMoverCard;
setInterval(() => { if (selectedMover) renderMoverCard(); }, 1000);

// --- Info: more about the selected object, satellite or aircraft, looked up on the web -------------

// The Info card sits below the object's (or satellite's, aircraft's) card and follows the selection while open.
let infoFor = null, infoSeq = 0;
const infoTarget = () => selectedMover ? selectedMover.id : S && S.selected ? S.selected.id : null;
const safeUrl = u => typeof u === "string" && /^https:\/\//i.test(u) ? u : null;
const link = (u, text) => safeUrl(u) ? `<a href="${esc(u)}" target="_blank" rel="noopener noreferrer">${esc(text)}</a>` : esc(text);

function showInfo(id) {
  infoFor = id;
  const seq = ++infoSeq;
  $("infoCard").hidden = false;
  $("infoBody").innerHTML = `<p class="note">Looking it up on the web…</p>`;
  markInfoButtons();
  api("desk/object-info?id=" + encodeURIComponent(id))
    .then(info => { if (seq === infoSeq) renderInfo(info); })
    .catch(e => { if (seq === infoSeq && !(e instanceof AuthError)) renderInfo({ found: false, message: e.message || String(e), facts: [], sources: [] }); });
}
function renderInfo(info) {
  const img = info.image && /^data:image\//.test(info.image.dataUri) ? info.image : null;
  const facts = info.facts || [], sources = info.sources || [];
  let html = info.title ? `<h2>${esc(info.title)}</h2>` : "";
  if (info.description) html += `<p class="desc">${esc(cap(info.description))}</p>`;
  if (img) html += `<figure><img src="${esc(img.dataUri)}" alt="${esc(info.title || "")}"><figcaption>${link(img.creditUrl, img.credit)}</figcaption></figure>`;
  if (info.summary) html += `<p class="summary">${esc(info.summary)}</p>`;
  if (facts.length) html += `<dl class="model">${facts.map(f => `<dt>${esc(f.name)}</dt><dd>${esc(f.value)}</dd>`).join("")}</dl>`;
  if (info.message) html += `<p class="note">${esc(info.message)}</p>`;
  if (sources.length) html += `<p class="sources">From ${sources.map(x => link(x.url, x.name)).join(", ")}${info.summary ? ". Wikipedia text is CC BY-SA" : ""}.</p>`;
  $("infoBody").innerHTML = html;
}
function closeInfo() {
  infoFor = null; infoSeq++;
  $("infoCard").hidden = true;
  markInfoButtons();
}
/** Keeps the Info card on what is selected: follows a new selection, closes when nothing is. */
function syncInfo() {
  if (!infoFor) return;
  const id = infoTarget();
  if (!id) closeInfo();
  else if (id !== infoFor) showInfo(id);
}
function markInfoButtons() {
  for (const b of [$("selInfo"), $("moverInfo")]) b.classList.toggle("on", !!infoFor);
}
function toggleInfo() {
  const id = infoTarget();
  if (!id || infoFor === id) closeInfo(); else showInfo(id);
}
$("selInfo").onclick = toggleInfo;
$("moverInfo").onclick = toggleInfo;
$("infoClose").onclick = closeInfo;

// --- sky and map -------------------------------------------------------------------------------

const sky = new SkyView({
  back: $("skyBack"), gl: $("skyGl"), front: $("skyFront"), area: $("skyArea"), api,
  onLoaded: () => { $("skyLoading").hidden = true; },
  onSelect: id => id.startsWith("scope:") ? pickOther(id.slice(6)) : /^(sat|ac):/.test(id) ? pickMover(id) : pickObject(id),
  onContext: showSkyMenu,
  onFollowChanged: follow => { opts.follow = follow; applyOptions(); },
});

const map = new MiniMap($("map"), $("mapCanvas"), {
  tileUrl: (z, x, y) => `api/desk/tiles/${z}/${x}/${y}?k=${encodeURIComponent(KEY)}`,
  onSize: size => setValues({ mapSize: size }),
  onPick: (lat, lon) => {
    const moved = MiniMap.distanceM(S.site.latitudeDeg, S.site.longitudeDeg, lat, lon);
    let message = `Set your observing location to ${lat.toFixed(6)}, ${lon.toFixed(6)}?\n\nThat is ${MiniMap.formatDistance(moved)} from the saved location. ` +
      `Elevation stays at ${Math.round(S.site.elevationM)} m (change it in Settings).`;
    if (S.telescope.connected && moved > 1000) message += "\n\nThe telescope is connected: after moving the location this far, align on a star again so GoTo stays accurate.";
    if (confirm(message)) api("desk/location", { latitude: lat, longitude: lon }).then(report).then(() => map.clearPending()).catch(fail);
  },
});

// Right-click on the sky: slew to / align on the object under the cursor, or look there.
function showSkyMenu(e) {
  if (!S) return;
  const menu = $("ctx");
  const connected = S.telescope.connected;
  const problem = alt => alt < S.settings.minGotoAltitude ? `below the lowest GoTo altitude (${S.settings.minGotoAltitude}°)`
    : alt > S.settings.maxGotoAltitude ? `above the highest GoTo altitude (${S.settings.maxGotoAltitude}°)` : null;
  const items = [];
  const item = (label, enabled, tip, action) => items.push({ label, enabled, tip, action });
  let head, info;
  if (e.other) {
    const o = e.other, limit = problem(e.altNow), mover = o.onId && /^(sat|ac):/.test(o.onId);
    head = o.name;
    info = `${o.doing || o.state}   Alt ${e.altNow.toFixed(1)}°  Az ${e.azNow.toFixed(1)}° ${compassPoint(e.azNow)}`;
    const why = !connected ? "Connect to the telescope first" : limit ? cap(limit) : null;
    if (mover) {
      const block = followBlock();
      item(`Follow ${o.onName}`, !block, block || "Point this telescope at it too and follow it", () => follow(o.onId));
    } else if (o.onId) {
      item(`Slew to ${o.onName}`, !why, why || "Select it and GoTo it with this telescope", () => api("desk/goto-object", { id: o.onId }).then(report).catch(fail));
    }
    item(o.onId ? "Slew to exactly where it points" : "Slew to where it points", !why, why || `Point this telescope where ${o.name} points`,
      () => api("desk/slew-to", { raHours: o.raHours, decDeg: o.decDeg }).then(report).catch(fail));
    items.push(null);
    if (o.onId) item(mover ? "Details" : `Select ${o.onName}`, true, null, () => mover ? pickMover(o.onId, o.onName) : pickObject(o.onId));
    item("Look at it", true, null, () => sky.lookAtOther(o.id));
  } else if (e.mover) {
    const m = e.mover, why = followBlock(), following = S.telescope.following && S.telescope.followTargetId === m.id;
    head = m.name;
    info = `${m.kind === "aircraft" ? "Aircraft" : "Satellite"}   Alt ${e.altNow.toFixed(1)}°  Az ${e.azNow.toFixed(1)}° ${compassPoint(e.azNow)}`;
    if (following) item("Stop following", true, null, stopFollowing);
    else item(`Follow ${m.name}`, !why, why || "Point the telescope at it and follow it", () => follow(m.id));
    items.push(null);
    item("Details", true, null, () => pickMover(m.id, m.name));
  } else if (e.object) {
    const o = e.object, limit = problem(e.altNow);
    head = o.name; info = `${o.type}   Alt ${e.altNow.toFixed(1)}°  Az ${e.azNow.toFixed(1)}° ${compassPoint(e.azNow)}`;
    item(`Slew to ${o.shortName}`, connected && !limit, !connected ? "Connect to the telescope first" : limit ? cap(limit) : "Select this object and GoTo it",
      () => api("desk/goto-object", { id: o.id }).then(report).catch(fail));
    item(`Align on ${o.shortName} (centred in the eyepiece)`, connected && e.altNow > 0,
      !connected ? "Connect to the telescope first" : e.altNow <= 0 ? "Below the horizon" : "It is centred in the eyepiece now: sync the telescope's pointing on it",
      () => api("desk/align-on", { id: o.id }).then(report).catch(fail));
    items.push(null);
    item("Select", true, null, () => pickObject(o.id));
    item("Look at it", true, null, () => sky.lookAtObject(o.id));
  } else {
    const limit = problem(e.altNow);
    head = `RA ${formatHours(e.ra)}  Dec ${formatDegrees(e.dec)}`;
    info = `Alt ${e.altNow.toFixed(1)}°  Az ${e.azNow.toFixed(1)}° ${compassPoint(e.azNow)}`;
    item("Slew here", connected && !limit, !connected ? "Connect to the telescope first" : limit ? cap(limit) : "Point the telescope at this spot",
      () => api("desk/slew-to", { raHours: e.ra, decDeg: e.dec }).then(report).catch(fail));
    item("Look here", true, null, () => { opts.follow = false; applyOptions(); sky.lookAt(e.alt, e.az); });
  }
  menu.innerHTML = `<div class="head">${esc(head)}</div><div class="info">${esc(info)}</div><hr>` + items.map((it, i) => it === null ? "<hr>"
    : `<button data-i="${i}" ${it.enabled ? "" : "disabled"} title="${esc(it.tip || "")}">${esc(it.label)}</button>`).join("");
  menu.querySelectorAll("button").forEach(b => b.onclick = () => { menu.hidden = true; items[+b.dataset.i].action(); });
  menu.hidden = false;
  menu.style.left = Math.min(e.clientX, innerWidth - menu.offsetWidth - 6) + "px";
  menu.style.top = Math.min(e.clientY, innerHeight - menu.offsetHeight - 6) + "px";
}

function compassPoint(az) {
  return ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"][Math.round(((az % 360) + 360) % 360 / 22.5) % 16];
}
function formatHours(h) {
  h = ((h % 24) + 24) % 24;
  const s = Math.round(h * 36000) / 10, hh = Math.floor(s / 3600), mm = Math.floor((s - hh * 3600) / 60), ss = s - hh * 3600 - mm * 60;
  return `${String(hh).padStart(2, "0")}h ${String(mm).padStart(2, "0")}m ${ss.toFixed(1).padStart(4, "0")}s`;
}
function formatDegrees(d) {
  const sign = d < 0 ? "-" : "+", a = Math.abs(d), s = Math.round(a * 3600), dd = Math.floor(s / 3600), mm = Math.floor((s - dd * 3600) / 60), ss = s - dd * 3600 - mm * 60;
  return `${sign}${String(dd).padStart(2, "0")}° ${String(mm).padStart(2, "0")}′ ${String(ss).padStart(2, "0")}″`;
}

// --- start -----------------------------------------------------------------------------------------

if (!KEY) $("auth").hidden = false;
applyOptions();
setLeftCollapsed(localStorage.getItem("cmLeftCollapsed") === "1");
addEventListener("resize", () => sky.resize());
sky.load().catch(fail);
connectEvents();
