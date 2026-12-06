using System.Collections;
using MediGuard.Core;
using MediGuard.Room;
using UnityEngine;

namespace MediGuard.Robot
{
    /// <summary>
    /// Payload sensors of the gripper, published to QNX as "payload_telemetry" (protocol v1):
    /// presence, attachment, grip force (N), tilt (deg), slip (mm), on-ground detection and a
    /// sensor sequence number that increments with every fresh reading.
    ///
    /// Unity only reports raw facts: QNX classifies the payload (P1..P5 rules). This component
    /// also renders the physical lab faults ordered by QNX through "fault_apply":
    ///   PACKAGE_UNSTABLE : grip loosens, the box tilts and slips slowly
    ///   PACKAGE_DROP     : the box falls on the floor
    ///   PACKAGE_LOST     : the box disappears (not detected anymore)
    ///   SENSOR_FREEZE    : the readings and the sequence number stop changing
    /// </summary>
    [RequireComponent(typeof(MediGuardRobot))]
    public class PayloadSensor : MonoBehaviour
    {
        [Tooltip("Sensor sampling rate (Hz).")]
        public float rate = 20f;
        public float nominalGripN = 46f;

        // ------------------------------------------------------------------ Published readings
        public long Seq { get; private set; }
        public bool Present { get; private set; }
        public bool Attached { get; private set; }
        public bool Detected { get; private set; }
        public bool OnGround { get; private set; }
        public float GripForceN { get; private set; }
        public float TiltDeg { get; private set; }
        public float SlipMm { get; private set; }
        public Vector3 BoxPosition { get; private set; }

        // ------------------------------------------------------------------ Faults
        public bool Unstable { get; private set; }
        public bool Frozen { get; private set; }
        public bool Dropped => _dropped;
        public bool Lost => _lost;

        private MediGuardRobot _robot;
        private RobotArm _arm;
        private MedicineBox _dropped, _lost;
        private float _next;
        private float _unstableBlend;

        private void Awake()
        {
            _robot = GetComponent<MediGuardRobot>();
            _arm = _robot.arm;
        }

        private void Update()
        {
            var held = _arm.HeldBox;

            // Physical behaviour of an unstable package (rendered even if the sensor is frozen)
            _unstableBlend = Mathf.MoveTowards(_unstableBlend, Unstable && held ? 1f : 0f, Time.deltaTime * 0.35f);
            if (held)
            {
                float tilt = Mathf.Lerp(0f, 16f, _unstableBlend);
                float slip = Mathf.Lerp(0f, 6f, _unstableBlend);
                held.transform.localRotation = Quaternion.AngleAxis(tilt, Vector3.forward) * _arm.GraspLocalRot;
                held.transform.localPosition = _arm.GraspLocalPos + Vector3.down * (slip / 1000f);
            }

            if (Frozen || Time.time < _next) return;          // frozen sensor: no fresh reading at all
            _next = Time.time + 1f / rate;
            Seq++;

            float n = (Mathf.PerlinNoise(Time.time * 4f, 0.3f) - 0.5f);
            if (held)
            {
                Present = Attached = Detected = true;
                OnGround = false;
                GripForceN = Mathf.Lerp(nominalGripN, 24f, _unstableBlend) + n * 1.5f;
                TiltDeg = Mathf.Lerp(1.2f, 16f, _unstableBlend) + n * 0.4f;
                SlipMm = Mathf.Lerp(0f, 6f, _unstableBlend);
                BoxPosition = held.transform.position;
            }
            else if (_dropped)
            {
                Present = Detected = OnGround = true;
                Attached = false;
                GripForceN = 0f; TiltDeg = 0f; SlipMm = 0f;
                BoxPosition = _dropped.transform.position;
            }
            else
            {
                Present = Attached = Detected = OnGround = false;
                GripForceN = 0f; TiltDeg = 0f; SlipMm = 0f;
                BoxPosition = _arm.gripPoint.position;
            }
        }

        // ================================================================== Lab faults (fault_apply)

        public void SetUnstable(bool on)
        {
            Unstable = on;
            EventLog.Log("FAULT", on ? "Package unstable: grip loosening, box tilting." : "Package stable again.",
                         on ? LogLevel.Warning : LogLevel.Info);
        }

        public void SetFrozen(bool on)
        {
            Frozen = on;
            if (_arm) _arm.SetLoadSensorStuck(on);
            EventLog.Log("FAULT", on ? $"Payload sensor frozen (sequence stuck at {Seq})." : "Payload sensor alive again.",
                         on ? LogLevel.Warning : LogLevel.Info);
        }

        /// <summary>The held box slips out of the gripper and falls on the floor.</summary>
        public void Drop()
        {
            var box = _arm.HeldBox;
            if (!box) { EventLog.Log("FAULT", "Drop ignored: the gripper is empty.", LogLevel.Warning); return; }
            _arm.Release(null);
            _dropped = box;
            StartCoroutine(Fall(box.transform));
            EventLog.Log("FAULT", $"{box.boxId} fell from the gripper!", LogLevel.Error);
        }

        /// <summary>The held box is lost (no longer detected anywhere).</summary>
        public void Lose()
        {
            var box = _arm.HeldBox;
            if (!box) { EventLog.Log("FAULT", "Loss ignored: the gripper is empty.", LogLevel.Warning); return; }
            _arm.Release(null);
            _lost = box;
            box.gameObject.SetActive(false);
            EventLog.Log("FAULT", $"{box.boxId} lost (not detected anymore).", LogLevel.Error);
        }

        /// <summary>REGRIP: staff put the package back in the gripper.</summary>
        public void Regrip()
        {
            var box = _dropped ? _dropped : _lost;
            if (!box && !_arm.HeldBox) { EventLog.Log("ROBOT", "REGRIP: nothing to re-grip.", LogLevel.Warning); return; }
            if (box)
            {
                StopAllCoroutines();
                box.gameObject.SetActive(true);
                _arm.Reattach(box);
                _dropped = _lost = null;
            }
            Unstable = false;
            _unstableBlend = 0f;
            EventLog.Log("ROBOT", "REGRIP: package secured in the gripper again.", LogLevel.Success);
        }

        /// <summary>CLEAR_PAYLOAD: staff removed the package, the robot is empty.</summary>
        public void ClearPayload()
        {
            var box = _dropped ? _dropped : _lost ? _lost : _arm.HeldBox;
            if (_arm.HeldBox) _arm.Release(null);
            if (box)
            {
                StopAllCoroutines();
                box.gameObject.SetActive(true);
                box.ResetToShelf();
            }
            _dropped = _lost = null;
            Unstable = false;
            EventLog.Log("ROBOT", "CLEAR_PAYLOAD: package removed by the staff, gripper empty.");
        }

        /// <summary>Clears every payload fault (lab reset).</summary>
        public void ResetFaults()
        {
            if (Frozen) SetFrozen(false);
            if (Unstable) Unstable = false;
        }

        private static IEnumerator Fall(Transform t)
        {
            float v = 0f;
            Quaternion spin = Quaternion.Euler(Random.Range(-30f, 30f), Random.Range(0f, 90f), Random.Range(60f, 100f));
            Quaternion start = t.rotation, end = spin * start;
            float h0 = t.position.y;
            while (t.position.y > 0.05f)
            {
                v += 9.81f * Time.deltaTime;
                var p = t.position;
                p.y = Mathf.Max(0.05f, p.y - v * Time.deltaTime);
                t.position = p;
                t.rotation = Quaternion.Slerp(start, end, 1f - (p.y - 0.05f) / Mathf.Max(0.01f, h0 - 0.05f));
                yield return null;
            }
        }
    }
}
