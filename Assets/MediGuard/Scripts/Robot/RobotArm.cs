using System.Collections;
using MediGuard.Room;
using UnityEngine;

namespace MediGuard.Robot
{
    /// <summary>
    /// 4-axis articulated arm + 2-finger gripper + load cell + optical scanner.
    ///
    /// Kinematic chain (each joint rotates around a single axis):
    ///   ShoulderYaw (Y) -> ShoulderPitch (X) -> Elbow (X) -> Wrist (X) -> gripper
    /// Positioning uses an analytic 2-link inverse kinematics solution in the vertical plane
    /// defined by the shoulder yaw; the wrist keeps the gripper at the requested pitch
    /// (horizontal by default).
    ///
    /// Every animation honours <see cref="Halted"/>: in SAFE_STOP the arm freezes exactly
    /// where it is and resumes its motion from that point.
    /// </summary>
    public class RobotArm : MonoBehaviour
    {
        [Header("Joints")]
        public Transform shoulderYaw;
        public Transform shoulderPitch;
        public Transform elbow;
        public Transform wrist;
        [Tooltip("Point between the fingers: this is what gets placed on the target.")]
        public Transform gripPoint;

        [Header("Gripper")]
        public Transform fingerL;
        public Transform fingerR;
        [Tooltip("Half finger gap when the gripper is open (m).")]
        public float fingerOpen = 0.14f;
        [Tooltip("Half finger gap when the empty gripper is closed (m).")]
        public float fingerClosed = 0.02f;

        [Header("Scanner (barcode / wristband)")]
        public Transform scannerOrigin;
        public LineRenderer scanBeam;

        [Header("Load cell")]
        [Tooltip("Measurement noise +/- in grams.")]
        public float loadNoise = 0.4f;

        /// <summary>When true, every arm animation is frozen (SAFE_STOP).</summary>
        public bool Halted { get; set; }

        /// <summary>Box currently held by the gripper (null if empty).</summary>
        public MedicineBox HeldBox { get; private set; }

        /// <summary>Fault injection: the load cell stays stuck on its last value.</summary>
        public bool LoadSensorStuck { get; set; }

        public float FingerHalfGap { get; private set; }

        private float _upper, _fore, _gripOffset;
        private float _stuckValue;
        private float _lastLoad;

        private void Awake()
        {
            // Segment lengths are derived from the hierarchy built in the editor
            _upper = elbow.localPosition.z;
            _fore = wrist.localPosition.z;
            _gripOffset = gripPoint.localPosition.z;
            FingerHalfGap = fingerOpen;
            if (scanBeam) scanBeam.enabled = false;
        }

        // ------------------------------------------------------------------ Load cell

        [Tooltip("Load cell response time constant (s).")]
        public float loadTimeConstant = 0.06f;

        /// <summary>Weight measured in the gripper (g). Simulates measurement noise and the "stuck sensor" fault.</summary>
        public float LoadGrams => LoadSensorStuck ? _stuckValue : Mathf.Max(0f, _lastLoad);

        private void Update()
        {
            // The load cell is sampled every frame with a first-order response, so the reading
            // does not depend on how often the UI or the VERIFY step reads it.
            float real = HeldBox ? HeldBox.weightGrams : 0f;
            float noisy = real + (Mathf.PerlinNoise(Time.time * 3f, 0.37f) - 0.5f) * 2f * loadNoise;
            _lastLoad = Mathf.Lerp(_lastLoad, noisy, 1f - Mathf.Exp(-Time.deltaTime / loadTimeConstant));
        }

        public void SetLoadSensorStuck(bool stuck)
        {
            if (stuck && !LoadSensorStuck) _stuckValue = LoadGrams;
            LoadSensorStuck = stuck;
        }

        // ------------------------------------------------------------------ Inverse kinematics

        /// <summary>
        /// Instantly sets the joints so that <see cref="gripPoint"/> reaches <paramref name="target"/>.
        /// <paramref name="gripElevationDeg"/>: gripper pitch (0 = horizontal, negative = pointing down).
        /// Returns false if the target is out of reach (the arm then stretches fully towards it).
        /// </summary>
        public bool SolveIK(Vector3 target, float gripElevationDeg = 0f)
        {
            // 1) Shoulder yaw: turn the arm plane towards the target
            Vector3 inBase = shoulderYaw.parent.InverseTransformPoint(target) - shoulderYaw.localPosition;
            float yaw = Mathf.Atan2(inBase.x, inBase.z) * Mathf.Rad2Deg;
            shoulderYaw.localRotation = Quaternion.Euler(0f, yaw, 0f);

            // 2) Target coordinates in the (forward, up) plane relative to the shoulder pivot
            Vector3 p = shoulderYaw.InverseTransformPoint(target) - shoulderPitch.localPosition;
            float e3 = gripElevationDeg * Mathf.Deg2Rad;
            float x = p.z - _gripOffset * Mathf.Cos(e3);   // wrist position
            float y = p.y - _gripOffset * Mathf.Sin(e3);

            float d = Mathf.Sqrt(x * x + y * y);
            float maxReach = _upper + _fore - 0.001f;
            float minReach = Mathf.Abs(_upper - _fore) + 0.01f;
            bool reachable = d <= maxReach && d >= minReach;
            d = Mathf.Clamp(d, minReach, maxReach);

            // 3) Shoulder-elbow-wrist triangle (law of cosines), "elbow up" configuration
            float phi = Mathf.Atan2(y, x);
            float beta = Mathf.Acos(Mathf.Clamp((_upper * _upper + d * d - _fore * _fore) / (2f * _upper * d), -1f, 1f));
            float gamma = Mathf.Acos(Mathf.Clamp((_upper * _upper + _fore * _fore - d * d) / (2f * _upper * _fore), -1f, 1f));
            float e1 = phi + beta;               // absolute upper arm elevation
            float e2 = e1 - (Mathf.PI - gamma);  // absolute forearm elevation

            // A positive X rotation lowers the Z axis: elevation e => angle -e
            shoulderPitch.localRotation = Quaternion.Euler(-e1 * Mathf.Rad2Deg, 0f, 0f);
            elbow.localRotation = Quaternion.Euler(-(e2 - e1) * Mathf.Rad2Deg, 0f, 0f);
            wrist.localRotation = Quaternion.Euler(-(e3 - e2) * Mathf.Rad2Deg, 0f, 0f);
            return reachable;
        }

        /// <summary>Moves the gripper in a straight line to a world position (eased motion).</summary>
        public IEnumerator MoveGripTo(Vector3 target, float duration, float gripElevationDeg = 0f)
        {
            Vector3 start = gripPoint.position;
            float startElev = CurrentGripElevation();
            float t = 0f;
            while (t < 1f)
            {
                if (!Halted) t = Mathf.Min(1f, t + Time.deltaTime / Mathf.Max(0.01f, duration));
                float s = Mathf.SmoothStep(0f, 1f, t);
                SolveIK(Vector3.Lerp(start, target, s), Mathf.LerpAngle(startElev, gripElevationDeg, s));
                yield return null;
            }
        }

        /// <summary>Moves the gripper to a point expressed in the robot frame (rest / carry poses).</summary>
        public IEnumerator MoveGripToLocal(Vector3 robotLocal, float duration, float gripElevationDeg = 0f)
        {
            Transform root = shoulderYaw.parent;
            return MoveGripTo(root.TransformPoint(robotLocal), duration, gripElevationDeg);
        }

        private float CurrentGripElevation()
        {
            Vector3 f = gripPoint.forward;
            return Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        // ------------------------------------------------------------------ Gripper

        /// <summary>Opens / closes the fingers to the given half gap.</summary>
        public IEnumerator SetGripper(float halfGap, float duration)
        {
            float start = FingerHalfGap, t = 0f;
            while (t < 1f)
            {
                if (!Halted) t = Mathf.Min(1f, t + Time.deltaTime / Mathf.Max(0.01f, duration));
                ApplyFingers(Mathf.Lerp(start, halfGap, Mathf.SmoothStep(0f, 1f, t)));
                yield return null;
            }
        }

        public IEnumerator OpenGripper(float duration = 0.5f) => SetGripper(fingerOpen, duration);

        /// <summary>Closes on a box: the fingers stop when they touch its sides.</summary>
        public IEnumerator CloseOnBox(MedicineBox box, float duration = 0.6f)
        {
            float halfWidth = box.transform.lossyScale.z * 0.5f + 0.015f;   // box sides + half blade (9 mm) + pad (6 mm)
            return SetGripper(halfWidth, duration);
        }

        private void ApplyFingers(float halfGap)
        {
            FingerHalfGap = halfGap;
            if (fingerL) fingerL.localPosition = new Vector3(-halfGap, fingerL.localPosition.y, fingerL.localPosition.z);
            if (fingerR) fingerR.localPosition = new Vector3(halfGap, fingerR.localPosition.y, fingerR.localPosition.z);
        }

        /// <summary>Pose of the box in the gripper frame when it was grasped (used to re-grip it).</summary>
        public Vector3 GraspLocalPos { get; private set; }
        public Quaternion GraspLocalRot { get; private set; } = Quaternion.identity;

        /// <summary>The box becomes attached to the gripper.</summary>
        public void Attach(MedicineBox box)
        {
            HeldBox = box;
            box.transform.SetParent(gripPoint, true);
            GraspLocalPos = box.transform.localPosition;
            GraspLocalRot = box.transform.localRotation;
        }

        /// <summary>Puts a box back between the fingers in its original grasp pose (REGRIP).</summary>
        public void Reattach(MedicineBox box)
        {
            HeldBox = box;
            box.transform.SetParent(gripPoint, false);
            box.transform.localPosition = GraspLocalPos;
            box.transform.localRotation = GraspLocalRot;
        }

        /// <summary>Releases the box and re-parents it (patient hand, shelf...).</summary>
        public MedicineBox Release(Transform newParent)
        {
            var box = HeldBox;
            HeldBox = null;
            if (box) box.transform.SetParent(newParent, true);
            return box;
        }

        // ------------------------------------------------------------------ Scanner

        /// <summary>Scanner laser beam aimed at a target for a given duration.</summary>
        public IEnumerator Scan(Transform target, float duration, Color color)
        {
            if (!scanBeam || !scannerOrigin || !target) yield break;
            scanBeam.enabled = true;
            scanBeam.startColor = scanBeam.endColor = color;
            float t = 0f;
            while (t < duration)
            {
                if (!Halted) t += Time.deltaTime;
                // small sweep around the target for the "reading" effect
                Vector3 sweep = target.right * Mathf.Sin(Time.time * 18f) * 0.03f;
                scanBeam.SetPosition(0, scannerOrigin.position);
                scanBeam.SetPosition(1, target.position + sweep);
                scanBeam.widthMultiplier = 0.004f + 0.002f * Mathf.Sin(Time.time * 40f);
                yield return null;
            }
            scanBeam.enabled = false;
        }
    }
}
