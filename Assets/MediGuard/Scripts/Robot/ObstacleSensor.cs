using MediGuard.Faults;
using MediGuard.Network;
using UnityEngine;

namespace MediGuard.Robot
{
    /// <summary>
    /// Simulated front lidar of the robot: distance to the nearest person inside a forward cone.
    /// The value is published in the telemetry (<c>obstacle_m</c>); QNX decides to stop the robot
    /// when it gets too close. Also records the instant an obstacle first enters the safety
    /// distance, so the HUD can show the end-to-end reaction time (detection -> QNX -> stop).
    /// </summary>
    [RequireComponent(typeof(MediGuardRobot))]
    public class ObstacleSensor : MonoBehaviour
    {
        [Tooltip("Half angle of the detection cone (deg).")]
        public float halfAngle = 40f;
        public float range = 4f;
        [Tooltip("Distance considered dangerous (must match the QNX policy).")]
        public float dangerDistance = 0.55f;
        [Tooltip("Distance from the robot centre to its front bumper (m).")]
        public float bodyRadius = 0.29f;

        /// <summary>QnxClock time (ms) when an obstacle last crossed the danger distance; -1 if none.</summary>
        public static double DangerOnsetMs = -1;

        private MediGuardRobot _robot;
        private bool _inDanger;

        private void Awake() => _robot = GetComponent<MediGuardRobot>();

        private void Update()
        {
            float nearest = 99f;
            Vector3 origin = transform.position;
            foreach (var p in PersonWalker.All)
            {
                Vector3 d = p.transform.position - origin;
                d.y = 0f;
                float dist = d.magnitude;
                if (dist > range + p.radius) continue;
                if (Vector3.Angle(transform.forward, d) > halfAngle) continue;
                nearest = Mathf.Min(nearest, Mathf.Max(0f, dist - bodyRadius - p.radius));
            }
            _robot.NearestObstacleM = nearest;

            bool danger = nearest < dangerDistance;
            if (danger && !_inDanger) DangerOnsetMs = QnxClock.NowMs;
            _inDanger = danger;
        }
    }
}
