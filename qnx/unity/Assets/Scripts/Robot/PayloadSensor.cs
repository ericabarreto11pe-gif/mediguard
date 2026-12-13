// MediGuard - Payload Guardian, Unity side: the simulated payload sensor.
//
// Sends RAW measurements to QNX at 20 Hz (payload_telemetry, PROTOCOL.md §7).
// QNX is the only classifier (§4): P1 tilt > 12 deg or grip < 28 N -> UNSTABLE,
// P2 slip > 10 mm -> SLIPPING, P3 not attached and on the ground -> DROPPED,
// P4 not attached / not detected > 1 s during a mission -> LOST,
// P5 sensor_seq frozen > 1 s while carrying -> SAFE_HOLD.
//
// Put it on the Robot GameObject.
using MediGuard.Communication;
using MediGuard.Hospital;
using UnityEngine;

namespace MediGuard.RobotSystems
{
    public class PayloadSensor : MonoBehaviour
    {
        public MessageDispatcher dispatcher;
        public RobotGripper gripper;
        public MedicalBox box;

        [Tooltip("Telemetry rate (Hz).")]
        public float rateHz = 20f;
        [Tooltip("A dropped box is still 'detected' when within this distance of the grip point (m).")]
        public float detectRadius = 1.5f;

        /// <summary>Fault SENSOR_FREEZE: keep sending the same values with the same sequence number.</summary>
        public bool Frozen { get; set; }

        public uint SensorSeq { get; private set; }
        public QnxMessage LastSample { get; private set; }

        private float _next;

        private void Awake()
        {
            if (dispatcher == null) dispatcher = FindFirstObjectByType<MessageDispatcher>();
            if (gripper == null) gripper = GetComponentInChildren<RobotGripper>();
            if (box == null) box = FindFirstObjectByType<MedicalBox>();
        }

        private void Update()
        {
            if (Time.unscaledTime < _next || dispatcher == null) return;
            _next = Time.unscaledTime + 1f / Mathf.Max(1f, rateHz);

            if (!Frozen || LastSample == null)
            {
                if (!Frozen) SensorSeq++;
                LastSample = Measure();
            }
            else
            {
                // A frozen sensor repeats itself; only the envelope time moves on.
                LastSample.With("t_ms", QnxMessage.NowMs());
            }
            dispatcher.Send(LastSample);
        }

        private QnxMessage Measure()
        {
            var m = QnxMessage.Create(Protocol.PayloadTelemetry).With("sensor_seq", SensorSeq);

            // Nothing in the robot's custody (before LOAD, after hand-over or CLEAR_PAYLOAD).
            if (box == null || !box.InCustody)
            {
                return m.With("present", false).With("attached", false).With("detected", false)
                        .With("grip_force_n", 0f).With("tilt_deg", 0f).With("slip_mm", 0f)
                        .With("on_ground", false).With("x", null).With("y", null);
            }

            bool attached = box.IsAttached;
            bool detected = !box.Hidden && (attached || gripper == null ||
                            Vector2.Distance(gripper.HoldPoint.position, box.transform.position) <= detectRadius);
            Vector3 p = box.transform.position;

            return m.With("present", true)
                    .With("attached", attached)
                    .With("detected", detected)
                    .With("grip_force_n", attached ? box.GripForceN : 0f)
                    .With("tilt_deg", box.Hidden ? 0f : box.TiltDeg)
                    .With("slip_mm", attached ? box.SlipMm : 0f)
                    .With("on_ground", box.OnGround)
                    .With("x", box.Hidden ? (object)null : p.x)
                    .With("y", box.Hidden ? (object)null : p.y)
                    .With("item", box.itemName);
        }
    }
}
