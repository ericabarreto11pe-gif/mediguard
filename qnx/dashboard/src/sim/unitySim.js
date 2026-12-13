/*
 * Simulated Unity 6 robot (digital twin) - stands in for the real Unity scene
 * until it is connected. It only does what Unity will do:
 *   - executes robot_command messages from QNX,
 *   - reports RAW sensor facts (robot_telemetry, payload_telemetry, obstacle),
 *   - never classifies the payload and never decides a safety reaction,
 *     except its own local watchdog: no QNX heartbeat for 400 ms -> freeze.
 * The C# scripts in Unity should mirror this behaviour message for message.
 */
import { PROTOCOL_VERSION, ROBOT_CMD, ROBOT_MODE } from '../protocol/protocol.js';
import { PHARMACY } from '../data/hospital.js';

const BASE_SPEED = 1.2;          // m/s
const NOMINAL_GRIP_N = 40;
const LOCAL_WATCHDOG_MS = 400;   // Unity QnxLink.localWatchdogMs (below QNX C1 500 ms)

const msg = (type, body) => ({ v: PROTOCOL_VERSION, type, src: 'unity', ...body });

export class UnityRobotSim {
  constructor(send) {
    this.send = send;
    this.crashed = false;
    this.faults = { unstable: false, sensorFreeze: false, obstacleUntil: 0 };
    this.lastQnxHeartbeat = 0;
    this.localHold = false;
    this.robot = {
      x: PHARMACY.x, y: PHARMACY.y, heading: 0, speed: 0,
      mode: ROBOT_MODE.IDLE, path: [], purpose: null, speedLimit: 1,
      paused: false, held: true, battery: 96, actionUntil: 0, pendingAction: null, lastActionDone: null,
    };
    this.payload = this.emptyPayload();
    this.sensorSeq = 0;
    this.frozenPayload = null;
    this.instability = 0;        // 0..1, grows while the PACKAGE_UNSTABLE fault is applied
  }

  emptyPayload() {
    return { present: false, attached: false, grip_force_n: 0, tilt_deg: 0, slip_mm: 0, on_ground: false, detected: false, x: null, y: null };
  }

  /* ------------------------- inbound from QNX ------------------------- */
  receive(m, now) {
    if (this.crashed) return;
    if (m.type === 'heartbeat') { this.lastQnxHeartbeat = now; return; }
    if (m.type === 'fault_apply') { this.applyFault(m.fault, m.active, now); return; }
    if (m.type !== 'robot_command') return;
    const r = this.robot;
    switch (m.command) {
      case ROBOT_CMD.LOAD:
        r.mode = ROBOT_MODE.LOADING; r.pendingAction = 'LOAD'; r.actionUntil = now + 2000; break;
      case ROBOT_CMD.MOVE_PATH:
        r.path = m.path.map((p) => [...p]); r.purpose = m.purpose; // a path never releases HOLD/PAUSE: only RESUME does
        r.mode = m.purpose === 'RETURN' ? ROBOT_MODE.RETURNING : ROBOT_MODE.MOVING; break;
      case ROBOT_CMD.SET_SPEED_LIMIT: r.speedLimit = Math.max(0, Math.min(1, m.factor)); break;
      case ROBOT_CMD.PAUSE: r.paused = true; break;
      case ROBOT_CMD.HOLD: r.held = true; break;
      case ROBOT_CMD.RESUME: r.held = false; r.paused = false; this.localHold = false; break;
      case ROBOT_CMD.RELEASE:
        r.mode = ROBOT_MODE.DELIVERING; r.pendingAction = 'RELEASE'; r.actionUntil = now + 2000; break;
      case ROBOT_CMD.REGRIP:
        if (this.payload.present || this.payload.on_ground) {
          this.instability = 0;
          this.payload = { ...this.emptyPayload(), present: true, attached: true, detected: true, grip_force_n: NOMINAL_GRIP_N };
        }
        break;
      case ROBOT_CMD.CLEAR_PAYLOAD: this.instability = 0; this.payload = this.emptyPayload(); break;
      default: break;
    }
  }

  applyFault(fault, active, now) {
    const p = this.payload;
    switch (fault) {
      case 'PACKAGE_UNSTABLE': this.faults.unstable = active; break;
      case 'PACKAGE_DROP':
        if (active && p.present) Object.assign(p, { attached: false, on_ground: true, grip_force_n: 0, tilt_deg: 90, x: this.robot.x + 0.4, y: this.robot.y });
        break;
      case 'PACKAGE_LOST':
        if (active && p.present) Object.assign(p, { attached: false, detected: false, on_ground: false, grip_force_n: 0, x: null, y: null });
        break;
      case 'SENSOR_FREEZE': this.faults.sensorFreeze = active; this.frozenPayload = active ? { ...this.payloadMsgBody() } : null; break;
      case 'OBSTACLE': this.faults.obstacleUntil = active ? now + 6000 : 0; break;
      case 'UNITY_CRASH':
        if (active) { this.crashed = true; }
        else if (this.crashed) { // restart: like mg_robot, come back up frozen
          this.crashed = false; this.robot.held = true; this.robot.speed = 0; this.lastQnxHeartbeat = now;
          this.send(msg('hello', { client: 'unity', version: PROTOCOL_VERSION, restarted: true, t_ms: now }));
        }
        break;
      default: break;
    }
  }

  /* ------------------------------ physics ------------------------------ */
  tick(dt, now) {
    if (this.crashed) return;
    const r = this.robot;
    const p = this.payload;

    // Local watchdog: Unity freezes itself if QNX goes silent (stricter, never more permissive).
    if (now - this.lastQnxHeartbeat > LOCAL_WATCHDOG_MS && this.lastQnxHeartbeat > 0) this.localHold = true;

    const obstacle = this.faults.obstacleUntil > now;
    const blocked = r.held || r.paused || this.localHold;

    // timed actions (load / hand-over)
    if (r.pendingAction && now >= r.actionUntil && !blocked) {
      if (r.pendingAction === 'LOAD') {
        this.payload = { ...this.emptyPayload(), present: true, attached: true, detected: true, grip_force_n: NOMINAL_GRIP_N };
      } else if (r.pendingAction === 'RELEASE') {
        this.payload = this.emptyPayload();
      }
      r.lastActionDone = r.pendingAction; r.pendingAction = null; r.mode = ROBOT_MODE.IDLE;
    }

    // drive
    let speed = 0;
    if (!blocked && !r.pendingAction && r.path.length) {
      const [tx, ty] = r.path[0];
      const dx = tx - r.x, dy = ty - r.y;
      const d = Math.hypot(dx, dy);
      speed = BASE_SPEED * r.speedLimit;
      const step = speed * dt;
      if (d > 0.01) r.heading = (Math.atan2(dy, dx) * 180) / Math.PI;
      if (d <= step) { r.x = tx; r.y = ty; r.path.shift(); } else { r.x += (dx / d) * step; r.y += (dy / d) * step; }
      if (!r.path.length) { r.mode = ROBOT_MODE.IDLE; r.lastActionDone = r.purpose === 'RETURN' ? 'ARRIVED_HOME' : 'ARRIVED'; }
    }
    r.speed = speed;
    r.battery = Math.max(5, r.battery - speed * dt * 0.02);

    // payload physics
    if (p.present && p.attached) {
      this.instability = this.faults.unstable ? Math.min(1, this.instability + dt / 3) : Math.max(0, this.instability - dt / 2);
      const wobble = Math.sin(now / 180) * (1 + 19 * this.instability);
      p.tilt_deg = Math.abs(wobble) + Math.random() * 0.6;
      p.grip_force_n = NOMINAL_GRIP_N - 22 * this.instability + (Math.random() - 0.5);
      if (this.instability > 0.5 && speed > 0) p.slip_mm += speed * dt * 15 * this.instability;
      if (p.slip_mm > 30 && speed > 0) Object.assign(p, { attached: false, on_ground: true, grip_force_n: 0, tilt_deg: 90, x: r.x, y: r.y });
      p.x = r.x; p.y = r.y;
    }

    // telemetry (raw facts only)
    this.send(msg('robot_telemetry', {
      t_ms: now,
      mode: this.localHold || r.held ? ROBOT_MODE.HOLD : r.paused ? ROBOT_MODE.PAUSED : r.mode,
      x: +r.x.toFixed(3), y: +r.y.toFixed(3), heading_deg: +r.heading.toFixed(1), speed_mps: +speed.toFixed(3),
      speed_limit: r.speedLimit, path_remaining: r.path.length, battery_pct: +r.battery.toFixed(1),
      gripper: p.attached ? 'CLOSED' : 'OPEN', arm: r.pendingAction ? 'ACTIVE' : 'STOWED',
      local_watchdog: this.localHold, last_action_done: r.lastActionDone,
    }));
    r.lastActionDone = null;

    this.send(msg('payload_telemetry', this.faults.sensorFreeze ? { ...this.frozenPayload, t_ms: now } : { ...this.payloadMsgBody(), t_ms: now }));
    this.send(msg('obstacle', { t_ms: now, present: obstacle, distance_m: obstacle ? 0.8 : null }));
  }

  payloadMsgBody() {
    if (!this.faults.sensorFreeze) this.sensorSeq += 1;
    const p = this.payload;
    return {
      sensor_seq: this.sensorSeq, present: p.present, attached: p.attached, detected: p.detected,
      grip_force_n: +p.grip_force_n.toFixed(1), tilt_deg: +p.tilt_deg.toFixed(1), slip_mm: +p.slip_mm.toFixed(1),
      on_ground: p.on_ground, x: p.x, y: p.y,
    };
  }
}
