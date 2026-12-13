// MediGuard - standalone simulation mode: a small emulation of the QNX
// safety controller INSIDE Unity, so the robot can be demonstrated without
// QNX connected. It speaks exactly the messages of PROTOCOL.md v1 through
// the same IQnxLink interface as the real TCP client, so switching to the
// real system is only an Inspector change on MessageDispatcher.
//
// IMPORTANT: this is a test double. In the real system every decision below
// is taken by the QNX controller, never by Unity.
//
// Emulated (PROTOCOL.md §3, §4, §8):
//   - heartbeat 20 Hz, controller_state 5 Hz + on change;
//   - payload rules P1-P5, link rule C1 (no Unity message > 500 ms),
//     obstacle rule O1 (WARNING + PAUSE until clear), OP1 / OP2;
//   - recovery_request with checks S1-S6, RECOVERY at 30 % for 3 s, then ACTIVE;
//   - a delivery mission: LOAD at the pharmacy -> Room 204 -> RELEASE -> return.
// Simulation-only extras (not in the shared spec, Unity dashboard only):
//   patient_vitals, mission, event; optional patient rule PT1 (critical patient -> SAFE_HOLD).
// Keys: M start mission, G staff re-secure the payload (= React "RESECURE_PAYLOAD"),
//       F10 patient desaturation, F11 patient monitor crash.
using System.Collections.Generic;
using UnityEngine;

namespace MediGuard.Communication
{
    public class SimulationMode : MonoBehaviour, IQnxLink
    {
        [Header("Hospital layout (metres; 1 Unity unit = 1 m)")]
        [Tooltip("Delivery destination. Empty = Room 204 at (32, 16.5) from the shared spec.")]
        public Transform room204Point;
        [Tooltip("Return position (the pharmacy). Empty = where the robot starts.")]
        public Transform homePoint;
        [Tooltip("Robot root. Empty = found automatically.")]
        public Transform robot;
        [Tooltip("Route through the corridor (y = corridorY) and the room door, as in the spec. Off for a small test scene.")]
        public bool useCorridor = false;
        public float corridorY = 10f;
        public float roomDoorY = 13f;

        [Header("Rule thresholds (PROTOCOL.md §4)")]
        public float tiltWarnDeg = 12f;
        public float gripMinN = 28f;
        public float slipCriticalMm = 10f;
        public float notDetectedLostSeconds = 1f;
        public float sensorFrozenSeconds = 1f;
        public float unityLinkTimeout = 0.5f;
        public float warningSpeedLimit = 0.4f;
        public float recoverySpeedLimit = 0.3f;
        public float recoverySeconds = 3f;
        public float linkHealthyForRecovery = 3f;

        [Header("Simulation-only patient rule")]
        [Tooltip("PT1: critical patient alert -> SAFE_HOLD (from the original MediGuard rule R3).")]
        public bool patientRuleEnabled = true;

        [Header("Keys")]
        public bool enableHotkeys = true;

        public string Description => "SIMULATION (no QNX)";
        public bool IsConnected => _open;

        // ---- link plumbing
        private readonly Queue<string> _toUnity = new Queue<string>();
        private bool _open;
        private float _outageUntil;
        private bool InOutage => Time.unscaledTime < _outageUntil;

        // ---- controller state
        private string _state = "STARTING", _reason = "Controller starting", _rule = "";
        private float _speedLimit;
        private float _startTime, _recoveryUntil = -1f;
        private int _cmdId = 1;
        private string _lastStateKey = "";
        private bool _pausedForObstacle;

        // ---- Unity link
        private float _lastUnityMsg = -1f, _linkHealthySince = -1f;

        // ---- payload
        private QnxMessage _payload;
        private double _lastSeq = -1;
        private float _lastSeqChange, _lastDetected;
        private bool _carrying;
        private string _payloadStatus = "NONE", _payloadSeverity = "NORMAL";

        // ---- robot
        private float _robotSpeed;
        private bool _obstacle;

        // ---- patient (simulation only)
        private float _hr = 74, _spo2 = 98, _sys = 120, _dia = 80, _temp = 36.8f;
        private float _desatUntil = -1f, _monitorDeadUntil = -1f, _lastVitals;
        private int _alert;

        // ---- mission
        private enum Step { None, Loading, ToRoom, Releasing, Returning }
        private Step _step = Step.None;
        private string _missionId = "";
        private Vector2 _home;

        private float _nextHb, _nextState, _nextVitals;

        private bool Held => _state == "SAFE_HOLD" || _state == "EMERGENCY_STOP";

        // ============================================================ IQnxLink
        public void Open()
        {
            _open = true;
            _startTime = Time.unscaledTime;
            if (robot == null)
            {
                var rc = FindFirstObjectByType<MediGuard.RobotSystems.RobotController>();
                if (rc != null) robot = rc.transform;
            }
            _home = homePoint != null ? (Vector2)homePoint.position : robot != null ? (Vector2)robot.position : new Vector2(4f, 10f);
            Log("INFO", "sim", "Simulation mode: emulated QNX controller (no QNX connected)");
        }

        public void Close() => _open = false;

        public void SimulateOutage(float seconds) => _outageUntil = Time.unscaledTime + seconds;

        public bool TryReceive(out string jsonLine)
        {
            jsonLine = null;
            if (!_open || _toUnity.Count == 0) return false;
            jsonLine = _toUnity.Dequeue();
            return true;
        }

        /// <summary>Unity -> "QNX".</summary>
        public void Send(string jsonLine)
        {
            if (!_open || InOutage) return;
            if (!QnxMessage.TryParse(jsonLine, out var m, out _)) return;
            float now = Time.unscaledTime;
            if (_lastUnityMsg < 0 || now - _lastUnityMsg > unityLinkTimeout) _linkHealthySince = now;
            _lastUnityMsg = now;

            switch (m.Type)
            {
                case Protocol.Hello:
                    if (m.Bool("restarted")) Log("WARNING", "unity", "Robot simulator restarted");
                    break;
                case Protocol.PayloadTelemetry: _payload = m; break;
                case Protocol.RobotTelemetry: OnRobotTelemetry(m); break;
                case Protocol.Obstacle: _obstacle = m.Bool("present"); break;
                case Protocol.ReqEmergencyStop: OnEmergencyStop(m); break;
                case Protocol.ReqOperatorHold: OnOperatorHold(m); break;
                case Protocol.ReqRecovery: OnRecovery(m); break;
            }
        }

        private void Emit(QnxMessage m)
        {
            if (InOutage) return; // the "network" is down in both directions
            m.With("src", "qnx");
            _toUnity.Enqueue(m.ToJson());
            while (_toUnity.Count > 2000) _toUnity.Dequeue();
        }

        // ============================================================ main loop
        private void Update()
        {
            if (!_open) return;
            float now = Time.unscaledTime;

            if (enableHotkeys)
            {
                if (Input.GetKeyDown(KeyCode.M)) StartDeliveryMission();
                if (Input.GetKeyDown(KeyCode.G)) ResecurePayload();
                if (Input.GetKeyDown(KeyCode.F10)) InjectPatientDesaturation();
                if (Input.GetKeyDown(KeyCode.F11)) InjectMonitorCrash();
            }

            UpdatePatient(now);
            Evaluate(now);

            if (now >= _nextHb) { _nextHb = now + 0.05f; Emit(QnxMessage.Create(Protocol.Heartbeat)); }
            string key = _state + "|" + _reason + "|" + _payloadStatus + "|" + _speedLimit;
            if (now >= _nextState || key != _lastStateKey) { _nextState = now + 0.2f; _lastStateKey = key; EmitState(); }
            if (now >= _nextVitals && now >= _monitorDeadUntil) { _nextVitals = now + 0.5f; EmitVitals(); }
        }

        private void Evaluate(float now)
        {
            bool linkOk = _lastUnityMsg > 0 && now - _lastUnityMsg <= unityLinkTimeout;

            if (_state == "STARTING")
            {
                if (linkOk && now - _startTime > 1.5f)
                {
                    SetActive("self-test passed, Unity link up");
                    EmitState();
                    Emit(Cmd(Protocol.CmdResume)); // as the QNX reference does on STARTING -> ACTIVE
                }
                return;
            }

            // C1 - robot simulator silent.
            if (!linkOk) Hold("C1", "No Unity telemetry for more than 500 ms");

            ClassifyPayload(now);

            // PT1 (simulation only) - patient.
            if (patientRuleEnabled)
            {
                if (_lastVitals > 0 && now - _lastVitals > 1f) Hold("PT1", "Patient monitoring data unavailable");
                else if (_alert == 2) Hold("PT1", "Critical patient alert");
            }

            if (Held) return;

            if (_state == "RECOVERY")
            {
                if (now >= _recoveryUntil) SetActive("recovery completed");
                return;
            }

            // Non-latching warnings: O1 obstacle (pause), P1 unstable payload (40 %).
            if (_obstacle)
            {
                if (!_pausedForObstacle) { _pausedForObstacle = true; Emit(Cmd(Protocol.CmdPause)); }
                SetWarning("O1", "Obstacle reported - robot paused", 0f);
            }
            else
            {
                if (_pausedForObstacle) { _pausedForObstacle = false; Emit(Cmd(Protocol.CmdResume)); }
                if (_payloadStatus == "UNSTABLE") SetWarning("P1", "Payload unstable - speed limited to 40 %", warningSpeedLimit);
                else if (_state == "WARNING") SetActive("warning cleared");
            }
        }

        private void ClassifyPayload(float now)
        {
            if (_payload == null) return;

            double seq = _payload.Num("sensor_seq", -1);
            if (seq != _lastSeq) { _lastSeq = seq; _lastSeqChange = now; }

            bool present = _payload.Bool("present"), attached = _payload.Bool("attached");
            bool detected = _payload.Bool("detected"), onGround = _payload.Bool("on_ground");
            float tilt = _payload.F("tilt_deg"), grip = _payload.F("grip_force_n"), slip = _payload.F("slip_mm");
            if (detected) _lastDetected = now;
            if (attached) _carrying = true;

            // Unity reports present=false only when the robot is empty on purpose
            // (before LOAD, after the hand-over or after CLEAR_PAYLOAD).
            if (!present) _carrying = false;
            if (!_carrying) { SetPayload("NONE", "NORMAL"); return; }

            if (now - _lastSeqChange > sensorFrozenSeconds)
                Hold("P5", "Payload sensor frozen (sensor_seq unchanged) - unknown is unsafe");
            else if (!attached && onGround)
            {
                SetPayload("DROPPED", "CRITICAL");
                Hold("P3", "Payload dropped - human intervention required");
            }
            else if (!attached || now - _lastDetected > notDetectedLostSeconds)
            {
                SetPayload("LOST", "CRITICAL");
                Hold("P4", "Payload lost during the mission");
            }
            else if (slip > slipCriticalMm)
            {
                SetPayload("SLIPPING", "CRITICAL");
                Hold("P2", $"Payload slipping ({slip:F0} mm) - stopped before the fall");
            }
            else if (tilt > tiltWarnDeg || grip < gripMinN)
                SetPayload("UNSTABLE", "WARNING");
            else
                SetPayload("SECURED", "NORMAL");
        }

        // ============================================================ state changes
        private void Hold(string rule, string reason) => EnterHeld("SAFE_HOLD", rule, reason);

        private void EnterHeld(string state, string rule, string reason)
        {
            if (Held && !(state == "EMERGENCY_STOP" && _state == "SAFE_HOLD")) return; // keep the first cause
            _state = state;
            _rule = rule;
            _reason = reason;
            _speedLimit = 0f;
            _recoveryUntil = -1f;
            Emit(Cmd(Protocol.CmdHold));
            EmitAlert("CRITICAL", rule, state, reason);
            Log("CRITICAL", "qnx", $"{state} [{rule}] {reason}");
            EmitState();
        }

        private void SetWarning(string rule, string reason, float speed)
        {
            if (_state == "WARNING" && _rule == rule) return;
            _state = "WARNING";
            _rule = rule;
            _reason = reason;
            _speedLimit = speed;
            EmitAlert("WARNING", rule, "WARNING", reason);
            Log("WARNING", "qnx", $"WARNING [{rule}] {reason}");
        }

        private void SetActive(string why)
        {
            _state = "ACTIVE";
            _rule = "";
            _reason = "";
            _speedLimit = 1f;
            Log("SUCCESS", "qnx", "ACTIVE - " + why);
        }

        private void SetPayload(string status, string severity)
        {
            if (status == _payloadStatus) return;
            _payloadStatus = status;
            _payloadSeverity = severity;
            Log(severity == "CRITICAL" ? "CRITICAL" : severity == "WARNING" ? "WARNING" : "INFO", "payload", "Payload " + status);
        }

        // ============================================================ operator requests
        private void OnEmergencyStop(QnxMessage m)
        {
            EnterHeld("EMERGENCY_STOP", "OP2", "Emergency stop by " + m.Str("operator", "operator"));
            Verdict(m, true, "OP2", "Emergency stop applied");
        }

        private void OnOperatorHold(QnxMessage m)
        {
            Hold("OP1", "Operator hold by " + m.Str("operator", "operator"));
            Verdict(m, true, "OP1", "Hold applied");
        }

        private void OnRecovery(QnxMessage m)
        {
            float now = Time.unscaledTime;
            string decision = m.Str("decision", "RESUME").ToUpperInvariant();
            bool abort = decision == "ABORT_RETURN";

            if (!Held)
            {
                // QNX is not holding: Unity froze on its own (e.g. a short downlink loss). Authorize it to continue.
                Verdict(m, true, "S0", "Controller is " + _state + ": RESUME sent to clear the robot's local freeze");
                Emit(Cmd(Protocol.CmdResume));
                return;
            }
            // S1 (alerts acknowledged): the Unity operator's confirmed request counts as the acknowledgement here.
            if (_payload != null && now - _lastSeqChange > sensorFrozenSeconds)
            { Verdict(m, false, "S2", "Active fault: payload sensor frozen"); return; }
            if (_obstacle) { Verdict(m, false, "S2", "Active fault: obstacle still reported"); return; }
            if (_lastUnityMsg < 0 || now - _lastUnityMsg > unityLinkTimeout || now - _linkHealthySince < linkHealthyForRecovery)
            { Verdict(m, false, "S3", $"Unity link must be healthy for {linkHealthyForRecovery:F0} s"); return; }
            if (_robotSpeed > 0.05f) { Verdict(m, false, "S4", "Robot is not stationary"); return; }
            bool payloadOk = !_carrying || _payloadStatus == "SECURED" || _payloadStatus == "UNSTABLE";
            if (!payloadOk && !abort)
            { Verdict(m, false, "S5", $"Payload is {_payloadStatus}: re-secure it first (key G) or choose ABORT_RETURN"); return; }
            if (!m.Bool("confirmed") || string.IsNullOrEmpty(m.Str("operator")))
            { Verdict(m, false, "S6", "Operator name and confirmed checklist required"); return; }
            if (patientRuleEnabled && (_alert == 2 || now - _lastVitals > 1f))
            { Verdict(m, false, "PT1", "Patient still critical or not monitored"); return; }

            // Accepted: RECOVERY at 30 % for 3 s, then ACTIVE.
            _state = "RECOVERY";
            _rule = "S1-S6";
            _reason = abort ? "Recovery: aborting mission and returning" : "Recovery: resuming mission at reduced speed";
            _speedLimit = recoverySpeedLimit;
            _recoveryUntil = now + recoverySeconds;
            Verdict(m, true, "S1-S6", _reason);
            EmitState();

            // Same order as the QNX reference: CLEAR_PAYLOAD, MOVE_PATH(RETURN), RESUME.
            if (abort && !payloadOk) { Emit(Cmd(Protocol.CmdClearPayload)); _carrying = false; }
            if (abort)
            {
                if (_step != Step.None) EmitMission("ABORTED");
                _step = Step.Returning;
                SendPath(_home, "RETURN");
            }
            Emit(Cmd(Protocol.CmdResume));
        }

        private void Verdict(QnxMessage req, bool ok, string rule, string reason)
        {
            Emit(QnxMessage.Create(Protocol.Verdict).With("id", (int)req.Num("id", -1)).With("request", req.Type)
                .With("accepted", ok).With("rule", rule).With("reason", reason));
            Log(ok ? "SUCCESS" : "WARNING", "qnx", $"{req.Type} {(ok ? "accepted" : "refused")} [{rule}] {reason}");
        }

        /// <summary>Staff put the package back in the gripper (React: recovery_action RESECURE_PAYLOAD). Key G.</summary>
        public void ResecurePayload()
        {
            if (!_carrying) { Log("INFO", "qnx", "Re-secure ignored: no payload in custody"); return; }
            Emit(Cmd(Protocol.CmdRegrip));
            Log("INFO", "qnx", "Staff re-secured the payload (REGRIP sent)");
        }

        private QnxMessage Cmd(string command) =>
            QnxMessage.Create(Protocol.RobotCommand).With("id", _cmdId++).With("command", command);

        // ============================================================ robot telemetry and mission
        private void OnRobotTelemetry(QnxMessage m)
        {
            _robotSpeed = m.F("speed_mps");
            string action = m.Str("last_action_done");
            if (string.IsNullOrEmpty(action)) return;

            switch (_step)
            {
                case Step.Loading when action == Protocol.ActionLoad:
                    _step = Step.ToRoom;
                    EmitMission("IN_TRANSIT");
                    SendPath(Room204(), "DELIVERY");
                    break;
                case Step.ToRoom when action == Protocol.ActionArrived:
                    _step = Step.Releasing;
                    EmitMission("ARRIVED");
                    Emit(Cmd(Protocol.CmdRelease));
                    break;
                case Step.Releasing when action == Protocol.ActionRelease:
                    _step = Step.Returning;
                    EmitMission("DELIVERED");
                    SendPath(_home, "RETURN");
                    break;
                case Step.Returning when action == Protocol.ActionArrivedHome:
                    _step = Step.None;
                    EmitMission("COMPLETED");
                    break;
            }
        }

        /// <summary>Demo delivery: LOAD at the pharmacy, Room 204, RELEASE, return. Key M or a UI Button.</summary>
        public void StartDeliveryMission()
        {
            if (_state != "ACTIVE") { Log("WARNING", "qnx", $"Mission rejected [M2]: controller is {_state}"); return; }
            if (_step != Step.None) { Log("WARNING", "qnx", "Mission rejected [M3]: robot busy with " + _missionId); return; }
            _missionId = "MSN-" + Random.Range(200, 999);
            EmitMission("VALIDATED");
            _step = Step.Loading;
            EmitMission("LOADING");
            Emit(Cmd(Protocol.CmdLoad));
        }

        private void SendPath(Vector2 target, string purpose)
        {
            Vector2 from = robot != null ? (Vector2)robot.position : _home;
            var pts = new List<object>();
            if (useCorridor)
            {
                pts.Add(P(from.x, corridorY));
                pts.Add(P(target.x, corridorY));
                if (purpose == "DELIVERY") pts.Add(P(target.x, roomDoorY));
            }
            pts.Add(P(target.x, target.y));
            Emit(Cmd(Protocol.CmdMovePath).With("path", pts).With("purpose", purpose));
            Log("INFO", "qnx", $"MOVE_PATH {purpose} to ({target.x:F1}, {target.y:F1})");
        }

        private static List<object> P(float x, float y) => new List<object> { (double)x, (double)y };

        private Vector2 Room204() => room204Point != null ? (Vector2)room204Point.position : new Vector2(32f, 16.5f);

        private int _alertSeq = 1;

        private void EmitAlert(string severity, string code, string title, string message)
        {
            Emit(QnxMessage.Create(Protocol.Alert).With("alert_id", "AL-" + _alertSeq++).With("severity", severity)
                .With("code", code).With("title", title).With("message", message)
                .With("active", true).With("acked", false).With("mission_id", _missionId));
        }

        private void EmitMission(string status)
        {
            var mission = new Dictionary<string, object>
            {
                ["mission_id"] = _missionId, ["item"] = "MedicalBox", ["room"] = "204",
                ["patient_name"] = "Simulated patient", ["status"] = status,
            };
            Emit(QnxMessage.Create(Protocol.MissionUpdate).With("mission", mission));
            Log(status == "ABORTED" ? "WARNING" : "SUCCESS", "mission", $"{_missionId} {status}");
        }

        // ============================================================ patient (simulation only)
        public void InjectPatientDesaturation()
        {
            _desatUntil = Time.unscaledTime + 12f;
            Log("WARNING", "fault", "Injected: patient desaturation");
        }

        public void InjectMonitorCrash()
        {
            _monitorDeadUntil = Time.unscaledTime + 6f;
            Log("WARNING", "fault", "Injected: patient monitor crash (6 s)");
        }

        private void UpdatePatient(float now)
        {
            float dt = Time.unscaledDeltaTime;
            float targetSpo2 = now < _desatUntil ? 86f : 98f;
            _spo2 = Mathf.MoveTowards(_spo2, targetSpo2, (targetSpo2 < _spo2 ? 1.5f : 1f) * dt);
            _hr = Mathf.MoveTowards(_hr, now < _desatUntil ? 118f : 74f, 4f * dt);

            int alert = (_spo2 < 90 || _hr < 40 || _hr > 140 || _sys < 85) ? 2
                      : (_spo2 < 94 || _hr < 50 || _hr > 110 || _sys < 95) ? 1 : 0;
            if (alert != _alert)
                Log(alert == 2 ? "CRITICAL" : alert == 1 ? "WARNING" : "SUCCESS", "patient",
                    alert == 0 ? "Patient stable" : alert == 1 ? "Patient warning" : "Patient CRITICAL");
            _alert = alert;
        }

        private void EmitVitals()
        {
            _lastVitals = Time.unscaledTime;
            Emit(QnxMessage.Create(Protocol.PatientVitals)
                .With("hr", Mathf.Round(_hr + Random.Range(-1.5f, 1.5f)))
                .With("spo2", Mathf.Round(_spo2))
                .With("sys", _sys + Random.Range(-2f, 2f)).With("dia", _dia + Random.Range(-1f, 1f))
                .With("temp_c", _temp + Random.Range(-0.05f, 0.05f))
                .With("alert", _alert));
        }

        // ============================================================ helpers
        private void EmitState()
        {
            Emit(QnxMessage.Create(Protocol.ControllerState)
                .With("ctrl_state", _state)
                .With("hold_reason", _reason)
                .With("hold_rule", _rule)
                .With("speed_limit", _speedLimit)
                .With("payload_status", _payloadStatus)
                .With("payload_severity", _payloadSeverity)
                .With("active_mission_id", _step == Step.None ? null : _missionId));
        }

        private void Log(string level, string src, string msg)
        {
            Emit(QnxMessage.Create(Protocol.EventLog).With("level", level).With("src", src).With("msg", msg));
        }
    }
}
