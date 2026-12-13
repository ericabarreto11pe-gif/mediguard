// MediGuard - the medical supply box carried by the robot (Payload Guardian).
//
// Simulates the physical facts a real payload sensor would measure:
// grip force, tilt, slip, attached, on the ground, detected. It does NOT
// classify them: PayloadSensor sends the raw values and QNX decides whether
// the payload is SECURED, UNSTABLE, SLIPPING, DROPPED or LOST.
// The model mirrors the shared reference (dashboard/src/sim/unitySim.js).
//
// Put this on the "MedicalBox" GameObject (tag "MedicalBox", a Collider2D,
// optional Rigidbody2D with Gravity Scale = 0 for the top-down view).
using UnityEngine;

namespace MediGuard.Hospital
{
    public class MedicalBox : MonoBehaviour
    {
        [Header("Identity")]
        public string itemName = "MedicalBox";

        [Header("Physical model (same values as the shared reference)")]
        [Tooltip("Grip force when held normally (N). QNX warns below 28 N.")]
        public float nominalGripForce = 40f;
        [Tooltip("Seconds for the instability to reach 100 % once PACKAGE_UNSTABLE is active.")]
        public float instabilityRiseSeconds = 3f;
        [Tooltip("Seconds for the instability to fade from 100 % once the fault is cleared.")]
        public float instabilityFallSeconds = 2f;
        [Tooltip("Slip gain: mm per metre travelled at full instability (only while moving).")]
        public float slipGainMmPerMetre = 15f;
        [Tooltip("The box leaves the gripper when the slip exceeds this value while moving (mm).")]
        public float dropAtSlipMm = 30f;

        [Header("Visuals")]
        [Tooltip("Visual exaggeration of the slip so it is visible on screen.")]
        public float visualSlipScale = 10f;
        public Color droppedTint = new Color(0.6f, 0.6f, 0.6f, 1f);

        // ---- raw facts read by PayloadSensor
        /// <summary>The robot is responsible for this box (from LOAD/grab until hand-over or CLEAR_PAYLOAD).</summary>
        public bool InCustody { get; private set; }
        public bool IsAttached => _gripper != null && _gripper.HeldObject == gameObject;
        public bool OnGround { get; private set; }
        public float GripForceN { get; private set; }
        public float TiltDeg { get; private set; }
        public float SlipMm { get; private set; }
        /// <summary>Fault PACKAGE_LOST, or removed by staff: invisible to every sensor.</summary>
        public bool Hidden { get; private set; }

        public bool DisturbanceActive { get; private set; }
        public float Instability { get; private set; } // 0..1

        private RobotGripper _gripper;
        private SpriteRenderer _sprite;
        private Color _baseColor = Color.white;
        private Vector3 _heldLocalPos;
        private Vector3 _lastRootPos;

        private void Awake()
        {
            _sprite = GetComponent<SpriteRenderer>();
            if (_sprite != null) _baseColor = _sprite.color;
            _gripper = FindFirstObjectByType<RobotGripper>();
        }

        private void OnEnable()
        {
            if (_gripper == null) _gripper = FindFirstObjectByType<RobotGripper>();
            if (_gripper == null) return;
            _gripper.OnGrabbed += HandleGrabbed;
            _gripper.OnReleased += HandleReleased;
        }

        private void OnDisable()
        {
            if (_gripper == null) return;
            _gripper.OnGrabbed -= HandleGrabbed;
            _gripper.OnReleased -= HandleReleased;
        }

        private void HandleGrabbed(GameObject go)
        {
            if (go != gameObject) return;
            InCustody = true;
            OnGround = false;
            SlipMm = 0f;
            TiltDeg = 0f;
            Instability = 0f;
            GripForceN = nominalGripForce;
            transform.localRotation = Quaternion.identity;
            _heldLocalPos = transform.localPosition;
            _lastRootPos = transform.root.position;
            if (_sprite != null) _sprite.color = _baseColor;
        }

        private void HandleReleased(GameObject go, bool intentional)
        {
            if (go != gameObject) return;
            GripForceN = 0f;
            if (intentional)
            {
                // Handed over / placed on purpose: the robot is empty again.
                InCustody = false;
                OnGround = false;
                TiltDeg = 0f;
                SlipMm = 0f;
                return;
            }
            // Fell: still the robot's responsibility, now on the floor next to it.
            OnGround = true;
            DisturbanceActive = false;
            TiltDeg = 90f;
            var rb = GetComponent<Rigidbody2D>();
            if (rb != null) { rb.linearVelocity = Vector2.zero; rb.angularVelocity = 0f; }
            transform.position += new Vector3(0.4f, 0f, 0f);
            transform.rotation = Quaternion.Euler(0, 0, Random.Range(-60f, 60f));
            if (_sprite != null) _sprite.color = droppedTint;
        }

        private void Update()
        {
            if (!IsAttached) return;

            float dt = Time.deltaTime;
            Vector3 rootPos = transform.root.position;
            float travelled = Vector2.Distance(rootPos, _lastRootPos);
            _lastRootPos = rootPos;

            Instability = DisturbanceActive
                ? Mathf.Min(1f, Instability + dt / instabilityRiseSeconds)
                : Mathf.Max(0f, Instability - dt / instabilityFallSeconds);

            float wobble = Mathf.Sin(Time.time * 1000f / 180f) * (1f + 19f * Instability);
            TiltDeg = Mathf.Abs(wobble) + Random.value * 0.6f;
            GripForceN = nominalGripForce - 22f * Instability + (Random.value - 0.5f);

            // The box only slides while the robot moves and the box is clearly unstable.
            bool moving = travelled > 0.0005f;
            if (Instability > 0.5f && moving) SlipMm += travelled * slipGainMmPerMetre * Instability;

            transform.localRotation = Quaternion.Euler(0, 0, wobble);
            transform.localPosition = _heldLocalPos + new Vector3(0f, -SlipMm / 1000f * visualSlipScale, 0f);

            if (SlipMm > dropAtSlipMm && moving && _gripper != null)
                _gripper.ForceDrop();
        }

        // ------------------------------------------------------------ faults and staff actions
        public void SetDisturbance(bool active) => DisturbanceActive = active;

        /// <summary>Fault PACKAGE_DROP: the box falls out of the gripper now.</summary>
        public void DropNow()
        {
            if (IsAttached && _gripper != null) _gripper.ForceDrop();
        }

        /// <summary>Fault PACKAGE_LOST: the box disappears from all sensors (still in custody).</summary>
        public void SetLost(bool lost)
        {
            if (lost && IsAttached && _gripper != null) _gripper.ForceDrop();
            if (lost) OnGround = false;
            SetHidden(lost);
        }

        /// <summary>REGRIP: staff put the package back in the gripper. Returns true if held.</summary>
        public bool Regrip()
        {
            if (_gripper == null || (!InCustody && !OnGround)) return false;
            SetHidden(false);
            DisturbanceActive = false;
            return _gripper.ForceGrab(gameObject); // HandleGrabbed resets slip, tilt, instability
        }

        /// <summary>CLEAR_PAYLOAD: staff removed the package; the robot is empty.</summary>
        public void RemoveByStaff()
        {
            if (IsAttached && _gripper != null) _gripper.Open();
            DisturbanceActive = false;
            Instability = 0f;
            SlipMm = 0f;
            InCustody = false;
            OnGround = false;
            SetHidden(true);
        }

        /// <summary>Makes the box visible and grabbable again at a position (e.g. back on the pharmacy shelf).</summary>
        public void Restore(Vector3 worldPosition)
        {
            if (IsAttached && _gripper != null) _gripper.Open();
            transform.SetParent(null);
            transform.SetPositionAndRotation(worldPosition, Quaternion.identity);
            InCustody = false;
            OnGround = false;
            if (_sprite != null) _sprite.color = _baseColor;
            SetHidden(false);
        }

        public void ClearFaults()
        {
            DisturbanceActive = false;
            if (Hidden && InCustody) SetHidden(false);
        }

        private void SetHidden(bool hidden)
        {
            Hidden = hidden;
            foreach (var r in GetComponentsInChildren<Renderer>()) r.enabled = !hidden;
            foreach (var c in GetComponentsInChildren<Collider2D>()) c.enabled = !hidden;
        }
    }
}
