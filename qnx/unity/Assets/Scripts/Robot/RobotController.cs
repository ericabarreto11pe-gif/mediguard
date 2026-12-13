// MediGuard - robot orchestrator. Put it on the "Robot" root GameObject.
//
// Wraps the team's RobotMovement / RobotArm / RobotGripper without
// rewriting them, and:
//   - applies the safety gate every frame (SafetyManager decides, this
//     script obeys): disables keyboard driving, freezes the arm, locks the
//     gripper, scales the speed;
//   - executes QNX robot_command messages exactly as PROTOCOL.md §8:
//     LOAD (~2 s), MOVE_PATH, SET_SPEED_LIMIT, PAUSE, HOLD, RESUME,
//     RELEASE (~2 s), REGRIP, CLEAR_PAYLOAD;
//   - follows waypoint paths in world metres (1 Unity unit = 1 m, 1.2 m/s nominal);
//   - watches for obstacles ahead;
//   - publishes robot_telemetry and obstacle at 10 Hz.
// Priority: safety > QNX commands > keyboard. A QNX path disables the keyboard.
using System.Collections;
using System.Collections.Generic;
using MediGuard.Communication;
using MediGuard.Hospital;
using MediGuard.Safety;
using UnityEngine;

namespace MediGuard.RobotSystems
{
    public class RobotController : MonoBehaviour
    {
        [Header("Existing robot scripts (scene hierarchy)")]
        [Tooltip("On Robot.")] public RobotMovement movement;
        [Tooltip("On Robot/Arm_Base/Arm.")] public RobotArm arm;
        [Tooltip("On Robot/Arm_Base/Arm/Gripper.")] public RobotGripper gripper;

        [Header("MediGuard systems")]
        public SafetyManager safety;
        public MessageDispatcher dispatcher;
        public WatchdogMonitor watchdog;
        public MedicalBox medicalBox;

        [Header("Manual control")]
        [Tooltip("Keyboard driving / arm / gripper allowed when no QNX command is running (and safety allows it).")]
        public bool allowManualControl = true;

        [Header("Path following (QNX MOVE_PATH)")]
        [Tooltip("Nominal speed for QNX paths (m/s). SET_SPEED_LIMIT and safety scale it.")]
        public float pathSpeed = 1.2f;
        public float waypointTolerance = 0.1f;
        [Tooltip("Drive forward only when the heading error is below this angle (degrees).")]
        public float maxHeadingErrorToDrive = 20f;

        [Header("Timed actions")]
        public float loadSeconds = 2f;
        public float releaseSeconds = 2f;
        [Tooltip("Arm angle used while loading / handing over (clamped by RobotArm limits).")]
        public float actionArmAngle = 30f;

        [Header("Obstacle detection")]
        [Tooltip("Obstacles closer than this ahead are reported to QNX (m).")]
        public float obstacleRange = 1.5f;
        [Tooltip("Local hard stop: never drive forward closer than this (m), whatever QNX says.")]
        public float obstacleStopDistance = 0.5f;
        [Tooltip("Layers that count as obstacles (e.g. an 'Obstacle' layer for carts, people). " +
                 "Nothing by default so that walls do not pause the robot; the OBSTACLE fault always works.")]
        public LayerMask obstacleMask = 0;

        [Header("Battery simulation")]
        public float batteryPercent = 92f;

        [Header("Telemetry")]
        public float telemetryRateHz = 10f;

        // ---- public state (dashboard, telemetry)
        public string Mode { get; private set; } = "HOLD";
        public int LastCommandId { get; private set; } = -1;
        public float SpeedMps { get; private set; }
        public float ObstacleDistance { get; private set; } = float.PositiveInfinity;
        public bool ObstaclePresent => ObstacleDistance <= obstacleRange;
        public int WaypointsRemaining => HasPath ? _path.Count - _pathIndex : 0;
        public string PendingAction => _pendingAction;

        /// <summary>Fault OBSTACLE: a virtual obstacle this far ahead (m). Infinity = none.</summary>
        public float SimulatedObstacleDistance { get; set; } = float.PositiveInfinity;

        private readonly List<Vector2> _path = new List<Vector2>();
        private int _pathIndex;
        private string _purpose = "";
        private bool _paused;
        private float _commandSpeedFactor = 1f;
        private string _pendingAction;      // "LOAD" / "RELEASE" while a timed action runs
        private string _actionDoneOnce;     // last_action_done, sent in ONE telemetry message
        private Vector3 _lastPos;
        private float _nextTelemetry;
        private Rigidbody2D _rb;

        private bool HasPath => _pathIndex < _path.Count;
        private bool Locked => safety == null || safety.IsLocked;
        private bool Blocked => Locked || _paused;

        // ------------------------------------------------------------ setup
        private void Awake()
        {
            if (movement == null) movement = GetComponent<RobotMovement>();
            if (arm == null) arm = GetComponentInChildren<RobotArm>();
            if (gripper == null) gripper = GetComponentInChildren<RobotGripper>();
            if (safety == null) safety = FindFirstObjectByType<SafetyManager>();
            if (dispatcher == null) dispatcher = FindFirstObjectByType<MessageDispatcher>();
            if (watchdog == null) watchdog = FindFirstObjectByType<WatchdogMonitor>();
            if (medicalBox == null) medicalBox = FindFirstObjectByType<MedicalBox>();
            _rb = GetComponent<Rigidbody2D>();
            _lastPos = transform.position;
        }

        private void OnEnable()
        {
            if (dispatcher != null) dispatcher.OnRobotCommand += HandleCommand;
            if (safety != null) safety.OnFreeze += HandleFreeze;
        }

        private void OnDisable()
        {
            if (dispatcher != null) dispatcher.OnRobotCommand -= HandleCommand;
            if (safety != null) safety.OnFreeze -= HandleFreeze;
        }

        // ------------------------------------------------------------ per frame
        private void Update()
        {
            float dt = Time.deltaTime;
            float factor = Locked ? 0f : Mathf.Min(safety.SpeedFactor, _commandSpeedFactor);

            ApplySafetyGate(factor);
            UpdateObstacle();

            if (!Blocked && _pendingAction == null && HasPath && factor > 0f)
                FollowPath(factor, dt);

            Vector3 pos = transform.position;
            SpeedMps = dt > 0f ? Vector2.Distance(pos, _lastPos) / dt : 0f;
            _lastPos = pos;
            batteryPercent = Mathf.Max(5f, batteryPercent - SpeedMps * dt * 0.02f);

            UpdateModeAndActivity();

            if (Time.unscaledTime >= _nextTelemetry)
            {
                _nextTelemetry = Time.unscaledTime + 1f / Mathf.Max(1f, telemetryRateHz);
                SendTelemetry(factor);
            }
        }

        /// <summary>The single place where safety is enforced on the existing scripts.</summary>
        private void ApplySafetyGate(float factor)
        {
            bool qnxBusy = HasPath || _pendingAction != null;
            bool manualDrive = allowManualControl && !Blocked && !qnxBusy && factor > 0f;
            if (movement != null)
            {
                movement.enabled = manualDrive;
                movement.speedFactor = factor;
                // Local obstacle stop while the forward key is held (turning / reversing stay possible).
                bool forwardKey = Input.GetKey(KeyCode.Z) || Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow);
                if (manualDrive && forwardKey && ObstacleDistance < obstacleStopDistance) movement.speedFactor = 0f;
            }
            if (arm != null)
                arm.enabled = !Locked && safety.ArmAllowed;
            if (gripper != null)
                gripper.manipulationLocked = Locked || !safety.ManipulationAllowed || !allowManualControl || qnxBusy;
        }

        private void HandleFreeze(string reason)
        {
            // 1. stop driving now, 2. stop the arm, 3. lock the gripper (it keeps what it holds).
            if (movement != null) movement.enabled = false;
            if (arm != null) { arm.CancelRemoteTarget(); arm.enabled = false; }
            if (gripper != null) gripper.manipulationLocked = true;
            if (_rb != null) { _rb.linearVelocity = Vector2.zero; _rb.angularVelocity = 0f; }
            // Path and pending action are kept but blocked; they continue only after RESUME.
            Debug.Log("[MediGuard] Robot frozen: " + reason);
        }

        // ------------------------------------------------------------ commands (PROTOCOL.md §8)
        private void HandleCommand(QnxMessage m)
        {
            string cmd = m.Str("command").ToUpperInvariant();
            int id = (int)m.Num("id", -1);
            LastCommandId = id;

            switch (cmd)
            {
                case Protocol.CmdHold:
                case Protocol.CmdEmergencyStop:
                    break; // SafetyManager latches the freeze

                case Protocol.CmdPause:
                    _paused = true;
                    break;

                case Protocol.CmdResume:
                    _paused = false; // SafetyManager clears its local latches on the same message
                    break;

                case Protocol.CmdSetSpeedLimit:
                    _commandSpeedFactor = Mathf.Clamp01(m.F("factor", 1f));
                    break;

                case Protocol.CmdMovePath:
                    _path.Clear();
                    _path.AddRange(m.Path("path"));
                    _pathIndex = 0;
                    _purpose = m.Str("purpose").ToUpperInvariant();
                    _paused = false;
                    if (_path.Count == 0) Debug.LogWarning("[MediGuard] MOVE_PATH without waypoints ignored.");
                    if (Locked) Debug.Log("[MediGuard] MOVE_PATH stored; the robot stays frozen until RESUME.");
                    break;

                case Protocol.CmdLoad:
                    StartAction(Protocol.ActionLoad, loadSeconds);
                    break;

                case Protocol.CmdRelease:
                    StartAction(Protocol.ActionRelease, releaseSeconds);
                    break;

                case Protocol.CmdRegrip:
                    // Staff put the package back in the gripper: immediate, slip reset to 0.
                    if (medicalBox == null || !medicalBox.Regrip())
                        Debug.LogWarning("[MediGuard] REGRIP: no package in custody to put back.");
                    break;

                case Protocol.CmdClearPayload:
                    // Staff removed the package: the robot is empty.
                    if (medicalBox != null) medicalBox.RemoveByStaff();
                    break;

                default:
                    Debug.LogWarning("[MediGuard] Unknown robot_command: " + cmd);
                    return;
            }

            if (dispatcher != null && id >= 0)
                dispatcher.Send(QnxMessage.Create(Protocol.Ack).With("id", id).With("command", cmd));
        }

        private void StartAction(string action, float seconds)
        {
            StopAllCoroutines();
            StartCoroutine(TimedAction(action, seconds));
        }

        /// <summary>LOAD / RELEASE: ~2 s of arm motion; the clock only runs while the robot is not blocked.</summary>
        private IEnumerator TimedAction(string action, float seconds)
        {
            _pendingAction = action;
            if (arm != null && !Locked) arm.SetRemoteTarget(actionArmAngle);

            float elapsed = 0f;
            while (elapsed < seconds)
            {
                if (!Blocked) elapsed += Time.deltaTime;
                yield return null;
            }

            if (action == Protocol.ActionLoad)
            {
                // The pharmacy puts the box in the gripper (no need to be pixel-perfect next to it).
                if (medicalBox != null && medicalBox.Hidden && !medicalBox.InCustody)
                    medicalBox.Restore(gripper != null ? gripper.HoldPoint.position : transform.position);
                bool ok = gripper != null && medicalBox != null && gripper.ForceGrab(medicalBox.gameObject);
                if (!ok) Debug.LogWarning("[MediGuard] LOAD: no MedicalBox to load.");
            }
            else if (gripper != null)
            {
                gripper.Open(); // intentional hand-over: the robot is empty again
            }

            if (arm != null && !Locked) arm.SetRemoteTarget(0f);
            _pendingAction = null;
            _actionDoneOnce = action;
        }

        // ------------------------------------------------------------ motion
        private void FollowPath(float factor, float dt)
        {
            Vector2 pos = transform.position;
            Vector2 target = _path[_pathIndex];
            Vector2 to = target - pos;

            if (to.magnitude <= waypointTolerance)
            {
                _pathIndex++;
                if (!HasPath)
                {
                    _actionDoneOnce = _purpose == "RETURN" ? Protocol.ActionArrivedHome : Protocol.ActionArrived;
                    _path.Clear();
                    _pathIndex = 0;
                }
                return;
            }

            float rotSpeed = movement != null ? movement.rotationSpeed : 180f;

            // Top-down: the robot's forward is its local +Y (same convention as RobotMovement).
            float desired = Mathf.Atan2(to.y, to.x) * Mathf.Rad2Deg - 90f;
            float next = Mathf.MoveTowardsAngle(transform.eulerAngles.z, desired, rotSpeed * Mathf.Max(factor, 0.3f) * dt);
            transform.rotation = Quaternion.Euler(0f, 0f, next);

            if (Mathf.Abs(Mathf.DeltaAngle(next, desired)) > maxHeadingErrorToDrive) return;
            if (ObstacleDistance < obstacleStopDistance) return; // local hard stop

            float step = Mathf.Min(pathSpeed * factor * dt, to.magnitude);
            transform.position += transform.up * step;
        }

        private float PathRemainingMetres()
        {
            if (!HasPath) return 0f;
            float d = Vector2.Distance(transform.position, _path[_pathIndex]);
            for (int i = _pathIndex + 1; i < _path.Count; i++) d += Vector2.Distance(_path[i - 1], _path[i]);
            return d;
        }

        private void UpdateObstacle()
        {
            float best = SimulatedObstacleDistance;
            var hits = Physics2D.RaycastAll(transform.position, transform.up, obstacleRange, obstacleMask);
            foreach (var h in hits)
            {
                if (h.collider == null || h.collider.isTrigger) continue;
                if (h.transform.IsChildOf(transform)) continue; // the robot itself
                if (medicalBox != null && h.transform.IsChildOf(medicalBox.transform)) continue;
                best = Mathf.Min(best, h.distance);
            }
            ObstacleDistance = best;
        }

        private void UpdateModeAndActivity()
        {
            bool holding = gripper != null && gripper.IsHolding;
            bool moving = SpeedMps > 0.02f;
            bool armMoving = arm != null && arm.enabled && (arm.IsManualInput || arm.HasRemoteTarget);

            if (Locked) Mode = "HOLD";
            else if (_paused) Mode = "PAUSED";
            else if (_pendingAction == Protocol.ActionLoad) Mode = "LOADING";
            else if (_pendingAction == Protocol.ActionRelease) Mode = "DELIVERING";
            else if (HasPath) Mode = _purpose == "RETURN" ? "RETURNING" : "MOVING";
            else if (moving) Mode = "MOVING";
            else Mode = "IDLE";

            if (safety == null) return;
            if (_pendingAction == Protocol.ActionRelease || (moving && holding)) safety.ReportActivity(RobotState.DELIVERING);
            else if (moving) safety.ReportActivity(RobotState.MOVING);
            else if (armMoving) safety.ReportActivity(RobotState.ARM_ACTIVE);
            else if (holding || _pendingAction == Protocol.ActionLoad) safety.ReportActivity(RobotState.GRIPPING);
            else safety.ReportActivity(RobotState.IDLE);
        }

        // ------------------------------------------------------------ telemetry (PROTOCOL.md §7)
        private void SendTelemetry(float factor)
        {
            if (dispatcher == null) return;
            Vector3 up = transform.up;
            float heading = Mathf.Atan2(up.y, up.x) * Mathf.Rad2Deg; // degrees from +X, counter-clockwise
            bool armActive = _pendingAction != null || (arm != null && arm.enabled && (arm.IsManualInput || arm.HasRemoteTarget));

            dispatcher.Send(QnxMessage.Create(Protocol.RobotTelemetry)
                .With("mode", Mode)
                .With("x", transform.position.x)
                .With("y", transform.position.y)
                .With("heading_deg", heading)
                .With("speed_mps", SpeedMps)
                .With("speed_limit", factor)
                .With("path_remaining", WaypointsRemaining)
                .With("battery_pct", batteryPercent)
                .With("gripper", gripper != null && gripper.IsHolding ? "CLOSED" : "OPEN")
                .With("arm", armActive ? Protocol.ArmActive : Protocol.ArmStowed)
                .With("local_watchdog", watchdog != null && watchdog.Tripped)
                .With("last_action_done", _actionDoneOnce)          // null except once per action
                // optional extras (ignored by QNX for decisions)
                .With("arm_angle", arm != null ? arm.CurrentAngle : 0f)
                .With("path_remaining_m", PathRemainingMetres())
                .With("display_state", safety != null ? safety.State.ToString() : "SAFE_HOLD"));
            _actionDoneOnce = null;

            dispatcher.Send(QnxMessage.Create(Protocol.Obstacle)
                .With("present", ObstaclePresent)
                .With("distance_m", ObstaclePresent ? (object)ObstacleDistance : null));
        }
    }
}
