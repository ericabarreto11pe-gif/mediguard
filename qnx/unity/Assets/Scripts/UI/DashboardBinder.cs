// MediGuard - connects the team's MediGuardDashboardUI to the live data.
//
// MediGuardDashboardUI stays unchanged: it only displays. This binder
// subscribes to the QNX link, the SafetyManager and the RobotController and
// calls the dashboard's public methods. Put it on the same GameObject as
// MediGuardDashboardUI (the Canvas or a "Dashboard" object).
using MediGuard.Communication;
using MediGuard.RobotSystems;
using MediGuard.Safety;
using TMPro;
using UnityEngine;

namespace MediGuard.UI
{
    public class DashboardBinder : MonoBehaviour
    {
        [Header("Existing dashboard")]
        public MediGuardDashboardUI dashboard;

        [Header("MediGuard systems")]
        public MessageDispatcher dispatcher;
        public SafetyManager safety;
        public WatchdogMonitor watchdog;
        public RobotController robot;

        [Header("Optional extra labels (TextMeshPro)")]
        [Tooltip("Shows SIMULATION or the QNX address.")]
        public TMP_Text linkModeText;
        public TMP_Text payloadText;
        public TMP_Text controllerStateText;
        public TMP_Text obstacleText;
        public TMP_Text verdictText;

        [Header("Refresh")]
        public float robotRefreshPeriod = 0.2f;
        [Tooltip("Show INFO events from QNX in the log (WARNING / CRITICAL / SUCCESS are always shown).")]
        public bool showInfoEvents = false;

        private bool? _lastConnected;
        private MediGuardDashboardUI.SafetyState? _lastSafety;
        private string _lastReason;
        private float _nextRobot;

        private void Awake()
        {
            if (dashboard == null) dashboard = GetComponent<MediGuardDashboardUI>();
            if (dispatcher == null) dispatcher = FindFirstObjectByType<MessageDispatcher>();
            if (safety == null) safety = FindFirstObjectByType<SafetyManager>();
            if (watchdog == null) watchdog = FindFirstObjectByType<WatchdogMonitor>();
            if (robot == null) robot = FindFirstObjectByType<RobotController>();
        }

        private void OnEnable()
        {
            if (dispatcher != null)
            {
                dispatcher.OnPatientVitals += HandleVitals;
                dispatcher.OnMissionUpdate += HandleMission;
                dispatcher.OnEventLog += HandleEvent;
            }
            if (safety != null)
            {
                safety.OnStateChanged += HandleSafety;
                safety.OnVerdictReceived += HandleVerdict;
            }
        }

        private void OnDisable()
        {
            if (dispatcher != null)
            {
                dispatcher.OnPatientVitals -= HandleVitals;
                dispatcher.OnMissionUpdate -= HandleMission;
                dispatcher.OnEventLog -= HandleEvent;
            }
            if (safety != null)
            {
                safety.OnStateChanged -= HandleSafety;
                safety.OnVerdictReceived -= HandleVerdict;
            }
        }

        private bool _initialised;

        private void Update()
        {
            if (dashboard == null) return;

            // First frame: runs after MediGuardDashboardUI.Start() has written its defaults.
            if (!_initialised)
            {
                _initialised = true;
                if (safety != null) HandleSafety(safety.State, safety.Reason);
            }

            bool connected = watchdog != null && !watchdog.Tripped;
            if (_lastConnected != connected)
            {
                _lastConnected = connected;
                dashboard.SetConnectionStatus(connected);
                dashboard.AddLog(connected ? "QNX link healthy" : "QNX link lost: " + (watchdog != null ? watchdog.LastReason : "?"));
            }

            if (linkModeText != null && dispatcher != null && dispatcher.Link != null)
                linkModeText.text = "Link: " + dispatcher.Link.Description;

            if (Time.unscaledTime < _nextRobot) return;
            _nextRobot = Time.unscaledTime + robotRefreshPeriod;

            if (robot != null && safety != null)
                dashboard.UpdateRobotStatus($"{safety.State} ({robot.Mode})", robot.batteryPercent);

            if (safety != null)
            {
                if (payloadText != null)
                {
                    payloadText.text = $"Payload: {safety.PayloadStatus}";
                    payloadText.color = safety.PayloadSeverity == "CRITICAL" ? new Color(0.95f, 0.3f, 0.3f)
                                      : safety.PayloadSeverity == "WARNING" ? new Color(0.95f, 0.65f, 0.15f)
                                      : new Color(0.3f, 0.85f, 0.45f);
                }
                if (controllerStateText != null)
                    controllerStateText.text = $"QNX: {safety.QnxState}  speed x{safety.SpeedFactor:F1}" +
                                               (string.IsNullOrEmpty(safety.QnxRule) ? "" : $"  [{safety.QnxRule}]");
            }

            if (obstacleText != null && robot != null)
                obstacleText.text = robot.ObstaclePresent ? $"Obstacle: {robot.ObstacleDistance:F1} m" : "Obstacle: none";
        }

        // ------------------------------------------------------------ handlers
        private void HandleVitals(QnxMessage m)
        {
            if (dashboard == null) return;
            dashboard.UpdatePatientVitals(Mathf.RoundToInt(m.F("hr")), Mathf.RoundToInt(m.F("spo2")), m.F("temp_c", 36.8f));
        }

        private void HandleMission(QnxMessage m)
        {
            if (dashboard == null) return;
            var mission = m.Obj("mission");
            string room = mission.Str("room", "?");
            string patient = mission.Str("patient_name");
            dashboard.UpdateMission(mission.Str("item", "MedicalBox"),
                $"Room {room}{(patient == "" ? "" : " (" + patient + ")")} - {mission.Str("status")} [{mission.Str("mission_id")}]");
        }

        private void HandleEvent(QnxMessage m)
        {
            if (dashboard == null) return;
            // Levels are INFO / WARNING / CRITICAL / SUCCESS (numbers 0-3 accepted too).
            string level = m.Str("level", "INFO").ToUpperInvariant();
            if ((level == "INFO" || level == "0") && !showInfoEvents) return;
            dashboard.AddLog($"[{m.Str("src")}] {m.Str("msg")}");
        }

        private void HandleVerdict(bool accepted, string text)
        {
            if (verdictText != null)
            {
                verdictText.text = text;
                verdictText.color = accepted ? new Color(0.3f, 0.85f, 0.45f) : new Color(0.95f, 0.4f, 0.4f);
            }
            if (dashboard != null) dashboard.AddLog(text);
        }

        private void HandleSafety(RobotState state, string reason)
        {
            if (dashboard == null) return;
            var mapped = state == RobotState.SAFE_HOLD || state == RobotState.EMERGENCY_STOP
                ? MediGuardDashboardUI.SafetyState.SAFE_HOLD
                : state == RobotState.WARNING ? MediGuardDashboardUI.SafetyState.WARNING
                : MediGuardDashboardUI.SafetyState.NORMAL;
            string shown = state == RobotState.EMERGENCY_STOP ? "EMERGENCY STOP - " + reason : reason;

            // The dashboard logs every call, so only forward real changes.
            if (_lastSafety == mapped && _lastReason == shown) return;
            _lastSafety = mapped;
            _lastReason = shown;
            dashboard.SetSafetyState(mapped, shown);
        }
    }
}
