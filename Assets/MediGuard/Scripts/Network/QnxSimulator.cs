using System;
using System.Collections.Generic;
using System.Globalization;

namespace MediGuard.Network
{
    /// <summary>
    /// In-process imitation of the QNX 8.0 safety controller of the MediGuard Shared Protocol v1,
    /// used when the real QNX VM is not reachable (demo without network). It consumes exactly the
    /// NDJSON lines Unity sends and answers like the real gateway (PROTOCOL.md):
    ///
    ///   heartbeat 20 Hz, controller_state 5 Hz + on change, verdict for every request,
    ///   mission orchestration LOAD -> MOVE_PATH DELIVERY -> RELEASE -> MOVE_PATH RETURN,
    ///   rules M1-M5 (missions), P1-P5 (payload), C1 (telemetry loss), O1 (obstacle),
    ///   OP1/OP2 (operator hold / emergency stop), S0-S6 (recovery), lab faults via fault_apply.
    /// </summary>
    public class QnxSimulator
    {
        /// <summary>Fault injection: every message is lost in both directions.</summary>
        public bool NetworkLoss;
        public float baseLatencyMs = 3f;
        public float jitterMs = 2f;

        private readonly List<(double due, string line)> _outbox = new();
        private readonly Random _rnd = new(42);
        private readonly HashSet<string> _faults = new();
        private int _cmdId, _missionNo = 200, _eventSeq = 1;

        // Controller
        private string _ctrl = "STARTING", _holdReason = "", _holdRule = "";
        private float _speed = 1f;
        private double _recoveryUntil = -1, _nextHb, _nextCs;

        // Robot facts (last telemetry)
        private double _lastTelemetry = -1, _linkSince = -1;
        private string _mode = "IDLE";
        private double _x, _y, _robotSpeed;
        private bool _localWatchdog;
        private long _seq = -1;
        private double _seqChangedAt;
        private bool _attached, _onGround, _detected = true;
        private double _grip, _tilt, _slip;
        private bool _obstaclePresent;
        private double _obstacleDist = 99, _clearSince = -1;
        private bool _paused;
        private string _payloadStatus = "NONE";
        private double _notDetectedSince = -1;

        // Mission
        private string _missionId = "", _missionStatus = "", _room = "", _item = "";
        private double _tx, _ty, _hx, _hy;
        private bool _carrying;

        public void Reset()
        {
            _outbox.Clear(); _faults.Clear();
            _ctrl = "STARTING"; _holdReason = _holdRule = ""; _speed = 1f;
            _recoveryUntil = -1; _lastTelemetry = -1; _linkSince = -1;
            _missionId = _missionStatus = ""; _carrying = false; _paused = false;
            _payloadStatus = "NONE"; _localWatchdog = false;
            NetworkLoss = false;
        }

        // ================================================================== Input (Unity -> QNX)

        public void Receive(string line, double now)
        {
            if (NetworkLoss) return;
            Dictionary<string, object> m;
            try { m = MiniJson.ParseObject(line); } catch (Exception) { return; }
            if (m == null) return;
            string type = m.Str("type");
            int id = (int)m.Num("id", -1);

            switch (type)
            {
                case "hello":
                    Event("INFO", "unity", "Unity simulator connected");
                    break;
                case "robot_telemetry": OnRobotTelemetry(m, now); break;
                case "payload_telemetry": OnPayload(m, now); break;
                case "obstacle":
                    _obstaclePresent = m.Bool("present");
                    _obstacleDist = m.Num("distance_m", 99);
                    break;
                case "ack": break;
                case "mission_create": OnMissionCreate(m, id, now); break;
                case "mission_cancel":
                    if (string.IsNullOrEmpty(_missionId)) { Verdict(id, "mission_cancel", false, "M0", "No active mission"); break; }
                    Verdict(id, "mission_cancel", true, "OP", $"{_missionId} cancelled");
                    SetMission("ABORTED");
                    Command("MOVE_PATH", ("path", Path(_hx, _hy)), ("purpose", "RETURN"));
                    break;
                case "operator_hold":
                    Verdict(id, "operator_hold", true, "OP1", "Operator hold");
                    Hold("OP1", "Operator hold requested");
                    break;
                case "emergency_stop":
                    Verdict(id, "emergency_stop", true, "OP2", "Emergency stop");
                    Hold("OP2", "Emergency stop", "EMERGENCY_STOP");
                    break;
                case "recovery_request": OnRecovery(m, id, now); break;
                case "recovery_action":
                    Verdict(id, "recovery_action", true, "S5", "Package re-secured by the staff: REGRIP");
                    _faults.Remove("PACKAGE_DROP"); _faults.Remove("PACKAGE_LOST");
                    Command("REGRIP");
                    break;
                case "safety_event":
                {
                    string code = m.Str("code");
                    string rule = code == "WRONG_PATIENT" ? "I1" : code == "VERIFY_FAILED" || code == "BOX_NOT_FOUND" ? "I2" : null;
                    if (rule == null) { Verdict(id, "safety_event", false, "R0", $"Unknown safety event '{code}'"); break; }
                    Verdict(id, "safety_event", true, rule, "SAFE_HOLD applied");
                    Hold(rule, (rule == "I1" ? "Wrong patient, handover refused: " : "Medication check failed: ") + m.Str("detail"));
                    break;
                }
                case "fault_inject":
                {
                    string f = m.Str("fault");
                    Verdict(id, "fault_inject", true, "LAB", $"Fault {f} injected");
                    Event("WARNING", "lab", $"fault injected: {f}");
                    if (f != "COMM_LOSS" && f != "NETWORK_DELAY")
                    {
                        _faults.Add(f);
                        Send(Msg("fault_apply").Str("fault", f).Bool("active", true));
                    }
                    break;
                }
                case "fault_clear":
                {
                    string f = m.Str("fault", "ALL");
                    Verdict(id, "fault_clear", true, "LAB", $"Fault {f} cleared");
                    var list = f == "ALL" ? new List<string>(_faults) : new List<string> { f };
                    foreach (var x in list) { _faults.Remove(x); Send(Msg("fault_apply").Str("fault", x).Bool("active", false)); }
                    break;
                }
                case "alert_ack":
                    Verdict(id, "alert_ack", true, "S1", "Alert acknowledged");
                    break;
                default:
                    if (id >= 0) Verdict(id, type, false, "R0", $"Unknown request type '{type}'");
                    break;
            }
        }

        private void OnRobotTelemetry(Dictionary<string, object> m, double now)
        {
            if (_lastTelemetry < 0 || now - _lastTelemetry > 500) _linkSince = now;
            _lastTelemetry = now;
            _mode = m.Str("mode");
            _x = m.Num("x"); _y = m.Num("y");
            _robotSpeed = m.Num("speed_mps");
            _localWatchdog = m.Bool("local_watchdog");

            switch (m.Str("last_action_done"))
            {
                case "LOAD":
                    if (_missionStatus != "LOADING") break;
                    _carrying = true;
                    SetMission("IN_TRANSIT");
                    Command("MOVE_PATH", ("path", Path(_tx, _ty)), ("purpose", "DELIVERY"));
                    break;
                case "ARRIVED":
                    if (_missionStatus != "IN_TRANSIT") break;
                    SetMission("ARRIVED");
                    Command("RELEASE");
                    break;
                case "RELEASE":
                    _carrying = false;
                    SetMission("DELIVERED");
                    Command("MOVE_PATH", ("path", Path(_hx, _hy)), ("purpose", "RETURN"));
                    SetMission("RETURNING");
                    break;
                case "ARRIVED_HOME":
                    if (!string.IsNullOrEmpty(_missionId) && _missionStatus != "ABORTED") SetMission("COMPLETED");
                    _missionId = ""; _missionStatus = ""; _carrying = false;
                    break;
            }
        }

        private void OnPayload(Dictionary<string, object> m, double now)
        {
            long seq = (long)m.Num("sensor_seq");
            if (seq != _seq) { _seq = seq; _seqChangedAt = now; }
            _attached = m.Bool("attached");
            _onGround = m.Bool("on_ground");
            _detected = m.Bool("detected");
            _grip = m.Num("grip_force_n");
            _tilt = m.Num("tilt_deg");
            _slip = m.Num("slip_mm");
        }

        private void OnMissionCreate(Dictionary<string, object> m, int id, double now)
        {
            string room = m.Str("room");
            if (string.IsNullOrEmpty(room) && string.IsNullOrEmpty(m.Str("patient_id")))
            { Verdict(id, "mission_create", false, "M1", "Unknown patient / room"); return; }
            if (_ctrl != "ACTIVE" && _ctrl != "WARNING")
            { Verdict(id, "mission_create", false, "M2", $"Controller is {_ctrl}: mission rejected"); return; }
            if (!string.IsNullOrEmpty(_missionId))
            { Verdict(id, "mission_create", false, "M3", $"Robot busy with {_missionId}"); return; }
            if (!LinkHealthy(now))
            { Verdict(id, "mission_create", false, "M5", "Unity link not healthy"); return; }

            _missionId = $"MSN-{++_missionNo}";
            _room = room; _item = m.Str("item");
            _tx = m.Num("target_x"); _ty = m.Num("target_y");
            _hx = m.Num("home_x", _x); _hy = m.Num("home_y", _y);
            Verdict(id, "mission_create", true, "M1-M5",
                    $"{_missionId} validated: {_item} to room {_room} ({_tx.ToString("0.0", CultureInfo.InvariantCulture)}, {_ty.ToString("0.0", CultureInfo.InvariantCulture)})",
                    _missionId);
            SetMission("VALIDATED");
            SetMission("LOADING");
            Command("LOAD");
        }

        private void OnRecovery(Dictionary<string, object> m, int id, double now)
        {
            bool held = _ctrl == "SAFE_HOLD" || _ctrl == "EMERGENCY_STOP";
            string decision = m.Str("decision", "RESUME");
            if (!held)
            {
                if (_localWatchdog)
                {
                    Verdict(id, "recovery_request", true, "S0", "Robot frozen by its local watchdog: RESUME");
                    Command("RESUME");
                }
                else Verdict(id, "recovery_request", false, "S0", "Controller is not holding");
                return;
            }
            string fail = null, rule = null;
            if (_faults.Count > 0) { rule = "S2"; fail = "Active fault: " + string.Join(", ", _faults); }
            else if (!LinkHealthy(now) || now - _linkSince < 3000) { rule = "S3"; fail = "The Unity link must be healthy for 3 s"; }
            else if (Math.Abs(_robotSpeed) > 0.05) { rule = "S4"; fail = "Robot not stationary"; }
            else if (decision != "ABORT_RETURN" && _carrying && !(_attached && _grip >= 28 && _tilt <= 12))
            { rule = "S5"; fail = "Payload not SECURED: re-secure it or choose ABORT_RETURN"; }
            else if (!m.Bool("confirmed")) { rule = "S6"; fail = "Operator checklist not confirmed"; }
            if (fail != null) { Verdict(id, "recovery_request", false, rule, fail); return; }

            Verdict(id, "recovery_request", true, "S1-S6",
                    decision == "ABORT_RETURN" ? "Mission aborted, robot returns to base" : "Mission resumes at reduced speed");
            SetCtrl("RECOVERY", "Controlled resume at 30 %", "S1-S6", 0.3f);
            _recoveryUntil = now + 3000;
            _paused = false;
            Command("SET_SPEED_LIMIT", ("factor", 0.3));
            Command("RESUME");
            if (decision == "ABORT_RETURN")
            {
                if (!string.IsNullOrEmpty(_missionId)) SetMission("ABORTED");
                _carrying = false;
                Command("MOVE_PATH", ("path", Path(_hx, _hy)), ("purpose", "RETURN"));
            }
            else if (!string.IsNullOrEmpty(_missionId)) SetMission(_carrying ? "IN_TRANSIT" : _missionStatus);
        }

        // ================================================================== Periodic (QNX -> Unity)

        public List<string> Pump(double now)
        {
            // Periodic traffic
            if (now >= _nextHb) { _nextHb = now + 50; Send(Msg("heartbeat")); }
            if (now >= _nextCs) { _nextCs = now + 200; SendControllerState(); }

            Evaluate(now);

            var ready = new List<string>();
            for (int i = 0; i < _outbox.Count;)
            {
                if (_outbox[i].due <= now)
                {
                    if (!NetworkLoss) ready.Add(_outbox[i].line);
                    _outbox.RemoveAt(i);
                }
                else i++;
            }
            return ready;
        }

        /// <summary>Safety rules evaluated continuously (C1, P1-P5, O1, recovery timer, start-up).</summary>
        private void Evaluate(double now)
        {
            bool held = _ctrl == "SAFE_HOLD" || _ctrl == "EMERGENCY_STOP";

            // Start-up: ACTIVE once the Unity link is up for 1 s
            if (_ctrl == "STARTING" && LinkHealthy(now) && now - _linkSince > 1000)
            {
                SetCtrl("ACTIVE", "", "", 1f);
                Command("RESUME");
                Event("SUCCESS", "ctrl", "ACTIVE (self-test OK, Unity link up)");
            }

            // C1: no Unity telemetry for more than 500 ms
            if (!held && _ctrl != "STARTING" && _lastTelemetry > 0 && now - _lastTelemetry > 500)
                Hold("C1", "No Unity telemetry for more than 500 ms");

            // Recovery period over
            if (_ctrl == "RECOVERY" && now >= _recoveryUntil)
            {
                SetCtrl("ACTIVE", "", "", 1f);
                Command("SET_SPEED_LIMIT", ("factor", 1.0));
                Event("SUCCESS", "ctrl", "ACTIVE (recovery completed)");
            }
            if (held || _ctrl == "STARTING") return;

            // Payload rules while a package is carried
            string status = "NONE";
            if (_carrying)
            {
                if (_attached) status = (_tilt > 12 || _grip < 28) ? "UNSTABLE" : "SECURED";
                if (_slip > 10) status = "SLIPPING";
                if (!_attached && _onGround) status = "DROPPED";
                if (!_detected) { if (_notDetectedSince < 0) _notDetectedSince = now; } else _notDetectedSince = -1;
                if (!_attached && !_onGround && (_notDetectedSince > 0 && now - _notDetectedSince > 1000 || !_detected)) status = "LOST";
            }
            else _notDetectedSince = -1;
            if (status != _payloadStatus) { _payloadStatus = status; Event(status == "SECURED" || status == "NONE" ? "INFO" : "WARNING", "qnx", $"package {status}"); }

            if (status == "SLIPPING") { Hold("P2", $"Package slipping ({_slip:0.0} mm): stop before the fall"); return; }
            if (status == "DROPPED") { Hold("P3", "Package dropped on the floor: human intervention"); return; }
            if (status == "LOST") { Hold("P4", "Package lost: not detected anymore"); return; }
            if (_carrying && _attached && now - _seqChangedAt > 1000) { Hold("P5", "Payload sensor frozen for more than 1 s (unknown = unsafe)"); return; }

            bool unstable = status == "UNSTABLE";
            bool obstacle = _obstaclePresent && _obstacleDist < 1.0 && _mode != "IDLE";

            // O1: obstacle -> WARNING + PAUSE until clear
            if (obstacle && !_paused)
            {
                _paused = true;
                Command("PAUSE");
                Event("WARNING", "qnx", $"O1 obstacle at {_obstacleDist:0.00} m: robot paused");
            }
            if (_paused)
            {
                if (!_obstaclePresent || _obstacleDist > 1.2) { if (_clearSince < 0) _clearSince = now; }
                else _clearSince = -1;
                if (_clearSince > 0 && now - _clearSince > 1000)
                {
                    _paused = false; _clearSince = -1;
                    Command("RESUME");
                    Event("SUCCESS", "qnx", "O1 path clear: robot resumes");
                }
            }

            // P1 / O1 warnings
            if (_ctrl == "ACTIVE" || _ctrl == "WARNING")
            {
                if (unstable) { if (_ctrl != "WARNING" || _holdRule != "P1") { SetCtrl("WARNING", "Package unstable: speed 40 %", "P1", 0.4f); Command("SET_SPEED_LIMIT", ("factor", 0.4)); } }
                else if (_paused) { if (_ctrl != "WARNING" || _holdRule != "O1") SetCtrl("WARNING", "Obstacle: robot paused", "O1", _speed); }
                else if (_ctrl == "WARNING") { SetCtrl("ACTIVE", "", "", 1f); Command("SET_SPEED_LIMIT", ("factor", 1.0)); }
            }
        }

        private bool LinkHealthy(double now) => _lastTelemetry > 0 && now - _lastTelemetry < 500;

        // ================================================================== Helpers

        private void Hold(string rule, string reason, string state = "SAFE_HOLD")
        {
            SetCtrl(state, reason, rule, 0f);
            Command("HOLD");
            Event("CRITICAL", "qnx", $"{state} [{rule}] {reason}");
            if (!string.IsNullOrEmpty(_missionId)) SetMission("ON_HOLD");
        }

        private void SetCtrl(string state, string reason, string rule, float speed)
        {
            bool changed = state != _ctrl || rule != _holdRule;
            _ctrl = state; _holdReason = reason; _holdRule = rule; _speed = speed;
            if (changed) SendControllerState();
        }

        private void SendControllerState()
        {
            Send(Msg("controller_state").Str("ctrl_state", _ctrl).Str("hold_reason", _holdReason).Str("hold_rule", _holdRule)
                    .Num("speed_limit", _speed, "0.00").Str("payload_status", _payloadStatus)
                    .Str("payload_severity", _payloadStatus switch { "UNSTABLE" => "WARNING", "SLIPPING" or "DROPPED" or "LOST" => "CRITICAL", _ => "NORMAL" })
                    .Str("active_mission_id", _missionId).Str("qnx_state", _ctrl == "SAFE_HOLD" || _ctrl == "EMERGENCY_STOP" ? "HOLD" : "RUN"));
        }

        private void SetMission(string status)
        {
            _missionStatus = status;
            Send(Msg("mission_update").Begin("mission").Str("mission_id", _missionId).Str("room", _room).Str("item", _item)
                    .Str("status", status).End());
            Event("INFO", "mission", $"mission {_missionId}: {status}");
        }

        private void Verdict(int id, string request, bool accepted, string rule, string reason, string missionId = null)
        {
            var j = Msg("verdict").Int("id", id).Str("request", request).Bool("accepted", accepted).Str("rule", rule).Str("reason", reason);
            if (missionId != null) j.Str("mission_id", missionId);
            Send(j);
            Event(accepted ? "SUCCESS" : "WARNING", "qnx", $"{request} {(accepted ? "accepted" : "rejected")} [{rule}] {reason}");
        }

        private void Command(string command, params (string key, object value)[] args)
        {
            var j = Msg("robot_command").Int("id", ++_cmdId).Str("command", command);
            foreach (var (k, v) in args)
            {
                if (v is string s) j.Str(k, s);
                else if (v is double d) j.Num(k, d, "0.###");
                else if (v is RawJson r) j.Raw(k, r.Json);
            }
            Send(j);
        }

        private void Event(string level, string src, string msg) =>
            Send(Msg("event").Int("seq", _eventSeq++).Str("level", level).Str("msg", $"[{src}] {msg}"));

        private JsonLine Msg(string type) =>
            JsonLine.Msg(type).Int("v", 1).Str("src", "qnx").Int("t_ms", (long)QnxClock.NowMs);

        private void Send(JsonLine j)
        {
            double lat = baseLatencyMs + _rnd.NextDouble() * jitterMs;
            _outbox.Add((QnxClock.NowMs + lat, j.Build()));
        }

        private static RawJson Path(double x, double y) =>
            new($"[[{x.ToString("0.###", CultureInfo.InvariantCulture)},{y.ToString("0.###", CultureInfo.InvariantCulture)}]]");

        private readonly struct RawJson
        {
            public readonly string Json;
            public RawJson(string json) { Json = json; }
        }
    }
}
