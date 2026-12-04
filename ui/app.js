/* Psionic Storm — launch console bridge.
   JS → C#: { action, args } via window.chrome.webview.postMessage
   C# → JS: { type, payload } via window.chrome.webview message event          */
(() => {
  "use strict";

  const bridge = window.chrome && window.chrome.webview ? window.chrome.webview : null;
  const $ = (id) => document.getElementById(id);
  const clamp = (n, lo, hi) => Math.min(hi, Math.max(lo, n));

  const MODE_INFO = {
    Coding: {
      label: "Coding",
      icon: "#i-code",
      accent: "accent-coding",
      tip: "Coding — keeps identifiers, paths, commands, literals and technical terms exactly as spoken. Use it for code, terminals and config.",
    },
    PromptBuilder: {
      label: "Prompt",
      icon: "#i-prompt",
      accent: "accent-prompt",
      tip: "Prompt Builder — reshapes the dictation into goal, context, constraints and expected output. Use it when writing an AI prompt.",
    },
    Clean: {
      label: "Default",
      icon: "#i-default",
      accent: "",
      tip: "Default — fixes punctuation, filler words and spoken self-corrections while keeping your meaning. This was Raw + Clean.",
    },
    Shorthand: {
      label: "Shorthand",
      icon: "#i-short",
      accent: "",
      tip: "Shorthand — condenses the dictation into terse notes or bullets. Use it for lists and quick capture.",
    },
    Formal: {
      label: "Formal",
      icon: "#i-formal",
      accent: "",
      tip: "Formal — rewrites in professional, audience-ready phrasing. Use it for email, reports and documents.",
    },
    LlmLowUsage: {
      label: "LLM",
      icon: "#i-chip",
      accent: "",
      tip: "LLM Low Usage — compresses hard while keeping every requirement and exact literal. Use it when tokens are tight.",
    },
    PlainEnglish: {
      label: "Plain",
      icon: "#i-formal",
      accent: "",
      tip: "Plain English — everyday words with jargon explained. Still available to Auto Mode.",
    },
    Raw: {
      label: "Raw",
      icon: "#i-default",
      accent: "",
      tip: "Raw — the untouched transcription.",
    },
  };
  const FALLBACK_MODES = ["Coding", "PromptBuilder", "Clean", "Shorthand", "Formal", "LlmLowUsage"];
  const SHORTCUTS = Array.from({ length: 12 }, (_, i) => "F" + (i + 1));

  let state = {
    mode: "Clean",
    modes: FALLBACK_MODES,
    auto: true,
    learning: "High",
    sounds: true,
    emoji: false,
    pinned: false,
    continuous: true,
    view: 0,
    viewName: "NORMAL",
    sensitivity: 88,
    pauseMs: 1600,
    hardEndMs: 45000,
    idleStopMs: 60000,
    guardMs: 1000,
    shortcut: "F9",
    provider: "groq",
    hasKey: false,
    offlineInstalled: false,
    device: "",
    devices: [],
    recording: false,
    busy: false,
    transcript: "",
    status: "",
    latestId: "",
    preferences: 0,
  };
  let history = [];
  let level = 0;
  let smooth = 0;
  let recordingSince = 0;
  let elapsedMs = 0;
  let clearArmed = 0;
  let dragTimer = 0;
  let logsOpen = false;

  const info = (mode) => MODE_INFO[mode] || {
    label: String(mode || "").replace(/([a-z])([A-Z])/g, "$1 $2"),
    icon: "#i-default",
    accent: "",
    tip: String(mode || ""),
  };
  const label = (mode) => info(mode).label;

  /* ── bridge ─────────────────────────────────────────────────────── */
  function post(action, args) {
    if (bridge) bridge.postMessage({ action, args: args || {} });
  }
  function on(type, handler) {
    if (!bridge) return;
    bridge.addEventListener("message", (event) => {
      const message = event.data;
      if (!message || message.type !== type) return;
      handler(message.payload || {});
    });
  }

  /* ── helpers ────────────────────────────────────────────────────── */
  function toast(message) {
    const el = $("toast");
    if (!el) return;
    el.textContent = message;
    el.classList.remove("hidden");
    clearTimeout(toast.timer);
    toast.timer = setTimeout(() => el.classList.add("hidden"), 2400);
  }
  function flashCopy(button, text) {
    if (!button) return;
    button.classList.add("done");
    const original = button.dataset.label || button.innerHTML;
    button.dataset.label = original;
    if (text) button.textContent = text;
    clearTimeout(button.copyTimer);
    button.copyTimer = setTimeout(() => {
      button.innerHTML = original;
      button.classList.remove("done");
    }, 1400);
  }
  function learningLabel(value) {
    return { Off: "OFF", Low: "LOW", Medium: "MED", High: "HIGH" }[value] || String(value || "").toUpperCase();
  }
  function sensitivityLabel(value) {
    if (value >= 80) return "High";
    if (value >= 55) return "Medium";
    if (value >= 30) return "Low";
    return "Very Low";
  }
  const seconds = (ms) => (ms >= 10000 ? Math.round(ms / 1000) + " s" : (ms / 1000).toFixed(1) + " s");
  const compactSeconds = (ms) => (ms >= 10000 ? Math.round(ms / 1000) + "s" : (ms / 1000).toFixed(1) + "s");

  /* ── modes ──────────────────────────────────────────────────────── */
  function renderModes() {
    const grid = $("modeGrid");
    if (!grid) return;
    const modes = state.modes && state.modes.length ? state.modes : FALLBACK_MODES;
    const locked = !!state.busy || !!state.recording;
    grid.innerHTML = "";
    for (const mode of modes) {
      const meta = info(mode);
      const button = document.createElement("button");
      button.type = "button";
      button.className = "mode" + (meta.accent ? " " + meta.accent : "") + (mode === state.mode ? " active" : "");
      button.dataset.mode = mode;
      button.dataset.tip = meta.tip;
      button.setAttribute("aria-label", meta.label + " — " + meta.tip);
      button.setAttribute("aria-pressed", String(mode === state.mode));
      button.disabled = locked;
      button.innerHTML = '<svg class="ic"><use href="' + meta.icon + '"/></svg><span class="mode-label">' + meta.label + "</span>";
      button.addEventListener("click", () => {
        if (state.busy) { toast("Processing — mode locked"); return; }
        if (state.recording) { toast("Stop dictation to change mode"); return; }
        if (!state.transcript && !history.length) toast("Mode set — dictate to apply it");
        state.mode = mode;
        renderModes();
        post("setMode", { mode, label: meta.label });
      });
      grid.appendChild(button);
    }
  }

  /* ── state ──────────────────────────────────────────────────────── */
  function applyState(next) {
    state = Object.assign(state, next || {});
    renderModes();

    setPressed("autoBtn", !!state.auto);
    setPressed("soundBtn", !!state.sounds);
    setPressed("emojiBtn", !!state.emoji);
    setPressed("pinBtn", !!state.pinned);
    setPressed("compactPin", !!state.pinned);
    setPressed("miniPin", !!state.pinned);
    setPressed("continuousBtn", !!state.continuous);

    $("fLearnValue").textContent = learningLabel(state.learning);
    for (const button of $("learnSeg").querySelectorAll("button")) {
      button.classList.toggle("active", button.dataset.level === state.learning);
    }

    if (document.activeElement !== $("sensSlider")) $("sensSlider").value = state.sensitivity;
    $("sensBadge").textContent = sensitivityLabel(state.sensitivity);

    syncMixer();
    applyView(state.view, state.viewName);

    if (document.activeElement !== $("transcript") && (state.transcript || "") !== $("transcript").value) {
      $("transcript").value = state.transcript || "";
    }
    if (state.status) $("statusText").textContent = state.status;

    setBusy(!!state.busy);
    setRecording(!!state.recording);
    updateCounts();
  }

  function setPressed(id, value) {
    const el = $(id);
    if (!el) return;
    el.setAttribute("aria-pressed", String(!!value));
    el.classList.toggle("active", !!value);
  }

  function setRecording(recording) {
    const was = state.recording;
    state.recording = !!recording;
    document.body.classList.toggle("recording", state.recording);
    $("recordBtn").classList.toggle("live", state.recording);
    $("miniRecord").classList.toggle("live", state.recording);
    if (was !== state.recording) renderModes();
    $("termState").textContent = state.recording
      ? "● RECORDING"
      : state.busy
        ? "◌ PROCESSING"
        : $("transcript").value.trim()
          ? "▸ " + label(state.mode).toUpperCase()
          : "○ STANDBY";
    if (state.recording) {
      recordingSince = recordingSince || Date.now();
    } else {
      elapsedMs = 0;
      recordingSince = 0;
    }
    updateCounts();
    renderModes();
  }

  function setBusy(busy) {
    state.busy = !!busy;
    document.body.classList.toggle("busy", state.busy);
    $("recordBtn").disabled = state.busy && !state.recording;
    $("miniRecord").disabled = state.busy && !state.recording;
    for (const button of $("modeGrid").querySelectorAll("button")) button.disabled = state.busy || state.recording;
    if (state.busy) $("termState").textContent = "◌ PROCESSING";
  }

  function updateCounts() {
    const text = $("transcript").value.trim();
    const words = text ? text.split(/\s+/).filter(Boolean).length : 0;
    $("words").textContent = words + (words === 1 ? " WORD" : " WORDS");
    const live = document.body.classList.contains("recording");
    const ms = live ? (recordingSince ? Date.now() - recordingSince : 0) : elapsedMs;
    const total = Math.floor(ms / 1000);
    $("timer").textContent = String(Math.floor(total / 60)).padStart(2, "0") + ":" + String(total % 60).padStart(2, "0");
    $("caret").classList.toggle("hidden", !live);
  }

  /* ── view ───────────────────────────────────────────────────────── */
  function applyView(index, name) {
    const names = ["NORMAL", "COMPACT", "MINI", "TRANSCRIPT"];
    const current = clamp(Number(index) || 0, 0, names.length - 1);
    state.view = current;
    state.viewName = name || names[current];
    document.body.dataset.view = state.viewName.toLowerCase();
    $("viewName").textContent = state.viewName;
    $("viewBtn").setAttribute("aria-label", "View: " + state.viewName + ". Click to cycle.");
    if (state.viewName !== "COMPACT") {
      // keep the compact-only glyphs out of the normal flow
      $("compactPin").setAttribute("aria-pressed", String(!!state.pinned));
    }
  }

  /* ── transcript ─────────────────────────────────────────────────── */
  function applyTranscript(payload) {
    const text = payload.text || "";
    state.transcript = text;
    $("transcript").value = text;
    if (payload.mode) state.mode = payload.mode;
    renderModes();
    if (!state.recording && !state.busy) {
      $("termState").textContent = text ? "▸ " + label(state.mode).toUpperCase() : "○ STANDBY";
    }
    updateCounts();
  }

  function applyStatus(payload) {
    const text = payload.text || "Ready";
    state.status = text;
    $("statusText").textContent = text;
    if (typeof payload.recording === "boolean") setRecording(payload.recording);
    if (typeof payload.busy === "boolean") setBusy(payload.busy);
    if (payload.mode && payload.mode !== state.mode) {
      state.mode = payload.mode;
      renderModes();
    }
    if (!payload.recording && !payload.busy) {
      $("termState").textContent = state.transcript ? "▸ " + label(state.mode).toUpperCase() : "○ STANDBY";
    }
  }

  /* ── history ────────────────────────────────────────────────────── */
  function applyHistory(entries) {
    history = Array.isArray(entries) ? entries : [];
    renderHistory();
  }

  function renderHistory() {
    const list = $("recentList");
    if (!list) return;
    const query = $("search").value.trim().toLowerCase();
    const filtered = query
      ? history.filter((item) => ((item.text || "") + " " + (item.raw || "") + " " + (item.app || "")).toLowerCase().includes(query))
      : history;
    $("logCount").textContent = String(history.length);
    $("logTotal").textContent = String(history.length);
    list.innerHTML = "";
    if (!filtered.length) {
      const empty = document.createElement("p");
      empty.className = "recent-empty";
      empty.textContent = history.length ? "No entries match that search." : "No transmissions logged yet. Press F9 and speak.";
      list.appendChild(empty);
      return;
    }
    for (const item of filtered) {
      const row = document.createElement("div");
      row.className = "recent-row" + (item.id === state.latestId ? " selected" : "");

      const main = document.createElement("button");
      main.type = "button";
      main.className = "recent-main";
      main.dataset.tip = (item.stamp || item.time || "") + (item.app ? " · " + item.app : "") + " — click to load this entry.";
      main.addEventListener("click", () => post("selectHistory", { id: item.id }));

      const time = document.createElement("span");
      time.className = "recent-time";
      time.textContent = item.time || "";
      const text = document.createElement("span");
      text.className = "recent-text";
      text.textContent = item.text || item.raw || "";
      main.append(time, text);
      if (item.outcome) {
        const outcome = document.createElement("span");
        outcome.className = "recent-outcome" + (item.outcome.startsWith("Pasted") ? "" : " failed");
        outcome.textContent = item.outcome.startsWith("Pasted") ? "PASTED" : "NOT PASTED";
        outcome.title = item.outcome;
        main.appendChild(outcome);
      }

      const actions = document.createElement("span");
      actions.className = "recent-actions";
      const copy = document.createElement("button");
      copy.type = "button";
      copy.textContent = "COPY";
      copy.setAttribute("aria-label", "Copy this entry");
      copy.addEventListener("click", (event) => {
        event.stopPropagation();
        post("copyTranscript", { text: item.text || item.raw || "" });
        flashCopy(copy, "COPIED");
      });
      actions.appendChild(copy);

      row.append(main, actions);
      list.appendChild(row);
    }
  }

  function setLogs(open) {
    logsOpen = !!open;
    $("logPanel").classList.toggle("hidden", !logsOpen);
    $("logsBtn").setAttribute("aria-expanded", String(logsOpen));
    $("logsBtn").setAttribute("aria-pressed", String(logsOpen));
    if (logsOpen) $("search").focus({ preventScroll: true });
    else $("search").blur();
  }

  /* ── flames ─────────────────────────────────────────────────────── */
  const canvas = $("wave");
  const ctx = canvas ? canvas.getContext("2d") : null;
  const reduced = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  function sizeCanvas() {
    const dpr = Math.min(2, window.devicePixelRatio || 1);
    const width = canvas.clientWidth || 240;
    const height = canvas.clientHeight || 96;
    const w = Math.floor(width * dpr);
    const h = Math.floor(height * dpr);
    if (canvas.width !== w || canvas.height !== h) {
      canvas.width = w;
      canvas.height = h;
    }
    return { width, height, dpr };
  }

  function field(p, t, freq, seed) {
    return (
      Math.sin(p * 9 * freq + t * 2.1 + seed) * 0.55 +
      Math.sin(p * 17 * freq - t * 3.2 + seed * 1.7) * 0.3 +
      Math.sin(p * 5 * freq + t * 1.3 + seed * 0.6) * 0.35
    );
  }

  let clock = 0;
  let lastTs = 0;
  function drawFlames(ts) {
    if (!ctx) return;
    const dt = lastTs ? Math.min(0.1, (ts - lastTs) * 0.001) : 0;
    lastTs = ts;
    // Idle flames burn at a fraction of the speed; speech brings them up to full pace.
    clock += dt * (document.body.classList.contains("recording") ? 1 : 0.2);
    const time = reduced ? 4.2 : clock;
    const { width, height, dpr } = sizeCanvas();
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, width, height);

    const active = document.body.classList.contains("recording");
    const target = active ? clamp(level / 100, 0, 1) : 0;
    smooth += (target - smooth) * (target > smooth ? 0.22 : 0.055);
    const energy = active ? 0.35 + 0.8 * smooth : 0.06 + 0.03 * Math.sin(time * 0.8);

    // floor glow
    const glow = ctx.createRadialGradient(width * 0.5, height * 1.05, 4, width * 0.5, height * 1.05, width * 0.55);
    glow.addColorStop(0, "rgba(255,110,10," + (0.26 + energy * 0.34) + ")");
    glow.addColorStop(0.55, "rgba(255,60,0," + (0.08 + energy * 0.14) + ")");
    glow.addColorStop(1, "rgba(255,40,0,0)");
    ctx.fillStyle = glow;
    ctx.fillRect(0, 0, width, height);

    const layers = [
      { color: [255, 40, 24], gain: 1.0, speed: 0.85, freq: 0.85, tongues: 5, alpha: 0.4 },
      { color: [255, 106, 0], gain: 0.8, speed: 1.25, freq: 1.2, tongues: 6, alpha: 0.62 },
      { color: [255, 190, 50], gain: 0.55, speed: 1.7, freq: 1.55, tongues: 8, alpha: 0.85 },
      { color: [255, 240, 170], gain: 0.3, speed: 2.2, freq: 1.9, tongues: 10, alpha: 0.8 },
    ];

    const step = Math.max(3, width / 170);

    layers.forEach((layer, index) => {
      const t = time * layer.speed;
      const base = height * (0.09 + 0.07 * (1 - index / layers.length));
      const drive = height * (0.1 + energy * 0.52) * layer.gain;
      const phase = index * 1.9;

      ctx.beginPath();
      ctx.moveTo(0, height);
      for (let x = 0; x <= width + step; x += step) {
        const p = clamp(x / width, 0, 1);
        const edge = 0.58 + 0.42 * Math.pow(Math.sin(Math.PI * p), 0.45);
        const wave = 0.5 + 0.5 * field(p, t, layer.freq, phase);
        const tongue = Math.pow(0.5 + 0.5 * Math.sin(p * Math.PI * 2 * layer.tongues + t * 2.4 + phase), 2.4);
        const flicker = 0.86 + 0.14 * Math.sin(t * 7.3 + p * 30 + phase);
        const rise = (base + drive * (wave * 0.62 + tongue * 0.72)) * edge * flicker;
        ctx.lineTo(x, height - Math.min(height * 0.96, rise));
      }
      ctx.lineTo(width, height);
      ctx.closePath();

      const gradient = ctx.createLinearGradient(0, height, 0, height * 0.04);
      gradient.addColorStop(0, "rgba(" + layer.color.join(",") + "," + layer.alpha + ")");
      gradient.addColorStop(0.45, "rgba(" + layer.color.join(",") + "," + layer.alpha * 0.72 + ")");
      gradient.addColorStop(0.85, "rgba(" + layer.color.join(",") + "," + layer.alpha * 0.12 + ")");
      gradient.addColorStop(1, "rgba(" + layer.color.join(",") + ",0)");
      ctx.fillStyle = gradient;
      ctx.fill();
    });

    // pixel crust along the flame edge
    for (let x = 0; x < width; x += 7) {
      const p = x / width;
      const edge = 0.58 + 0.42 * Math.pow(Math.sin(Math.PI * p), 0.45);
      const wave = 0.5 + 0.5 * field(p, time * 1.25, 1.25, 0.7);
      const drive = height * (0.1 + energy * 0.5);
      const y = height - (height * 0.1 + drive * wave * 0.9) * edge;
      const blink = Math.sin(time * 9 + p * 41);
      if (blink > -0.35) {
        ctx.fillStyle = blink > 0.6 ? "rgba(255,240,190,.85)" : "rgba(255,150,30,.6)";
        const s = blink > 0.75 ? 3 : 2;
        ctx.fillRect(Math.round(x), Math.round(y), s, s);
      }
    }

    // rising pixel sparks
    const sparks = active ? 34 : 5;
    for (let i = 0; i < sparks; i++) {
      const seed = (i * 0.6180339887) % 1;
      const speed = 0.14 + (i % 7) * 0.028 + smooth * 0.1;
      const phase = (time * speed + seed * 3.1) % 1;
      const x = seed * width + Math.sin(phase * 7 + i * 1.4) * (4 + phase * 13);
      const y = height - phase * height * (0.72 + (i % 4) * 0.07);
      const alpha = (1 - phase) * (active ? 0.95 : 0.45);
      const size = 1 + (i % 3 === 0 ? 2 : 1);
      ctx.fillStyle = i % 4 === 0
        ? "rgba(255,245,200," + alpha + ")"
        : i % 3 === 0
          ? "rgba(255,205,80," + alpha + ")"
          : "rgba(255,120,20," + alpha + ")";
      ctx.fillRect(Math.round(x), Math.round(y), size, size);
    }

    // curling flame wisps
    const curls = active ? 7 : 4;
    for (let i = 0; i < curls; i++) {
      const p = (i + 0.6) / (curls + 0.2);
      const cx = p * width + Math.sin(time * 0.9 + i) * 8;
      const rise = height * (0.34 + 0.16 * (i % 3)) - smooth * height * 0.1;
      const spin = time * (1.2 + (i % 3) * 0.35) + i;
      ctx.beginPath();
      for (let a = 0; a < Math.PI * 2.6; a += 0.34) {
        const radius = 1.5 + a * 1.25;
        const x = cx + Math.cos(a + spin) * radius;
        const y = height - rise - a * 2.5 + Math.sin(a + spin) * radius * 0.35;
        if (y < 0) break;
        if (a === 0) ctx.moveTo(x, y);
        else ctx.lineTo(x, y);
      }
      ctx.strokeStyle = i % 2 === 0 ? "rgba(255,180,60,.28)" : "rgba(255,90,10,.24)";
      ctx.lineWidth = 1;
      ctx.stroke();
    }

    requestAnimationFrame(drawFlames);
  }

  /* ── ambient embers ─────────────────────────────────────────────── */
  function spawnEmbers() {
    const layer = $("embers");
    if (!layer) return;
    const count = reduced ? 0 : 16;
    for (let i = 0; i < count; i++) {
      const ember = document.createElement("span");
      ember.className = "ember";
      const size = 2 + Math.random() * 3;
      ember.style.width = size + "px";
      ember.style.height = size * (1.4 + Math.random()) + "px";
      ember.style.left = Math.random() * 100 + "%";
      ember.style.background = Math.random() > 0.6 ? "#ffc233" : "#ff6a00";
      ember.style.filter = "blur(" + Math.random() * 0.5 + "px)";
      ember.style.animationDuration = 7 + Math.random() * 10 + "s";
      ember.style.animationDelay = -Math.random() * 14 + "s";
      layer.appendChild(ember);
    }
  }

  /* ── tooltips ───────────────────────────────────────────────────── */
  const tip = $("tip");
  let tipTarget = null;

  function hideTip() {
    tipTarget = null;
    if (tip) tip.classList.add("hidden");
  }

  function placeTip(el) {
    if (!tip) return;
    const r = el.getBoundingClientRect();
    const t = tip.getBoundingClientRect();
    let x = r.left + r.width / 2 - t.width / 2;
    let y = r.top - t.height - 9;
    if (y < 8) y = r.bottom + 9;
    x = clamp(x, 8, Math.max(8, window.innerWidth - t.width - 8));
    y = clamp(y, 8, Math.max(8, window.innerHeight - t.height - 8));
    tip.style.left = Math.round(x) + "px";
    tip.style.top = Math.round(y) + "px";
  }

  document.addEventListener("pointerover", (event) => {
    const el = event.target.closest && event.target.closest("[data-tip]");
    if (!el || el === tipTarget || !tip) return;
    tipTarget = el;
    tip.textContent = el.dataset.tip;
    tip.classList.remove("hidden");
    placeTip(el);
  });
  document.addEventListener("pointerout", (event) => {
    const el = event.target.closest && event.target.closest("[data-tip]");
    if (!el || el !== tipTarget) return;
    if (event.relatedTarget && el.contains(event.relatedTarget)) return;
    hideTip();
  });
  document.addEventListener("click", hideTip, true);
  document.addEventListener("keydown", hideTip, true);
  window.addEventListener("blur", hideTip);

  /* ── modals ─────────────────────────────────────────────────────── */
  function openModal(id) {
    closeModals();
    $(id).classList.remove("hidden");
    if (id === "settingsModal") fillSettings();
    if (id === "syntaxModal") $("syntaxCount").textContent = String(state.preferences || 0);
  }
  function closeModals() {
    $("settingsModal").classList.add("hidden");
    $("syntaxModal").classList.add("hidden");
  }

  function syncMixer() {
    const pairs = [
      ["fSens", "fSensValue", state.sensitivity, (v) => v + "%"],
      ["fPause", "fPauseValue", state.pauseMs, seconds],
      ["fHard", "fHardValue", state.hardEndMs, seconds],
      ["fIdle", "fIdleValue", state.idleStopMs, seconds],
      ["fGuard", "fGuardValue", state.guardMs, seconds],
    ];
    for (const [input, output, value, format] of pairs) {
      const field = $(input);
      if (document.activeElement !== field) field.value = value;
      $(output).textContent = format(Number(field.value));
    }
    const compact = [
      ["mmPause", "mmPauseValue", state.pauseMs],
      ["mmHard", "mmHardValue", state.hardEndMs],
      ["mmIdle", "mmIdleValue", state.idleStopMs],
      ["mmGuard", "mmGuardValue", state.guardMs],
    ];
    for (const [input, output, value] of compact) {
      const field = $(input);
      if (document.activeElement !== field) field.value = value;
      $(output).textContent = compactSeconds(Number(field.value));
    }
  }

  function fillSettings() {
    $("setProvider").value = state.provider || "groq";
    providerNote();
    $("setKey").value = "";
    $("setKey").placeholder = state.hasKey ? "A key is saved — paste a new one to replace" : "Paste API key";
    $("setRemoveKey").checked = false;

    const shortcut = $("setShortcut");
    if (!shortcut.options.length) {
      for (const name of SHORTCUTS) {
        const option = document.createElement("option");
        option.value = name;
        option.textContent = name;
        shortcut.appendChild(option);
      }
    }
    shortcut.value = state.shortcut || "F9";

    const device = $("setDevice");
    device.innerHTML = "";
    const automatic = document.createElement("option");
    automatic.value = "";
    automatic.textContent = "Windows default microphone";
    device.appendChild(automatic);
    for (const name of state.devices || []) {
      if (!name) continue;
      const option = document.createElement("option");
      option.value = name;
      option.textContent = name;
      device.appendChild(option);
    }
    device.value = state.device || "";

    syncMixer();
    $("settingsHint").textContent = state.hasKey
      ? "A protected key is stored for this Windows user."
      : "Settings are protected per Windows user.";
  }

  function providerNote() {
    const provider = $("setProvider").value;
    $("providerNote").textContent =
      provider === "offline"
        ? "Offline Whisper transcribes raw English only; mode rewrites need Groq or OpenAI."
        : provider === "openai"
          ? "Recordings and text go to OpenAI using your API key."
          : "Recordings and text go to Groq using your API key.";
  }

  function saveSettings() {
    const learning = $("learnSeg").querySelector("button.active");
    post("saveSettings", {
      shortcut: $("setShortcut").value,
      provider: $("setProvider").value,
      apiKey: $("setKey").value,
      removeKey: $("setRemoveKey").checked,
      device: $("setDevice").value,
      continuous: $("continuousBtn").getAttribute("aria-pressed") === "true",
      learning: learning ? learning.dataset.level : state.learning,
      sensitivity: Number($("fSens").value),
      pauseMs: Number($("fPause").value),
      hardEndMs: Number($("fHard").value),
      idleStopMs: Number($("fIdle").value),
      guardMs: Number($("fGuard").value),
    });
    closeModals();
    toast("Settings applied");
  }

  /* ── timing wiring ──────────────────────────────────────────────── */
  function wireTiming(input, key, output, compact) {
    const field = $(input);
    field.addEventListener("input", () => {
      const value = Number(field.value);
      $(output).textContent = compact ? compactSeconds(value) : seconds(value);
      post("setTiming", { key, value, save: false });
    });
    field.addEventListener("change", () => {
      post("setTiming", { key, value: Number(field.value), save: true });
    });
  }
  wireTiming("fPause", "pauseMs", "fPauseValue", false);
  wireTiming("fHard", "hardEndMs", "fHardValue", false);
  wireTiming("fIdle", "idleStopMs", "fIdleValue", false);
  wireTiming("fGuard", "guardMs", "fGuardValue", false);
  wireTiming("mmPause", "pauseMs", "mmPauseValue", true);
  wireTiming("mmHard", "hardEndMs", "mmHardValue", true);
  wireTiming("mmIdle", "idleStopMs", "mmIdleValue", true);
  wireTiming("mmGuard", "guardMs", "mmGuardValue", true);

  $("fSens").addEventListener("input", () => {
    const value = Number($("fSens").value);
    $("fSensValue").textContent = value + "%";
    post("setSensitivity", { value, save: false });
  });
  $("fSens").addEventListener("change", () => {
    post("setSensitivity", { value: Number($("fSens").value), save: true });
  });

  $("learnSeg").addEventListener("click", (event) => {
    const button = event.target.closest("button[data-level]");
    if (!button) return;
    for (const peer of $("learnSeg").querySelectorAll("button")) peer.classList.remove("active");
    button.classList.add("active");
    $("fLearnValue").textContent = learningLabel(button.dataset.level);
    post("setLearning", { value: button.dataset.level });
  });

  /* ── window drag ────────────────────────────────────────────────── */
  function startDrag() {
    post("dragStart");
    stopDrag();
    dragTimer = setInterval(() => post("dragMove"), 20);
    window.addEventListener("pointerup", stopDrag, { once: true });
    window.addEventListener("pointercancel", stopDrag, { once: true });
    window.addEventListener("blur", stopDrag, { once: true });
  }
  function stopDrag() {
    if (!dragTimer) return;
    clearInterval(dragTimer);
    dragTimer = 0;
    post("dragEnd");
  }

  /* ── wire up ────────────────────────────────────────────────────── */
  function toggleRecording() {
    if (state.busy && !state.recording) return;
    post(state.recording ? "stopDictation" : "startDictation");
  }

  $("recordBtn").addEventListener("click", toggleRecording);
  $("miniRecord").addEventListener("click", toggleRecording);

  function copyTranscript(button) {
    const text = $("transcript").value;
    if (!text) { toast("Nothing to copy yet"); return; }
    post("copyTranscript", { text });
    if (!bridge && navigator.clipboard) navigator.clipboard.writeText(text).catch(() => {});
    flashCopy(button, "COPIED");
  }
  $("copyBtn").addEventListener("click", () => copyTranscript($("copyBtn")));
  $("miniCopy").addEventListener("click", () => copyTranscript($("miniCopy")));

  $("logsBtn").addEventListener("click", () => setLogs(!logsOpen));

  $("clearBtn").addEventListener("click", () => {
    if (!history.length) return;
    const now = Date.now();
    const caption = $("clearBtn").querySelector("span");
    if (now - clearArmed > 4000) {
      clearArmed = now;
      $("clearBtn").classList.add("armed");
      caption.textContent = "CONFIRM";
      setTimeout(() => {
        if (!clearArmed || Date.now() - clearArmed < 4000) return;
        clearArmed = 0;
        $("clearBtn").classList.remove("armed");
        caption.textContent = "CLEAR";
      }, 4100);
      return;
    }
    clearArmed = 0;
    $("clearBtn").classList.remove("armed");
    caption.textContent = "CLEAR";
    post("clearHistory");
    toast("Flight log cleared");
  });

  $("search").addEventListener("input", renderHistory);

  $("autoBtn").addEventListener("click", () => post("setAuto", { value: !state.auto }));
  $("soundBtn").addEventListener("click", () => post("setSound", { value: !state.sounds }));
  $("emojiBtn").addEventListener("click", () => post("setEmoji", { value: !state.emoji }));
  $("continuousBtn").addEventListener("click", () => post("setContinuous", { value: $("continuousBtn").getAttribute("aria-pressed") !== "true" }));
  $("pinBtn").addEventListener("click", () => post("setPinned", { value: !state.pinned }));
  $("compactPin").addEventListener("click", () => post("setPinned", { value: !state.pinned }));
  $("miniPin").addEventListener("click", () => post("setPinned", { value: !state.pinned }));
  $("settingsBtn").addEventListener("click", () => openModal("settingsModal"));

  $("viewBtn").addEventListener("click", () => post("cycleView"));
  $("compactView").addEventListener("click", () => post("cycleView"));
  $("miniView").addEventListener("click", () => post("cycleView"));

  $("sensSlider").addEventListener("input", (event) => {
    const value = Number(event.target.value);
    state.sensitivity = value;
    $("sensBadge").textContent = sensitivityLabel(value);
    post("setSensitivity", { value, save: false });
  });
  $("sensSlider").addEventListener("change", (event) => {
    post("setSensitivity", { value: Number(event.target.value), save: true });
  });

  document.querySelectorAll("[data-win]").forEach((button) => {
    button.addEventListener("click", () => post(button.dataset.win));
  });
  document.querySelectorAll("[data-close]").forEach((button) => {
    button.addEventListener("click", () => closeModals());
  });
  document.querySelectorAll("[data-open]").forEach((button) => {
    button.addEventListener("click", () => openModal(button.dataset.open + "Modal"));
  });
  document.querySelector("[data-nav='dictation']").addEventListener("click", () => {
    closeModals();
    setLogs(false);
  });

  $("setProvider").addEventListener("change", providerNote);
  $("saveSettingsBtn").addEventListener("click", saveSettings);
  $("clearSyntaxBtn").addEventListener("click", () => post("clearSyntax"));

  $("titlebar").addEventListener("pointerdown", (event) => {
    if (event.target.closest("button")) return;
    if (event.pointerId !== undefined) {
      try { event.currentTarget.setPointerCapture(event.pointerId); } catch { }
    }
    startDrag();
  });
  $("titlebar").addEventListener("dblclick", (event) => {
    if (!event.target.closest("button")) post("toggleMaximize");
  });

  document.addEventListener("keydown", (event) => {
    if (event.key === "Escape") {
      closeModals();
      if (document.activeElement && document.activeElement.blur) document.activeElement.blur();
    }
    if (event.key === "Enter" && (event.target === $("setKey") || event.target === $("saveSettingsBtn"))) {
      event.preventDefault();
      saveSettings();
    }
  });

  $("transcript").addEventListener("input", updateCounts);

  /* ── messages from the engine ───────────────────────────────────── */
  on("onStateUpdate", applyState);
  on("onTranscriptUpdate", applyTranscript);
  on("onStatusChange", applyStatus);
  on("onHistoryUpdate", applyHistory);
  on("onViewUpdate", (payload) => applyView(payload.view, payload.name));
  on("onLevelChange", (payload) => {
    level = clamp(Number(payload.level) || 0, 0, 100);
    $("levelText").textContent = Math.round(level) + "%";
  });
  on("openSettings", () => openModal("settingsModal"));

  /* ── boot ───────────────────────────────────────────────────────── */
  spawnEmbers();
  requestAnimationFrame(drawFlames);
  setInterval(updateCounts, 500);
  updateCounts();
  renderModes();
  applyView(state.view, state.viewName);

  if (bridge) {
    post("ready");
  } else {
    // Browser preview without the engine: show the console with sample data.
    applyState({
      mode: "Coding",
      auto: true,
      learning: "High",
      sounds: true,
      pinned: false,
      view: 0,
      viewName: "NORMAL",
      status: "Preview · WebView2 engine not connected",
    });
    applyHistory([
      { id: "p1", time: "3:32 PM", stamp: "12/2/2026 3:32 PM", app: "Word", raw: "", text: "Initialize ignition sequence. Audio channel is open and calibrated." },
      { id: "p2", time: "3:29 PM", stamp: "12/2/2026 3:29 PM", app: "Chrome", raw: "", text: "Scanning launch telemetry. Convert this capture into a command console." },
    ]);
    applyTranscript({ text: "Target trajectory confirmed. Dark launch pad, molten orange, and flame glow.", mode: "Coding" });
  }
})();
