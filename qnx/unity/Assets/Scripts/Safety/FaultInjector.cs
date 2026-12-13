// MediGuard - Fault Injection Lab, Unity side (physical faults of the simulated robot).
//
// Faults arrive from the React Command Center through QNX/bridge as
// fault_apply {fault, active}, or from local hotkeys for demos:
//   F1 PACKAGE_UNSTABLE (toggle)   F2 PACKAGE_DROP        F3 PACKAGE_LOST (toggle)
//   F4 SENSOR_FREEZE (toggle)      F5 OBSTACLE (toggle)   F6 COMM_LOSS (2 s)
//   F7 UNITY_CRASH (3 s)           F9 clear all faults
// Unity only creates the physical symptom. It never decides the reaction:
// QNX sees the effect in the telemetry and decides (WARNING, SAFE_HOLD...).
// Exception: losing the link is detected locally too (WatchdogMonitor).
using System.Collections;
using MediGuard.Communication;
using MediGuard.Hospital;
using MediGuard.RobotSystems;
using UnityEngine;

namespace MediGuard.Safety
{
    public class FaultInjector : MonoBehaviour
    {
        public MessageDispatcher dispatcher;
        public SafetyManager safety;
        public RobotController robot;
        public PayloadSensor payloadSensor;
        public MedicalBox medicalBox;

        [Header("Fault parameters")]
        public float commLossSeconds = 2f;
        public float unityCrashSeconds = 3f;
        public float simulatedObstacleDistance = 1.0f;

        [Header("Hotkeys")]
        public bool enableHotkeys = true;

        public string LastFault { get; private set; } = "none";

        private bool _unstable, _lost, _frozen, _obstacle;

        private void Awake()
        {
            if (dispatcher == null) dispatcher = FindFirstObjectByType<MessageDispatcher>();
            if (safety == null) safety = FindFirstObjectByType<SafetyManager>();
            if (robot == null) robot = FindFirstObjectByType<RobotController>();
            if (payloadSensor == null) payloadSensor = FindFirstObjectByType<PayloadSensor>();
            if (medicalBox == null) medicalBox = FindFirstObjectByType<MedicalBox>();
        }

        private void OnEnable() { if (dispatcher != null) dispatcher.OnFaultApply += HandleFaultApply; }
        private void OnDisable() { if (dispatcher != null) dispatcher.OnFaultApply -= HandleFaultApply; }

        private void HandleFaultApply(QnxMessage m) => Apply(m.Str("fault").ToUpperInvariant(), m.Bool("active", true));

        private void Update()
        {
            if (!enableHotkeys) return;
            if (Input.GetKeyDown(KeyCode.F1)) Apply(Protocol.FaultPackageUnstable, !_unstable);
            if (Input.GetKeyDown(KeyCode.F2)) Apply(Protocol.FaultPackageDrop, true);
            if (Input.GetKeyDown(KeyCode.F3)) Apply(Protocol.FaultPackageLost, !_lost);
            if (Input.GetKeyDown(KeyCode.F4)) Apply(Protocol.FaultSensorFreeze, !_frozen);
            if (Input.GetKeyDown(KeyCode.F5)) Apply(Protocol.FaultObstacle, !_obstacle);
            if (Input.GetKeyDown(KeyCode.F6)) Apply(Protocol.FaultCommLoss, true);
            if (Input.GetKeyDown(KeyCode.F7)) Apply(Protocol.FaultUnityCrash, true);
            if (Input.GetKeyDown(KeyCode.F9)) ClearAll();
        }

        /// <summary>Applies or removes one physical fault. Also usable from UI Buttons via the wrappers below.</summary>
        public void Apply(string fault, bool active)
        {
            LastFault = active ? fault : "none";
            Debug.Log($"[MediGuard] Fault {fault} {(active ? "ON" : "OFF")}");
            switch (fault)
            {
                case Protocol.FaultPackageUnstable:
                    _unstable = active;
                    if (medicalBox != null) medicalBox.SetDisturbance(active);
                    break;
                case Protocol.FaultPackageDrop:
                    if (active && medicalBox != null) medicalBox.DropNow();
                    break;
                case Protocol.FaultPackageLost:
                    _lost = active;
                    if (medicalBox != null) medicalBox.SetLost(active);
                    break;
                case Protocol.FaultSensorFreeze:
                    _frozen = active;
                    if (payloadSensor != null) payloadSensor.Frozen = active;
                    break;
                case Protocol.FaultObstacle:
                    _obstacle = active;
                    if (robot != null) robot.SimulatedObstacleDistance = active ? simulatedObstacleDistance : float.PositiveInfinity;
                    break;
                case Protocol.FaultCommLoss:
                    if (active && dispatcher != null && dispatcher.Link != null) dispatcher.Link.SimulateOutage(commLossSeconds);
                    break;
                case Protocol.FaultUnityCrash:
                    if (active) StartCoroutine(SimulatedCrash());
                    break;
                default:
                    Debug.LogWarning("[MediGuard] Unknown fault: " + fault);
                    break;
            }
        }

        public void ClearAll()
        {
            Apply(Protocol.FaultPackageUnstable, false);
            Apply(Protocol.FaultPackageLost, false);
            Apply(Protocol.FaultSensorFreeze, false);
            Apply(Protocol.FaultObstacle, false);
            if (medicalBox != null) medicalBox.ClearFaults();
            LastFault = "none";
        }

        /// <summary>The simulator "crashes": robot frozen, no telemetry, then restarts and says hello again.</summary>
        private IEnumerator SimulatedCrash()
        {
            if (safety != null) safety.LatchLocal("Unity simulator crash (simulated)");
            if (robot != null) robot.enabled = false;
            if (payloadSensor != null) payloadSensor.enabled = false;
            if (dispatcher != null && dispatcher.Link != null) dispatcher.Link.SimulateOutage(unityCrashSeconds);
            yield return new WaitForSecondsRealtime(unityCrashSeconds);
            if (robot != null) robot.enabled = true;
            if (payloadSensor != null) payloadSensor.enabled = true;
            if (dispatcher != null)
                dispatcher.Send(QnxMessage.Create(Protocol.Hello)
                    .With("client", "unity").With("version", Protocol.Version).With("restarted", true));
        }

        // ---- wrappers for UI Buttons (OnClick accepts methods with 0 or 1 simple argument)
        public void ToggleUnstable() => Apply(Protocol.FaultPackageUnstable, !_unstable);
        public void DropPackage() => Apply(Protocol.FaultPackageDrop, true);
        public void ToggleLost() => Apply(Protocol.FaultPackageLost, !_lost);
        public void ToggleSensorFreeze() => Apply(Protocol.FaultSensorFreeze, !_frozen);
        public void ToggleObstacle() => Apply(Protocol.FaultObstacle, !_obstacle);
        public void CommLoss() => Apply(Protocol.FaultCommLoss, true);
        public void UnityCrash() => Apply(Protocol.FaultUnityCrash, true);
    }
}
