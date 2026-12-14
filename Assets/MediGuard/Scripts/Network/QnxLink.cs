using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using MediGuard.Core;
using MediGuard.Faults;
using MediGuard.Robot;
using MediGuard.Room;
using UnityEngine;

namespace MediGuard.Network
{
    public enum QnxConnectMode
    {
        /// <summary>Try the real QNX gateway; fall back to the built-in simulator if it cannot be reached at startup.</summary>
        Auto,
        /// <summary>Real QNX gateway only (keeps retrying, never simulates).</summary>
        RealOnly,
        /// <summary>Built-in QNX simulator only (demo without network).</summary>
        SimulationOnly
    }

    /// <summary>
    /// Unity side of the MediGuard Shared Protocol v1 (PROTOCOL.md): TCP client of the QNX 8.0
    /// safety controller gateway, NDJSON (one JSON object per line).
    ///
    ///   Unity -> QNX : hello, robot_telemetry + payload_telemetry + obstacle (20 Hz), ack,
    ///                  requests (mission_create, recovery_request, recovery_action, emergency_stop,
    ///                  operator_hold, mission_cancel, fault_inject, fault_clear) answered by a verdict
    ///   QNX -> Unity : heartbeat (20 Hz), controller_state, robot_command (LOAD, MOVE_PATH, RELEASE,
    ///                  PAUSE, HOLD, RESUME, SET_SPEED_LIMIT, REGRIP, CLEAR_PAYLOAD), verdict,
    ///                  mission_update, event, alert, fault_apply
    ///
    /// QNX is the only safety authority: Unity executes the commands step by step and reports raw
    /// sensor facts. Local watchdog: no QNX heartbeat for 400 ms -> the robot freezes itself and
    /// only a QNX RESUME (after a recovery_request) releases it.
    /// </summary>
    public class QnxLink : MonoBehaviour
    {
        public static QnxLink Instance { get; private set; }

        /// <summary>Windows PC hosting the QNX VM (port 9090 forwarded to the QNX gateway).</summary>
        public const string DefaultHost = "10.73.111.155";
        public const int DefaultPort = 9090;

        [Header("QNX gateway (Windows PC running the QNX VM)")]
        public string host = DefaultHost;
        public int port = DefaultPort;
        public QnxConnectMode mode = QnxConnectMode.Auto;
        public bool connectOnStart = true;
        [Tooltip("Name sent as 'operator' in the requests (shown in the QNX / React logs).")]
        public string operatorName = "Unity nurse station";

        [Header("Timing (ms)")]
        public int telemetryPeriodMs = 50;
        [Tooltip("Unity freezes itself if no QNX heartbeat arrives for this long (400 ms: below QNX C1 500 ms, tolerant of Wi-Fi jitter).")]
        public int localWatchdogMs = 400;
        public int connectTimeoutMs = 1500;
        public float reconnectDelaySeconds = 1f;

        [Header("Mapping to the QNX hospital model")]
        [Tooltip("Unity room number -> QNX room id (rooms must exist on the QNX side, rule M1).")]
        public string[] roomMap = { "12:201", "14:202", "15:203" };
        [Tooltip("Added to Unity (x, z) to get the protocol (x, y) coordinates (metres).")]
        public Vector2 worldOffset = new(10f, 10f);

        public QnxSimulator Simulator { get; private set; }
        public bool UsingSimulator => _useSim;

        // ---- TCP state (shared with the network threads)
        private TcpClient _client;
        private NetworkStream _stream;
        private readonly ConcurrentQueue<string> _rx = new();
        private BlockingCollection<string> _tx;
        private volatile int _connectState;          // 0 idle, 1 connecting, 2 connected, 3 failed
        private volatile bool _dropped;
        private volatile string _netError = "";
        private volatile int _connGen;               // connection attempt generation
        private readonly object _connLock = new();

        // ---- Main-thread state
        private bool _useSim, _everConnectedReal, _everHeard, _watchdogTripped;
        private float _nextReconnect = -1f;
        private double _nextTelemetryMs;
        private int _nextRequestId = 1;
        private float _lastFrameReal = -1f, _stallGraceUntil = -1f;
        private float _linkCutUntil = -1f, _crashUntil = -1f;
        private float _lastHeartbeat = -1f;
        private bool _pausedByQnx;
        private readonly Dictionary<int, (double sentMs, string what, MissionRequest req)> _pending = new();

        private MediGuardRobot _robot;
        private PayloadSensor _payload;

        private static MediGuardRobot Robot => MediGuardRobot.Instance;

        // ================================================================== Lifecycle

        private void Awake()
        {
            Instance = this;
            Application.runInBackground = true;
            Simulator = new QnxSimulator();
            QnxLinkState.Host = host;
            QnxLinkState.Port = port;
            QnxLinkState.WatchdogMs = localWatchdogMs;
        }

        private void Start()
        {
            _robot = Robot;
            if (_robot) _payload = _robot.GetComponent<PayloadSensor>();
            if (connectOnStart) Connect();
        }

        private void OnDestroy() => CloseSocket();
        private void OnApplicationQuit() => CloseSocket();

        // ================================================================== Connection control (UI)

        public void Connect(string newHost = null, int newPort = -1)
        {
            CloseSocket();
            _useSim = false;
            if (!string.IsNullOrWhiteSpace(newHost)) host = newHost.Trim();
            if (newPort > 0) port = newPort;
            QnxLinkState.Host = host;
            QnxLinkState.Port = port;
            ResetControllerView();
            if (mode == QnxConnectMode.SimulationOnly) StartSimulation("simulation mode selected");
            else BeginTcpConnect();
        }

        public void UseSimulation()
        {
            mode = QnxConnectMode.SimulationOnly;
            Connect();
        }

        public void UseRealTarget(string newHost = null, int newPort = -1)
        {
            if (mode == QnxConnectMode.SimulationOnly) mode = QnxConnectMode.Auto;
            Connect(newHost, newPort);
        }

        private void ResetControllerView()
        {
            QnxLinkState.CtrlState = QnxLinkState.HoldReason = QnxLinkState.HoldRule = QnxLinkState.ActiveMissionId = "";
            QnxLinkState.LocalWatchdog = false;
            _everHeard = false;
            _watchdogTripped = false;
            _lastHeartbeat = -1f;
        }

        private void StartSimulation(string why)
        {
            CloseSocket();
            _useSim = true;
            Simulator.Reset();
            QnxLinkState.Mode = QnxMode.Simulation;
            ResetControllerView();
            EventLog.Log("QNX", $"Built-in QNX simulator active ({why}).", LogLevel.Warning);
            SendHello();
        }

        private void BeginTcpConnect()
        {
            QnxLinkState.Mode = QnxMode.Connecting;
            int gen;
            lock (_connLock) gen = ++_connGen;
            _connectState = 1;
            string h = host; int p = port; int timeout = connectTimeoutMs;
            EventLog.Log("QNX", $"Connecting to the QNX gateway {h}:{p}...");
            new Thread(() =>
            {
                TcpClient c = null;
                try
                {
                    c = new TcpClient { NoDelay = true };   // Nagle off: small messages, low latency
                    var task = c.ConnectAsync(h, p);
                    if (!task.Wait(timeout) || !c.Connected) throw new TimeoutException($"no answer within {timeout} ms");
                    lock (_connLock)
                    {
                        if (gen != _connGen) { c.Close(); return; }
                        _client = c;
                        _stream = c.GetStream();
                        _connectState = 2;
                    }
                }
                catch (Exception e)
                {
                    try { c?.Close(); } catch { /* ignored */ }
                    lock (_connLock)
                    {
                        if (gen != _connGen) return;
                        _netError = (e is AggregateException ae && ae.InnerException != null ? ae.InnerException : e).Message;
                        _connectState = 3;
                    }
                }
            }) { IsBackground = true, Name = "QnxConnect" }.Start();
        }

        private void OnTcpConnected()
        {
            _dropped = false;
            int gen = _connGen;
            var stream = _stream;
            var tx = _tx = new BlockingCollection<string>(new ConcurrentQueue<string>(), 512);
            new Thread(() => ReadLoop(stream, gen)) { IsBackground = true, Name = "QnxRead" }.Start();
            new Thread(() => WriteLoop(stream, tx, gen)) { IsBackground = true, Name = "QnxWrite" }.Start();
            _everConnectedReal = true;
            ResetControllerView();
            QnxLinkState.Mode = QnxMode.Connected;
            EventLog.Log("QNX", $"Connected to the QNX gateway {host}:{port}.", LogLevel.Success);
            SendHello();
        }

        private void CloseSocket()
        {
            lock (_connLock)
            {
                _connGen++;
                try { _tx?.CompleteAdding(); } catch { /* ignored */ }
                try { _stream?.Close(); } catch { /* ignored */ }
                try { _client?.Close(); } catch { /* ignored */ }
                _stream = null;
                _client = null;
                _connectState = 0;
            }
            while (_rx.TryDequeue(out _)) { }
            if (QnxLinkState.Mode != QnxMode.Simulation) QnxLinkState.Mode = QnxMode.Offline;
        }

        private void ReadLoop(NetworkStream stream, int gen)
        {
            try
            {
                using var reader = new StreamReader(stream, new UTF8Encoding(false));
                while (gen == _connGen)
                {
                    string line = reader.ReadLine();
                    if (line == null) break;
                    if (line.Length > 0 && gen == _connGen) _rx.Enqueue(line);
                }
            }
            catch (Exception e) { if (gen == _connGen) _netError = e.Message; }
            if (gen == _connGen) _dropped = true;
        }

        private void WriteLoop(NetworkStream stream, BlockingCollection<string> tx, int gen)
        {
            try
            {
                foreach (var line in tx.GetConsumingEnumerable())
                {
                    var bytes = Encoding.UTF8.GetBytes(line);
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception e) { if (gen == _connGen) { _netError = e.Message; _dropped = true; } }
        }

        // ================================================================== Main loop

        private void Update()
        {
            // Unity itself froze (editor hiccup): do not blame QNX for the silence
            float real = Time.realtimeSinceStartup;
            if (_lastFrameReal > 0f && (real - _lastFrameReal) * 1000f > localWatchdogMs * 0.6f)
                _stallGraceUntil = real + 0.5f;
            _lastFrameReal = real;

            HandleConnectionEvents();

            bool cut = LinkCut;
            if (_linkCutUntil > 0f && !cut)
            {
                _linkCutUntil = -1f;
                Simulator.NetworkLoss = false;
                EventLog.Log("FAULT", "QNX link restored (cable plugged back).", LogLevel.Success);
            }
            if (_useSim)
                foreach (var line in Simulator.Pump(QnxClock.NowMs)) { if (!cut) Handle(line); }
            else
                while (_rx.TryDequeue(out var line)) { if (!cut) Handle(line); }

            double now = QnxClock.NowMs;
            if (QnxLinkState.IsLinked && now >= _nextTelemetryMs)
            {
                _nextTelemetryMs = now + telemetryPeriodMs;
                SendTelemetry();
            }

            CheckLocalWatchdog();

            var r = Robot;
            if (r != _safetyRobot)
            {
                // Identity checks failed on the robot (wristband, label): QNX must decide (rules I1 / I2)
                if (_safetyRobot) _safetyRobot.OnSafetyEvent -= ReportSafetyEvent;
                _safetyRobot = r;
                if (r) r.OnSafetyEvent += ReportSafetyEvent;
            }
            if (r)
            {
                // QNX drives the robot step by step while linked; offline the robot runs autonomously
                r.QnxDriven = QnxLinkState.IsLinked;
                r.localSafetyFallback = true;     // identity checks (VERIFY, wristband) are local interlocks
            }
        }

        private void HandleConnectionEvents()
        {
            if (_connectState == 2 && QnxLinkState.Mode == QnxMode.Connecting) OnTcpConnected();
            else if (_connectState == 3)
            {
                CloseSocket();
                EventLog.Log("QNX", $"QNX gateway unreachable at {host}:{port} ({_netError}).", LogLevel.Warning);
                if (mode == QnxConnectMode.Auto && !_everConnectedReal) StartSimulation("QNX unreachable at startup");
                else _nextReconnect = Time.unscaledTime + reconnectDelaySeconds;
            }
            if (_dropped)
            {
                _dropped = false;
                CloseSocket();
                EventLog.Log("QNX", $"Connection to QNX lost ({_netError}). Reconnecting...", LogLevel.Error);
                _nextReconnect = Time.unscaledTime + reconnectDelaySeconds;
            }
            if (!_useSim && mode != QnxConnectMode.SimulationOnly && QnxLinkState.Mode == QnxMode.Offline &&
                _nextReconnect > 0 && Time.unscaledTime >= _nextReconnect)
            {
                _nextReconnect = -1f;
                BeginTcpConnect();
            }
        }

        /// <summary>No QNX heartbeat for localWatchdogMs (400 ms): freeze locally (stricter than QNX's own 500 ms C1).</summary>
        private void CheckLocalWatchdog()
        {
            if (!_everHeard || _lastHeartbeat < 0f) return;
            float real = Time.realtimeSinceStartup;
            if (real < _stallGraceUntil)
            {
                _lastHeartbeat = Mathf.Max(_lastHeartbeat, _stallGraceUntil - 0.5f);
                QnxLinkState.LastRxTime = Mathf.Max(QnxLinkState.LastRxTime, _lastHeartbeat);
                return;
            }
            float silence = (real - _lastHeartbeat) * 1000f;
            if (silence > localWatchdogMs)
            {
                if (_watchdogTripped) return;
                _watchdogTripped = true;
                QnxLinkState.LocalWatchdog = true;
                EventLog.Log("WATCHDOG", $"No QNX heartbeat for {silence:0} ms (limit {localWatchdogMs} ms): robot frozen.", LogLevel.Error);
                if (Robot) Robot.SafeStop($"Local watchdog: no QNX heartbeat for {silence:0} ms", "WATCHDOG");
            }
            else if (_watchdogTripped)
            {
                _watchdogTripped = false;
                EventLog.Log("WATCHDOG", "QNX heartbeats back - press RESUME (recovery request to QNX).", LogLevel.Warning);
            }
        }

        // ================================================================== Incoming messages

        private void Handle(string line)
        {
            Dictionary<string, object> m;
            try { m = MiniJson.ParseObject(line); }
            catch (Exception) { EventLog.Log("QNX", $"Invalid JSON from QNX: {Trim(line)}", LogLevel.Warning); return; }
            if (m == null) return;

            QnxLinkState.LastRxTime = Time.realtimeSinceStartup;
            _everHeard = true;
            string type = m.Str("type");
            var robot = Robot;

            switch (type)
            {
                case "heartbeat":
                {
                    float now = Time.realtimeSinceStartup;
                    if (_lastHeartbeat > 0f) QnxLinkState.PushLatency((now - _lastHeartbeat) * 1000f);
                    _lastHeartbeat = now;
                    QnxLinkState.HeartbeatsReceived++;
                    return;
                }
                case "controller_state": OnControllerState(m); return;
                case "robot_command": OnRobotCommand(m); return;
                case "verdict": OnVerdict(m); return;
                case "mission_update": OnMissionUpdate(m.Obj("mission")); return;
                case "fault_apply":
                    if (FaultInjector.Instance) FaultInjector.Instance.ApplyFromQnx(m.Str("fault"), m.Bool("active", true));
                    return;
                case "event":
                {
                    string lvl = m.Str("level");
                    EventLog.Log("QNX", m.Str("msg"), lvl == "CRITICAL" ? LogLevel.Error : lvl == "WARNING" ? LogLevel.Warning :
                                                      lvl == "SUCCESS" ? LogLevel.Success : LogLevel.Info);
                    return;
                }
                case "alert":
                    if (m.Bool("active", true) && !m.Bool("acked"))
                        EventLog.Log("QNX", $"ALERT {m.Str("code")}: {m.Str("title")} - {m.Str("message")}",
                                     m.Str("severity") == "CRITICAL" ? LogLevel.Error : LogLevel.Warning);
                    return;
                default:
                    return;     // patient_vitals, welcome, system_state... : informative, ignored
            }
        }

        private void OnControllerState(Dictionary<string, object> m)
        {
            string prev = QnxLinkState.CtrlState;
            string state = m.Str("ctrl_state");
            QnxLinkState.CtrlState = state;
            QnxLinkState.HoldReason = m.Str("hold_reason");
            QnxLinkState.HoldRule = m.Str("hold_rule");
            QnxLinkState.SpeedLimit = (float)m.Num("speed_limit", 1);
            QnxLinkState.PayloadStatus = m.Str("payload_status", "NONE");
            QnxLinkState.PayloadSeverity = m.Str("payload_severity", "NORMAL");
            QnxLinkState.ActiveMissionId = m.Str("active_mission_id");

            var robot = Robot;
            if (robot) robot.SetSpeedFactor(QnxLinkState.SpeedLimit <= 0f ? 1f : QnxLinkState.SpeedLimit);
            bool held = state == "SAFE_HOLD" || state == "EMERGENCY_STOP";
            if (state != prev)
            {
                string rule = string.IsNullOrEmpty(QnxLinkState.HoldRule) ? "" : $" [{QnxLinkState.HoldRule}]";
                EventLog.Log("QNX", $"Controller {state}{rule} {QnxLinkState.HoldReason}",
                             held ? LogLevel.Error : state == "WARNING" ? LogLevel.Warning : LogLevel.Success);
                RecordDecision($"{state}{rule}");
            }
            // Defensive: a holding controller always freezes a moving robot
            if (held && robot && robot.State != RobotState.SAFE_STOP && robot.State != RobotState.IDLE)
                robot.SafeStop($"QNX {state}{(string.IsNullOrEmpty(QnxLinkState.HoldRule) ? "" : " [" + QnxLinkState.HoldRule + "]")}: {QnxLinkState.HoldReason}", "QNX");
        }

        private void OnRobotCommand(Dictionary<string, object> m)
        {
            int id = (int)m.Num("id", -1);
            string cmd = m.Str("command");
            Send(V1("ack").Int("id", id));
            var robot = Robot;
            if (!robot) return;
            string rule = string.IsNullOrEmpty(QnxLinkState.HoldRule) ? "" : $" [{QnxLinkState.HoldRule}]";

            switch (cmd)
            {
                case "LOAD":
                    EventLog.Log("QNX", "Command LOAD: pick the package at the pharmacy.");
                    robot.RunStep(MediGuardRobot.Step.Load);
                    break;
                case "MOVE_PATH":
                {
                    string purpose = m.Str("purpose", "DELIVERY");
                    EventLog.Log("QNX", $"Command MOVE_PATH {purpose} {PathText(m.Arr("path"))}");
                    robot.RunStep(purpose == "RETURN" ? MediGuardRobot.Step.Return : MediGuardRobot.Step.Deliver);
                    break;
                }
                case "RELEASE":
                    EventLog.Log("QNX", "Command RELEASE: hand the package over.");
                    robot.RunStep(MediGuardRobot.Step.Release);
                    break;
                case "SET_SPEED_LIMIT":
                {
                    float f = (float)m.Num("factor", 1);
                    robot.SetSpeedFactor(f);
                    EventLog.Log("QNX", $"Command SET_SPEED_LIMIT {f * 100f:0} %");
                    break;
                }
                case "PAUSE":
                    _pausedByQnx = true;
                    RecordDecision("PAUSE" + rule);
                    robot.SafeStop($"QNX PAUSE{rule}: {Reason("obstacle in the path")}", "QNX");
                    break;
                case "HOLD":
                    _pausedByQnx = false;
                    RecordDecision("HOLD" + rule);
                    robot.SafeStop($"QNX HOLD{rule}: {Reason("safety hold")}", "QNX");
                    break;
                case "RESUME":
                    _pausedByQnx = false;
                    QnxLinkState.LocalWatchdog = false;
                    _watchdogTripped = false;
                    if (robot.State == RobotState.SAFE_STOP)
                    {
                        RecordDecision("RESUME");
                        robot.Resume("QNX");
                    }
                    break;
                case "REGRIP":
                    if (_payload) _payload.Regrip();
                    break;
                case "CLEAR_PAYLOAD":
                    if (_payload) _payload.ClearPayload();
                    break;
                default:
                    EventLog.Log("QNX", $"Unknown robot_command '{cmd}' (ignored).", LogLevel.Warning);
                    break;
            }
        }

        private void OnVerdict(Dictionary<string, object> m)
        {
            int id = (int)m.Num("id", -1);
            bool accepted = m.Bool("accepted");
            string rule = m.Str("rule"), reason = m.Str("reason"), request = m.Str("request");
            float ms = -1f;
            MissionRequest req = null;
            if (_pending.TryGetValue(id, out var p))
            {
                _pending.Remove(id);
                ms = (float)(QnxClock.NowMs - p.sentMs);
                req = p.req;
            }
            QnxLinkState.LastDecision = $"{request} {(accepted ? "ACCEPTED" : "REJECTED")} [{rule}]";
            if (ms >= 0f) QnxLinkState.LastDecisionMs = ms;
            EventLog.Log("QNX", $"Verdict {request}: {(accepted ? "accepted" : "REJECTED")} [{rule}] {reason}" + (ms >= 0 ? $" ({ms:0.0} ms)" : ""),
                         accepted ? LogLevel.Success : LogLevel.Warning);

            if (request == "mission_create" && accepted && req != null && Robot)
            {
                req.missionId = m.Str("mission_id", req.missionId);
                Robot.PrepareMission(req);
            }
        }

        /// <summary>Missions created elsewhere (React command center): adopt them when QNX starts them.</summary>
        private void OnMissionUpdate(Dictionary<string, object> mission)
        {
            if (mission == null) return;
            string id = mission.Str("mission_id"), status = mission.Str("status");
            var robot = Robot;
            if (!robot || string.IsNullOrEmpty(id)) return;
            if (robot.CurrentMission != null && robot.CurrentMission.missionId == id) return;
            if (status != "VALIDATED" && status != "LOADING") return;

            // Map the QNX room back to a Unity room. A mission without a known room (web console
            // "Launch mission") goes to the patient selected at the nurse station, else the first room.
            string qnxRoom = mission.Str("room");
            RoomInfo room = null;
            foreach (var pair in roomMap)
            {
                var kv = pair.Split(':');
                if (kv.Length == 2 && kv[1] == qnxRoom) room = RoomInfo.ForPatient(PatientOfRoom(kv[0]));
            }
            if (!room) room = RoomInfo.ForPatient(MediGuard.UI.HudSelection.PatientId);
            if (!room && RoomInfo.All.Count > 0) room = RoomInfo.All[0];
            if (!room) return;
            var rec = MediGuard.Data.HospitalData.Find(room.patient.patientId);
            var presc = rec?.NextPrescription ?? (rec != null && rec.prescriptions.Count > 0 ? rec.prescriptions[0] : null);
            if (presc == null) return;
            robot.PrepareMission(new MissionRequest
            {
                missionId = id, patientId = room.patient.patientId, boxId = presc.boxId,
                medication = presc.medication, dose = presc.dose,
                requestedBy = string.IsNullOrEmpty(mission.Str("requested_by")) ? "QNX" : mission.Str("requested_by")
            });
            EventLog.Log("QNX", $"Mission {id} from the command center ({mission.Str("item")}, QNX room {qnxRoom}) -> {room.Label}.");
        }

        private static string PatientOfRoom(string unityRoom)
        {
            foreach (var r in RoomInfo.All) if (r.roomNumber == unityRoom && r.patient) return r.patient.patientId;
            return null;
        }

        private void RecordDecision(string what)
        {
            QnxLinkState.LastDecision = what;
            var fi = FaultInjector.Instance;
            QnxLinkState.LastDecisionMs = fi && fi.OnsetMs > 0 && QnxClock.NowMs - fi.OnsetMs < 15000
                ? (float)(QnxClock.NowMs - fi.OnsetMs)
                : QnxLinkState.LatencyMs;
        }

        private static string Reason(string def) =>
            string.IsNullOrEmpty(QnxLinkState.HoldReason) ? def : QnxLinkState.HoldReason;

        private static string PathText(List<object> path)
        {
            if (path == null || path.Count == 0) return "[]";
            var last = path[path.Count - 1] as List<object>;
            return last != null && last.Count >= 2 ? $"-> ({last[0]}, {last[1]}) [{path.Count} pt]" : $"[{path.Count} pt]";
        }

        private static string Trim(string s) => s.Length > 120 ? s.Substring(0, 120) + "..." : s;

        // ================================================================== Outgoing messages

        private static JsonLine V1(string type) =>
            JsonLine.Msg(type).Int("v", 1).Str("src", "unity").Int("t_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        private void Send(JsonLine msg)
        {
            if (LinkCut || Crashed) return;
            string line = msg.Build();
            if (_useSim) { Simulator.Receive(line, QnxClock.NowMs); return; }
            if (QnxLinkState.Mode != QnxMode.Connected || _tx == null || _tx.IsAddingCompleted) return;
            _tx.TryAdd(line + "\n");
        }

        private void SendHello() => Send(V1("hello").Str("client", "unity").Int("version", 1).Bool("restarted", false));

        private Vector2 ToProto(Vector3 p) => new(p.x + worldOffset.x, p.z + worldOffset.y);

        private void SendTelemetry()
        {
            var r = Robot;
            if (!r) return;
            QnxLinkState.HeartbeatsSent++;
            Vector2 p = ToProto(r.Position);
            string done = r.PendingActionDone;
            r.PendingActionDone = null;
            if (done != null) EventLog.Log("UNITY", $"Action done reported to QNX: {done}.");

            var agent = r.Agent;
            float remaining = agent && agent.hasPath ? agent.remainingDistance : 0f;
            bool armActive = r.State is RobotState.PICK or RobotState.VERIFY or RobotState.HANDOVER;
            bool gripperClosed = r.arm && r.arm.FingerHalfGap < 0.12f;
            float heading = Mathf.Repeat(90f - r.HeadingDeg, 360f);    // protocol: top view, 0 = +x, counter-clockwise

            Send(V1("robot_telemetry")
                .Str("mode", ProtocolMode(r)).Num("x", p.x, "0.00").Num("y", p.y, "0.00")
                .Num("heading_deg", heading, "0.0").Num("speed_mps", r.Speed, "0.00")
                .Num("speed_limit", r.SpeedFactor, "0.00").Num("path_remaining", remaining, "0.00")
                .Num("battery_pct", r.battery, "0.0")
                .Str("gripper", gripperClosed ? "CLOSED" : "OPEN").Str("arm", armActive ? "ACTIVE" : "STOWED")
                .Bool("local_watchdog", QnxLinkState.LocalWatchdog)
                .StrOrNull("last_action_done", done)
                // optional fields (ignored by QNX for its decisions)
                .Str("unity_state", r.State.ToString())
                .Str("mission_id", r.CurrentMission?.missionId ?? ""));

            var ps = _payload;
            if (ps)
            {
                Vector2 bp = ToProto(ps.BoxPosition);
                Send(V1("payload_telemetry")
                    .Int("sensor_seq", ps.Seq).Bool("present", ps.Present).Bool("attached", ps.Attached)
                    .Bool("detected", ps.Detected).Num("grip_force_n", ps.GripForceN, "0.0")
                    .Num("tilt_deg", ps.TiltDeg, "0.0").Num("slip_mm", ps.SlipMm, "0.0")
                    .Bool("on_ground", ps.OnGround).Num("x", bp.x, "0.00").Num("y", bp.y, "0.00")
                    .Str("box_id", r.arm && r.arm.HeldBox ? r.arm.HeldBox.boxId : ""));
            }

            bool obstacle = r.NearestObstacleM < 3f;
            Send(V1("obstacle").Bool("present", obstacle).Num("distance_m", obstacle ? r.NearestObstacleM : 99f, "0.00"));
        }

        /// <summary>Unity state machine -> protocol robot mode.</summary>
        private string ProtocolMode(MediGuardRobot r) => r.State switch
        {
            RobotState.IDLE => "IDLE",
            RobotState.GO_TO_CABINET or RobotState.PICK or RobotState.VERIFY => "LOADING",
            RobotState.DELIVER => "MOVING",
            RobotState.HANDOVER => "DELIVERING",
            RobotState.RETURN => "RETURNING",
            RobotState.SAFE_STOP => _pausedByQnx ? "PAUSED" : "HOLD",
            _ => "IDLE"
        };

        private int SendRequest(JsonLine msg, string what, MissionRequest req = null)
        {
            int id = _nextRequestId++;
            _pending[id] = (QnxClock.NowMs, what, req);
            Send(msg.Int("id", id).Str("operator", operatorName));
            return id;
        }

        // ================================================================== Fault injection (local link effects)

        private bool LinkCut => _linkCutUntil > 0f && Time.realtimeSinceStartup < _linkCutUntil;
        private bool Crashed => _crashUntil > 0f && Time.realtimeSinceStartup < _crashUntil;

        /// <summary>COMM_LOSS without bridge: nothing is sent nor received for the given duration.</summary>
        public void SimulateLinkLoss(float seconds)
        {
            _linkCutUntil = Time.realtimeSinceStartup + seconds;
            Simulator.NetworkLoss = true;
        }

        /// <summary>UNITY_CRASH: Unity stops talking for the given duration (QNX must apply C1).</summary>
        public void SimulateCrash(float seconds)
        {
            _crashUntil = Time.realtimeSinceStartup + seconds;
            EventLog.Log("FAULT", $"Unity simulator 'crashed': no telemetry for {seconds:0} s.", LogLevel.Error);
        }

        // ================================================================== Operator gateway (used by the UI)

        private MediGuardRobot _safetyRobot;

        /// <summary>
        /// The robot stopped itself on a failed identity check (local interlock, defence in depth):
        /// report it so that QNX applies SAFE_HOLD, raises the alert and owns the recovery.
        /// </summary>
        private void ReportSafetyEvent(string code, string detail)
        {
            if (!QnxLinkState.IsLinked) return;
            SendRequest(V1("safety_event").Str("code", code).Str("detail", detail)
                            .Str("mission_id", Robot && Robot.CurrentMission != null ? Robot.CurrentMission.missionId : ""),
                        "safety_event");
        }

        private static bool Linked(out QnxLink link)
        {
            link = Instance;
            return link && QnxLinkState.IsLinked;
        }

        /// <summary>Delivery request: QNX validates it (M1-M5) and then drives the robot step by step.</summary>
        public static bool RequestMission(MissionRequest req)
        {
            if (!Linked(out var link))
            {
                EventLog.Log("UNITY", "QNX offline: mission executed locally (no supervision).", LogLevel.Warning);
                return Robot && Robot.StartMission(req);
            }
            var room = RoomInfo.ForPatient(req.patientId);
            if (!room) { EventLog.Log("UNITY", $"No bed for patient {req.patientId}.", LogLevel.Warning); return false; }
            Vector2 target = link.ToProto(room.bedside.position);
            Vector2 home = Robot && Robot.wpDock ? link.ToProto(Robot.wpDock.position) : target;
            link.SendRequest(V1("mission_create")
                .Str("room", link.QnxRoom(room.roomNumber)).Str("item", req.medication)
                .Str("priority", "URGENT").Str("notes", $"{req.boxId} {req.dose} for {req.patientId} (Unity room {room.roomNumber})")
                .Num("target_x", target.x, "0.00").Num("target_y", target.y, "0.00")
                .Num("home_x", home.x, "0.00").Num("home_y", home.y, "0.00"), "mission_create", req);
            EventLog.Log(req.requestedBy, $"Mission request sent to QNX: {req.medication} for {req.patientId} (QNX room {link.QnxRoom(room.roomNumber)}).");
            return true;
        }

        /// <summary>Resume: recovery_request RESUME (QNX checks S0-S6 and answers RESUME).</summary>
        public static void RequestResume(string source)
        {
            if (!Linked(out var link)) { if (Robot) Robot.Resume(source); return; }
            link.SendRequest(V1("recovery_request").Str("decision", "RESUME").Bool("confirmed", true)
                                 .Str("comment", $"Resume requested by {source} from Unity"), "recovery_request");
            EventLog.Log(source, "Recovery request (RESUME) sent to QNX.");
        }

        /// <summary>Abort: ABORT_RETURN recovery while held, otherwise mission_cancel.</summary>
        public static void RequestAbort(string source)
        {
            if (!Linked(out var link)) { if (Robot) Robot.AbortMission(source); return; }
            bool held = QnxLinkState.CtrlState is "SAFE_HOLD" or "EMERGENCY_STOP";
            if (held)
                link.SendRequest(V1("recovery_request").Str("decision", "ABORT_RETURN").Bool("confirmed", true)
                                     .Str("comment", $"Abort and return requested by {source}"), "recovery_request");
            else
            {
                // Fall back to the mission QNX reports: after a Unity restart QNX may still hold one.
                string missionId = Robot && Robot.CurrentMission != null
                    ? Robot.CurrentMission.missionId : QnxLinkState.ActiveMissionId;
                if (!string.IsNullOrEmpty(missionId))
                    link.SendRequest(V1("mission_cancel").Str("mission_id", missionId), "mission_cancel");
            }
            EventLog.Log(source, held ? "Recovery request (ABORT_RETURN) sent to QNX." : "Mission cancel sent to QNX.");
        }

        /// <summary>Staff put the package back in the gripper: QNX answers with REGRIP.</summary>
        public static void RequestResecure(string source)
        {
            if (!Linked(out var link)) { var p = Robot ? Robot.GetComponent<PayloadSensor>() : null; if (p) p.Regrip(); return; }
            link.SendRequest(V1("recovery_action").Str("action", "RESECURE_PAYLOAD"), "recovery_action");
            EventLog.Log(source, "Package re-secured by the staff (recovery_action sent to QNX).");
        }

        /// <summary>Emergency stop: executed locally and immediately, then sent to QNX (OP2).</summary>
        public static void EmergencyStop(string source, string reason)
        {
            if (Robot) Robot.SafeStop(reason, source);
            if (Linked(out var link))
                link.SendRequest(V1("emergency_stop").Str("comment", reason), "emergency_stop");
        }

        /// <summary>Lab fault request (QNX answers with fault_apply). Returns false when offline.</summary>
        public static bool InjectFault(string fault)
        {
            if (!Linked(out var link)) return false;
            link.SendRequest(V1("fault_inject").Str("fault", fault), "fault_inject");
            return true;
        }

        public static void ClearFaults()
        {
            if (Linked(out var link)) link.SendRequest(V1("fault_clear").Str("fault", "ALL"), "fault_clear");
        }

        private string QnxRoom(string unityRoom)
        {
            foreach (var pair in roomMap)
            {
                var kv = pair.Split(':');
                if (kv.Length == 2 && kv[0] == unityRoom) return kv[1];
            }
            return unityRoom;
        }
    }
}
