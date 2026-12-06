using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MediGuard.Core;
using MediGuard.Room;
using UnityEngine;
using UnityEngine.AI;

namespace MediGuard.Robot
{
    /// <summary>
    /// Main MediGuard robot controller: state machine of the delivery mission.
    ///
    ///   IDLE -> GO_TO_CABINET -> PICK -> VERIFY -> DELIVER -> HANDOVER -> RETURN -> IDLE
    ///                    (any state) -> SAFE_STOP -> (resume) -> previous state
    ///
    /// "QNX decides, Unity executes": the robot runs the steps and reports anomalies through
    /// <see cref="OnSafetyEvent"/>. As long as no external authority (QNX, phase 4) is connected,
    /// <see cref="localSafetyFallback"/> makes the robot enter SAFE_STOP by itself.
    /// </summary>
    [RequireComponent(typeof(NavMeshAgent))]
    public class MediGuardRobot : MonoBehaviour
    {
        public static MediGuardRobot Instance { get; private set; }

        [Header("Components")]
        public RobotArm arm;
        public BeaconLight beacon;

        [Header("Waypoints")]
        public Transform wpDock;
        public Transform wpCabinet;

        [Header("Settings")]
        [Tooltip("Allowed difference between the expected weight and the one measured by the gripper (g).")]
        public float weightTolerance = 3f;
        [Tooltip("If no external authority handles anomalies, the robot enters SAFE_STOP by itself.")]
        public bool localSafetyFallback = true;
        [Tooltip("Global animation speed factor (demo).")]
        public float animSpeed = 1f;
        [Tooltip("Nominal driving speed (m/s); QNX may impose a fraction of it (SET_SPEED_LIMIT).")]
        public float nominalSpeed = 0.7f;

        [Header("Battery")]
        [Range(0, 100)] public float battery = 87f;
        public float drainIdle = 0.01f, drainMoving = 0.12f, chargeRate = 0.8f;

        // ------------------------------------------------------------------ Public state (telemetry)

        public RobotState State { get; private set; } = RobotState.IDLE;
        public RobotState StateBeforeSafeStop { get; private set; } = RobotState.IDLE;
        public MissionRequest CurrentMission { get; private set; }
        public MissionRecord CurrentRecord { get; private set; }
        /// <summary>Room of the patient served by the current mission (null when idle).</summary>
        public RoomInfo CurrentRoom { get; private set; }
        public string SafeStopReason { get; private set; } = "";
        public string SafeStopSource { get; private set; } = "";
        public float StateEnterTime { get; private set; }
        public float Speed => _agent ? _agent.velocity.magnitude : 0f;
        public Vector3 Position => transform.position;
        public float HeadingDeg => transform.eulerAngles.y;
        public float LoadGrams => arm ? arm.LoadGrams : 0f;
        /// <summary>Distance (m) to the nearest dynamic obstacle in front of the robot (lidar); 99 = none.</summary>
        public float NearestObstacleM { get; set; } = 99f;
        public bool IsHalted => State == RobotState.SAFE_STOP;
        public bool IsBusy => State != RobotState.IDLE;
        public NavMeshAgent Agent => _agent;
        public readonly List<MissionRecord> History = new();

        /// <summary>
        /// Double verification of the current mission, displayed by the HUD:
        /// right medication, right dose, right patient on the label, plausible weight, right wristband.
        /// </summary>
        public readonly SafetyCheck[] Checks =
        {
            new("Right medication (box label)"),
            new("Right dose"),
            new("Right patient (box label)"),
            new("Weight (load cell)"),
            new("Right patient (wristband scan)"),
        };
        private const int CheckMed = 0, CheckDose = 1, CheckLabelPatient = 2, CheckWeight = 3, CheckWristband = 4;

        /// <summary>(old state, new state)</summary>
        public event Action<RobotState, RobotState> OnStateChanged;
        /// <summary>(code, detail) — anomaly detected by the robot, to be arbitrated by QNX.</summary>
        public event Action<string, string> OnSafetyEvent;
        public event Action<MissionRecord> OnMissionFinished;

        // ------------------------------------------------------------------ Fault injection (phase 5)

        /// <summary>If set, the robot grabs this box instead of the right one ("wrong box" fault).</summary>
        [NonSerialized] public MedicineBox faultWrongBox;

        // ------------------------------------------------------------------ Internals

        private NavMeshAgent _agent;
        private Coroutine _mission;
        private int _missionCounter;
        private static readonly Color ScanRed = new(1f, 0.1f, 0.1f);
        private const float GraspOffset = 0.03f;

        // Arm poses in the robot frame (forward = +Z)
        private static readonly Vector3 PoseRest = new(0f, 1.18f, 0.24f);
        private static readonly Vector3 PoseCarry = new(0f, 1.02f, 0.40f);

        private void Awake()
        {
            Instance = this;
            // The digital twin must keep running (and keep sending its heartbeat to QNX)
            // even when the Unity window does not have focus.
            Application.runInBackground = true;
            _agent = GetComponent<NavMeshAgent>();
            nominalSpeed = _agent.speed;
        }

        private void Start()
        {
            StateEnterTime = Time.time;
            ApplyBeacon();
            StartCoroutine(arm.MoveGripToLocal(PoseRest, 0.01f, -20f));
            EventLog.Log("ROBOT", "MediGuard ready at the charging dock.", LogLevel.Success);
        }

        private void Update()
        {
            UpdateBattery();
        }

        // ================================================================== Public API (UI / QNX)

        /// <summary>Starts a delivery mission. Rejected if the robot is already busy.</summary>
        public bool StartMission(MissionRequest req)
        {
            if (State != RobotState.IDLE)
            {
                EventLog.Log("ROBOT", $"Mission rejected: robot busy ({State}).", LogLevel.Warning);
                return false;
            }
            if (battery < 10f)
            {
                EventLog.Log("ROBOT", "Mission rejected: battery too low.", LogLevel.Warning);
                return false;
            }
            var room = RoomInfo.ForPatient(req.patientId);
            if (!room)
            {
                EventLog.Log("ROBOT", $"Mission rejected: no bed assigned to patient {req.patientId}.", LogLevel.Warning);
                return false;
            }
            CurrentRoom = room;
            foreach (var c in Checks) { c.status = CheckStatus.Pending; c.detail = ""; }
            RestockCabinet();
            req.missionId = string.IsNullOrEmpty(req.missionId) ? $"M-{++_missionCounter:000}" : req.missionId;
            CurrentMission = req;
            CurrentRecord = new MissionRecord { request = req, startTime = DateTime.Now };
            History.Insert(0, CurrentRecord);
            EventLog.Log(req.requestedBy, $"Mission {req.missionId}: {req.medication} ({req.boxId}) for {req.patientId} - {room.Label}.");
            _mission = StartCoroutine(RunMission(req));
            return true;
        }

        /// <summary>Safety stop: the robot freezes immediately (navigation + arm).</summary>
        public void SafeStop(string reason, string source = "ROBOT")
        {
            if (State == RobotState.SAFE_STOP) return;
            StateBeforeSafeStop = State;
            SafeStopReason = reason;
            SafeStopSource = source;
            if (_agent.isOnNavMesh) { _agent.isStopped = true; _agent.velocity = Vector3.zero; }
            arm.Halted = true;
            SetState(RobotState.SAFE_STOP);
            EventLog.Log(source, $"SAFE_STOP: {reason}", LogLevel.Error);
        }

        /// <summary>Resume after a SAFE_STOP: the robot continues in the state it was in.</summary>
        public void Resume(string source = "NURSE")
        {
            if (State != RobotState.SAFE_STOP) return;
            arm.Halted = false;
            if (_agent.isOnNavMesh) _agent.isStopped = false;
            SetState(StateBeforeSafeStop, true);
            EventLog.Log(source, $"Mission resumed ({State}).", LogLevel.Success);
        }

        /// <summary>
        /// Mission abort ("stop"): the mission is cancelled, any box being held is brought back
        /// to the cabinet, then the robot returns to the dock.
        /// </summary>
        public void AbortMission(string source = "NURSE")
        {
            if (State == RobotState.IDLE && _mission == null) return;
            if (_mission != null) StopCoroutine(_mission);
            arm.Halted = false;
            if (_agent.isOnNavMesh) _agent.isStopped = false;
            if (arm.scanBeam) arm.scanBeam.enabled = false;
            if (State == RobotState.SAFE_STOP) SetState(RobotState.RETURN, true);
            FinishRecord(MissionResult.Aborted, $"Aborted by {source}");
            EventLog.Log(source, "Mission aborted, returning to the dock.", LogLevel.Warning);
            _mission = StartCoroutine(AbortRoutine());
        }

        /// <summary>
        /// Demo helper: puts back in the cabinet the boxes already handed to the patient during a
        /// previous mission, so demos can be chained.
        /// </summary>
        public void RestockCabinet()
        {
            foreach (var b in FindObjectsByType<MedicineBox>())
            {
                if (b.transform.parent == b.homeParent || b == arm.HeldBox) continue;
                b.ResetToShelf();
                EventLog.Log("UNITY", $"Cabinet restocked: {b.boxId}.");
            }
        }

        // ================================================================== Mission

        /// <summary>Autonomous mission (no QNX supervision): the four phases chained locally.</summary>
        private IEnumerator RunMission(MissionRequest req)
        {
            yield return LoadPhase(req);
            if (!_phaseOk)
            {
                yield return ReturnPhase();
                yield break;
            }
            yield return DeliverPhase();
            yield return HandoverPhase(req);
            yield return ReturnPhase();
        }

        // ------------------------------------------------------------------ Phases
        // Each phase is also executed alone when QNX drives the robot step by step
        // (robot_command LOAD / MOVE_PATH DELIVERY / RELEASE / MOVE_PATH RETURN).

        private bool _phaseOk;

        /// <summary>GO_TO_CABINET -> PICK -> VERIFY. Ends holding the verified box (_phaseOk) or empty-handed.</summary>
        private IEnumerator LoadPhase(MissionRequest req)
        {
            _phaseOk = false;
            // --------------------------------------------------- GO_TO_CABINET
            SetState(RobotState.GO_TO_CABINET);
            yield return arm.MoveGripToLocal(PoseRest, 0.6f / animSpeed, -20f);
            yield return NavigateTo(wpCabinet.position, wpCabinet.rotation);

            // --------------------------------------------------- PICK
            SetState(RobotState.PICK);
            var boxes = FindObjectsByType<MedicineBox>()
                        .Where(b => b.transform.parent == b.homeParent)
                        .OrderBy(b => Mathf.Round(b.transform.position.y * 10f))      // bottom shelf first
                        .ThenBy(b => b.homeParent.InverseTransformPoint(b.transform.position).z)
                        .ToList();

            // Quick read of the visible labels (barcodes) to locate the right box
            MedicineBox target = null;
            yield return arm.MoveGripToLocal(new Vector3(0f, 1.15f, 0.32f), 0.5f / animSpeed);
            foreach (var b in boxes)
            {
                yield return arm.Scan(LabelOf(b), 0.35f / animSpeed, ScanRed);
                bool match = b.boxId == req.boxId;
                EventLog.Log("ROBOT", $"Scan {b.boxId} - {b.medicationName}{(match ? "  <- target" : "")}");
                if (match) target = b;
            }
            if (!target)
            {
                RaiseSafety("BOX_NOT_FOUND", $"Box {req.boxId} not found in the cabinet.");
                FinishRecord(MissionResult.Failed, "Box not found");
                yield break;
            }

            // Injected fault: the robot grabs the neighbouring box
            var grabbed = faultWrongBox ? faultWrongBox : target;
            faultWrongBox = null;
            yield return PickBox(grabbed);

            // --------------------------------------------------- VERIFY
            SetState(RobotState.VERIFY);
            yield return arm.Scan(LabelOf(grabbed), 0.6f / animSpeed, ScanRed);
            yield return WaitUnhalted(0.3f);

            string verifyError = VerifyHeldBox(req, target);
            if (verifyError != null)
            {
                RaiseSafety("VERIFY_FAILED", verifyError);
                yield return AwaitSafetyDecision();
                // After resume: put the box back and pick the right one again (wrong box grabbed,
                // or load cell repaired), then verify again from scratch.
                yield return PutBackHeldBox();
                EventLog.Log("ROBOT", grabbed != target ? "Correction: grabbing the right box." : "Retry: picking the box again.",
                             LogLevel.Warning);
                SetState(RobotState.PICK);
                yield return PickBox(target);
                SetState(RobotState.VERIFY);
                yield return arm.Scan(LabelOf(target), 0.6f / animSpeed, ScanRed);
                yield return WaitUnhalted(0.3f);
                verifyError = VerifyHeldBox(req, target);
                if (verifyError != null)
                {
                    FinishRecord(MissionResult.Failed, verifyError);
                    if (arm.HeldBox) yield return PutBackHeldBox();
                    yield break;
                }
            }
            EventLog.Log("ROBOT", $"Verification OK: {target.boxId} / {target.patientId} / {target.dose} / {LoadGrams:0.0} g", LogLevel.Success);
            yield return arm.MoveGripToLocal(PoseCarry, 0.8f / animSpeed);
            _phaseOk = true;
        }

        /// <summary>DELIVER: drive to the bedside of the mission room.</summary>
        private IEnumerator DeliverPhase()
        {
            SetState(RobotState.DELIVER);
            var room = CurrentRoom;
            EventLog.Log("ROBOT", $"Heading to {room.Label} ({room.patient.fullName}).");
            yield return arm.MoveGripToLocal(PoseCarry, 0.6f / animSpeed);
            yield return NavigateTo(room.bedside.position, room.bedside.rotation);
        }

        /// <summary>HANDOVER: wristband scan (right patient?) then hand the box over. Sets _phaseOk.</summary>
        private IEnumerator HandoverPhase(MissionRequest req)
        {
            _phaseOk = false;
            SetState(RobotState.HANDOVER);
            var patient = CurrentRoom.patient;
            while (true)
            {
                // Wristband scan: right patient?
                yield return arm.MoveGripTo(patient.bracelet.position + Vector3.up * 0.22f + transform.forward * -0.12f, 0.9f / animSpeed, -35f);
                yield return arm.Scan(patient.bracelet, 0.9f / animSpeed, ScanRed);
                bool ok = patient.braceletId == req.patientId;
                SetCheck(CheckWristband, ok, $"wristband {patient.braceletId} / prescription {req.patientId}");
                if (ok) break;
                RaiseSafety("WRONG_PATIENT", $"Wristband {patient.braceletId} != prescribed patient {req.patientId}.");
                yield return AwaitSafetyDecision();
                if (!QnxDriven)
                {
                    // Autonomous mode: never hand over to the wrong person, bring the box back
                    FinishRecord(MissionResult.Failed, "Wrong patient");
                    yield return arm.MoveGripToLocal(PoseCarry, 0.8f / animSpeed);
                    yield break;
                }
                // QNX mode: scan again after the resume (staff fixed the mix-up) - or QNX orders
                // the return (ABORT_RETURN), which cancels this phase.
            }
            EventLog.Log("ROBOT", $"Wristband {patient.braceletId} confirmed: {patient.fullName}.", LogLevel.Success);

            // Hold the box out over the patient's hand
            Vector3 give = patient.handTarget.position;
            yield return arm.MoveGripTo(give + Vector3.up * 0.08f, 1.0f / animSpeed);
            yield return arm.MoveGripTo(give, 0.7f / animSpeed);
            EventLog.Log("ROBOT", "Box presented to the patient.");
            yield return WaitUnhalted(1.0f);
            yield return arm.OpenGripper(0.5f / animSpeed);
            var given = arm.Release(patient.handTarget);
            if (given) EventLog.Log("PATIENT", $"{patient.fullName} received {given.medicationName}.", LogLevel.Success);
            yield return arm.MoveGripTo(give + Vector3.up * 0.15f + transform.forward * -0.15f, 0.7f / animSpeed);
            FinishRecord(MissionResult.Success, "Handed to the patient");
            _phaseOk = true;
        }

        /// <summary>RETURN: bring back an undelivered box to the cabinet if needed, then go to the dock.</summary>
        private IEnumerator ReturnPhase()
        {
            if (arm.HeldBox)
            {
                SetState(RobotState.RETURN);
                yield return arm.MoveGripToLocal(PoseCarry, 0.6f / animSpeed);
                yield return PutBackHeldBox();
            }
            FinishRecord(MissionResult.Aborted, "Returned without delivery");
            yield return ReturnToDock();
        }

        // ================================================================== QNX step-by-step control

        /// <summary>True while the QNX supervisor drives the robot step by step (protocol v1).</summary>
        public bool QnxDriven { get; set; }

        /// <summary>Last physical action completed, reported once to QNX (LOAD, ARRIVED, RELEASE, ARRIVED_HOME).</summary>
        public string PendingActionDone { get; set; }

        /// <summary>
        /// Registers a mission validated by QNX without starting it: QNX then sends the steps.
        /// </summary>
        public bool PrepareMission(MissionRequest req)
        {
            var room = RoomInfo.ForPatient(req.patientId);
            if (!room)
            {
                EventLog.Log("ROBOT", $"Mission ignored: no bed assigned to patient {req.patientId}.", LogLevel.Warning);
                return false;
            }
            if (CurrentMission != null && CurrentMission.missionId == req.missionId) return true;
            CurrentRoom = room;
            foreach (var c in Checks) { c.status = CheckStatus.Pending; c.detail = ""; }
            RestockCabinet();
            CurrentMission = req;
            CurrentRecord = new MissionRecord { request = req, startTime = DateTime.Now };
            History.Insert(0, CurrentRecord);
            EventLog.Log(req.requestedBy, $"Mission {req.missionId}: {req.medication} ({req.boxId}) for {req.patientId} - {room.Label}.");
            return true;
        }

        public enum Step { Load, Deliver, Release, Return }

        /// <summary>Runs one QNX-commanded step; <see cref="PendingActionDone"/> is set when it completes.</summary>
        public void RunStep(Step step)
        {
            if (step != Step.Return && CurrentMission == null)
            {
                EventLog.Log("ROBOT", $"{step} ignored: no mission known.", LogLevel.Warning);
                return;
            }
            if (_mission != null) StopCoroutine(_mission);
            if (arm.scanBeam) arm.scanBeam.enabled = false;
            // a new order never lifts a HOLD: the step starts but stays frozen until RESUME
            _mission = StartCoroutine(StepRoutine(step));
        }

        private IEnumerator StepRoutine(Step step)
        {
            var req = CurrentMission;
            switch (step)
            {
                case Step.Load:
                    yield return LoadPhase(req);
                    if (_phaseOk) PendingActionDone = "LOAD";
                    else SafeStop("Load failed: the right box could not be verified - staff decision needed", "ROBOT");
                    break;
                case Step.Deliver:
                    yield return DeliverPhase();
                    PendingActionDone = "ARRIVED";
                    break;
                case Step.Release:
                    yield return HandoverPhase(req);
                    if (_phaseOk) PendingActionDone = "RELEASE";
                    break;
                case Step.Return:
                    yield return ReturnPhase();
                    PendingActionDone = "ARRIVED_HOME";
                    break;
            }
            _mission = null;
        }

        /// <summary>Speed limit imposed by QNX (factor 0..1 of the nominal speed).</summary>
        public void SetSpeedFactor(float factor)
        {
            SpeedFactor = Mathf.Clamp01(factor);
            if (_agent) _agent.speed = nominalSpeed * Mathf.Max(0.05f, SpeedFactor);
        }

        public float SpeedFactor { get; private set; } = 1f;

        /// <summary>
        /// Label + weight cross-check (fills <see cref="Checks"/>). Returns null if everything
        /// matches, otherwise the first error.
        /// </summary>
        private string VerifyHeldBox(MissionRequest req, MedicineBox expected)
        {
            var held = arm.HeldBox;
            if (!held) return "Gripper empty";
            float load = LoadGrams;
            bool med = held.boxId == req.boxId;
            bool dose = string.IsNullOrEmpty(req.dose) || held.dose == req.dose;
            bool pat = held.patientId == req.patientId;
            bool weight = Mathf.Abs(load - expected.weightGrams) <= weightTolerance;
            SetCheck(CheckMed, med, $"{held.boxId} {held.medicationName}");
            SetCheck(CheckDose, dose, held.dose);
            SetCheck(CheckLabelPatient, pat, $"{held.patientId} {held.patientName}");
            SetCheck(CheckWeight, weight, $"{load:0.0} g / expected {expected.weightGrams:0.0} +/- {weightTolerance:0} g");

            if (!med) return $"Wrong box: {held.boxId} ({held.medicationName}) instead of {req.boxId}.";
            if (!pat) return $"Label patient {held.patientId} != {req.patientId}.";
            if (!dose) return $"Dose {held.dose} != prescribed {req.dose}.";
            if (!weight) return $"Inconsistent weight: {load:0.0} g measured, {expected.weightGrams:0.0} g expected (load cell).";
            return null;
        }

        private void SetCheck(int index, bool ok, string detail)
        {
            Checks[index].status = ok ? CheckStatus.Ok : CheckStatus.Failed;
            Checks[index].detail = detail;
        }

        // ================================================================== Motion building blocks

        /// <summary>Moves in front of the box, approaches it, grasps it and pulls it off the shelf.</summary>
        private IEnumerator PickBox(MedicineBox box)
        {
            Vector3 boxPos = box.transform.position;
            // Lateral offset in front of the box (along the cabinet)
            Vector3 front = wpCabinet.position + Vector3.Project(boxPos - wpCabinet.position, wpCabinet.right);
            front.y = wpCabinet.position.y;
            yield return NavigateTo(front, wpCabinet.rotation);

            Vector3 dir = wpCabinet.forward;
            // Grip point 3 cm in front of the box centre: the fingers cover the front 2/3 of the box
            // and the palm stays 5 mm in front of the box face.
            Vector3 grasp = boxPos - dir * GraspOffset;
            Vector3 pre = grasp - dir * 0.16f;
            yield return arm.OpenGripper(0.4f / animSpeed);
            yield return arm.MoveGripTo(pre, 0.9f / animSpeed);
            yield return arm.MoveGripTo(grasp, 0.6f / animSpeed);
            yield return arm.CloseOnBox(box, 0.5f / animSpeed);
            arm.Attach(box);
            EventLog.Log("ROBOT", $"Grabbed {box.boxId} - load cell: {box.weightGrams:0} g");
            yield return arm.MoveGripTo(grasp + Vector3.up * 0.03f, 0.3f / animSpeed);
            yield return arm.MoveGripTo(pre + Vector3.up * 0.03f, 0.7f / animSpeed);
        }

        /// <summary>Puts the held box back at its original place in the cabinet.</summary>
        private IEnumerator PutBackHeldBox()
        {
            var box = arm.HeldBox;
            if (!box) yield break;
            Vector3 home = box.homeParent.TransformPoint(box.homePosition);
            Vector3 front = wpCabinet.position + Vector3.Project(home - wpCabinet.position, wpCabinet.right);
            front.y = wpCabinet.position.y;
            yield return NavigateTo(front, wpCabinet.rotation);

            Vector3 dir = wpCabinet.forward;
            Vector3 grasp = home - dir * GraspOffset;
            yield return arm.MoveGripTo(grasp - dir * 0.16f + Vector3.up * 0.03f, 0.9f / animSpeed);
            yield return arm.MoveGripTo(grasp + Vector3.up * 0.03f, 0.6f / animSpeed);
            yield return arm.MoveGripTo(grasp, 0.3f / animSpeed);
            yield return arm.OpenGripper(0.4f / animSpeed);
            arm.Release(box.homeParent);
            box.ResetToShelf();
            EventLog.Log("ROBOT", $"{box.boxId} put back in the cabinet.");
            yield return arm.MoveGripTo(grasp - dir * 0.18f, 0.6f / animSpeed);
        }

        private IEnumerator ReturnToDock()
        {
            SetState(RobotState.RETURN);
            yield return arm.SetGripper(arm.fingerClosed + 0.03f, 0.4f / animSpeed);
            yield return arm.MoveGripToLocal(PoseRest, 0.8f / animSpeed, -20f);
            yield return NavigateTo(wpDock.position, wpDock.rotation);
            CurrentMission = null;
            CurrentRoom = null;
            _mission = null;
            SetState(RobotState.IDLE);
            EventLog.Log("ROBOT", "Back at the charging dock.", LogLevel.Success);
        }

        private IEnumerator AbortRoutine()
        {
            SetState(RobotState.RETURN);
            if (arm.HeldBox)
            {
                yield return arm.MoveGripToLocal(PoseCarry, 0.6f / animSpeed);
                yield return PutBackHeldBox();
            }
            yield return ReturnToDock();
        }

        /// <summary>NavMesh navigation then alignment to the requested heading. Freezes in SAFE_STOP.</summary>
        private IEnumerator NavigateTo(Vector3 pos, Quaternion facing)
        {
            if (!_agent.isOnNavMesh) { EventLog.Log("ROBOT", "Not on the NavMesh!", LogLevel.Error); yield break; }
            _agent.updateRotation = true;
            _agent.SetDestination(pos);
            yield return null;
            while (_agent.pathPending || _agent.remainingDistance > _agent.stoppingDistance + 0.01f)
                yield return null;

            // Final in-place rotation (the NavMeshAgent does not handle the arrival heading)
            _agent.updateRotation = false;
            while (Quaternion.Angle(transform.rotation, facing) > 0.5f)
            {
                if (!IsHalted)
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, facing, 120f * animSpeed * Time.deltaTime);
                yield return null;
            }
            _agent.updateRotation = true;
        }

        private IEnumerator WaitUnhalted(float seconds)
        {
            float t = 0f;
            while (t < seconds) { if (!IsHalted) t += Time.deltaTime; yield return null; }
        }

        /// <summary>
        /// After an anomaly: holds the mission until the safety decision is applied (QNX safe_stop,
        /// Unity fail-safe timer, or the local fallback), then until the robot is resumed.
        /// </summary>
        private IEnumerator AwaitSafetyDecision()
        {
            float t = 0f;
            while (State != RobotState.SAFE_STOP && t < 2f) { t += Time.deltaTime; yield return null; }
            if (State != RobotState.SAFE_STOP) SafeStop("No safety decision received (local fail-safe)", "ROBOT");
            while (IsHalted) yield return null;
        }

        private static Transform LabelOf(MedicineBox b)
        {
            var l = b.transform.Find("Label");
            return l ? l : b.transform;
        }

        // ================================================================== Manual driving (nurse panel)

        /// <summary>
        /// Manual driving: forward speed (m/s) and turn rate (deg/s). Only allowed when IDLE or in
        /// SAFE_STOP to move the robot out of the way; the NavMeshAgent prevents driving through obstacles.
        /// </summary>
        public void ManualDrive(float forward, float turnDegPerSec)
        {
            if (State != RobotState.IDLE && State != RobotState.SAFE_STOP) return;
            if (!_agent.isOnNavMesh) return;
            transform.Rotate(0f, turnDegPerSec * Time.deltaTime, 0f);
            _agent.Move(transform.forward * forward * Time.deltaTime);
        }

        // ================================================================== Helpers

        private void RaiseSafety(string code, string detail)
        {
            EventLog.Log("ROBOT", $"Anomaly {code}: {detail}", LogLevel.Error);
            OnSafetyEvent?.Invoke(code, detail);
            if (localSafetyFallback && State != RobotState.SAFE_STOP)
                SafeStop(detail, "ROBOT");
        }

        /// <summary>
        /// Changes the state. While in SAFE_STOP a step that progresses only updates the state to
        /// resume to: only <see cref="Resume"/> / <see cref="AbortMission"/> (force) leave SAFE_STOP.
        /// </summary>
        private void SetState(RobotState s, bool force = false)
        {
            if (State == RobotState.SAFE_STOP && s != RobotState.SAFE_STOP && !force)
            {
                StateBeforeSafeStop = s;
                return;
            }
            if (s == State) return;
            var old = State;
            State = s;
            StateEnterTime = Time.time;
            ApplyBeacon();
            OnStateChanged?.Invoke(old, s);
            if (s != RobotState.SAFE_STOP) EventLog.Log("ROBOT", $"State: {old} -> {s}");
        }

        private void ApplyBeacon()
        {
            if (!beacon) return;
            beacon.SetMode(State switch
            {
                RobotState.IDLE => BeaconMode.Green,
                RobotState.SAFE_STOP => BeaconMode.Red,
                _ => BeaconMode.Orange
            });
        }

        private void FinishRecord(MissionResult result, string detail)
        {
            if (CurrentRecord == null || CurrentRecord.result != MissionResult.InProgress) return;
            CurrentRecord.result = result;
            CurrentRecord.detail = detail;
            CurrentRecord.endTime = DateTime.Now;
            OnMissionFinished?.Invoke(CurrentRecord);
        }

        private void UpdateBattery()
        {
            bool docked = State == RobotState.IDLE && wpDock &&
                          Vector3.Distance(transform.position, wpDock.position) < 0.15f;
            if (docked) battery = Mathf.Min(100f, battery + chargeRate * Time.deltaTime);
            else battery = Mathf.Max(0f, battery - (Speed > 0.05f ? drainMoving : drainIdle) * Time.deltaTime);
        }
    }
}
