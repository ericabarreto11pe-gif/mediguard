// MediGuard - Unity-side safety gate. HIGHEST PRIORITY SCRIPT IN THE SCENE.
//
// QNX is the safety authority: it classifies the payload, the patient and
// the faults, and publishes controller_state. This script:
//   1. applies the QNX state to the robot (SAFE_HOLD, EMERGENCY_STOP, ...);
//   2. adds LOCAL fail-safes that can only be stricter than QNX:
//      lost QNX link, local emergency stop, HOLD command;
//   3. keeps the robot frozen until an explicit resume authorization
//      (a RESUME robot_command from QNX, sent after a human validated it);
//   4. publishes what is allowed this frame (motion, arm, gripper, speed).
//
// Priority: EMERGENCY_STOP > SAFE_HOLD > WARNING > network commands > keyboard.
// Software demonstration only - not a certified medical device.
using System;
using MediGuard.Communication;
using UnityEngine;

namespace MediGuard.Safety
{
    /// <summary>States shown to the user (dashboard and robot status).</summary>
    public enum RobotState { IDLE, MOVING, ARM_ACTIVE, GRIPPING, DELIVERING, WARNING, SAFE_HOLD, EMERGENCY_STOP }

    [DefaultExecutionOrder(-100)]
    public class SafetyManager : MonoBehaviour
    {
        [Header("References")]
        public MessageDispatcher dispatcher;

        [Header("Operator")]
        [Tooltip("Name sent with operator requests from this Unity station.")]
        public string operatorName = "unity-station";

        [Header("Recovery")]
        [Tooltip("Speed factor while QNX is in RECOVERY (controlled regrip / return).")]
        [Range(0f, 1f)] public float recoverySpeedFactor = 0.3f;

        // ---- QNX view
        public string QnxState { get; private set; } = Protocol.StStarting;
        public string QnxReason { get; private set; } = "Waiting for QNX";
        public string QnxRule { get; private set; } = "";
        public float QnxSpeedLimit { get; private set; } = 0f;
        public string PayloadStatus { get; private set; } = "NONE";
        public string PayloadSeverity { get; private set; } = "NORMAL";
        public string ActiveMissionId { get; private set; } = "";
        public bool HasQnxState { get; private set; }

        // ---- local fail-safes
        /// <summary>Non-empty while a local latch holds the robot (link lost, HOLD command...).</summary>
        public string LocalLatchReason { get; private set; } = "";
        public bool LocalEmergencyStop { get; private set; }
        /// <summary>True while the link to QNX is considered alive (set by WatchdogMonitor).</summary>
        public bool LinkHealthy { get; private set; }

        // ---- operator requests
        public string LastVerdictText { get; private set; } = "";
        public bool LastVerdictAccepted { get; private set; }
        private int _pendingRecoveryId = -1, _pendingEstopId = -1, _pendingHoldId = -1;

        // ---- activity reported by RobotController
        private RobotState _activity = RobotState.IDLE;

        /// <summary>Raised when the displayed state or its reason changes.</summary>
        public event Action<RobotState, string> OnStateChanged;
        /// <summary>Raised when the robot must stop NOW (entering any locked state).</summary>
        public event Action<string> OnFreeze;
        /// <summary>Raised when a verdict answers one of our operator requests.</summary>
        public event Action<bool, string> OnVerdictReceived;

        public RobotState State { get; private set; } = RobotState.SAFE_HOLD;
        public string Reason { get; private set; } = "Waiting for QNX";

        // ------------------------------------------------------------ queries
        /// <summary>Robot fully frozen: no driving, no arm, no gripper.</summary>
        public bool IsLocked =>
            LocalEmergencyStop
            || !string.IsNullOrEmpty(LocalLatchReason)
            || !LinkHealthy
            || !HasQnxState
            || QnxState == Protocol.StStarting
            || QnxState == Protocol.StSafeHold
            || QnxState == Protocol.StEmergencyStop;

        public bool MotionAllowed => !IsLocked && SpeedFactor > 0f;
        public bool ArmAllowed => !IsLocked;
        /// <summary>Gripper changes (grab, release) allowed. Forbidden in WARNING.</summary>
        public bool ManipulationAllowed => !IsLocked && QnxState != Protocol.StWarning;

        /// <summary>Speed multiplier (0..1) imposed by safety.</summary>
        public float SpeedFactor
        {
            get
            {
                if (IsLocked) return 0f;
                float f = HasQnxState ? Mathf.Clamp01(QnxSpeedLimit) : 0f;
                if (QnxState == Protocol.StRecovery) f = Mathf.Min(f <= 0f ? recoverySpeedFactor : f, recoverySpeedFactor);
                return f;
            }
        }

        // ------------------------------------------------------------ lifecycle
        private void OnEnable()
        {
            if (dispatcher == null) dispatcher = FindFirstObjectByType<MessageDispatcher>();
            if (dispatcher == null) { Debug.LogError("[MediGuard] SafetyManager: no MessageDispatcher. Robot stays frozen."); return; }
            dispatcher.OnControllerState += HandleControllerState;
            dispatcher.OnRobotCommand += HandleSafetyCommand;
            dispatcher.OnVerdict += HandleVerdict;
        }

        private void OnDisable()
        {
            if (dispatcher == null) return;
            dispatcher.OnControllerState -= HandleControllerState;
            dispatcher.OnRobotCommand -= HandleSafetyCommand;
            dispatcher.OnVerdict -= HandleVerdict;
        }

        private void LateUpdate() => Refresh();

        // ------------------------------------------------------------ QNX input
        private void HandleControllerState(QnxMessage m)
        {
            bool wasLocked = IsLocked;
            HasQnxState = true;
            QnxState = m.Str("ctrl_state", Protocol.StSafeHold).ToUpperInvariant();
            QnxReason = m.Str("hold_reason");
            QnxRule = m.Str("hold_rule");
            QnxSpeedLimit = m.F("speed_limit", 0f);
            PayloadStatus = m.Str("payload_status", "NONE");
            PayloadSeverity = m.Str("payload_severity", "NORMAL");
            ActiveMissionId = m.Str("active_mission_id");
            if (!wasLocked && IsLocked) Freeze(DescribeQnx());
            Refresh();
        }

        private void HandleSafetyCommand(QnxMessage m)
        {
            string cmd = m.Str("command").ToUpperInvariant();
            if (cmd == Protocol.CmdHold)
                LatchLocal("HOLD command from QNX" + (m.Has("reason") ? ": " + m.Str("reason") : ""));
            else if (cmd == Protocol.CmdEmergencyStop)
                LatchLocal("EMERGENCY STOP from QNX");
            else if (cmd == Protocol.CmdResume)
                TryClearLocalLatches();
        }

        /// <summary>RESUME from QNX = explicit authorization. Only honoured when QNX itself is no longer holding.</summary>
        private void TryClearLocalLatches()
        {
            bool qnxHolding = QnxState == Protocol.StSafeHold || QnxState == Protocol.StEmergencyStop || QnxState == Protocol.StStarting;
            if (!LinkHealthy || qnxHolding)
            {
                Debug.LogWarning($"[MediGuard] RESUME ignored: link healthy={LinkHealthy}, QNX state={QnxState}.");
                return;
            }
            if (!string.IsNullOrEmpty(LocalLatchReason) || LocalEmergencyStop)
                Debug.Log($"[MediGuard] Resume authorized by QNX. Clearing local latch: {LocalLatchReason}");
            LocalLatchReason = "";
            LocalEmergencyStop = false;
            Refresh();
        }

        private void HandleVerdict(QnxMessage m)
        {
            int id = (int)m.Num("id", -1);
            if (id != _pendingRecoveryId && id != _pendingEstopId && id != _pendingHoldId) return;
            LastVerdictAccepted = m.Bool("accepted");
            string rule = m.Str("rule");
            LastVerdictText = (LastVerdictAccepted ? "Accepted" : "Refused") +
                              (string.IsNullOrEmpty(rule) ? "" : $" [{rule}]") + ": " + m.Str("reason");
            if (id == _pendingRecoveryId) _pendingRecoveryId = -1;
            if (id == _pendingEstopId) _pendingEstopId = -1;
            if (id == _pendingHoldId) _pendingHoldId = -1;
            OnVerdictReceived?.Invoke(LastVerdictAccepted, LastVerdictText);
        }

        // ------------------------------------------------------------ local fail-safes
        /// <summary>Called by WatchdogMonitor every frame.</summary>
        public void SetLinkHealthy(bool healthy, string reasonIfNot)
        {
            if (LinkHealthy == healthy) return;
            LinkHealthy = healthy;
            // A lost link after a successful connection is an incident: latch it.
            if (!healthy && HasQnxState) LatchLocal(reasonIfNot);
            if (!healthy) Freeze(reasonIfNot);
            Refresh();
        }

        /// <summary>Freeze the robot until QNX explicitly authorizes resume.</summary>
        public void LatchLocal(string reason)
        {
            if (string.IsNullOrEmpty(LocalLatchReason)) LocalLatchReason = reason;
            Freeze(reason);
            Refresh();
        }

        /// <summary>Local emergency stop (button or key). Also asks QNX to enter EMERGENCY_STOP.</summary>
        public void TriggerEmergencyStop(string source)
        {
            bool first = !LocalEmergencyStop;
            LocalEmergencyStop = true;
            Freeze("EMERGENCY STOP (" + source + ")");
            if (first && dispatcher != null)
                _pendingEstopId = dispatcher.SendRequest(Protocol.ReqEmergencyStop, operatorName);
            Refresh();
        }

        /// <summary>Operator stop: asks QNX for a hold and freezes locally right away.</summary>
        public void RequestOperatorHold()
        {
            LatchLocal("Operator hold (Unity station)");
            if (dispatcher != null) _pendingHoldId = dispatcher.SendRequest(Protocol.ReqOperatorHold, operatorName);
        }

        /// <summary>
        /// Operator asks to resume. Unity does NOT unlock itself: it sends a
        /// recovery_request; QNX runs its recovery checks and, if they pass,
        /// sends controller_state ACTIVE/RECOVERY then robot_command RESUME.
        /// </summary>
        public void RequestResume(string decision = "RESUME")
        {
            if (dispatcher == null) return;
            if (!LinkHealthy)
            {
                LastVerdictAccepted = false;
                LastVerdictText = "Refused locally: no healthy link to QNX";
                OnVerdictReceived?.Invoke(false, LastVerdictText);
                return;
            }
            LastVerdictText = "Resume requested, waiting for QNX checks...";
            _pendingRecoveryId = dispatcher.SendRequest(Protocol.ReqRecovery, operatorName,
                ("decision", decision), ("confirmed", true));
        }

        // ------------------------------------------------------------ activity / display
        /// <summary>RobotController reports what the robot is doing (ignored while locked).</summary>
        public void ReportActivity(RobotState activity) => _activity = activity;

        private void Freeze(string reason) => OnFreeze?.Invoke(reason);

        private string DescribeQnx()
        {
            string r = string.IsNullOrEmpty(QnxReason) ? QnxState : QnxReason;
            return string.IsNullOrEmpty(QnxRule) ? r : $"{r} [{QnxRule}]";
        }

        private void Refresh()
        {
            RobotState s;
            string reason;

            if (LocalEmergencyStop || QnxState == Protocol.StEmergencyStop)
            {
                s = RobotState.EMERGENCY_STOP;
                reason = LocalEmergencyStop ? "Emergency stop pressed on the Unity station" : DescribeQnx();
            }
            else if (!LinkHealthy)
            {
                s = RobotState.SAFE_HOLD;
                reason = HasQnxState ? (LocalLatchReason != "" ? LocalLatchReason : "Communication timeout") : "Waiting for QNX connection";
            }
            else if (!string.IsNullOrEmpty(LocalLatchReason))
            {
                s = RobotState.SAFE_HOLD;
                reason = LocalLatchReason + " - waiting for resume authorization";
            }
            else if (!HasQnxState || QnxState == Protocol.StStarting)
            {
                s = RobotState.SAFE_HOLD;
                reason = "QNX controller starting";
            }
            else if (QnxState == Protocol.StSafeHold)
            {
                s = RobotState.SAFE_HOLD;
                reason = DescribeQnx();
            }
            else if (QnxState == Protocol.StWarning)
            {
                s = RobotState.WARNING;
                reason = DescribeQnx();
            }
            else
            {
                s = _activity;
                reason = QnxState == Protocol.StRecovery ? "Controlled recovery in progress" : "Nominal operation";
            }

            if (s != State || reason != Reason)
            {
                State = s;
                Reason = reason;
                OnStateChanged?.Invoke(s, reason);
            }
        }
    }
}
