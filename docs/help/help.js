// OpenGoTo help: search, the contents highlight, night mode and the clips.
(() => {
  "use strict";
  // Raise after re-filming: the files keep their names, so without it browsers keep the old ones.
  const MEDIA_VERSION = 1;

  const $ = id => document.getElementById(id);
  const articles = [...document.querySelectorAll("article")];
  const tocLinks = [...document.querySelectorAll(".toc a")];
  const reducedMotion = matchMedia("(prefers-reduced-motion: reduce)").matches;

  // --- night mode ---------------------------------------------------------------------------------
  $("nightBtn").onclick = () => {
    const on = document.documentElement.classList.toggle("night");
    localStorage.setItem("ogHelpNight", on ? "1" : "0");
  };

  // --- clips: a <figure class="clip" data-clip="name"> becomes a silent looping video ---------------
  // It plays while on screen and pauses off it, so only the clips being watched download. A click
  // pauses or resumes; with reduced motion asked for, it never starts by itself.
  const watcher = "IntersectionObserver" in window ? new IntersectionObserver(entries => {
    for (const e of entries) {
      const v = e.target.querySelector("video");
      if (e.isIntersecting && !v.dataset.userPaused && !reducedMotion) v.play().catch(() => {});
      else if (!e.isIntersecting) v.pause();
    }
  }, { threshold: 0.6 }) : null;
  for (const fig of document.querySelectorAll("figure.clip")) {
    const name = fig.dataset.clip;
    const caption = fig.querySelector("figcaption");
    const frame = document.createElement("div");
    frame.className = "clip-frame paused";
    frame.innerHTML = `<video muted loop playsinline preload="none" poster="media/${name}.webp?v=${MEDIA_VERSION}">` +
      `<source src="media/${name}.mp4?v=${MEDIA_VERSION}" type="video/mp4"></video><span class="clip-play" aria-hidden="true"></span>`;
    const video = frame.querySelector("video");
    if (caption) video.setAttribute("aria-label", caption.textContent);
    if (reducedMotion) video.controls = true;
    video.addEventListener("play", () => frame.classList.remove("paused"));
    video.addEventListener("pause", () => frame.classList.add("paused"));
    frame.addEventListener("click", () => {
      if (reducedMotion) return;
      if (video.paused) { delete video.dataset.userPaused; video.play().catch(() => {}); }
      else { video.dataset.userPaused = "1"; video.pause(); }
    });
    fig.insertBefore(frame, caption);
    if (watcher) watcher.observe(fig);
  }

  // --- search: shows only the articles with every word typed, and marks the words ------------------
  const original = new Map(articles.map(a => [a, a.innerHTML]));
  const words = q => q.toLowerCase().split(/\s+/).filter(w => w.length > 1);
  function search(q) {
    const ws = words(q);
    let shown = 0;
    for (const a of articles) {
      a.innerHTML = original.get(a);
      const hay = (a.textContent + " " + (a.dataset.keywords || "")).toLowerCase();
      const match = ws.every(w => hay.includes(w));
      a.hidden = !match;
      if (match) { shown++; if (ws.length) mark(a, ws); }
    }
    for (const l of tocLinks) l.classList.toggle("hidden", ws.length > 0 && $(l.hash.slice(1))?.hidden);
    $("noMatch").hidden = shown > 0;
    rewireClips();
  }
  function mark(root, ws) {
    const re = new RegExp("(" + ws.map(w => w.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")).join("|") + ")", "gi");
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, {
      acceptNode: n => n.parentElement.closest("figure, code") ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT });
    const nodes = [];
    while (walker.nextNode()) nodes.push(walker.currentNode);
    for (const n of nodes) {
      if (!re.test(n.nodeValue)) continue;
      re.lastIndex = 0;
      const span = document.createElement("span");
      span.innerHTML = n.nodeValue.replace(/[&<>]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" })[c]).replace(re, "<mark>$1</mark>");
      n.replaceWith(...span.childNodes);
    }
  }
  // Restoring an article's HTML replaces its clip elements: hook the new ones up again.
  function rewireClips() {
    for (const frame of document.querySelectorAll(".clip-frame")) {
      const fig = frame.parentElement, video = frame.querySelector("video");
      if (video.dataset.wired) continue;
      video.dataset.wired = "1";
      video.addEventListener("play", () => frame.classList.remove("paused"));
      video.addEventListener("pause", () => frame.classList.add("paused"));
      frame.addEventListener("click", () => video.paused ? video.play().catch(() => {}) : video.pause());
      if (watcher) watcher.observe(fig);
    }
  }
  for (const f of document.querySelectorAll(".clip-frame video")) f.dataset.wired = "1";
  let timer;
  $("q").addEventListener("input", e => { clearTimeout(timer); timer = setTimeout(() => search(e.target.value), 150); });
  $("q").addEventListener("keydown", e => {
    if (e.key === "Escape") { e.target.value = ""; search(""); }
    if (e.key === "Enter") { const first = articles.find(a => !a.hidden); if (first) first.scrollIntoView(); }
  });

  // --- the contents: highlight the article being read ---------------------------------------------
  if ("IntersectionObserver" in window) {
    const seen = new IntersectionObserver(entries => {
      for (const e of entries) if (e.isIntersecting) {
        for (const l of tocLinks) l.classList.toggle("current", l.hash === "#" + e.target.id);
      }
    }, { rootMargin: "-80px 0px -70% 0px" });
    articles.forEach(a => seen.observe(a));
  }
  // An address like help/#aligning, from the app's ? button: clear any search so the article shows.
  window.addEventListener("hashchange", () => { if ($("q").value) { $("q").value = ""; search(""); } });
})();
