/*
 * MediGuard shared protocol (v1) - single source of truth for the dashboard.
 *
 * The same JSON messages travel on every hop:
 *   React  <--WebSocket (1 JSON object per frame)-->  Node.js bridge
 *   bridge <--TCP, NDJSON (1 JSON object per line)-->  QNX safety controller
 *   QNX    <--TCP, NDJSON-->                           Unity 6 robot simulator
 *
 * Authority: QNX is the ONLY safety authority. React displays state and sends
 * requests; every request gets a `verdict` from QNX. Unity reports raw sensor
 * facts and executes `robot_command`s. The bridge forwards messages verbatim.
 *
 * See docs/PROTOCOL.md for the full specification.
 */

export const PROTOCOL_VERSION = 1;

/* ------------------------------------------------------------------ */
/* Allowed states                                                      */
/* ------------------------------------------------------------------ */

/** Safety controller state (QNX). Maps to mg_ctrl_state: STARTING, ACTIVE, HOLD. */
export const CTRL_STATE = Object.freeze({
  STARTING: 'STARTING',
  ACTIVE: 'ACTIVE',
  WARNING: 'WARNING',            // degraded: robot slowed or paused, mission continues
  SAFE_HOLD: 'SAFE_HOLD',        // == MG_CS_HOLD: everything frozen, human decision required
  EMERGENCY_STOP: 'EMERGENCY_STOP',
  RECOVERY: 'RECOVERY',          // authorized controlled restart in progress
});

/** Robot motion mode (reported by Unity, extends mg_robot_mode). */
export const ROBOT_MODE = Object.freeze({
  IDLE: 'IDLE',
  LOADING: 'LOADING',
  MOVING: 'MOVING',
  DELIVERING: 'DELIVERING',      // handing the payload over (== DISPENSING)
  RETURNING: 'RETURNING',
  PAUSED: 'PAUSED',              // stopped on WARNING (obstacle, slip risk)
  HOLD: 'HOLD',                  // frozen by QNX or by its own watchdog
  OFFLINE: 'OFFLINE',            // no telemetry
});

/** Payload Guardian classification (computed by QNX from Unity sensor facts). */
export const PAYLOAD_STATUS = Object.freeze({
  NONE: 'NONE',                  // robot carries nothing
  SECURED: 'SECURED',
  UNSTABLE: 'UNSTABLE',
  SLIPPING: 'SLIPPING',
  DROPPED: 'DROPPED',
  LOST: 'LOST',
});

export const SEVERITY = Object.freeze({
  NORMAL: 'NORMAL',
  INFO: 'INFO',
  WARNING: 'WARNING',
  CRITICAL: 'CRITICAL',
});

/** Severity imposed by each payload status. */
export const PAYLOAD_SEVERITY = Object.freeze({
  NONE: SEVERITY.NORMAL,
  SECURED: SEVERITY.NORMAL,
  UNSTABLE: SEVERITY.WARNING,
  SLIPPING: SEVERITY.CRITICAL,
  DROPPED: SEVERITY.CRITICAL,
  LOST: SEVERITY.CRITICAL,
});

export const MISSION_STATUS = Object.freeze({
  REQUESTED: 'REQUESTED',
  REJECTED: 'REJECTED',
  VALIDATED: 'VALIDATED',
  LOADING: 'LOADING',
  IN_TRANSIT: 'IN_TRANSIT',
  PAUSED: 'PAUSED',
  ON_HOLD: 'ON_HOLD',
  ARRIVED: 'ARRIVED',
  DELIVERED: 'DELIVERED',
  RETURNING: 'RETURNING',
  COMPLETED: 'COMPLETED',
  ABORTED: 'ABORTED',
});

/** Missions in one of these states occupy the robot. */
export const MISSION_ACTIVE = new Set([
  'VALIDATED', 'LOADING', 'IN_TRANSIT', 'PAUSED', 'ON_HOLD', 'ARRIVED', 'DELIVERED', 'RETURNING',
]);

export const PRIORITY = Object.freeze({ ROUTINE: 'ROUTINE', URGENT: 'URGENT', STAT: 'STAT' });

/** Faults the Fault Injection Lab can request. QNX decides whether to accept. */
export const FAULT = Object.freeze({
  PACKAGE_UNSTABLE: 'PACKAGE_UNSTABLE',
  PACKAGE_DROP: 'PACKAGE_DROP',
  PACKAGE_LOST: 'PACKAGE_LOST',
  COMM_LOSS: 'COMM_LOSS',
  NETWORK_DELAY: 'NETWORK_DELAY',
  UNITY_CRASH: 'UNITY_CRASH',
  SENSOR_FREEZE: 'SENSOR_FREEZE',
  OBSTACLE: 'OBSTACLE',
});

/** Commands QNX sends to Unity. */
export const ROBOT_CMD = Object.freeze({
  LOAD: 'LOAD',                  // close gripper on the package at the pharmacy
  MOVE_PATH: 'MOVE_PATH',        // follow waypoints {path:[[x,y],...], speed}
  SET_SPEED_LIMIT: 'SET_SPEED_LIMIT', // {factor: 0..1}
  PAUSE: 'PAUSE',
  HOLD: 'HOLD',                  // freeze drive, arm and gripper
  RESUME: 'RESUME',
  RELEASE: 'RELEASE',            // hand the package over at destination
  REGRIP: 'REGRIP',              // re-secure the package after staff intervention
  CLEAR_PAYLOAD: 'CLEAR_PAYLOAD', // staff removed the package from the robot
});

/** Recovery checks evaluated by QNX before any restart (Safe Recovery). */
export const RECOVERY_CHECKS = Object.freeze([
  { id: 'S1', label: 'All critical alerts acknowledged by staff' },
  { id: 'S2', label: 'No active fault (injected faults cleared)' },
  { id: 'S3', label: 'Unity robot link healthy for 3 s' },
  { id: 'S4', label: 'Robot stationary' },
  { id: 'S5', label: 'Payload secured, or mission aborted' },
  { id: 'S6', label: 'Operator identified and checklist confirmed' },
]);

/* ------------------------------------------------------------------ */
/* Message types                                                       */
/* ------------------------------------------------------------------ */

/** UI -> QNX (through the bridge). Every request carries an `id` and gets a `verdict`. */
export const UI_TO_QNX = Object.freeze({
  HELLO: 'hello',
  HEARTBEAT: 'heartbeat',
  MISSION_CREATE: 'mission_create',
  MISSION_CANCEL: 'mission_cancel',
  OPERATOR_HOLD: 'operator_hold',
  EMERGENCY_STOP: 'emergency_stop',
  FAULT_INJECT: 'fault_inject',
  FAULT_CLEAR: 'fault_clear',
  ALERT_ACK: 'alert_ack',
  RECOVERY_ACTION: 'recovery_action',
  RECOVERY_REQUEST: 'recovery_request',
});

/** QNX -> UI. */
export const QNX_TO_UI = Object.freeze({
  WELCOME: 'welcome',
  SYSTEM_STATE: 'system_state',
  ROBOT_STATE: 'robot_state',
  PAYLOAD_STATE: 'payload_state',
  MISSION_UPDATE: 'mission_update',
  ALERT: 'alert',
  EVENT: 'event',
  INCIDENT: 'incident',
  VERDICT: 'verdict',
});

/** Unity <-> QNX. */
export const UNITY_TO_QNX = Object.freeze({
  HELLO: 'hello',
  ROBOT_TELEMETRY: 'robot_telemetry',
  PAYLOAD_TELEMETRY: 'payload_telemetry',
  OBSTACLE: 'obstacle',
});
export const QNX_TO_UNITY = Object.freeze({
  HEARTBEAT: 'heartbeat',
  ROBOT_COMMAND: 'robot_command',
  FAULT_APPLY: 'fault_apply',    // simulation only: ask Unity to simulate a physical fault
});

/* ------------------------------------------------------------------ */
/* Helpers                                                             */
/* ------------------------------------------------------------------ */

let nextId = 1;

/** Build a UI request. `src` is always "ui"; QNX answers with a verdict carrying the same id. */
export function request(type, payload = {}) {
  return { v: PROTOCOL_VERSION, type, id: nextId++, src: 'ui', t_ms: Date.now(), ...payload };
}

/** Minimal structural validation used by both transports before dispatching. */
export function isValidMessage(m) {
  return !!m && typeof m === 'object' && m.v === PROTOCOL_VERSION && typeof m.type === 'string';
}

export const severityRank = (s) => ({ NORMAL: 0, INFO: 0, WARNING: 1, CRITICAL: 2 }[s] ?? 0);
