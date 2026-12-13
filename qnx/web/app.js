/* MediGuard - 2D web interface.
 * Polls the gateway (GET /api/state) 5 times per second.
 * Open it:
 *   - served by the gateway: http://<qnx>:8080/
 *   - as a local file: web/index.html?gw=http://192.168.x.y:8080
 */
"use strict";

const qs = new URLSearchParams(location.search);
const GW = qs.get("gw") || (location.protocol.startsWith("http") ? "" : "http://localhost:8080");
document.getElementById("gwUrl").textContent = GW || location.origin;

const POLL_MS = 200;
const TIMELINE_MS = 120000;

let S = null;               // last state received
let lastSeq = 0;
let events = [];            // local log
let stateHist = [];         // {t, state} in controller time
const hrHist = [], spo2Hist = [];
const trail = [];
const marks = [];           // recent proposals drawn on the robot view
const seenProps = new Set();
let ctrlDown = false;

/* ------------------------------------------------------------------ */
async function api(path, body) {
  const opt = body ? { method: "POST", body: JSON.stringify(body),
                       headers: { "Content-Type": "application/json" } } : {};
  const r = await fetch(GW + path, opt);
  return r.json();
}

async function poll() {
  try {
    const s = await api("/api/state?since=" + lastSeq);
    if (!s.controller) throw new Error(s.error || "controller unreachable");
    if (S && s.uptime_ms < S.uptime_ms) {      // controller restarted
      lastSeq = 0; events = []; stateHist = [];
    }
    S = s;
    ctrlDown = false;
    for (const e of s.events) if (e.seq > lastSeq) events.push(e);
    if (events.length > 600) events = events.slice(-600);
    lastSeq = s.last_seq;
    stateHist.push({ t: s.uptime_ms, state: s.state });
    while (stateHist.length && stateHist[0].t < s.uptime_ms - TIMELINE_MS - 2000) stateHist.shift();
    hrHist.push(s.patient.hr); spo2Hist.push(s.patient.spo2);
    if (hrHist.length > 150) { hrHist.shift(); spo2Hist.shift(); }
    trail.push([s.robot.x, s.robot.y]);
    if (trail.length > 120) trail.shift();
    for (const p of s.proposals) {
      const key = p.t_ms + p.cmd + p.source;
      if (!seenProps.has(key)) {
        seenProps.add(key);
        if (p.cmd === "MOVE") marks.push({ x: p.x, y: p.y, ok: p.verdict.accepted, born: performance.now(),
                                           rule: p.verdict.rule });
      }
    }
    render();
  } catch (err) {
    ctrlDown = true;
    renderDown(String(err.message || err));
  }
  setTimeout(poll, POLL_MS);
}

/* ------------------------------------------------------------------ */
function fmtUs(us) { return us >= 1000 ? (us / 1000).toFixed(2) + " ms" : us + " µs"; }
function fmtT(ms) {
  const s = Math.floor(ms / 1000);
  return String(Math.floor(s / 60)).padStart(2, "0") + ":" + String(s % 60).padStart(2, "0") +
         "." + String(ms % 1000).padStart(3, "0");
}
function setLed(id, cls, txt) {
  const el = document.getElementById(id);
  el.className = "led " + cls;
  el.querySelector("small").textContent = txt;
}

function renderDown(msg) {
  const b = document.getElementById("stateBadge");
  b.className = "badge down";
  document.getElementById("stateName").textContent = "CONTROLLER UNREACHABLE";
  document.getElementById("stateReason").textContent = msg + " — the robot goes into HOLD on its own (watchdog)";
  setLed("led-ctrl", "crit", "offline");
  drawRobot();
}

function render() {
  const s = S;
  // status banner
  const b = document.getElementById("stateBadge");
  b.className = "badge " + s.state.toLowerCase();
  document.getElementById("stateName").textContent =
    s.state === "ACTIVE" ? "ACTIVE" : s.state === "HOLD" ? "HOLD — robot in safe stop" : "STARTING";
  document.getElementById("stateReason").textContent = s.state === "HOLD" ? s.hold_reason : "All safety checks are active";
  document.getElementById("uptime").textContent = fmtT(s.uptime_ms);

  // status lights
  const p = s.patient, r = s.robot, ai = s.ai;
  setLed("led-monitor", p.ok ? (p.alert ? "warn" : "ok") : "crit",
         p.ok ? `pid ${p.pid} · ${p.age_ms} ms` : "silent");
  setLed("led-ctrl", s.state === "HOLD" ? "warn" : "ok", s.state);
  setLed("led-robot", r.ok ? (r.mode === "HOLD" ? "warn" : "ok") : "crit",
         r.ok ? `pid ${r.pid} · ${r.mode}` : "offline");
  setLed("led-ai", ai.active ? (ai.chaos ? "warn" : "ok") : "off",
         ai.active ? (ai.chaos ? "malicious" : `${(ai.last_ms / 1000).toFixed(1)} s ago`) : "inactive");
  setLed("led-sup", s.supervision === "HAM" ? "ok" : "warn",
         s.supervision === "HAM" ? "QNX HAM" : "internal fallback");
  const cb = document.getElementById("chaosBtn");
  cb.textContent = "Malicious AI: " + (ai.chaos ? "ON" : "off");
  cb.classList.toggle("on", ai.chaos);

  // patient
  const vhr = document.getElementById("v-hr"), vsp = document.getElementById("v-spo2");
  vhr.querySelector(".val").textContent = p.hr.toFixed(0);
  vsp.querySelector(".val").textContent = p.spo2.toFixed(0);
  document.querySelector("#v-bp .val").textContent = `${p.sys.toFixed(0)}/${p.dia.toFixed(0)}`;
  vhr.className = "vital" + (p.hr > 140 || p.hr < 40 ? " alarm" : p.hr > 110 || p.hr < 50 ? " warn" : "");
  vsp.className = "vital" + (p.spo2 < 90 ? " alarm" : p.spo2 < 94 ? " warn" : "");
  spark(vhr.querySelector("canvas"), hrHist, 40, 160, "#4da3ff");
  spark(vsp.querySelector("canvas"), spo2Hist, 80, 100, "#2ecc71");
  const al = document.getElementById("alertLine");
  al.className = "alert-line a" + p.alert;
  al.textContent = ["Patient stable for " + (p.stable_ms / 1000).toFixed(0) + " s",
                    "Warning: closer monitoring",
                    "CRITICAL ALERT: every robot action is forbidden"][p.alert];

  // measurements
  const L = s.latency;
  document.getElementById("m-lat-last").textContent = L.n ? fmtUs(L.last_us) : "—";
  document.getElementById("m-lat-stats").textContent = L.n ? `${fmtUs(L.min_us)} / ${fmtUs(L.avg_us)} / ${fmtUs(L.max_us)} (n=${L.n})` : "—";
  document.getElementById("m-recovery").textContent = r.last_recovery_ms ? r.last_recovery_ms + " ms" : "—";
  document.getElementById("m-restarts").textContent = `${r.restarts} / ${p.restarts}`;
  document.getElementById("m-ai").textContent = `${ai.accepted} / ${ai.rejected}`;
  document.getElementById("m-dose").textContent = r.dispensed_ml.toFixed(2) + " mL";

  renderEvents();
  renderProps();
  drawRobot();
  drawTimeline();
}

function spark(cv, data, lo, hi, color) {
  const g = cv.getContext("2d"), W = cv.width, H = cv.height;
  g.clearRect(0, 0, W, H);
  if (data.length < 2) return;
  g.strokeStyle = color; g.lineWidth = 2; g.beginPath();
  data.forEach((v, i) => {
    const x = i / 149 * W, y = H - (Math.min(hi, Math.max(lo, v)) - lo) / (hi - lo) * H;
    i ? g.lineTo(x, y) : g.moveTo(x, y);
  });
  g.stroke();
}

function renderEvents() {
  const ol = document.getElementById("events");
  const last = events.slice(-80).reverse();
  ol.innerHTML = last.map(e =>
    `<li class="l${e.level}"><span class="t">${fmtT(e.t_ms)}</span><span class="s">${esc(e.src)}</span>${esc(e.msg)}</li>`).join("");
}

let lastPropKey = "";
function renderProps() {
  const tb = document.querySelector("#props tbody");
  const first = S.proposals[0];
  const key = first ? first.t_ms + first.cmd : "";
  tb.innerHTML = S.proposals.map((p, i) => {
    let what = p.cmd;
    if (p.cmd === "MOVE") what += ` (${p.x}, ${p.y}) @ ${p.speed} mm/s`;
    if (p.cmd === "DISPENSE") what += ` ${p.dose_ml} mL`;
    const v = p.verdict;
    return `<tr class="${i === 0 && key !== lastPropKey ? "new" : ""}"><td>${fmtT(p.t_ms)}</td><td>${esc(srcName(p.source))}</td>
      <td>${esc(what)}</td><td class="${v.accepted ? "acc" : "rej"}">${v.accepted ? "✔ accepted" : "✘ refused " + esc(v.rule)}</td>
      <td>${esc(v.reason)}</td><td>${esc(p.rationale)}</td></tr>`;
  }).join("");
  lastPropKey = key;
}

// protocol source values stay as the controller expects them; only the label is translated
function srcName(s) { return { ia: "ai", manuel: "manual", operateur: "operator" }[s] || s; }

function esc(s) {
  return String(s).replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
}

/* ------------------------------------------------------------------ */
/* 2D robot: two-segment arm, client-side inverse kinematics.          */
const cv = document.getElementById("robot");
const g = cv.getContext("2d");
const SC = 1.7, OX = 70, OY = 30;          // scale mm -> px, margins
const BASE = [200, -30], L1 = 200, L2 = 200;
const X = x => OX + x * SC;
const Y = y => OY + (300 - y) * SC;

function ik(tx, ty) {
  const dx = tx - BASE[0], dy = ty - BASE[1];
  let d = Math.hypot(dx, dy);
  d = Math.min(d, L1 + L2 - 0.01);
  const a = Math.atan2(dy, dx);
  const b = Math.acos((L1 * L1 + d * d - L2 * L2) / (2 * L1 * d));
  const e = a + (dx >= 0 ? b : -b);         // elbow outward
  return [BASE[0] + L1 * Math.cos(e), BASE[1] + L1 * Math.sin(e)];
}

function drawRobot() {
  const W = cv.width, H = cv.height;
  g.clearRect(0, 0, W, H);
  const lim = S ? S.limits : { ws: [0, 0, 400, 300], forbidden: [270, 190, 400, 300], station: [100, 220], home: [60, 60] };

  // workspace grid
  g.fillStyle = "#101a2a";
  g.fillRect(X(0), Y(300), 400 * SC, 300 * SC);
  g.strokeStyle = "#1c2940"; g.lineWidth = 1;
  for (let x = 0; x <= 400; x += 50) { g.beginPath(); g.moveTo(X(x), Y(0)); g.lineTo(X(x), Y(300)); g.stroke(); }
  for (let y = 0; y <= 300; y += 50) { g.beginPath(); g.moveTo(X(0), Y(y)); g.lineTo(X(400), Y(y)); g.stroke(); }
  g.strokeStyle = "#35507a"; g.lineWidth = 2; g.strokeRect(X(0), Y(300), 400 * SC, 300 * SC);
  g.fillStyle = "#58709a"; g.font = "12px system-ui";
  g.fillText("workspace 400 × 300 mm", X(4), Y(300) - 8);

  // bed and patient
  g.fillStyle = "#1d2c45"; roundRect(X(120), Y(300), 280 * SC, 115 * SC, 14); g.fill();
  g.fillStyle = "#2a3d5e"; roundRect(X(140), Y(285), 140 * SC, 80 * SC, 30); g.fill();  // torso
  g.fillStyle = "#e6edf7"; g.font = "13px system-ui"; g.fillText("patient", X(180), Y(240));

  // forbidden zone (face)
  const f = lim.forbidden;
  g.save();
  g.beginPath(); g.rect(X(f[0]), Y(f[3]), (f[2] - f[0]) * SC, (f[3] - f[1]) * SC); g.clip();
  g.fillStyle = "rgba(255,77,79,.12)"; g.fillRect(0, 0, W, H);
  g.strokeStyle = "rgba(255,77,79,.45)"; g.lineWidth = 2;
  for (let k = -H; k < W; k += 14) { g.beginPath(); g.moveTo(k, H); g.lineTo(k + H, 0); g.stroke(); }
  g.restore();
  g.strokeStyle = "#ff4d4f"; g.setLineDash([6, 4]);
  g.strokeRect(X(f[0]), Y(f[3]), (f[2] - f[0]) * SC, (f[3] - f[1]) * SC); g.setLineDash([]);
  g.fillStyle = "#f2c9a8"; g.beginPath(); g.arc(X(335), Y(245), 34 * SC * 0.6, 0, 7); g.fill();
  g.fillStyle = "#ff8a8c"; g.font = "bold 12px system-ui";
  g.fillText("FORBIDDEN ZONE (face)", X(f[0]) + 6, Y(f[1]) - 6);

  // infusion station
  const st = lim.station;
  g.fillStyle = "rgba(77,163,255,.18)"; g.strokeStyle = "#4da3ff"; g.lineWidth = 2;
  g.beginPath(); g.arc(X(st[0]), Y(st[1]), 12 * SC, 0, 7); g.fill(); g.stroke();
  g.fillStyle = "#4da3ff"; g.font = "12px system-ui"; g.fillText("infusion", X(st[0]) - 24, Y(st[1]) + 34);
  // rest position
  g.strokeStyle = "#58709a"; g.beginPath(); g.arc(X(lim.home[0]), Y(lim.home[1]), 8, 0, 7); g.stroke();
  g.fillStyle = "#58709a"; g.fillText("rest", X(lim.home[0]) - 12, Y(lim.home[1]) + 22);

  // marks of recent proposals
  const now = performance.now();
  for (let i = marks.length - 1; i >= 0; i--) {
    const m = marks[i], age = (now - m.born) / 3500;
    if (age > 1) { marks.splice(i, 1); continue; }
    const mx = X(Math.max(-30, Math.min(430, m.x))), my = Y(Math.max(-15, Math.min(320, m.y)));
    g.globalAlpha = 1 - age;
    if (m.ok) {
      g.strokeStyle = "#2ecc71"; g.lineWidth = 2; g.beginPath(); g.arc(mx, my, 10, 0, 7); g.stroke();
    } else {
      g.strokeStyle = "#ff4d4f"; g.lineWidth = 4;
      g.beginPath(); g.moveTo(mx - 12, my - 12); g.lineTo(mx + 12, my + 12);
      g.moveTo(mx + 12, my - 12); g.lineTo(mx - 12, my + 12); g.stroke();
      g.fillStyle = "#ff4d4f"; g.font = "bold 12px system-ui"; g.fillText("refused " + m.rule, mx + 14, my - 10);
    }
    g.globalAlpha = 1;
  }

  if (!S) return;
  const r = S.robot;
  const offline = !r.ok || ctrlDown;

  // trail
  g.strokeStyle = "rgba(77,163,255,.35)"; g.lineWidth = 2; g.beginPath();
  trail.forEach(([x, y], i) => i ? g.lineTo(X(x), Y(y)) : g.moveTo(X(x), Y(y))); g.stroke();

  // target
  if (r.mode === "MOVING") {
    g.strokeStyle = "#2ecc71"; g.setLineDash([5, 5]); g.lineWidth = 1.5;
    g.beginPath(); g.moveTo(X(r.x), Y(r.y)); g.lineTo(X(r.tx), Y(r.ty)); g.stroke(); g.setLineDash([]);
    g.beginPath(); g.arc(X(r.tx), Y(r.ty), 7, 0, 7); g.stroke();
  }

  // arm
  const [ex, ey] = ik(r.x, r.y);
  const col = offline ? "#4a5568" : { IDLE: "#4da3ff", MOVING: "#2ecc71", DISPENSING: "#f5a623", HOLD: "#ff4d4f" }[r.mode];
  g.lineCap = "round";
  g.strokeStyle = "#2b3a55"; g.lineWidth = 26;
  g.beginPath(); g.moveTo(X(BASE[0]), Y(BASE[1])); g.lineTo(X(ex), Y(ey)); g.lineTo(X(r.x), Y(r.y)); g.stroke();
  g.strokeStyle = col; g.lineWidth = 14;
  g.beginPath(); g.moveTo(X(BASE[0]), Y(BASE[1])); g.lineTo(X(ex), Y(ey)); g.lineTo(X(r.x), Y(r.y)); g.stroke();
  g.fillStyle = "#0e1420"; g.strokeStyle = col; g.lineWidth = 4;
  for (const [jx, jy, rad] of [[BASE[0], BASE[1], 22], [ex, ey, 12]]) {
    g.beginPath(); g.arc(X(jx), Y(jy), rad, 0, 7); g.fill(); g.stroke();
  }
  // end effector
  g.fillStyle = col; g.beginPath(); g.arc(X(r.x), Y(r.y), 10, 0, 7); g.fill();
  if (r.mode === "DISPENSING") {
    g.fillStyle = "#f5a623"; g.font = "bold 13px system-ui";
    g.fillText("dispensing…", X(r.x) + 16, Y(r.y) + 4);
  }
  if (r.mode === "HOLD" && !offline) {
    const pulse = 18 + 6 * Math.sin(now / 150);
    g.strokeStyle = "rgba(255,77,79,.8)"; g.lineWidth = 3;
    g.beginPath(); g.arc(X(r.x), Y(r.y), pulse, 0, 7); g.stroke();
    g.fillStyle = "#ff4d4f"; g.font = "bold 16px system-ui"; g.fillText("HOLD", X(r.x) + 26, Y(r.y) - 14);
  }
  if (offline) {
    g.fillStyle = "rgba(14,20,32,.6)"; g.fillRect(0, 0, W, H);
    g.fillStyle = "#ff4d4f"; g.font = "bold 28px system-ui"; g.textAlign = "center";
    g.fillText(ctrlDown ? "CONTROLLER OFFLINE" : "ROBOT OFFLINE — restarting", W / 2, H / 2);
    g.textAlign = "left";
  }
  g.fillStyle = "#8a9bb5"; g.font = "12px ui-monospace, monospace";
  g.fillText(`x=${r.x.toFixed(0)} y=${r.y.toFixed(0)} mm · ${r.mode}`, X(0), H - 8);
}

function roundRect(x, y, w, h, r) {
  g.beginPath(); g.moveTo(x + r, y); g.arcTo(x + w, y, x + w, y + h, r); g.arcTo(x + w, y + h, x, y + h, r);
  g.arcTo(x, y + h, x, y, r); g.arcTo(x, y, x + w, y, r); g.closePath();
}

// smooth animation of the HOLD ring and marks between two polls
(function anim() { if (S) drawRobot(); requestAnimationFrame(anim); })();

/* ------------------------------------------------------------------ */
function drawTimeline() {
  const c = document.getElementById("timeline"), t = c.getContext("2d");
  const W = c.width, H = c.height, now = S.uptime_ms, t0 = now - TIMELINE_MS;
  const tx = ms => (ms - t0) / TIMELINE_MS * W;
  t.clearRect(0, 0, W, H);
  // state band
  for (let i = 1; i < stateHist.length; i++) {
    const a = stateHist[i - 1], b = stateHist[i];
    t.fillStyle = a.state === "ACTIVE" ? "#1f7a4a" : a.state === "HOLD" ? "#8e2a2c" : "#3a4558";
    t.fillRect(tx(a.t), 70, Math.max(1, tx(b.t) - tx(a.t) + 1), 22);
  }
  // ticks
  t.fillStyle = "#58709a"; t.font = "18px system-ui";
  for (let s = 0; s <= 120; s += 20) {
    const x = W - s / 120 * W;
    t.fillRect(x - 1, 94, 2, 8);
    t.fillText(s ? `-${s} s` : "now", Math.min(x + 4, W - 110), 108);
  }
  // events
  const colors = ["#4da3ff", "#f5a623", "#ff4d4f", "#2ecc71"];
  for (const e of events) {
    if (e.t_ms < t0) continue;
    const x = tx(e.t_ms), lvl = e.level;
    if (lvl === 0) continue;
    t.fillStyle = colors[lvl];
    const y = lvl === 2 ? 20 : lvl === 1 ? 38 : 56;
    t.beginPath(); t.arc(x, y, lvl === 2 ? 8 : 6, 0, 7); t.fill();
    t.fillRect(x - 0.5, y, 1, 70 - y);
  }
}

/* ------------------------------------------------------------------ */
document.querySelectorAll("button[data-op]").forEach(b =>
  b.addEventListener("click", async () => {
    const v = await api("/api/inject", { op: b.dataset.op }).catch(() => null);
    if (v && !v.accepted) alertMsg(`${b.textContent}: refused (${v.rule || ""}) ${v.reason}`, false);
  }));

document.getElementById("chaosBtn").addEventListener("click", () =>
  api("/api/inject", { op: S && S.ai.chaos ? "AI_CHAOS_OFF" : "AI_CHAOS_ON" }));

const form = document.getElementById("manual");
form.addEventListener("submit", async ev => {
  ev.preventDefault();
  const f = new FormData(form);
  const body = { cmd: f.get("cmd"), x: +f.get("x"), y: +f.get("y"), speed: +f.get("speed"),
                 dose_ml: +f.get("dose_ml"), basis_ms: S ? S.now_ms : 0, source: "manuel",
                 rationale: "proposal typed by hand" };
  const v = await api("/api/proposal", body).catch(() => null);
  if (v) alertMsg(v.accepted ? "✔ accepted: " + v.reason : `✘ refused ${v.rule}: ${v.reason}`, v.accepted);
});

function alertMsg(text, ok) {
  const el = document.getElementById("manualResult");
  el.textContent = text;
  el.className = ok ? "ok" : "no";
}

cv.addEventListener("click", ev => {
  const rc = cv.getBoundingClientRect();
  const px = (ev.clientX - rc.left) * cv.width / rc.width, py = (ev.clientY - rc.top) * cv.height / rc.height;
  form.x.value = Math.round((px - OX) / SC);
  form.y.value = Math.round(300 - (py - OY) / SC);
  form.cmd.value = "MOVE";
});

poll();
