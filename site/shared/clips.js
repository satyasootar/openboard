// Plays the shared motion clips (shared/clips/<name>-<light|dark>.mp4) on any
// site version. Markup:
//
//   <video data-clip="board" muted loop playsinline></video>
//
// data-clip-theme="dark" or "light" picks a variant; without it the page's
// color scheme decides, and the clip follows when it changes. A clip plays only
// while it is on screen; with reduced motion it shows its still and never plays.
(() => {
  const base = document.currentScript.src.replace(/clips\.js.*$/, "clips/");
  const dark = matchMedia("(prefers-color-scheme: dark)");
  const still = matchMedia("(prefers-reduced-motion: reduce)");
  const videos = [...document.querySelectorAll("video[data-clip]")];
  const themeOf = (v) => v.dataset.clipTheme || document.documentElement.dataset.theme || (dark.matches ? "dark" : "light");

  const load = (v) => {
    const file = `${base}${v.dataset.clip}-${themeOf(v)}`;
    if (v.dataset.loaded === file) return;
    v.dataset.loaded = file;
    v.poster = `${file}.jpg`;
    if (!v.getAttribute("aria-label")) v.setAttribute("aria-label", v.dataset.clipLabel || "");
    if (still.matches) {
      v.removeAttribute("src");
      v.load();
      return;
    }
    v.src = `${file}.mp4`;
    if (v.dataset.visible) v.play().catch(() => {});
  };

  const seen = new IntersectionObserver((entries) => {
    for (const { target: v, isIntersecting } of entries) {
      if (isIntersecting) {
        v.dataset.visible = "1";
        if (!still.matches) v.play().catch(() => {});
      } else {
        delete v.dataset.visible;
        v.pause();
      }
    }
  }, { rootMargin: "120px" });

  for (const v of videos) {
    v.muted = true;
    v.loop = true;
    v.playsInline = true;
    v.preload = "metadata";
    load(v);
    seen.observe(v);
  }
  const reload = () => videos.forEach(load);
  dark.addEventListener("change", reload);
  still.addEventListener("change", reload);
  // A page that sets data-theme on <html> calls this after changing it.
  window.refreshClips = reload;
})();
