// MediGuard - single entry point between the link (QNX or simulation) and
// the Unity scripts.
//
// - Chooses the link from the Inspector (Simulation or QNX).
// - On the main thread, drains received lines, parses them and raises typed
//   C# events. Runs very early in the frame so that safety reacts to the
//   newest data before any robot script moves.
// - Sends the Unity heartbeat and offers Send helpers to the other scripts.
using System;
using UnityEngine;

namespace MediGuard.Communication
{
    public enum LinkMode { Simulation, Qnx }

    [DefaultExecutionOrder(-200)]
    public class MessageDispatcher : MonoBehaviour
    {
        [Header("Link selection")]
        public LinkMode mode = LinkMode.Simulation;
        public SimulationMode simulation;
        public QnxNetworkClient network;

        [Header("Timing")]
        [Tooltip("Unity -> QNX heartbeat period (seconds).")]
        public float heartbeatPeriod = 0.1f;
        [Tooltip("Max messages processed per frame (protects the frame rate).")]
        public int maxMessagesPerFrame = 200;

        [Header("Debug")]
        public bool logTraffic = false;

        public IQnxLink Link { get; private set; }

        /// <summary>Time.unscaledTime of the last message received from QNX (any type).</summary>
        public float LastReceiveTime { get; private set; } = -1f;
        public bool HasReceivedAnything => LastReceiveTime >= 0f;
        public float SecondsSinceLastMessage => HasReceivedAnything ? Time.unscaledTime - LastReceiveTime : float.PositiveInfinity;
        public int ParseErrors { get; private set; }

        // ---- typed events (always raised on the Unity main thread)
        public event Action<QnxMessage> OnAnyMessage;
        public event Action<QnxMessage> OnHeartbeat;
        public event Action<QnxMessage> OnControllerState;
        public event Action<QnxMessage> OnRobotCommand;
        public event Action<QnxMessage> OnFaultApply;
        public event Action<QnxMessage> OnVerdict;
        public event Action<QnxMessage> OnAlert;
        public event Action<QnxMessage> OnPatientVitals;
        public event Action<QnxMessage> OnMissionUpdate;
        public event Action<QnxMessage> OnEventLog;

        private float _nextHeartbeat;
        private int _nextRequestId = 1;

        private void Awake()
        {
            if (mode == LinkMode.Simulation)
            {
                if (simulation == null) simulation = FindFirstObjectByType<SimulationMode>();
                Link = simulation;
                if (network != null) network.enabled = false;
            }
            else
            {
                if (network == null) network = FindFirstObjectByType<QnxNetworkClient>();
                Link = network;
                if (simulation != null) simulation.enabled = false;
            }

            if (Link == null)
                Debug.LogError($"[MediGuard] MessageDispatcher: no {(mode == LinkMode.Simulation ? "SimulationMode" : "QnxNetworkClient")} assigned. The robot will stay in SAFE_HOLD.");
        }

        private void Start() => Link?.Open();

        private void OnDestroy() => Link?.Close();

        private void Update()
        {
            if (Link == null) return;

            for (int n = 0; n < maxMessagesPerFrame && Link.TryReceive(out var line); n++)
            {
                if (!QnxMessage.TryParse(line, out var msg, out var err))
                {
                    ParseErrors++;
                    if (logTraffic) Debug.LogWarning($"[MediGuard] bad message ({err}): {line}");
                    continue;
                }
                LastReceiveTime = Time.unscaledTime;
                if (logTraffic) Debug.Log("[MediGuard] <- " + line);
                Route(msg);
            }

            if (Time.unscaledTime >= _nextHeartbeat)
            {
                _nextHeartbeat = Time.unscaledTime + heartbeatPeriod;
                Send(QnxMessage.Create(Protocol.Heartbeat));
            }
        }

        private void Route(QnxMessage m)
        {
            Safe(OnAnyMessage, m);
            switch (m.Type)
            {
                case Protocol.Heartbeat: Safe(OnHeartbeat, m); break;
                case Protocol.ControllerState: Safe(OnControllerState, m); break;
                case Protocol.RobotCommand: Safe(OnRobotCommand, m); break;
                case Protocol.FaultApply: Safe(OnFaultApply, m); break;
                case Protocol.Verdict: Safe(OnVerdict, m); break;
                case Protocol.Alert: Safe(OnAlert, m); break;
                case Protocol.PatientVitals: Safe(OnPatientVitals, m); break;
                case Protocol.MissionUpdate: Safe(OnMissionUpdate, m); break;
                case Protocol.EventLog: Safe(OnEventLog, m); break;
                // Unknown types are ignored on purpose (forward compatibility).
            }
        }

        // One faulty subscriber must never stop the others (especially safety).
        private static void Safe(Action<QnxMessage> handler, QnxMessage m)
        {
            if (handler == null) return;
            foreach (Action<QnxMessage> h in handler.GetInvocationList())
            {
                try { h(m); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        // ------------------------------------------------------------ sending
        public void Send(QnxMessage m)
        {
            if (Link == null) return;
            string json = m.ToJson();
            if (logTraffic && m.Type != Protocol.Heartbeat) Debug.Log("[MediGuard] -> " + json);
            Link.Send(json);
        }

        /// <summary>Sends an operator request (answered by a "verdict" with the same id). Returns the id.</summary>
        public int SendRequest(string type, string operatorName, params (string key, object value)[] fields)
        {
            int id = _nextRequestId++;
            var m = QnxMessage.Create(type).With("id", id).With("operator", operatorName);
            foreach (var f in fields) m.With(f.key, f.value);
            Send(m);
            return id;
        }
    }
}
