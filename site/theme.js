// The theme editor from the app, working on the page: the same math as ThemeEditor.swift and
// SpaceTheme.swift, drawn over a small OpenBoard window that wears the result.
(() => {
  const root = document.getElementById("theme-stage");
  if (!root) return;
  const mini = document.getElementById("mini");
  const bg = mini.querySelector(".mini-bg");
  const grainLayer = mini.querySelector(".mini-grain");
  const field = document.getElementById("field");
  const canvas = document.getElementById("dots");
  const wave = document.getElementById("wave");
  const thumb = document.getElementById("thumb");
  const dial = document.getElementById("dial");
  const addButton = document.getElementById("add");
  const removeButton = document.getElementById("remove");
  const swatches = document.getElementById("swatches");
  const modeButtons = [...root.querySelectorAll("[data-mode]")];
  const systemDark = matchMedia("(prefers-color-scheme: dark)");

  const PRESETS = [
    ["#E5484D", "#F76B15", "#FFC53D", "#46A758", "#12A594", "#0090FF", "#3E63DD", "#8E4EC6", "#D6409F"],
    ["#F4C2C2", "#F8D5B5", "#F6E7A8", "#C8E6C0", "#B8E3DC", "#BBD8F2", "#C9C8F2", "#DCC6EE", "#F1C4DD"],
    ["#FFFFFF", "#E4E4E4", "#C4C4C4", "#9C9C9C", "#747474", "#4E4E4E", "#2C2C2C", "#000000"],
  ];

  const state = {
    handles: [{ h: 0.71, s: 0.5, b: 0.9 }, { h: 0.8, s: 0.38, b: 0.9 }],
    selected: 0,
    mode: "light",
    intensity: 0.6,
    grain: 0.3,
    page: 0,
  };

  // Color math -----------------------------------------------------------------
  const rgb = ({ h, s, b }) => {
    const i = Math.floor(h * 6), f = h * 6 - i, p = b * (1 - s), q = b * (1 - f * s), t = b * (1 - (1 - f) * s);
    return [[b, t, p], [q, b, p], [p, b, t], [p, q, b], [t, p, b], [b, p, q]][((i % 6) + 6) % 6].map((v) => Math.round(v * 255));
  };
  const css = (c, a = 1) => `rgba(${rgb(c).join(", ")}, ${a})`;
  const hsbOf = (hex) => {
    const n = parseInt(hex.slice(1), 16);
    const [r, g, b] = [(n >> 16) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255];
    const max = Math.max(r, g, b), d = max - Math.min(r, g, b);
    let h = 0;
    if (d) h = max === r ? ((g - b) / d) % 6 : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
    return { h: ((h / 6) + 1) % 1, s: max ? d / max : 0, b: max };
  };
  const size = () => ({ w: field.clientWidth, h: field.clientHeight });
  const radiusOf = ({ w, h }) => Math.min(w, h) / 2 - 18;
  // The angle around the center picks the hue, the distance from it the saturation.
  const hsbAt = (x, y, sz) => {
    const dx = x - sz.w / 2, dy = y - sz.h / 2;
    let h = Math.atan2(dy, dx) / (2 * Math.PI);
    if (h < 0) h += 1;
    return { h, s: Math.min(1, Math.hypot(dx, dy) / radiusOf(sz)), b: 0.9 };
  };
  const pointOf = (c, sz) => {
    const a = c.h * 2 * Math.PI, r = c.s * radiusOf(sz);
    return { x: sz.w / 2 + Math.cos(a) * r, y: sz.h / 2 + Math.sin(a) * r };
  };

  // Drawing ----------------------------------------------------------------------
  function drawDots() {
    const sz = size(), scale = devicePixelRatio || 1;
    canvas.width = sz.w * scale;
    canvas.height = sz.h * scale;
    const ctx = canvas.getContext("2d");
    ctx.scale(scale, scale);
    for (let y = 5.5; y < sz.h; y += 11) {
      for (let x = 5.5; x < sz.w; x += 11) {
        ctx.fillStyle = css(hsbAt(x, y, sz), 0.6);
        ctx.beginPath();
        ctx.arc(x, y, 1.15, 0, Math.PI * 2);
        ctx.fill();
      }
    }
  }

  const handleEls = [];
  function render() {
    const sz = size();
    while (handleEls.length < state.handles.length) {
      const el = document.createElement("i");
      el.className = "ed-handle";
      field.append(el);
      handleEls.push(el);
    }
    while (handleEls.length > state.handles.length) handleEls.pop().remove();
    state.handles.forEach((c, i) => {
      const el = handleEls[i], at = pointOf(c, sz), d = i === 0 ? 40 : 28;
      Object.assign(el.style, { left: `${at.x}px`, top: `${at.y}px`, width: `${d}px`, height: `${d}px`, background: css(c) });
      el.toggleAttribute("data-selected", i === state.selected);
    });
    addButton.disabled = state.handles.length >= 3;
    removeButton.disabled = state.handles.length <= 1;
    thumb.style.left = `${8 + state.intensity * (wave.clientWidth - 16)}px`;
    wave.setAttribute("aria-valuenow", Math.round(state.intensity * 100));
    dial.style.setProperty("--turn", `${state.grain * 300 - 150}deg`);
    dial.setAttribute("aria-valuenow", Math.round(state.grain * 100));
    modeButtons.forEach((b) => b.setAttribute("aria-checked", String(b.dataset.mode === state.mode)));

    // The window, as SpaceTheme draws it: a base as solid as the intensity, the gradient over it.
    const dark = state.mode === "auto" ? systemDark.matches : state.mode === "dark";
    const stops = state.handles.length === 1 ? [state.handles[0], state.handles[0]] : state.handles;
    const strength = (0.25 + 0.55 * state.intensity) * (dark ? 0.8 : 1);
    const base = `rgba(${dark ? "33, 33, 36" : "246, 246, 246"}, ${(0.92 * state.intensity).toFixed(3)})`;
    bg.style.background = `linear-gradient(155deg, ${stops.map((c) => css(c, strength)).join(", ")}), linear-gradient(${base}, ${base}), ${dark ? "#1b1a20" : "#d9d7e0"}`;
    mini.toggleAttribute("data-dark", dark);
    grainLayer.style.opacity = String(state.grain * (dark ? 0.22 : 0.35));
  }

  function renderSwatches() {
    swatches.replaceChildren(...PRESETS[state.page].map((hex) => {
      const b = document.createElement("button");
      b.type = "button";
      b.style.background = hex;
      b.setAttribute("aria-label", `Use ${hex}`);
      b.addEventListener("click", () => {
        const c = hsbOf(hex);
        state.handles[state.selected] = { h: c.s < 0.05 ? state.handles[state.selected].h : c.h, s: c.s, b: Math.max(0.12, c.b) };
        render();
      });
      return b;
    }));
  }

  // Dragging -----------------------------------------------------------------------
  function dragOn(el, onMove, onStart) {
    el.addEventListener("pointerdown", (e) => {
      e.preventDefault();
      el.setPointerCapture(e.pointerId);
      onStart?.(e);
      onMove(e);
      const move = (ev) => onMove(ev);
      const up = () => { el.removeEventListener("pointermove", move); el.removeEventListener("pointerup", up); el.removeEventListener("pointercancel", up); };
      el.addEventListener("pointermove", move);
      el.addEventListener("pointerup", up);
      el.addEventListener("pointercancel", up);
    });
  }

  let dragging = 0;
  // In the element's own pixels, so it holds while the editor is drawn scaled
  const local = (e, el) => { const r = el.getBoundingClientRect(); const k = el.clientWidth / r.width; return { x: (e.clientX - r.left) * k, y: (e.clientY - r.top) * k }; };
  dragOn(field, (e) => {
    const sz = size(), p = local(e, field), to = hsbAt(p.x, p.y, sz);
    if (dragging === 0) {
      // The big handle turns the whole set, so the colors stay in harmony.
      const first = state.handles[0], dh = to.h - first.h, ds = to.s - first.s;
      state.handles = state.handles.map((c, i) => i === 0 ? { ...to, b: c.b } : { h: (c.h + dh + 1) % 1, s: Math.min(1, Math.max(0, c.s + ds)), b: c.b });
    } else {
      state.handles[dragging] = { ...to, b: state.handles[dragging].b };
    }
    render();
  }, (e) => {
    const sz = size(), p = local(e, field);
    let best = -1, bestDistance = 26;
    state.handles.forEach((c, i) => {
      const at = pointOf(c, sz), d = Math.hypot(at.x - p.x, at.y - p.y);
      if (d < bestDistance) { best = i; bestDistance = d; }
    });
    dragging = best >= 0 ? best : state.selected;
    state.selected = dragging;
  });

  const setIntensity = (v) => { state.intensity = Math.min(1, Math.max(0, v)); render(); };
  dragOn(wave, (e) => setIntensity((local(e, wave).x - 8) / (wave.clientWidth - 16)));
  wave.addEventListener("keydown", (e) => {
    if (e.key === "ArrowRight" || e.key === "ArrowUp") { setIntensity(state.intensity + 0.05); e.preventDefault(); }
    if (e.key === "ArrowLeft" || e.key === "ArrowDown") { setIntensity(state.intensity - 0.05); e.preventDefault(); }
  });

  const setGrain = (v) => { state.grain = Math.min(1, Math.max(0, v)); render(); };
  dragOn(dial, (e) => {
    const p = local(e, dial), r = dial.clientWidth / 2;
    let deg = Math.atan2(p.x - r, -(p.y - r)) * 180 / Math.PI; // 0 at the top, clockwise
    deg = Math.max(-150, Math.min(150, deg));
    setGrain((deg + 150) / 300);
  });
  dial.addEventListener("keydown", (e) => {
    if (e.key === "ArrowRight" || e.key === "ArrowUp") { setGrain(state.grain + 0.05); e.preventDefault(); }
    if (e.key === "ArrowLeft" || e.key === "ArrowDown") { setGrain(state.grain - 0.05); e.preventDefault(); }
  });

  // Buttons --------------------------------------------------------------------------
  addButton.addEventListener("click", () => {
    if (state.handles.length >= 3) return;
    const last = state.handles[state.handles.length - 1];
    state.handles.push({ h: (last.h + 0.18) % 1, s: Math.max(0.35, last.s), b: last.b });
    state.selected = state.handles.length - 1;
    render();
  });
  removeButton.addEventListener("click", () => {
    if (state.handles.length <= 1) return;
    state.handles.splice(state.selected === 0 ? state.handles.length - 1 : state.selected, 1);
    state.selected = Math.min(state.selected, state.handles.length - 1);
    render();
  });
  modeButtons.forEach((b) => {
    b.setAttribute("role", "radio");
    b.addEventListener("click", () => { state.mode = b.dataset.mode; render(); });
  });
  document.getElementById("prev").addEventListener("click", () => { state.page = (state.page + PRESETS.length - 1) % PRESETS.length; renderSwatches(); });
  document.getElementById("next").addEventListener("click", () => { state.page = (state.page + 1) % PRESETS.length; renderSwatches(); });
  systemDark.addEventListener("change", render);
  addEventListener("resize", () => { drawDots(); render(); });

  drawDots();
  renderSwatches();
  render();
})();
