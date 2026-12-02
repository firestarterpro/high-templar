/* Psionic Speech — launch console bridge.
   JS → C#: { action, args } via window.chrome.webview.postMessage
   C# → JS: { type, payload } via window.chrome.webview message event          */
(() => {
  "use strict";

  const bridge = window.chrome && window.chrome.webview ? window.chrome.webview : null;
  const $ = (id) => document.getElementById(id);
  const MODE_LABELS = {
    Raw: "Raw",
    Clean: "Clean",
    Shorthand: "Shorthand",
    PlainEnglish: "Plain English",
    Formal: "Formal",
    Coding: "Coding",
    LlmLowUsage: "LLM Low Usage",
    PromptBuilder: "Prompt Builder",
  };
  const FALLBACK_MODES = Object.keys(MODE_LABELS);
  const SHORTCUTS = Array.from({ length: 12 }, (_, i) => "F" + (i + 1));

  let state = {
    mode: "Clean",
    modes: FALLBACK_MODES,
    auto: true,
    learning: "High",
    sounds: true,
    emoji: false,
    pinned: false,
    compact: false,
    sensitivity: 88,
    pauseMs: 2000,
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
  let recordingSince = 0;
  let elapsedMs = 0;
  let clearArmed = 0;
  let dragTimer = 0;
  let resizeTimer = 0;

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
  const label = (mode) => MODE_LABELS[mode] || String(mode || "").replace(/([a-z])([A-Z])/g, "$1 $2");
  const clamp = (n, lo, hi) => Math.min(hi, Math.max(lo, n));
  function toast(message) {
    const el = $("toast");
    el.textContent = message;
    el.classList.remove("hidden");
    clearTimeout(toast.timer);
    toast.timer = setTimeout(() => el.classList.add("hidden"), 2200);
  }
  function flashCopy(button, text) {
    if (button) {
      button.classList.add("done");
      const original = button.dataset.label || button.innerHTML;
      button.dataset.label = original;
      button.innerHTML = text || "COPIED";
      clearTimeout(button.copyTimer);
      button.copyTimer = setTimeout(() => {
        button.innerHTML = original;
        button.classList.remove("done");
      }, 1400);
    }
  }
  function formatshort(value) {
    const map = { Off: "OFF", Low: "LOW", Medium: "MED", High: "HIGH" };
    return map[value] || String(value || "").toUpperCase();
  }

  /* ── modes ──────────────────────────────────────────────────────── */
  function renderModes() {
    const grid = $("modeGrid");
    const modes = state.modes && state.modes.length ? state.modes : FALLBACK_MODES;
    grid.innerHTML = "";
    for (const mode of modes) {
      const button = document.createElement("button");
      button.type = "button";
      button.className = "mode" + (mode === state.mode ? " active" : "");
      button.textContent = label(mode);
      button.title = label(mode) + " — re-transform the loaded transcript";
      button.setAttribute("aria-pressed", String(mode === state.mode));
      button.addEventListener("click", () => post("setMode", { mode }));
      grid.appendChild(button);
    }
  }

  /* ── state ──────────────────────────────────────────────────────── */
  function applyState(next) {
    state = Object.assign(state, next || {});
    renderModes();
    $("autoBtn").setAttribute("aria-pressed", String(!!state.auto));
    $("learnBtn").setAttribute("aria-pressed", String(state.learning !== "Off"));
    $("learnBadge").textContent = formatshort(state.learning);
    $("soundBtn").setAttribute("aria-pressed", String(!!state.sounds));
    $("emojiBtn").setAttribute("aria-pressed", String(!!state.emoji));
    $("pinBtn").setAttribute("aria-pressed", String(!!state.pinned));
    $("pinBtn").classList.toggle("active", !!state.pinned);
    $("compactBtn").setAttribute("aria-pressed", String(!!state.compact));
    $("compactBtn").classList.toggle("active", !!state.compact);
    $("pinMeta").textContent = state.pinned ? "STAY ON TOP LOCKED" : "STAY ON TOP FREE";
    $("panelMeta").textContent = state.compact ? "COMPACT PANEL" : "FULL PANEL";
    document.body.classList.toggle("compact", !!state.compact);
    $("app").classList.toggle("compact", !!state.compact);

    if (document.activeElement !== $("sensSlider")) $("sensSlider").value = state.sensitivity;
    $("sensBadge").textContent = sensitivityLabel(state.sensitivity);

    if (document.activeElement !== $("transcript") && state.transcript !== $("transcript").value) {
      $("transcript").value = state.transcript || "";
    }
    if (state.status) $("statusText").textContent = state.status;
    $("footStatus").textContent = state.status || "Ready";
    $("linkNote").textContent =
      "MISSION LINK: " + (state.recording ? "RECORDING" : state.hasKey || state.provider === "offline" ? "LIVE" : "KEY REQUIRED") + " · ORANGE / GOLD";
    $("syntaxCount").textContent = String(state.preferences || 0);

    $("autoBtn").title = state.auto ? "Auto Mode is choosing the mode" : "Auto Mode is off";
    $("learnBtn").title = state.learning === "Off" ? "Learning is off" : "Learning " + formatshort(state.learning);

    setBusy(!!state.busy);
    setRecording(!!state.recording);
    updateCounts();
  }

  function sensitivityLabel(value) {
    if (value >= 80) return "High";
    if (value >= 55) return "Medium";
    if (value >= 30) return "Low";
    return "Very Low";
  }

  function setRecording(recording) {
    const was = document.body.classList.contains("recording");
    if (recording === was) {
      $("recordLabel").textContent = recording ? "STOP" : "LAUNCH";
      $("standby").classList.toggle("hidden", recording);
      $("thrust").classList.toggle("hidden", !recording);
      return;
    }
    document.body.classList.toggle("recording", recording);
    $("recordLabel").textContent = recording ? "STOP" : "LAUNCH";
    $("recordIcon").firstElementChild.setAttribute("href", recording ? "#i-stop" : "#i-rocket");
    $("standby").classList.toggle("hidden", recording);
    $("thrust").classList.toggle("hidden", !recording);
    if (recording) {
      recordingSince = Date.now();
      elapsedMs = 0;
    }
    $("termState").textContent = recording
      ? "● RECORDING"
      : $("transcript").value.trim()
        ? "▸ " + label(state.mode).toUpperCase()
        : "○ STANDBY";
    updateCounts();
  }

  function setBusy(busy) {
    document.body.classList.toggle("busy", busy);
    $("recordBtn").disabled = busy;
    if (busy) $("termState").textContent = "◌ PROCESSING";
  }

  function updateCounts() {
    const text = $("transcript").value.trim();
    const words = text ? text.split(/\s+/).filter(Boolean).length : 0;
    $("words").textContent = words + (words === 1 ? " WORD" : " WORDS");
    const ms = document.body.classList.contains("recording") ? Date.now() - recordingSince : elapsedMs;
    const total = Math.floor(ms / 1000);
    const minutes = String(Math.floor(total / 60)).padStart(2, "0");
    const seconds = String(total % 60).padStart(2, "0");
    $("timer").textContent = minutes + ":" + seconds;
    $("caret").classList.toggle("hidden", !document.body.classList.contains("recording"));
  }

  /* ── transcript ─────────────────────────────────────────────────── */
  function applyTranscript(payload) {
    const text = payload.text || "";
    state.transcript = text;
    $("transcript").value = text;
    if (payload.mode) state.mode = payload.mode;
    renderModes();
    if (!document.body.classList.contains("recording") && !state.busy) {
      $("termState").textContent = text ? "▸ " + label(state.mode).toUpperCase() : "○ STANDBY";
    }
    updateCounts();
  }

  function applyStatus(payload) {
    const text = payload.text || "Ready";
    state.status = text;
    $("statusText").textContent = text;
    $("footStatus").textContent = text;
    if (typeof payload.recording === "boolean") setRecording(payload.recording);
    if (typeof payload.busy === "boolean") setBusy(payload.busy);
    if (payload.mode) {
      state.mode = payload.mode;
      renderModes();
    }
    if (!payload.recording && !payload.busy && state.transcript) {
      $("termState").textContent = "▸ " + label(state.mode).toUpperCase();
    }
    $("linkNote").textContent = "MISSION LINK: " + (payload.recording ? "RECORDING" : "LIVE") + " · ORANGE / GOLD";
  }

  /* ── history ────────────────────────────────────────────────────── */
  function applyHistory(entries) {
    history = Array.isArray(entries) ? entries : [];
    renderHistory();
  }

  function renderHistory() {
    const list = $("recentList");
    const query = $("search").value.trim().toLowerCase();
    const filtered = query
      ? history.filter((item) => (item.text + " " + item.raw + " " + item.app).toLowerCase().includes(query))
      : history;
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
      main.title = (item.stamp || item.time) + (item.app ? " · " + item.app : "") + "\n" + (item.text || "");
      main.addEventListener("click", () => post("selectHistory", { id: item.id }));

      const time = document.createElement("span");
      time.className = "recent-time";
      time.textContent = item.time || "";
      const copy = document.createElement("span");
      copy.className = "recent-text";
      copy.textContent = item.text || item.raw || "";
      main.append(time, copy);

      const actions = document.createElement("span");
      actions.className = "recent-actions";
      const copyButton = document.createElement("button");
      copyButton.type = "button";
      copyButton.textContent = "COPY";
      copyButton.setAttribute("aria-label", "Copy this entry");
      copyButton.addEventListener("click", (event) => {
        event.stopPropagation();
        post("copyTranscript", { text: item.text || item.raw || "" });
        flashCopy(copyButton, "COPIED");
      });
      actions.appendChild(copyButton);

      row.append(main, actions);
      list.appendChild(row);
    }
  }

  /* ── meter ──────────────────────────────────────────────────────── */
  const canvas = $("wave");
  const ctx = canvas.getContext("2d");
  function sizeCanvas() {
    const dpr = window.devicePixelRatio || 1;
    const width = canvas.clientWidth || 120;
    const height = canvas.clientHeight || 30;
    if (canvas.width !== Math.floor(width * dpr) || canvas.height !== Math.floor(height * dpr)) {
      canvas.width = Math.floor(width * dpr);
      canvas.height = Math.floor(height * dpr);
    }
    return { width, height, dpr };
  }
  function drawMeter(time) {
    const { width, height } = sizeCanvas();
    const dpr = window.devicePixelRatio || 1;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, width, height);
    const bars = 22;
    const gap = 2;
    const barWidth = Math.max(2, (width - gap * (bars - 1)) / bars);
    const active = document.body.classList.contains("recording");
    const amplitude = active ? Math.max(level, 4) : 3;
    for (let i = 0; i < bars; i++) {
      const wave = Math.sin((time / 240) + i * 0.55) * 0.5 + 0.5;
      const trail = Math.abs(i - bars / 2) / (bars / 2);
      const energy = (amplitude / 100) * (0.45 + wave * 0.75) * (1 - trail * 0.45);
      const barHeight = Math.max(2, energy * height);
      const gradient = ctx.createLinearGradient(0, height - barHeight, 0, height);
      gradient.addColorStop(0, "#ffe08a");
      gradient.addColorStop(0.55, "#ff8a00");
      gradient.addColorStop(1, "#ff2d20");
      ctx.fillStyle = active ? gradient : "#5a3218";
      ctx.fillRect(i * (barWidth + gap), height - barHeight, barWidth, barHeight);
    }
    requestAnimationFrame(drawMeter);
  }

  /* ── embers ─────────────────────────────────────────────────────── */
  function spawnEmbers() {
    const layer = $("embers");
    const count = window.matchMedia("(prefers-reduced-motion: reduce)").matches ? 0 : 18;
    for (let i = 0; i < count; i++) {
      const ember = document.createElement("span");
      ember.className = "ember";
      const size = 2 + Math.random() * 3;
      ember.style.width = size + "px";
      ember.style.height = size * (1.5 + Math.random()) + "px";
      ember.style.left = Math.random() * 100 + "%";
      ember.style.background = Math.random() > 0.6 ? "#ffc233" : "#ff6a00";
      ember.style.filter = "blur(" + (Math.random() * 0.6) + "px)";
      ember.style.animationDuration = 6 + Math.random() * 9 + "s";
      ember.style.animationDelay = -Math.random() * 12 + "s";
      layer.appendChild(ember);
    }
  }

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

    for (const button of $("learnSeg").querySelectorAll("button")) {
      button.classList.toggle("active", button.dataset.level === state.learning);
    }
    $("setSens").value = state.sensitivity;
    $("setSensLabel").textContent = sensitivityLabel(state.sensitivity).toUpperCase() + " · " + state.sensitivity + "%";
    $("setPause").value = state.pauseMs;
    $("setPauseLabel").textContent = (state.pauseMs / 1000).toFixed(2).replace(/0$/, "") + " s";
    $("setGuard").value = state.guardMs;
    $("setGuardLabel").textContent = (state.guardMs / 1000).toFixed(1) + " s";
    $("settingsHint").textContent = state.hasKey
      ? "A protected key is stored for this Windows user."
      : "Settings are protected per Windows user.";
  }

  function providerNote() {
    const provider = $("setProvider").value;
    $("providerNote").textContent =
      provider === "offline"
        ? "Offline Whisper transcribes raw English only; mode conversion needs Groq or OpenAI."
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
      learning: learning ? learning.dataset.level : state.learning,
      sensitivity: Number($("setSens").value),
      pauseMs: Number($("setPause").value),
      guardMs: Number($("setGuard").value),
    });
    closeModals();
    toast("Settings applied");
  }

  /* ── window chrome ──────────────────────────────────────────────── */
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
  function startResize() {
    post("resizeStart");
    stopResize();
    resizeTimer = setInterval(() => post("resizeMove"), 20);
    window.addEventListener("pointerup", stopResize, { once: true });
    window.addEventListener("pointercancel", stopResize, { once: true });
    window.addEventListener("blur", stopResize, { once: true });
  }
  function stopResize() {
    if (!resizeTimer) return;
    clearInterval(resizeTimer);
    resizeTimer = 0;
    post("resizeEnd");
  }

  /* ── wire up ────────────────────────────────────────────────────── */
  $("recordBtn").addEventListener("click", () => {
    if (state.busy) return;
    post(state.recording ? "stopDictation" : "startDictation");
  });

  $("copyBtn").addEventListener("click", () => {
    const text = $("transcript").value;
    if (!text) {
      toast("Nothing to copy yet");
      return;
    }
    post("copyTranscript", { text });
    if (!bridge && navigator.clipboard) navigator.clipboard.writeText(text).catch(() => {});
    flashCopy($("copyBtn"), "COPIED");
  });

  $("clearBtn").addEventListener("click", () => {
    if (!history.length) return;
    const now = Date.now();
    if (now - clearArmed > 4000) {
      clearArmed = now;
      $("clearBtn").classList.add("armed");
      $("clearBtn").lastChild.textContent = " CONFIRM";
      setTimeout(() => {
        if (Date.now() - clearArmed < 4000) return;
        $("clearBtn").classList.remove("armed");
        $("clearBtn").lastChild.textContent = " CLEAR";
      }, 4100);
      return;
    }
    clearArmed = 0;
    $("clearBtn").classList.remove("armed");
    $("clearBtn").lastChild.textContent = " CLEAR";
    post("clearHistory");
    toast("Flight log cleared");
  });

  $("search").addEventListener("input", renderHistory);

  $("autoBtn").addEventListener("click", () => post("setAuto", { value: !state.auto }));
  $("soundBtn").addEventListener("click", () => post("setSound", { value: !state.sounds }));
  $("emojiBtn").addEventListener("click", () => post("setEmoji", { value: !state.emoji }));
  $("learnBtn").addEventListener("click", () => {
    const order = ["Off", "Low", "Medium", "High"];
    const index = order.indexOf(state.learning);
    post("setLearning", { value: order[(index + 1) % order.length] });
  });
  $("pinBtn").addEventListener("click", () => post("setPinned", { value: !state.pinned }));
  $("compactBtn").addEventListener("click", () => post("setCompact", { value: !state.compact }));
  $("settingsBtn").addEventListener("click", () => openModal("settingsModal"));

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
    $("app").scrollTo({ top: 0, behavior: "smooth" });
  });

  $("setProvider").addEventListener("change", providerNote);
  $("setSens").addEventListener("input", () => {
    const value = Number($("setSens").value);
    $("setSensLabel").textContent = sensitivityLabel(value).toUpperCase() + " · " + value + "%";
  });
  $("setPause").addEventListener("input", () => {
    $("setPauseLabel").textContent = (Number($("setPause").value) / 1000).toFixed(2).replace(/0$/, "") + " s";
  });
  $("setGuard").addEventListener("input", () => {
    $("setGuardLabel").textContent = (Number($("setGuard").value) / 1000).toFixed(1) + " s";
  });
  $("learnSeg").addEventListener("click", (event) => {
    const button = event.target.closest("button[data-level]");
    if (!button) return;
    for (const peer of $("learnSeg").querySelectorAll("button")) peer.classList.remove("active");
    button.classList.add("active");
  });
  $("saveSettingsBtn").addEventListener("click", saveSettings);
  $("clearSyntaxBtn").addEventListener("click", () => post("clearSyntax"));

  $("titlebar").addEventListener("pointerdown", (event) => {
    if (event.target.closest("button")) return;
    if (event.pointerId !== undefined) {
      try { event.currentTarget.setPointerCapture(event.pointerId); } catch { }
    }
    startDrag();
  });
  $("resizeGrip").addEventListener("pointerdown", (event) => {
    event.preventDefault();
    if (event.pointerId !== undefined) {
      try { event.currentTarget.setPointerCapture(event.pointerId); } catch { }
    }
    startResize();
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
  on("onLevelChange", (payload) => {
    level = clamp(Number(payload.level) || 0, 0, 100);
    $("levelText").textContent = Math.round(level) + "%";
  });
  on("openSettings", () => openModal("settingsModal"));

  /* ── boot ───────────────────────────────────────────────────────── */
  spawnEmbers();
  requestAnimationFrame(drawMeter);
  setInterval(updateCounts, 500);
  updateCounts();

  if (bridge) {
    post("ready");
  } else {
    // Browser preview without the engine: show the console with sample data.
    applyState({
      auto: true,
      learning: "High",
      sounds: true,
      pinned: false,
      compact: false,
      status: "Preview · WebView2 engine not connected",
    });
    applyHistory([
      { id: "p1", time: "3:32 PM", stamp: "12/2/2026 3:32 PM", app: "Word", raw: "", text: "Initialize ignition sequence. Audio channel is open and calibrated." },
      { id: "p2", time: "3:29 PM", stamp: "12/2/2026 3:29 PM", app: "Chrome", raw: "", text: "Scanning launch telemetry. Convert this capture into a command console." },
    ]);
    applyTranscript({ text: "Target trajectory confirmed. Dark launch pad, molten orange, and flame glow.", mode: "Clean" });
  }
})();
