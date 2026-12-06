using MediGuard.Robot;
using MediGuard.Room;
using MediGuard.UI;
using UnityEngine;

namespace MediGuard.Cameras
{
    /// <summary>
    /// Drives the main camera between several demo views with smooth transitions:
    ///   Ward     : top-down "X-ray" view of the whole ward (ceilings hidden)
    ///   Room     : wide view of the focus room
    ///   Robot    : chase camera following the robot
    ///   Gripper  : close-up on the gripper (picking, scanning, handover)
    ///   Bedside  : view of the patient of the focus room
    /// The focus room is the room of the current mission, or the room of the patient selected
    /// at the nurse station when the robot is idle. Phase 5 adds an automatic cinematic mode.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class CameraDirector : MonoBehaviour
    {
        public enum View { Ward, Room, Robot, Gripper, Bedside }

        public static CameraDirector Instance { get; private set; }

        public View view = View.Room;
        [Tooltip("Cinematic mode: the view follows the action automatically (demo).")]
        public bool auto;
        [Tooltip("Minimum time on a shot in cinematic mode (s).")]
        public float minShotSeconds = 3f;
        [Tooltip("Higher = snappier camera transitions.")]
        public float smoothing = 3.5f;
        [Tooltip("Layer of the ceilings, hidden in the Ward view (-1 = none).")]
        public int ceilingLayer = -1;

        [Header("Ward view")]
        public Vector3 wardCenter = new(6.1f, 0f, -0.9f);
        public float wardHeight = 18.5f;

        private Camera _cam;
        private int _defaultMask;
        private Vector3 _pos;
        private Quaternion _rot;
        private float _fov;

        private void Awake()
        {
            Instance = this;
            _cam = GetComponent<Camera>();
            _defaultMask = _cam.cullingMask;
        }

        private void Start()
        {
            // Start exactly on the first view (no transition)
            Target(out _pos, out _rot, out _fov);
            Apply(1f);
        }

        public void SetView(View v)
        {
            // Jump directly when entering/leaving the overview: interpolating through walls looks bad
            bool jump = (v == View.Ward) != (view == View.Ward);
            view = v;
            if (jump) { Target(out _pos, out _rot, out _fov); Apply(1f); }
        }

        /// <summary>Room the Room / Bedside views look at.</summary>
        public static RoomInfo FocusRoom
        {
            get
            {
                var robot = MediGuardRobot.Instance;
                if (robot && robot.CurrentRoom) return robot.CurrentRoom;
                var r = RoomInfo.ForPatient(HudSelection.PatientId);
                return r ? r : (RoomInfo.All.Count > 0 ? RoomInfo.All[0] : null);
            }
        }

        private float _shotStart;
        private RobotState _lastState = RobotState.IDLE;
        private float _stateSince;

        /// <summary>Cinematic mode: picks the most telling shot for the current robot state.</summary>
        private void UpdateAuto()
        {
            var robot = MediGuardRobot.Instance;
            if (!robot) return;
            if (robot.State != _lastState) { _lastState = robot.State; _stateSince = Time.time; }
            float inState = Time.time - _stateSince;

            View want = robot.State switch
            {
                RobotState.IDLE => View.Ward,
                RobotState.GO_TO_CABINET => View.Robot,
                RobotState.PICK => inState < 1.5f ? View.Robot : View.Gripper,
                RobotState.VERIFY => View.Gripper,
                RobotState.DELIVER => inState < 4f ? View.Robot : View.Room,
                RobotState.HANDOVER => inState < 3f ? View.Bedside : View.Gripper,
                RobotState.RETURN => inState < 3f ? View.Room : View.Robot,
                RobotState.SAFE_STOP => View.Robot,
                _ => view
            };
            // Safety events cut immediately; otherwise respect a minimum shot length
            bool urgent = robot.State == RobotState.SAFE_STOP;
            if (want != view && (urgent || Time.time - _shotStart >= minShotSeconds))
            {
                SetView(want);
                _shotStart = Time.time;
            }
        }

        private void LateUpdate()
        {
            if (auto) UpdateAuto();
            // Views attached to the robot must follow it tightly, otherwise the camera lags behind
            // a moving robot; the other views use the softer cinematic smoothing.
            float s = view == View.Gripper ? 25f : view == View.Robot ? 6f : smoothing;
            Apply(1f - Mathf.Exp(-s * Time.unscaledDeltaTime));
        }

        private void Apply(float k)
        {
            Target(out var p, out var r, out var f);
            _pos = Vector3.Lerp(_pos, p, k);
            _rot = Quaternion.Slerp(_rot, r, k);
            _fov = Mathf.Lerp(_fov, f, k);
            transform.SetPositionAndRotation(_pos, _rot);
            _cam.fieldOfView = _fov;
            _cam.cullingMask = view == View.Ward && ceilingLayer >= 0 ? _defaultMask & ~(1 << ceilingLayer) : _defaultMask;
            if (auto && (view == View.Room || view == View.Bedside || view == View.Ward))
            {
                // Slow cinematic drift on the wide shots
                float t = Time.time * 0.18f;
                transform.position += transform.right * Mathf.Sin(t) * 0.18f + transform.up * Mathf.Sin(t * 0.7f) * 0.06f;
            }
        }

        /// <summary>
        /// Chase-camera collision: if a wall stands between the robot and the desired camera
        /// position, the camera is pulled in front of the wall (the robot itself has no colliders).
        /// </summary>
        private static Vector3 AvoidWalls(Vector3 from, Vector3 desired)
        {
            Vector3 d = desired - from;
            float dist = d.magnitude;
            if (dist < 0.01f) return desired;
            if (Physics.SphereCast(from, 0.12f, d / dist, out var hit, dist, ~0, QueryTriggerInteraction.Ignore))
                return from + d / dist * Mathf.Max(0.3f, hit.distance - 0.05f);
            return desired;
        }

        /// <summary>Computes the target pose of the current view.</summary>
        private void Target(out Vector3 pos, out Quaternion rot, out float fov)
        {
            var robot = MediGuardRobot.Instance;
            var room = FocusRoom;
            switch (view)
            {
                case View.Ward:
                    // Straight down, rotated so the long axis of the ward runs vertically on screen
                    pos = wardCenter + Vector3.up * wardHeight;
                    rot = Quaternion.LookRotation(Vector3.down, Vector3.left);
                    fov = 60f;
                    return;
                case View.Robot when robot:
                {
                    Transform t = robot.transform;
                    pos = t.position - t.forward * 1.7f + t.right * 0.5f + Vector3.up * 1.75f;
                    Vector3 look = t.position + t.forward * 0.5f + Vector3.up * 0.7f;
                    pos = AvoidWalls(t.position + Vector3.up * 1.2f, pos);
                    rot = Quaternion.LookRotation(look - pos);
                    fov = 60f;
                    return;
                }
                case View.Gripper when robot && robot.arm:
                {
                    // Three-quarter view from behind / beside / slightly above the gripper.
                    // It always stays outside the cabinet (the gripper works between two shelves),
                    // clear of the elbow (which is above the arm) and beside the robot head while carrying.
                    Transform t = robot.transform;
                    Vector3 grip = robot.arm.gripPoint.position;
                    pos = grip - t.forward * 0.42f + t.right * 0.22f + Vector3.up * 0.12f;
                    rot = Quaternion.LookRotation(grip + t.forward * 0.03f - pos);
                    fov = 50f;
                    return;
                }
                case View.Bedside when room:
                    pos = room.transform.TransformPoint(room.bedsideViewPos);
                    rot = Quaternion.LookRotation(room.transform.TransformPoint(room.bedsideViewTarget) - pos);
                    fov = 55f;
                    return;
                default:
                    if (room)
                    {
                        // High above the window side: sees the bed, the door and the robot coming in
                        pos = room.transform.TransformPoint(room.roomViewPos);
                        rot = Quaternion.LookRotation(room.transform.TransformPoint(room.roomViewTarget) - pos);
                    }
                    else
                    {
                        pos = new Vector3(-2.8f, 2.6f, 0.6f);
                        rot = Quaternion.LookRotation(new Vector3(3.2f, -2.3f, -0.6f));
                    }
                    fov = 72f;
                    return;
            }
        }
    }
}
