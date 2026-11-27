"use strict";
(() => {
  const $ = id => document.getElementById(id);
  const fields = { Wpm: $("wpm"), DutyPercent: $("duty"), PreDelayMs: $("delay"), PulseLimitSeconds: $("pulse-limit"), KeyDownLimitSeconds: $("key-limit") };
  let token = null, challenge = null, state = null, heartbeatTimer = null;
  let held = false, busy = false, dirty = false, sessionGeneration = 0;
  let responseRevision = -1;
  let ledState = null, ledSnapshotAt = 0, commandError = "", errorUntil = 0;
  let previousCat = null, catCommandError = "";

  async function request(path, body, timeout = 800) {
    const abort = new AbortController();
    const timer = setTimeout(() => abort.abort(), timeout);
    try {
      const response = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body), signal: abort.signal, cache: "no-store", credentials: "omit" });
      const value = await response.json();
      if (!response.ok) {
        const error = new Error(value.error || "Request failed.");
        error.status = response.status;
        throw error;
      }
      return value;
    } finally { clearTimeout(timer); }
  }

  function releaseBeacon(oldToken) {
    if (!oldToken) return;
    // This is only a fast path. The PC watchdog remains authoritative even
    // when the browser cannot deliver a beacon (power loss / Wi-Fi failure).
    const body = JSON.stringify({ token: oldToken });
    try {
      if (navigator.sendBeacon && navigator.sendBeacon("/api/release", new Blob([body], { type: "application/json" }))) return;
      fetch("/api/release", { method: "POST", headers: { "Content-Type": "application/json" }, body, keepalive: true }).catch(() => {});
    } catch (_) { }
  }

  function loseConnection(message) {
    const oldToken = token;
    token = null; challenge = null; held = false; busy = false;
    ledState = null;
    sessionGeneration++;
    clearTimeout(heartbeatTimer);
    releaseBeacon(oldToken);
    $("controls").hidden = true;
    $("pair-panel").hidden = false;
    $("pair-button").disabled = false;
    $("pair-message").textContent = message;
    $("pair-message").classList.add("error");
    $("tune").classList.remove("held");
  }

  function preview() {
    const wpm = Number(fields.Wpm.value), duty = Number(fields.DutyPercent.value);
    if (!Number.isFinite(wpm) || wpm < Number(fields.Wpm.min) || wpm > Number(fields.Wpm.max) || duty < 10 || duty > 90) return;
    const period = 2400 / wpm, on = period * duty / 100;
    $("rate").textContent = (1000 / period).toFixed(2) + " Hz";
    $("on-time").textContent = on.toFixed(1).replace(/\.0$/, "") + " ms";
    $("off-time").textContent = (period - on).toFixed(1).replace(/\.0$/, "") + " ms";
    $("period").textContent = period.toFixed(1).replace(/\.0$/, "") + " ms";
    let path = "M0 70";
    for (let x = 0; x < 640; x += 160) path += `V18H${x + 160 * duty / 100}V70H${x + 160}`;
    $("wave").setAttribute("d", path);
  }

  function render(next, syncInputs = false, catAction = "") {
    if (next.revision < responseRevision) return;
    if (next !== state) { ledState = next; ledSnapshotAt = performance.now(); }
    responseRevision = next.revision;
    state = next;
    const transmitting = state.mode !== "idle";
    $("status").textContent = state.preDelay ? "PTT pre-delay" : state.mode === "pulse" ? "Pulse tuning" : state.mode === "keydown" ? "Key down" : state.connected ? "Ready" : state.cat ? "CAT ready" : "Disconnected";
    $("status-dot").classList.toggle("active", transmitting);
    $("output").textContent = "· " + (state.cat && !state.connected ? "Keying disconnected" : state.output);
    $("simulation").hidden = !state.simulation;
    $("countdown").textContent = transmitting ? state.remainingSeconds.toFixed(1) : "—";
    for (const [id, on] of [["ptt-led", state.ptt], ["cw-led", state.key]]) {
      $(id).setAttribute("aria-label", (id === "ptt-led" ? "PTT" : "CW") + (on ? " on" : " off"));
    }
    const showError = commandError && performance.now() < errorUntil;
    $("tx-message").textContent = showError ? commandError : state.message;
    $("tx-message").classList.toggle("error", Boolean(showError));
    if (syncInputs || !dirty) {
      for (const [key, input] of Object.entries(fields)) input.value = state.settings[key];
      preview();
    }
    const controlsDisabled = transmitting || busy || state.catBusy;
    Object.values(fields).forEach(input => input.disabled = controlsDisabled);
    document.querySelectorAll("[data-duty]").forEach(button => button.disabled = controlsDisabled);
    $("apply").disabled = controlsDisabled || !dirty;
    $("apply").textContent = dirty ? "Apply settings" : "Settings applied";
    $("settings-note").textContent = transmitting ? "Stop to change settings" : dirty ? "Unapplied changes" : "Change while stopped";
    $("pulse").disabled = controlsDisabled || dirty || !state.connected;
    // Keep the held button enabled until pointerup / keyup is received.
    $("tune").disabled = !held && (controlsDisabled || dirty || !state.connected);
    $("stop").disabled = false;
    renderCat(catAction, controlsDisabled);
  }

  function renderCat(action, disabled) {
    const cat = state.cat;
    $("cat-controls").hidden = $("cat-read").hidden = $("cat-model").hidden = !cat;
    $("cat-fields").disabled = $("cat-read").disabled = disabled;
    const error = catCommandError || state.catError;
    $("cat-message").textContent = error || (state.mode !== "idle" ? "Stop tuning to change radio settings." :
      state.catBusy ? "Communicating with the radio…" : cat ? cat.notice || "" : "Connect the radio's CAT port in the Windows app.");
    $("cat-message").classList.toggle("error", Boolean(error));
    if (cat) {
      const frequency = (cat.frequencyHz / 1000000).toFixed(6);
      $("cat-model").textContent = cat.model;
      $("cat-frequency-readback").textContent = frequency + " MHz";
      if (!previousCat || previousCat.frequencyHz !== cat.frequencyHz || action.endsWith("Frequency") || action === "Read") {
        $("cat-band").value = "";
        $("cat-frequency").value = frequency;
        $("cat-frequency").setCustomValidity("");
      }
      $("cat-power-fields").disabled = cat.powerWatts == null;
      $("cat-power-readback").textContent = cat.powerWatts == null ? "— W" : cat.powerWatts + " W";
      if (!previousCat || previousCat.powerWatts !== cat.powerWatts || previousCat.maxPower !== cat.maxPower ||
          action.endsWith("Power") || action === "Read") {
        $("cat-power").min = cat.minPower;
        $("cat-power").max = cat.maxPower;
        $("cat-power").value = Math.round(cat.powerWatts ?? cat.minPower);
        updatePowerButton();
      }
    }
    previousCat = cat;
  }

  function updatePowerButton() {
    $("cat-set-power").textContent = "Set " + $("cat-power").value + " W";
  }

  function catCommand(action, value) {
    if (!state || !state.cat || busy || state.catBusy || state.mode !== "idle") return;
    catCommandError = "";
    command("/api/cat", { action, value, revision: state.revision }, { catAction: action });
  }

  function animateLeds() {
    const elapsed = performance.now() - ledSnapshotAt;
    const active = token && ledState && ledState.ptt && elapsed < 1000 && elapsed < ledState.remainingSeconds * 1000;
    let cw = false;
    if (active) {
      const s = ledState, edge = s.transitionInMs;
      if (s.mode === "keydown") cw = !s.preDelay || elapsed >= edge;
      else if (s.mode === "pulse" && (!s.preDelay || elapsed >= edge)) {
        const period = 2400 / s.settings.Wpm, on = period * s.settings.DutyPercent / 100;
        const atSnapshot = s.preDelay ? -edge : s.key ? on - edge : period - edge;
        const phase = ((atSnapshot + elapsed) % period + period) % period;
        // Short flashes are stretched visually only. The PC still produces
        // the exact requested nominal on/off durations on the CW output.
        cw = phase < Math.max(on, Math.min(30, period * 0.7));
      }
    }
    $("ptt-led").classList.toggle("on", Boolean(active));
    $("cw-led").classList.toggle("on", cw);
    requestAnimationFrame(animateLeds);
  }

  async function heartbeat(generation) {
    if (!token || generation !== sessionGeneration) return;
    try {
      const result = await request("/api/heartbeat", { token, challenge, held });
      if (generation !== sessionGeneration) return;
      challenge = result.challenge;
      render(result.state);
      heartbeatTimer = setTimeout(() => heartbeat(generation), 200);
    } catch (_) {
      if (generation === sessionGeneration) loseConnection("Connection lost. The PC watchdog releases PTT within about 1 second of the last valid heartbeat. Pair again to resume.");
    }
  }

  async function command(path, body, options = {}) {
    if (!token) return;
    const generation = sessionGeneration;
    const oldToken = token;
    commandError = "";
    if (!options.stop) busy = true;
    if (state) render(state);
    try {
      const usesCat = options.catAction || (path === "/api/start" && state.cat);
      const result = await request(path, { token: oldToken, ...body }, usesCat ? 10000 : 800);
      if (generation !== sessionGeneration) return;
      if (options.settings) dirty = false;
      if (options.catAction && result.revision < responseRevision && state) render(state, false, options.catAction);
      else render(result, Boolean(options.settings), options.catAction);
    } catch (error) {
      if (generation !== sessionGeneration) return;
      if (options.catAction && (error.status === 409 || error.status === 400 || error.status === 503)) {
        catCommandError = error.message;
      } else if (error.status === 409 || error.status === 400) {
        commandError = error.message;
        errorUntil = performance.now() + 6000;
      } else {
        loseConnection("Control connection lost. PTT will be released by the PC watchdog. Pair again to resume.");
      }
    } finally {
      if (generation === sessionGeneration) { if (!options.stop) busy = false; if (state) render(state); }
    }
  }

  async function pair(code) {
    if (token || $("pair-button").disabled) return;
    $("pair-button").disabled = true;
    $("pair-message").textContent = "Connecting…";
    $("pair-message").classList.remove("error");
    const generation = ++sessionGeneration;
    try {
      const result = await request("/api/pair", { code: code.trim() });
      if (generation !== sessionGeneration || document.hidden) { releaseBeacon(result.token); return; }
      token = result.token; challenge = result.challenge;
      responseRevision = -1; dirty = false; busy = false;
      previousCat = null; catCommandError = "";
      $("pair-panel").hidden = true;
      $("controls").hidden = false;
      render(result.state, true);
      heartbeat(generation);
    } catch (error) {
      if (generation === sessionGeneration) {
        $("pair-message").textContent = error.name === "AbortError" ? "The PC did not respond. Check the connection and try again." : error.message;
        $("pair-message").classList.add("error");
      }
    } finally { $("pair-button").disabled = false; }
  }

  $("pair-form").addEventListener("submit", event => {
    event.preventDefault();
    pair($("code").value);
  });

  $("cat-band").addEventListener("change", event => {
    if (event.target.value) $("cat-frequency").value = event.target.value;
    $("cat-frequency").setCustomValidity("");
  });
  $("cat-frequency").addEventListener("input", event => event.target.setCustomValidity(""));
  $("cat-frequency-form").addEventListener("submit", event => {
    event.preventDefault();
    const input = $("cat-frequency");
    const hz = Math.round(Number(input.value.replace(",", ".")) * 1000000);
    if (hz < 1800000 || hz > 54000000) {
      input.setCustomValidity("Enter a frequency from 1.8 to 54 MHz.");
      input.reportValidity();
      return;
    }
    catCommand("SetFrequency", hz);
  });
  document.querySelectorAll("[data-cat-frequency]").forEach(button => button.addEventListener("click", () =>
    catCommand("StepFrequency", Number(button.dataset.catFrequency))));
  $("cat-read").addEventListener("click", () => catCommand("Read"));
  $("cat-power").addEventListener("input", updatePowerButton);
  $("cat-set-power").addEventListener("click", () => catCommand("SetPower", Number($("cat-power").value)));
  $("cat-power-down").addEventListener("click", () => catCommand("StepPower", -Number($("cat-power-step").value)));
  $("cat-power-up").addEventListener("click", () => catCommand("StepPower", Number($("cat-power-step").value)));

  for (const input of Object.values(fields)) input.addEventListener("input", () => { dirty = true; preview(); if (state) render(state); });
  document.querySelectorAll("[data-duty]").forEach(button => button.addEventListener("click", () => {
    fields.DutyPercent.value = button.dataset.duty; dirty = true; preview(); if (state) render(state);
  }));
  $("settings-form").addEventListener("submit", event => {
    event.preventDefault();
    if (busy || !state || state.mode !== "idle" || !$("settings-form").reportValidity()) return;
    const settings = Object.fromEntries(Object.entries(fields).map(([key, input]) => [key, Number(input.value)]));
    command("/api/settings", { settings }, { settings: true });
  });
  $("pulse").addEventListener("click", () => {
    if (!busy && state && !dirty) command("/api/start", { mode: "pulse", revision: state.revision });
  });

  function beginHold(event) {
    if (event.type === "pointerdown" && event.button !== 0) return;
    if (held || busy || !token || !state || state.mode !== "idle" || dirty) return;
    event.preventDefault();
    held = true;
    if (event.pointerId !== undefined) $("tune").setPointerCapture(event.pointerId);
    $("tune").classList.add("held");
    command("/api/start", { mode: "keydown", revision: state.revision });
  }

  function endHold() {
    if (!held) return;
    held = false;
    $("tune").classList.remove("held");
    // Stop may overtake an in-flight Start. Server revisions invalidate that
    // older Start so releasing quickly cannot leave the transmitter keyed.
    command("/api/stop", {}, { stop: true });
  }

  $("tune").addEventListener("pointerdown", beginHold);
  for (const name of ["pointerup", "pointercancel", "lostpointercapture"]) $("tune").addEventListener(name, endHold);
  $("tune").addEventListener("contextmenu", event => event.preventDefault());
  $("tune").addEventListener("keydown", event => { if ((event.code === "Space" || event.code === "Enter") && !event.repeat) beginHold(event); });
  $("tune").addEventListener("keyup", event => { if (event.code === "Space" || event.code === "Enter") { event.preventDefault(); endHold(); } });
  $("tune").addEventListener("blur", endHold);
  $("stop").addEventListener("click", () => { held = false; $("tune").classList.remove("held"); command("/api/stop", {}, { stop: true }); });
  document.addEventListener("keydown", event => { if (event.code === "Escape" && token) { event.preventDefault(); held = false; command("/api/stop", {}, { stop: true }); } });
  $("disconnect").addEventListener("click", () => loseConnection("Phone control released. Pair again when you are ready."));
  document.addEventListener("visibilitychange", () => { if (document.hidden && token) loseConnection("Page hidden. Transmission stopped; pair again to resume."); });
  window.addEventListener("pagehide", () => { if (token) loseConnection("Phone control released."); });
  window.addEventListener("blur", endHold);
  window.addEventListener("offline", () => { if (token) loseConnection("Network disconnected. The PC watchdog releases PTT; pair again to resume."); });
  preview();
  requestAnimationFrame(animateLeds);
  function consumeQrLink() {
    const qrCode = new URLSearchParams(window.location.hash.slice(1)).get("pair");
    if (qrCode !== null) {
      // Consume the scan once. A reload or reconnection must never silently
      // reclaim control after the session has ended.
      history.replaceState(null, "", window.location.pathname + window.location.search);
      if (/^[0-9a-f]{10}$/i.test(qrCode)) {
        $("code").value = qrCode.toUpperCase();
        pair(qrCode);
      }
    }
  }
  // Phone cameras may reuse a tab, producing a same-document navigation.
  window.addEventListener("hashchange", consumeQrLink);
  consumeQrLink();
})();
