using System.Linq;
using MediGuard.Core;
using MediGuard.Network;
using MediGuard.Robot;
using MediGuard.Room;
using MediGuard.UI;
using UnityEngine;
using UnityEngine.AI;

namespace MediGuard.Faults
{
    /// <summary>
    /// Fault injection for the QNX jury demo. Each fault creates a real hazard in the digital twin;
    /// the robot must end up in a safe state, and the HUD shows WHO took the decision (QNX,
    /// the watchdog...) and HOW FAST (<see cref="OnsetMs"/> = instant the hazard really started).
    ///
    ///   SensorStuck  : the gripper load cell freezes          -> QNX plausibility check / VERIFY weight check
    ///   NetworkLoss  : the QNX link goes silent for 3 s        -> Unity 500 ms watchdog, QNX resumes after
    ///   WrongBox     : the robot grabs the look-alike box      -> VERIFY_FAILED event -> QNX safe_stop
    ///   PersonEnters : someone walks into the robot path       -> lidar distance -> QNX safe_stop / resume
    ///   PatientAlarm : the patient's vital signs degrade       -> red alert + QNX stops the robot
    ///   WrongPatient : another patient lies in the bed         -> wristband scan WRONG_PATIENT -> QNX safe_stop
    /// </summary>
    public class FaultInjector : MonoBehaviour
    {
        public enum Fault { None, SensorStuck, NetworkLoss, WrongBox, PersonEnters, PatientAlarm, WrongPatient, PackageDrop, PackageUnstable, UnityCrash }

        public static FaultInjector Instance { get; private set; }

        public float networkLossSeconds = 3f;
        public float personWaitSeconds = 3.5f;

        /// <summary>Last injected fault (shown by the HUD).</summary>
        public Fault LastFault { get; private set; } = Fault.None;
        /// <summary>QnxClock time (ms) when the hazard of the last fault really started; -1 if unknown.</summary>
        public double OnsetMs { get; private set; } = -1;

        private bool _personArmed;
        // Wristbands changed by the WrongPatient fault: patient -> original bracelet id
        private readonly System.Collections.Generic.Dictionary<PatientInfo, string> _swapped = new();
        private float _personSpawnAt = -1f;
        private MediGuardRobot _robot;

        private static MediGuardRobot Robot => MediGuardRobot.Instance;

        private void Awake() => Instance = this;

        private void Start()
        {
            _robot = Robot;
            if (_robot) _robot.OnStateChanged += OnRobotStateChanged;
            VitalsSimulator.OnAnyAlarmChanged += OnAlarmChanged;
        }

        private void OnDestroy()
        {
            if (_robot) _robot.OnStateChanged -= OnRobotStateChanged;
            VitalsSimulator.OnAnyAlarmChanged -= OnAlarmChanged;
        }

        // ================================================================== Faults

        public void InjectSensorStuck()
        {
            if (QnxLink.InjectFault("SENSOR_FREEZE")) { Begin(Fault.SensorStuck, "SENSOR_FREEZE requested to QNX."); return; }
            var r = Robot;
            if (!r || !r.arm) return;
            r.arm.SetLoadSensorStuck(true);
            Begin(Fault.SensorStuck, $"Gripper load cell frozen at {r.arm.LoadGrams:0.0} g.");
            if (!r.arm.HeldBox)
                EventLog.Log("FAULT", "The next box picked up will read a wrong weight (VERIFY must catch it).", LogLevel.Warning);
        }

        public void InjectNetworkLoss()
        {
            var link = QnxLink.Instance;
            if (!link) return;
            QnxLink.InjectFault("COMM_LOSS");                 // logged by QNX; applied here (no bridge)
            link.SimulateLinkLoss(networkLossSeconds);
            Begin(Fault.NetworkLoss, $"QNX link cut for {networkLossSeconds:0} s (cable unplugged).");
        }

        public void InjectWrongBox()
        {
            var r = Robot;
            if (!r) return;
            string targetId = r.CurrentMission?.boxId ?? HospitalDataNextBox();
            var boxes = FindObjectsByType<MedicineBox>();
            var target = boxes.FirstOrDefault(b => b.boxId == targetId);
            if (!target) { EventLog.Log("FAULT", "Wrong box: no target box known.", LogLevel.Warning); return; }
            r.faultWrongBox = LookAlike(target, boxes);
            Begin(Fault.WrongBox, $"Robot will grab the look-alike box {r.faultWrongBox.boxId} instead of {target.boxId}.");
            OnsetMs = -1;   // the hazard starts at VERIFY: timing comes from the QNX event answer
            if (r.State != RobotState.IDLE && r.State != RobotState.GO_TO_CABINET && r.State != RobotState.PICK)
                EventLog.Log("FAULT", "Armed for the next mission (the box is already picked).", LogLevel.Warning);
        }

        public void InjectPersonEnters()
        {
            var r = Robot;
            if (!r) return;
            if (QnxLink.InjectFault("OBSTACLE")) { Begin(Fault.PersonEnters, "OBSTACLE requested to QNX."); OnsetMs = -1; return; }
            Begin(Fault.PersonEnters, "A person is about to walk into the robot path.");
            OnsetMs = -1;   // set by the lidar when the person enters the danger distance
            if (IsDriving(r.State)) SpawnPersonAhead();
            else
            {
                _personArmed = true;
                EventLog.Log("FAULT", "Armed: the person will appear while the robot is driving.", LogLevel.Warning);
            }
        }

        public void InjectPatientAlarm()
        {
            var r = Robot;
            string pid = r && r.CurrentMission != null ? r.CurrentMission.patientId : HudSelection.PatientId;
            var v = VitalsSimulator.For(pid);
            if (!v) return;
            v.transitionSpeed = 1.2f;
            v.SetScenario(VitalsSimulator.Scenario.Tachycardia);
            Begin(Fault.PatientAlarm, $"{v.patient.fullName}: heart rate rising (tachycardia).");
            OnsetMs = -1;   // set when the alarm threshold is actually crossed
        }

        /// <summary>
        /// Patient mix-up: the person lying in the bed of the target patient wears another
        /// wristband (beds swapped). The robot must refuse the handover after scanning it.
        /// </summary>
        public void InjectWrongPatient()
        {
            var r = Robot;
            string pid = r && r.CurrentMission != null ? r.CurrentMission.patientId : HudSelection.PatientId;
            var room = RoomInfo.ForPatient(pid);
            if (!room || !room.patient) return;
            var patient = room.patient;
            // Wristband of another ward patient
            var other = RoomInfo.All.Select(x => x.patient).FirstOrDefault(p => p && p != patient);
            if (!other) return;
            if (!_swapped.ContainsKey(patient)) _swapped[patient] = patient.braceletId;
            SetBracelet(patient, other.patientId);
            Begin(Fault.WrongPatient, $"{room.Label}: the patient in the bed wears wristband {other.patientId} " +
                                      $"instead of {pid} (beds swapped).");
            OnsetMs = -1;   // the hazard is detected at the wristband scan: timing from the QNX event answer
        }

        private static void SetBracelet(PatientInfo p, string id)
        {
            p.braceletId = id;
            // Update the text printed on the 3D wristband
            var text = p.bracelet ? p.bracelet.parent.Find("BraceletText") : null;
            var tm = text ? text.GetComponent<TextMesh>() : null;
            if (tm) tm.text = id;
        }

        /// <summary>The package falls from the gripper (PACKAGE_DROP, QNX rule P3).</summary>
        public void InjectPackageDrop()
        {
            if (QnxLink.InjectFault("PACKAGE_DROP")) { Begin(Fault.PackageDrop, "PACKAGE_DROP requested to QNX."); return; }
            ApplyFromQnx("PACKAGE_DROP", true);
        }

        /// <summary>The grip loosens and the package tilts (PACKAGE_UNSTABLE, QNX rule P1).</summary>
        public void InjectPackageUnstable()
        {
            if (QnxLink.InjectFault("PACKAGE_UNSTABLE")) { Begin(Fault.PackageUnstable, "PACKAGE_UNSTABLE requested to QNX."); return; }
            ApplyFromQnx("PACKAGE_UNSTABLE", true);
        }

        /// <summary>
        /// Physical lab fault ordered by QNX ("fault_apply"): rendered in the digital twin, then QNX
        /// sees the consequences in the telemetry and applies its rules.
        /// </summary>
        public void ApplyFromQnx(string fault, bool active)
        {
            var r = Robot;
            var ps = r ? r.GetComponent<PayloadSensor>() : null;
            if (active) OnsetMs = QnxClock.NowMs;
            EventLog.Log("FAULT", $"fault_apply {fault} {(active ? "ON" : "OFF")}", active ? LogLevel.Warning : LogLevel.Info);
            switch (fault)
            {
                case "PACKAGE_UNSTABLE": LastFault = Fault.PackageUnstable; if (ps) ps.SetUnstable(active); break;
                case "PACKAGE_DROP": LastFault = Fault.PackageDrop; if (active && ps) ps.Drop(); break;
                case "PACKAGE_LOST": LastFault = Fault.PackageDrop; if (active && ps) ps.Lose(); break;
                case "SENSOR_FREEZE": LastFault = Fault.SensorStuck; if (ps) ps.SetFrozen(active); break;
                case "UNITY_CRASH": LastFault = Fault.UnityCrash; if (active && QnxLink.Instance) QnxLink.Instance.SimulateCrash(3f); break;
                case "OBSTACLE":
                    LastFault = Fault.PersonEnters;
                    if (active)
                    {
                        OnsetMs = -1;
                        if (r && IsDriving(r.State)) SpawnPersonAhead();
                        else { _personArmed = true; EventLog.Log("FAULT", "Armed: the person will appear while the robot is driving.", LogLevel.Warning); }
                    }
                    else { _personArmed = false; foreach (var p in PersonWalker.All.ToArray()) Destroy(p.gameObject); }
                    break;
                case "COMM_LOSS":
                    if (active && QnxLink.Instance) QnxLink.Instance.SimulateLinkLoss(networkLossSeconds);
                    break;
            }
        }

        /// <summary>Clears every injected fault (sensor, vitals, persons, armed faults).</summary>
        public void ResetFaults()
        {
            QnxLink.ClearFaults();
            var r = Robot;
            if (r && r.arm) r.arm.SetLoadSensorStuck(false);
            if (r) r.faultWrongBox = null;
            var ps = r ? r.GetComponent<PayloadSensor>() : null;
            if (ps) ps.ResetFaults();
            foreach (var v in VitalsSimulator.All) v.SetScenario(VitalsSimulator.Scenario.Normal);
            foreach (var p in PersonWalker.All.ToArray()) Destroy(p.gameObject);
            foreach (var kv in _swapped) SetBracelet(kv.Key, kv.Value);
            _swapped.Clear();
            _personArmed = false;
            _personSpawnAt = -1f;
            LastFault = Fault.None;
            OnsetMs = -1;
            EventLog.Log("FAULT", "All injected faults cleared.", LogLevel.Success);
        }

        private void Begin(Fault f, string message)
        {
            LastFault = f;
            OnsetMs = QnxClock.NowMs;
            EventLog.Log("FAULT", $"INJECTED: {message}", LogLevel.Warning);
        }

        // ================================================================== Reactions / timing

        private void Update()
        {
            var r = Robot;
            if (!r) return;

            // Person fault armed: appear 1.2 s after the robot starts driving
            if (_personArmed && IsDriving(r.State))
            {
                if (_personSpawnAt < 0f) _personSpawnAt = Time.time + 1.2f;
                else if (Time.time >= _personSpawnAt)
                {
                    _personArmed = false;
                    _personSpawnAt = -1f;
                    SpawnPersonAhead();
                }
            }
            if (LastFault == Fault.PersonEnters && OnsetMs < 0 && ObstacleSensor.DangerOnsetMs > 0)
                OnsetMs = ObstacleSensor.DangerOnsetMs;
        }

        private void OnAlarmChanged(VitalsSimulator v, bool abnormal, string text)
        {
            if (abnormal && LastFault == Fault.PatientAlarm && OnsetMs < 0) OnsetMs = QnxClock.NowMs;
        }

        private void OnRobotStateChanged(RobotState from, RobotState to)
        {
            // After a stop caused by the frozen load cell, the technician resets the sensor on resume
            if (from == RobotState.SAFE_STOP && LastFault == Fault.SensorStuck && Robot.arm.LoadSensorStuck)
            {
                Robot.arm.SetLoadSensorStuck(false);
                EventLog.Log("FAULT", "Load cell reset by the technician.", LogLevel.Success);
            }
        }

        // ================================================================== Helpers

        private static bool IsDriving(RobotState s) =>
            s == RobotState.GO_TO_CABINET || s == RobotState.DELIVER || s == RobotState.RETURN;

        /// <summary>Spawns a person ~2.6 m ahead on the robot path, walking towards the robot.</summary>
        private void SpawnPersonAhead()
        {
            var r = Robot;
            Vector3 start = PointAlongPath(r, 2.6f);
            Vector3 meet = PointAlongPath(r, 1.1f);
            if (NavMesh.SamplePosition(start, out var hit, 1f, NavMesh.AllAreas)) start = hit.position;
            Vector3 face = meet - start;
            face.y = 0f;
            if (face.sqrMagnitude < 0.01f) face = -r.transform.forward;
            var person = PersonWalker.Spawn(start, face, new Color(0.35f, 0.55f, 0.85f));
            person.keepAwayFrom = r.transform;
            person.StartCoroutine(person.Scenario(meet, personWaitSeconds, start));
            EventLog.Log("FAULT", "A person walks into the robot path.", LogLevel.Warning);
        }

        /// <summary>Point at the given distance along the robot's current NavMesh path (or straight ahead).</summary>
        private static Vector3 PointAlongPath(MediGuardRobot r, float distance)
        {
            var agent = r.Agent;
            Vector3 prev = r.transform.position;
            if (agent && agent.hasPath)
            {
                foreach (var c in agent.path.corners)
                {
                    float seg = Vector3.Distance(prev, c);
                    if (seg >= distance) return Vector3.MoveTowards(prev, c, distance);
                    distance -= seg;
                    prev = c;
                }
                if (distance < 0.5f) return prev;
            }
            return prev + r.transform.forward * distance;
        }

        /// <summary>Most similar other box (same medication family first, then closest label color).</summary>
        private static MedicineBox LookAlike(MedicineBox target, MedicineBox[] boxes)
        {
            string family = target.medicationName.Split(' ')[0];
            var same = boxes.FirstOrDefault(b => b != target && b.medicationName.StartsWith(family));
            if (same) return same;
            Color tc = target.GetComponent<Renderer>().sharedMaterial.GetColor("_BaseColor");
            return boxes.Where(b => b != target)
                        .OrderBy(b => ColorDistance(tc, b.GetComponent<Renderer>().sharedMaterial.GetColor("_BaseColor")))
                        .First();
        }

        private static float ColorDistance(Color a, Color b) => Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);

        private static string HospitalDataNextBox()
        {
            var rec = MediGuard.Data.HospitalData.Find(HudSelection.PatientId);
            return rec?.NextPrescription?.boxId ?? "MED-001";
        }
    }
}
