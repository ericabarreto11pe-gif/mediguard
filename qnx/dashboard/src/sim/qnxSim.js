/*
 * Simulated QNX 8.0 safety controller. Mirrors what mg_controller will do once
 * the TCP/JSON link is in place. It is the ONLY place where safety decisions
 * are made: mission validation (M-rules), Payload Guardian (P-rules),
 * communication watchdogs (C-rules) and recovery checks (S-rules).
 *
 * Inputs : UI requests (via bridge) and Unity telemetry.
 * Outputs: state broadcasts + verdicts to the UI, robot_command to Unity.
 */
import {
  PROTOCOL_VERSION, CTRL_STATE, PAYLOAD_STATUS, PAYLOAD_SEVERITY, MISSION_STATUS, MISSION_ACTIVE,
  FAULT, ROBOT_CMD, RECOVERY_CHECKS, SEVERITY,
} from '../protocol/protocol.js';
import { patientById } from '../data/patients.js';
import { roomById, pathToRoom, pathToPharmacy } from '../data/hospital.js';

/* Safety thresholds (would live next to mg_proto.h constants) */
export const LIMITS = Object.freeze({
  UNITY_LINK_TIMEOUT_MS: 500,     // C1
  LINK_LATENCY_WARN_MS: 300,      // C2
  PAYLOAD_SENSOR_STALE_MS: 1000,  // P5
  PAYLOAD_UNDETECTED_MS: 1000,    // P4
  TILT_WARN_DEG: 12,              // P1
  GRIP_MIN_N: 28,                 // P1
  SLIP_CRIT_MM: 10,               // P2
  UNSTABLE_SPEED_FACTOR: 0.4,
  DELAY_SPEED_FACTOR: 0.5,
  RECOVERY_SPEED_FACTOR: 0.3,
  RECOVERY_DURATION_MS: 3000,
  LINK_STABLE_FOR_RESUME_MS: 3000, // S3
});

const PHYSICAL_FAULTS = new Set([FAULT.PACKAGE_UNSTABLE, FAULT.PACKAGE_DROP, FAULT.PACKAGE_LOST, FAULT.SENSOR_FREEZE, FAULT.OBSTACLE, FAULT.UNITY_CRASH]);
const PAYLOAD_FAULTS = new Set([FAULT.PACKAGE_UNSTABLE, FAULT.PACKAGE_DROP, FAULT.PACKAGE_LOST, FAULT.SENSOR_FREEZE]);

const out = (type, body) => ({ v: PROTOCOL_VERSION, type, src: 'qnx', ...body });

export class QnxControllerSim {
  /**
   * @param toUi    (msg) => void
   * @param toUnity (msg) => void
   * @param linkFaults object the bridge layer reads to simulate network faults
   */
  constructor(toUi, toUnity, linkFaults) {
    this.toUi = toUi;
    this.toUnity = toUnity;
    this.linkFaults = linkFaults;
    this.boot = 0;
    this.state = CTRL_STATE.STARTING;
    this.holdReason = '';
    this.holdRule = '';
    this.speedLimit = 1;
    this.warnings = [];
    this.faults = new Set();
    this.missions = [];
    this.missionSeq = 200;
    this.alerts = [];
    this.alertSeq = 0;
    this.events = [];
    this.eventSeq = 0;
    this.incident = null;
    this.incidentSeq = 0;
    this.recoveryUntil = 0;
    this.holdCauses = new Set();
    this.paused = false;
    this.unity = { lastRx: 0, linkUpSince: 0, latency: 0, telemetry: null, payload: null, obstacle: null, helloSeen: false };
    this.payload = { status: PAYLOAD_STATUS.NONE, severity: SEVERITY.NORMAL, rule: null, sensor_ok: true, lastSeq: -1, lastSeqChange: 0, undetectedSince: 0, goodSince: 0 };
    this.lastBroadcast = 0;
  }

  /* ============================ helpers ============================ */
  now() { return this._now; }

  event(level, src, text) {
    const e = { seq: ++this.eventSeq, t_ms: this.now(), level, src, msg: text };
    this.events.push(e);
    if (this.events.length > 300) this.events.shift();
    this.toUi(out('event', e));
    this.toUnity(out('event', e));
  }

  raiseAlert(severity, code, title, message) {
    // de-duplicate: same code still active and not acknowledged
    const open = this.alerts.find((a) => a.code === code && a.active);
    if (open) return open;
    const a = { alert_id: `AL-${String(++this.alertSeq).padStart(4, '0')}`, t_ms: this.now(), severity, code, title, message, active: true, acked: false, acked_by: null, mission_id: this.activeMission()?.mission_id ?? null };
    this.alerts.unshift(a);
    this.toUi(out('alert', a));
    this.toUnity(out('alert', a));
    if (this.incident) this.incidentLog(`Alert ${a.alert_id} [${code}] ${title}`);
    return a;
  }

  clearAlert(code) {
    for (const a of this.alerts) if (a.code === code && a.active) { a.active = false; this.toUi(out('alert', a)); }
  }

  activeMission() { return this.missions.find((m) => MISSION_ACTIVE.has(m.status)); }

  setMission(m, status, note) {
    m.status = status;
    m.history.push({ t_ms: this.now(), status, note: note || '' });
    m.updated_ms = this.now();
    this.toUi(out('mission_update', { mission: m }));
    this.toUnity(out('mission_update', { mission: m }));
  }

  cmd(command, extra = {}) {
    this.cmdSeq = (this.cmdSeq || 0) + 1;
    this.toUnity(out('robot_command', { id: this.cmdSeq, t_ms: this.now(), command, ...extra }));
  }

  verdict(req, accepted, rule, reason, extra = {}) {
    this.toUi(out('verdict', { id: req.id, request: req.type, accepted, rule, reason, t_ms: this.now(), ...extra }));
    this.event(accepted ? 'INFO' : 'WARNING', 'QNX', `${accepted ? 'Accepted' : 'Rejected'} ${req.type} (${rule}): ${reason}`);
    return accepted;
  }

  /* ========================== safety states ========================== */
  enterHold(rule, reason, { estop = false } = {}) {
    const target = estop ? CTRL_STATE.EMERGENCY_STOP : CTRL_STATE.SAFE_HOLD;
    const held = this.state === CTRL_STATE.EMERGENCY_STOP || this.state === CTRL_STATE.SAFE_HOLD;
    if (held && (this.state === CTRL_STATE.EMERGENCY_STOP || !estop)) {
      if (!this.holdCauses.has(rule)) { this.holdCauses.add(rule); this.incidentLog(`Additional cause: [${rule}] ${reason}`); }
      return;
    }
    this.holdCauses.add(rule);
    const prev = this.state;
    this.state = target;
    this.holdRule = rule;
    this.holdReason = reason;
    this.recoveryUntil = 0;
    this.cmd(ROBOT_CMD.HOLD);
    const m = this.activeMission();
    if (m && m.status !== MISSION_STATUS.ON_HOLD) { m.resumeStatus = m.status; this.setMission(m, MISSION_STATUS.ON_HOLD, `${rule}: ${reason}`); }
    this.event('CRITICAL', 'QNX', `${prev} -> ${target} [${rule}] ${reason}`);
    if (!this.incident || this.incident.closed) {
      const t = this.unity.telemetry;
      this.incident = {
        incident_id: `INC-${String(++this.incidentSeq).padStart(3, '0')}`,
        opened_ms: this.now(), closed: false, rule, reason, kind: estop ? 'EMERGENCY_STOP' : 'SAFE_HOLD',
        mission_id: m?.mission_id ?? null,
        robot_at: t ? [t.x, t.y] : null,
        payload_status: this.payload.status,
        timeline: [{ t_ms: this.now(), text: `${target} imposed by QNX - [${rule}] ${reason}` }],
        actions: [], resolution: null,
      };
    }
    this.pushIncident();
  }

  incidentLog(text) {
    if (!this.incident || this.incident.closed) return;
    this.incident.timeline.push({ t_ms: this.now(), text });
    this.pushIncident();
  }

  pushIncident() { this.toUi(out('incident', { incident: this.incident })); }

  /* ========================= recovery checks ========================= */
  recoveryChecks(decision = 'RESUME', operator = '', confirmed = false) {
    const t = this.unity.telemetry;
    const linkOk = this.unityLinkOk() && this.now() - this.unity.linkUpSince >= LIMITS.LINK_STABLE_FOR_RESUME_MS;
    const unacked = this.alerts.filter((a) => a.severity === SEVERITY.CRITICAL && !a.acked);
    const ps = this.payload.status;
    const m = this.activeMission();
    const payloadOk = !m || decision === 'ABORT_RETURN' || ps === PAYLOAD_STATUS.SECURED;
    const detail = {
      S1: unacked.length ? `${unacked.length} critical alert(s) not acknowledged` : 'OK',
      S2: this.faults.size ? `Active: ${[...this.faults].join(', ')}` : 'OK',
      S3: linkOk ? 'OK' : this.unityLinkOk() ? 'Link up, stabilising' : 'No telemetry from Unity',
      S4: t && t.speed_mps < 0.01 ? 'OK' : 'Robot still moving or unknown',
      S5: payloadOk ? 'OK' : `Payload is ${ps}: re-secure it or abort the mission`,
      S6: operator && confirmed ? `Confirmed by ${operator}` : 'Operator name and confirmation required',
    };
    const ok = {
      S1: !unacked.length, S2: !this.faults.size, S3: linkOk, S4: !!t && t.speed_mps < 0.01, S5: payloadOk, S6: !!operator && confirmed,
    };
    const checks = RECOVERY_CHECKS.map((c) => ({ ...c, ok: ok[c.id], detail: detail[c.id] }));
    return { checks, ready: checks.every((c) => c.ok) };
  }

  /* ========================= request handling ======================== */
  handleUi(req) {
    this._now = this._now ?? 0;
    switch (req.type) {
      case 'hello':
        this.toUi(out('welcome', {
          t_ms: this.now(), protocol: PROTOCOL_VERSION, controller: 'qnx-sim',
          missions: this.missions, alerts: this.alerts, events: this.events.slice(-120), incident: this.incident, limits: LIMITS,
        }));
        this.event('INFO', 'BRIDGE', 'Command Center connected');
        return;
      case 'heartbeat': return;
      case 'mission_create': return this.onMissionCreate(req);
      case 'mission_cancel': return this.onMissionCancel(req);
      case 'operator_hold':
        this.enterHold('OP1', `Operator hold requested by ${req.operator || 'staff'}`);
        this.raiseAlert(SEVERITY.WARNING, 'OP1', 'Operator hold', `Hold requested by ${req.operator || 'staff'}`);
        return this.verdict(req, true, 'OP1', 'Robot frozen. Use Safe Recovery to restart.');
      case 'emergency_stop':
        this.enterHold('OP2', `Emergency stop by ${req.operator || 'staff'}`, { estop: true });
        this.raiseAlert(SEVERITY.CRITICAL, 'OP2', 'Emergency stop', `Emergency stop pressed by ${req.operator || 'staff'}`);
        return this.verdict(req, true, 'OP2', 'Emergency stop engaged.');
      case 'fault_inject': return this.onFaultInject(req);
      case 'fault_clear': return this.onFaultClear(req);
      case 'alert_ack': {
        const a = this.alerts.find((x) => x.alert_id === req.alert_id);
        if (!a) return this.verdict(req, false, 'A1', 'Unknown alert');
        a.acked = true; a.acked_by = req.operator || 'staff'; a.acked_ms = this.now();
        this.toUi(out('alert', a));
        this.incidentLog(`${a.alert_id} acknowledged by ${a.acked_by}`);
        return this.verdict(req, true, 'A1', `${a.alert_id} acknowledged`);
      }
      case 'recovery_action': return this.onRecoveryAction(req);
      case 'recovery_request': return this.onRecoveryRequest(req);
      default:
        return this.verdict(req, false, 'R0', `Unknown request type "${req.type}"`);
    }
  }

  onMissionCreate(req) {
    const p = patientById(req.patient_id);
    if (!p) return this.verdict(req, false, 'M1', 'Unknown patient');
    if (!roomById(p.room)) return this.verdict(req, false, 'M1', `Unknown room ${p.room}`);
    if (this.state !== CTRL_STATE.ACTIVE) return this.verdict(req, false, 'M2', `Controller is ${this.state}: missions are only accepted when ACTIVE`);
    if (this.activeMission()) return this.verdict(req, false, 'M3', `Robot busy with ${this.activeMission().mission_id}`);
    if (!p.prescriptions.includes(req.item)) return this.verdict(req, false, 'M4', `"${req.item}" is not on ${p.name}'s active prescription`);
    if (!this.unityLinkOk()) return this.verdict(req, false, 'M5', 'Robot link not healthy');
    const m = {
      mission_id: `MSN-${++this.missionSeq}`, patient_id: p.id, patient_name: p.name, room: p.room,
      item: req.item, priority: req.priority || 'ROUTINE', requested_by: req.operator || 'staff', notes: req.notes || '',
      created_ms: this.now(), updated_ms: this.now(), status: MISSION_STATUS.REQUESTED, history: [{ t_ms: this.now(), status: 'REQUESTED', note: `by ${req.operator || 'staff'}` }],
    };
    this.missions.unshift(m);
    this.setMission(m, MISSION_STATUS.VALIDATED, 'M1-M5 passed');
    this.setMission(m, MISSION_STATUS.LOADING, 'Gripper closing on package at pharmacy');
    this.cmd(ROBOT_CMD.LOAD);
    return this.verdict(req, true, 'M1-M5', `${m.mission_id} validated: ${m.item} to room ${m.room}`, { mission_id: m.mission_id });
  }

  onMissionCancel(req) {
    const m = this.missions.find((x) => x.mission_id === req.mission_id);
    if (!m || !MISSION_ACTIVE.has(m.status)) return this.verdict(req, false, 'M6', 'No such active mission');
    if (this.state === CTRL_STATE.SAFE_HOLD || this.state === CTRL_STATE.EMERGENCY_STOP) {
      return this.verdict(req, false, 'M6', 'Robot is held: cancel through Safe Recovery (abort & return)');
    }
    this.setMission(m, MISSION_STATUS.ABORTED, `Cancelled by ${req.operator || 'staff'}`);
    const t = this.unity.telemetry;
    if (t) this.cmd(ROBOT_CMD.MOVE_PATH, { path: pathToPharmacy(t.x, t.y), purpose: 'RETURN' });
    return this.verdict(req, true, 'M6', `${m.mission_id} cancelled, robot returning to pharmacy`);
  }

  onFaultInject(req) {
    const f = req.fault;
    if (!Object.values(FAULT).includes(f)) return this.verdict(req, false, 'F1', `Unknown fault ${f}`);
    if (this.faults.has(f)) return this.verdict(req, false, 'F2', `${f} already active`);
    if (PAYLOAD_FAULTS.has(f) && !this.unity.payload?.present) return this.verdict(req, false, 'F3', 'No payload on board: start a mission first');
    this.faults.add(f);
    if (PHYSICAL_FAULTS.has(f)) this.toUnity(out('fault_apply', { t_ms: this.now(), fault: f, active: true }));
    if (f === FAULT.COMM_LOSS) this.linkFaults.commLoss = true;
    if (f === FAULT.NETWORK_DELAY) this.linkFaults.delayMs = 450;
    this.event('WARNING', 'LAB', `Fault injected: ${f}`);
    this.incidentLog(`Fault injected: ${f}`);
    return this.verdict(req, true, 'F0', `${f} injected - watch the controller react`);
  }

  onFaultClear(req) {
    const list = req.fault === 'ALL' ? [...this.faults] : [req.fault];
    for (const f of list) {
      if (!this.faults.delete(f)) continue;
      if (PHYSICAL_FAULTS.has(f)) this.toUnity(out('fault_apply', { t_ms: this.now(), fault: f, active: false }));
      if (f === FAULT.COMM_LOSS) this.linkFaults.commLoss = false;
      if (f === FAULT.NETWORK_DELAY) this.linkFaults.delayMs = 0;
      this.event('SUCCESS', 'LAB', `Fault cleared: ${f}`);
      this.incidentLog(`Fault cleared: ${f}`);
    }
    return this.verdict(req, true, 'F0', list.length ? `Cleared: ${list.join(', ')}` : 'Nothing to clear');
  }

  onRecoveryAction(req) {
    if (this.state !== CTRL_STATE.SAFE_HOLD && this.state !== CTRL_STATE.EMERGENCY_STOP) return this.verdict(req, false, 'S0', 'Recovery actions are only allowed while held');
    const t = this.unity.telemetry;
    if (req.action === 'RESECURE_PAYLOAD') {
      if (!t || t.speed_mps > 0.01) return this.verdict(req, false, 'S4', 'Robot must be stationary');
      if (this.faults.has(FAULT.PACKAGE_UNSTABLE)) return this.verdict(req, false, 'S2', 'Clear the PACKAGE_UNSTABLE fault first');
      if (this.unity.payload && !this.unity.payload.present && !this.unity.payload.on_ground) return this.verdict(req, false, 'S5', 'Payload is lost: abort the mission instead');
      this.cmd(ROBOT_CMD.REGRIP);
      this.incident?.actions.push({ t_ms: this.now(), action: 'RESECURE_PAYLOAD', by: req.operator });
      this.incidentLog(`${req.operator || 'Staff'} re-secured the payload (REGRIP sent to robot)`);
      return this.verdict(req, true, 'S5', 'REGRIP sent: Payload Guardian will re-assess');
    }
    return this.verdict(req, false, 'S0', `Unknown recovery action ${req.action}`);
  }

  onRecoveryRequest(req) {
    if (this.state !== CTRL_STATE.SAFE_HOLD && this.state !== CTRL_STATE.EMERGENCY_STOP) {
      // Robot froze on its own local watchdog (short downlink loss) while QNX was not holding: release it.
      if (this.unity.telemetry?.local_watchdog && this.state !== CTRL_STATE.STARTING) {
        this.cmd(ROBOT_CMD.RESUME);
        return this.verdict(req, true, 'S0', 'Robot local watchdog released: QNX was not holding');
      }
      return this.verdict(req, false, 'S0', `Nothing to recover: controller is ${this.state}`);
    }
    const decision = req.decision === 'ABORT_RETURN' ? 'ABORT_RETURN' : 'RESUME';
    const { checks, ready } = this.recoveryChecks(decision, req.operator, req.confirmed);
    if (!ready) {
      const failed = checks.filter((c) => !c.ok);
      this.incidentLog(`Recovery refused (${failed.map((c) => c.id).join(', ')})`);
      return this.verdict(req, false, failed[0].id, failed.map((c) => `${c.id}: ${c.detail}`).join(' | '), { checks });
    }
    const m = this.activeMission();
    const inc = this.incident;
    if (inc) {
      inc.resolution = { decision, operator: req.operator, comment: req.comment || '', t_ms: this.now() };
      this.incidentLog(`Recovery authorised by ${req.operator}: ${decision}${req.comment ? ` - "${req.comment}"` : ''}`);
      inc.closed = true; inc.closed_ms = this.now();
    }
    for (const a of this.alerts) if (a.active) { a.active = false; this.toUi(out('alert', a)); }
    this.state = CTRL_STATE.RECOVERY;
    this.holdCauses.clear();
    this.paused = false;
    this.recoveryUntil = this.now() + LIMITS.RECOVERY_DURATION_MS;
    this.holdReason = ''; this.holdRule = '';
    this.cmd(ROBOT_CMD.SET_SPEED_LIMIT, { factor: LIMITS.RECOVERY_SPEED_FACTOR });
    if (m && decision === 'ABORT_RETURN') {
      this.setMission(m, MISSION_STATUS.ABORTED, `Aborted after ${inc?.incident_id ?? 'incident'} by ${req.operator}`);
      this.cmd(ROBOT_CMD.CLEAR_PAYLOAD);
      const t = this.unity.telemetry;
      this.cmd(ROBOT_CMD.MOVE_PATH, { path: pathToPharmacy(t.x, t.y), purpose: 'RETURN' });
    } else if (m) {
      this.setMission(m, m.resumeStatus || MISSION_STATUS.IN_TRANSIT, `Resumed after ${inc?.incident_id ?? 'incident'} by ${req.operator}`);
    }
    this.cmd(ROBOT_CMD.RESUME);
    this.event('SUCCESS', 'QNX', `RECOVERY authorised by ${req.operator} (${decision}), reduced speed for ${LIMITS.RECOVERY_DURATION_MS / 1000} s`);
    this.pushIncident();
    return this.verdict(req, true, 'S1-S6', `All recovery checks passed: ${decision}`, { checks });
  }

  /* ========================== Unity inbound ========================== */
  handleUnity(m, now) {
    this._now = now;
    if (!this.unityLinkOk()) this.unity.linkUpSince = now;
    this.unity.lastRx = now;
    this.unity.latency = Math.max(0, now - (m.t_ms ?? now));
    switch (m.type) {
      case 'hello':
        this.unity.helloSeen = true;
        this.event('INFO', 'UNITY', m.restarted ? 'Unity simulator restarted (robot comes up frozen)' : 'Unity simulator connected');
        break;
      case 'robot_telemetry': this.unity.telemetry = m; this.onRobotTelemetry(m); break;
      case 'payload_telemetry': this.unity.payload = m; break;
      case 'obstacle': this.unity.obstacle = m; break;
      default: break;
    }
  }

  unityLinkOk() { return this.unity.lastRx > 0 && this.now() - this.unity.lastRx < LIMITS.UNITY_LINK_TIMEOUT_MS; }

  onRobotTelemetry(t) {
    const m = this.activeMission();
    if (!m || !t.last_action_done) return;
    const blocked = this.state === CTRL_STATE.SAFE_HOLD || this.state === CTRL_STATE.EMERGENCY_STOP;
    if (blocked) return;
    switch (t.last_action_done) {
      case 'LOAD':
        if (m.status === MISSION_STATUS.LOADING) {
          this.setMission(m, MISSION_STATUS.IN_TRANSIT, `Package secured, heading to room ${m.room}`);
          this.cmd(ROBOT_CMD.MOVE_PATH, { path: pathToRoom(m.room), purpose: 'DELIVERY' });
        }
        break;
      case 'ARRIVED':
        if (m.status === MISSION_STATUS.IN_TRANSIT) {
          this.setMission(m, MISSION_STATUS.ARRIVED, `At room ${m.room}`);
          this.cmd(ROBOT_CMD.RELEASE);
        }
        break;
      case 'RELEASE':
        if (m.status === MISSION_STATUS.ARRIVED) {
          this.setMission(m, MISSION_STATUS.DELIVERED, `Handed over in room ${m.room}`);
          this.setMission(m, MISSION_STATUS.RETURNING, 'Returning to pharmacy');
          this.cmd(ROBOT_CMD.MOVE_PATH, { path: pathToPharmacy(t.x, t.y), purpose: 'RETURN' });
          this.event('SUCCESS', 'QNX', `${m.mission_id} delivered to room ${m.room}`);
        }
        break;
      case 'ARRIVED_HOME':
        if (m.status === MISSION_STATUS.RETURNING) this.setMission(m, MISSION_STATUS.COMPLETED, 'Robot back at pharmacy');
        break;
      default: break;
    }
  }

  /* ========================= Payload Guardian ======================== */
  classifyPayload(now) {
    const p = this.unity.payload;
    const g = this.payload;
    if (!p) return g;
    if (p.sensor_seq !== g.lastSeq) { g.lastSeq = p.sensor_seq; g.lastSeqChange = now; }
    g.sensor_ok = now - g.lastSeqChange < LIMITS.PAYLOAD_SENSOR_STALE_MS;
    if (!p.detected && p.present === false && !p.on_ground) {
      // Either nothing was ever loaded, or the package vanished during a mission.
      const m = this.activeMission();
      const shouldCarry = m && [MISSION_STATUS.IN_TRANSIT, MISSION_STATUS.PAUSED, MISSION_STATUS.ON_HOLD].includes(m.status) && g.status !== PAYLOAD_STATUS.NONE;
      if (shouldCarry) {
        if (!g.undetectedSince) g.undetectedSince = now;
        if (now - g.undetectedSince > LIMITS.PAYLOAD_UNDETECTED_MS) return this.setPayload(PAYLOAD_STATUS.LOST, 'P4');
        return g;
      }
      g.undetectedSince = 0;
      return this.setPayload(PAYLOAD_STATUS.NONE, null);
    }
    g.undetectedSince = 0;
    if (!p.attached && p.on_ground) return this.setPayload(PAYLOAD_STATUS.DROPPED, 'P3');
    if (!p.attached) return this.setPayload(PAYLOAD_STATUS.LOST, 'P4');
    if (p.slip_mm > LIMITS.SLIP_CRIT_MM) return this.setPayload(PAYLOAD_STATUS.SLIPPING, 'P2');
    const unstable = p.tilt_deg > LIMITS.TILT_WARN_DEG || p.grip_force_n < LIMITS.GRIP_MIN_N;
    if (unstable) { g.goodSince = 0; return this.setPayload(PAYLOAD_STATUS.UNSTABLE, 'P1'); }
    // hysteresis: stay UNSTABLE until 1.5 s of good readings
    if (g.status === PAYLOAD_STATUS.UNSTABLE) {
      if (!g.goodSince) g.goodSince = now;
      if (now - g.goodSince < 1500) return g;
    }
    // SLIPPING / DROPPED / LOST only go back to SECURED after REGRIP (slip reset to 0, attached)
    return this.setPayload(PAYLOAD_STATUS.SECURED, null);
  }

  setPayload(status, rule) {
    const g = this.payload;
    if (g.status !== status) {
      this.event(PAYLOAD_SEVERITY[status] === 'CRITICAL' ? 'CRITICAL' : PAYLOAD_SEVERITY[status] === 'WARNING' ? 'WARNING' : 'INFO', 'GUARDIAN', `Payload ${g.status} -> ${status}${rule ? ` [${rule}]` : ''}`);
      this.incidentLog(`Payload Guardian: ${g.status} -> ${status}`);
    }
    g.status = status; g.rule = rule; g.severity = PAYLOAD_SEVERITY[status];
    return g;
  }

  /* ============================= tick ============================== */
  tick(now) {
    this._now = now;
    if (!this.boot) this.boot = now;
    this.toUnity(out('heartbeat', { t_ms: now }));

    const linkOk = this.unityLinkOk();

    // STARTING -> ACTIVE once Unity is talking
    if (this.state === CTRL_STATE.STARTING && linkOk && now - this.boot > 1500) {
      this.state = CTRL_STATE.ACTIVE;
      this.cmd(ROBOT_CMD.RESUME);
      this.event('SUCCESS', 'QNX', 'Self-test passed: controller ACTIVE');
    }

    const held = this.state === CTRL_STATE.SAFE_HOLD || this.state === CTRL_STATE.EMERGENCY_STOP;

    // C1: Unity link watchdog
    if (this.state !== CTRL_STATE.STARTING && !linkOk) {
      if (!held) this.enterHold('C1', `No telemetry from robot for > ${LIMITS.UNITY_LINK_TIMEOUT_MS} ms (communication loss)`);
      this.raiseAlert(SEVERITY.CRITICAL, 'C1', 'Robot communication lost', 'QNX lost the robot link and imposed SAFE_HOLD. Unity froze itself through its local watchdog.');
    }

    // Payload Guardian
    const g = this.classifyPayload(now);
    if (g.status === PAYLOAD_STATUS.SLIPPING) {
      this.enterHold('P2', 'Package slipping from the gripper - stopped before it falls');
      this.raiseAlert(SEVERITY.CRITICAL, 'P2', 'Package slipping', 'Payload Guardian detected slip. Robot stopped before the package could fall.');
    } else if (g.status === PAYLOAD_STATUS.DROPPED) {
      this.enterHold('P3', 'Package dropped on the floor - human intervention required');
      this.raiseAlert(SEVERITY.CRITICAL, 'P3', 'Package dropped', 'The package fell from the gripper. Staff must inspect the package before any restart.');
    } else if (g.status === PAYLOAD_STATUS.LOST) {
      this.enterHold('P4', 'Package not detected on the robot - package lost');
      this.raiseAlert(SEVERITY.CRITICAL, 'P4', 'Package lost', 'The package is no longer detected. Locate it before any restart.');
    }
    if (!g.sensor_ok && this.unity.payload?.present) {
      this.enterHold('P5', 'Payload sensors frozen - payload state unknown');
      this.raiseAlert(SEVERITY.CRITICAL, 'P5', 'Payload sensor frozen', 'No fresh payload readings for 1 s. Treated as unsafe.');
    }

    // Warnings (degraded but moving)
    const warnings = [];
    let factor = 1;
    let pause = false;
    if (g.status === PAYLOAD_STATUS.UNSTABLE) {
      warnings.push({ code: 'P1', msg: 'Package unstable - speed limited to 40 %' });
      factor = Math.min(factor, LIMITS.UNSTABLE_SPEED_FACTOR);
      this.raiseAlert(SEVERITY.WARNING, 'P1', 'Package unstable', 'Tilt or grip force out of range. Robot slowed down.');
    } else this.clearAlert('P1');
    if (linkOk && this.unity.latency > LIMITS.LINK_LATENCY_WARN_MS) {
      warnings.push({ code: 'C2', msg: `Network latency ${Math.round(this.unity.latency)} ms - speed limited to 50 %` });
      factor = Math.min(factor, LIMITS.DELAY_SPEED_FACTOR);
      this.raiseAlert(SEVERITY.WARNING, 'C2', 'High network latency', 'Robot telemetry is delayed. Speed reduced.');
    } else this.clearAlert('C2');
    if (this.unity.obstacle?.present) {
      warnings.push({ code: 'O1', msg: `Obstacle at ${this.unity.obstacle.distance_m} m - robot paused` });
      pause = true;
      this.raiseAlert(SEVERITY.WARNING, 'O1', 'Obstacle in path', 'Robot paused until the path is clear.');
    } else this.clearAlert('O1');
    // the obstacle fault ends on its own when the person walks away
    if (this.unity.obstacle?.present) this.obstacleSeen = true;
    else if (this.obstacleSeen && this.faults.has(FAULT.OBSTACLE)) {
      this.obstacleSeen = false; this.faults.delete(FAULT.OBSTACLE);
      this.event('SUCCESS', 'UNITY', 'Obstacle cleared, path free');
    }
    this.warnings = warnings;

    // recovery window
    if (this.state === CTRL_STATE.RECOVERY) {
      factor = Math.min(factor, LIMITS.RECOVERY_SPEED_FACTOR);
      if (now >= this.recoveryUntil) { this.state = CTRL_STATE.ACTIVE; this.event('SUCCESS', 'QNX', 'Recovery complete: controller ACTIVE, nominal speed'); }
    }
    if (this.state === CTRL_STATE.ACTIVE && warnings.length) this.state = CTRL_STATE.WARNING;
    else if (this.state === CTRL_STATE.WARNING && !warnings.length) this.state = CTRL_STATE.ACTIVE;

    // apply speed / pause to the robot when something changed
    if (!(this.state === CTRL_STATE.SAFE_HOLD || this.state === CTRL_STATE.EMERGENCY_STOP)) {
      if (factor !== this.speedLimit) { this.speedLimit = factor; this.cmd(ROBOT_CMD.SET_SPEED_LIMIT, { factor }); }
      if (pause !== this.paused) {
        this.paused = pause;
        this.cmd(pause ? ROBOT_CMD.PAUSE : ROBOT_CMD.RESUME);
        const m = this.activeMission();
        if (m && pause && m.status === MISSION_STATUS.IN_TRANSIT) this.setMission(m, MISSION_STATUS.PAUSED, 'Obstacle in path');
        if (m && !pause && m.status === MISSION_STATUS.PAUSED) this.setMission(m, MISSION_STATUS.IN_TRANSIT, 'Path clear');
      }
    }

    if (now - this.lastBroadcast >= 200) { this.lastBroadcast = now; this.broadcast(now); }
  }

  broadcast(now) {
    const held = this.state === CTRL_STATE.SAFE_HOLD || this.state === CTRL_STATE.EMERGENCY_STOP;
    const t = this.unity.telemetry;
    const linkOk = this.unityLinkOk();
    // Unity shows the controller state on its own HUD
    this.toUnity(out('controller_state', {
      t_ms: now, ctrl_state: this.state, hold_reason: this.holdReason, hold_rule: this.holdRule,
      speed_limit: held ? 0 : this.speedLimit, payload_status: this.payload.status, payload_severity: this.payload.severity,
      active_mission_id: this.activeMission()?.mission_id ?? null,
    }));
    this.toUi(out('system_state', {
      t_ms: now, uptime_ms: now - this.boot, ctrl_state: this.state, hold_reason: this.holdReason, hold_rule: this.holdRule,
      speed_limit: held ? 0 : this.speedLimit, warnings: this.warnings, faults: [...this.faults],
      links: { unity: { ok: linkOk, age_ms: this.unity.lastRx ? now - this.unity.lastRx : null, latency_ms: Math.round(this.unity.latency) }, qnx: { ok: true } },
      recovery: held ? this.recoveryChecks('RESUME') : null,
      active_mission_id: this.activeMission()?.mission_id ?? null,
      incident_id: this.incident && !this.incident.closed ? this.incident.incident_id : null,
    }));
    this.toUi(out('robot_state', {
      t_ms: now, online: linkOk, mode: linkOk ? t?.mode : 'OFFLINE', x: t?.x, y: t?.y, heading_deg: t?.heading_deg, speed_mps: t?.speed_mps,
      speed_limit: t?.speed_limit, battery_pct: t?.battery_pct, gripper: t?.gripper, arm: t?.arm, local_watchdog: t?.local_watchdog,
    }));
    const p = this.unity.payload;
    this.toUi(out('payload_state', {
      t_ms: now, status: this.payload.status, severity: this.payload.severity, rule: this.payload.rule, sensor_ok: this.payload.sensor_ok,
      grip_force_n: p?.grip_force_n, tilt_deg: p?.tilt_deg, slip_mm: p?.slip_mm, attached: p?.attached, on_ground: p?.on_ground, detected: p?.detected, x: p?.x, y: p?.y,
    }));
  }
}
