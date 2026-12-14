using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace MediGuard.Faults
{
    /// <summary>
    /// A person (visitor / staff member) built from primitives who walks into the robot path,
    /// stands still for a while, then walks away. Detected by the robot lidar
    /// (<see cref="MediGuard.Robot.ObstacleSensor"/>) through the static <see cref="All"/> registry.
    /// </summary>
    public class PersonWalker : MonoBehaviour
    {
        public static readonly List<PersonWalker> All = new();

        [Tooltip("Body radius used by the lidar (m).")]
        public float radius = 0.22f;
        public float walkSpeed = 1.1f;
        [Tooltip("The person stops when this close to it (centre to centre, m) - e.g. the robot.")]
        public Transform keepAwayFrom;
        public float keepDistance = 0.85f;

        private Transform _legL, _legR, _armL, _armR;
        private float _walkPhase;
        private bool _walking;

        private void OnEnable() => All.Add(this);
        private void OnDisable() => All.Remove(this);

        /// <summary>Creates a person at <paramref name="pos"/> facing <paramref name="facing"/>.</summary>
        public static PersonWalker Spawn(Vector3 pos, Vector3 facing, Color scrubs)
        {
            var root = new GameObject("Person (fault injection)");
            root.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(facing, Vector3.up));
            var p = root.AddComponent<PersonWalker>();
            p.Build(scrubs);
            // Other agents avoid the person; no carving so the robot does not silently re-plan:
            // stopping is QNX's decision.
            var obs = root.AddComponent<NavMeshObstacle>();
            obs.shape = NavMeshObstacleShape.Capsule;
            obs.radius = p.radius;
            obs.height = 1.75f;
            obs.center = new Vector3(0, 0.875f, 0);
            obs.carving = false;
            return p;
        }

        private void Build(Color scrubs)
        {
            var skin = MakeMat(new Color(0.88f, 0.70f, 0.58f));
            var cloth = MakeMat(scrubs);
            var dark = MakeMat(new Color(0.12f, 0.13f, 0.16f));
            var hair = MakeMat(new Color(0.22f, 0.16f, 0.12f));

            _legL = Limb("Leg_L", new Vector3(-0.09f, 0.9f, 0), new Vector3(0.12f, 0.45f, 0.12f), dark);
            _legR = Limb("Leg_R", new Vector3( 0.09f, 0.9f, 0), new Vector3(0.12f, 0.45f, 0.12f), dark);
            Part(PrimitiveType.Capsule, "Torso", new Vector3(0, 1.2f, 0), new Vector3(0.36f, 0.32f, 0.22f), cloth);
            _armL = Limb("Arm_L", new Vector3(-0.23f, 1.42f, 0), new Vector3(0.09f, 0.32f, 0.09f), cloth);
            _armR = Limb("Arm_R", new Vector3( 0.23f, 1.42f, 0), new Vector3(0.09f, 0.32f, 0.09f), cloth);
            Part(PrimitiveType.Sphere, "Head", new Vector3(0, 1.64f, 0), new Vector3(0.2f, 0.23f, 0.21f), skin);
            Part(PrimitiveType.Sphere, "Hair", new Vector3(0, 1.69f, -0.02f), new Vector3(0.21f, 0.15f, 0.21f), hair);
            Part(PrimitiveType.Cube, "Badge", new Vector3(0.08f, 1.32f, 0.11f), new Vector3(0.06f, 0.08f, 0.01f), MakeMat(Color.white));
        }

        /// <summary>Limb hanging from a pivot (hip / shoulder) so it can swing while walking.</summary>
        private Transform Limb(string name, Vector3 pivot, Vector3 scale, Material m)
        {
            var p = new GameObject(name).transform;
            p.SetParent(transform, false);
            p.localPosition = pivot;
            var g = Part(PrimitiveType.Capsule, name + "_Mesh", Vector3.zero, scale, m);
            g.transform.SetParent(p, false);
            g.transform.localPosition = new Vector3(0, -scale.y, 0);
            return p;
        }

        private GameObject Part(PrimitiveType t, string name, Vector3 pos, Vector3 scale, Material m)
        {
            var g = GameObject.CreatePrimitive(t);
            g.name = name;
            Destroy(g.GetComponent<Collider>());
            g.transform.SetParent(transform, false);
            g.transform.localPosition = pos;
            g.transform.localScale = scale;
            g.GetComponent<Renderer>().sharedMaterial = m;
            return g;
        }

        private static Material MakeMat(Color c)
        {
            var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", 0.25f);
            return m;
        }

        // ------------------------------------------------------------------ Behaviour

        /// <summary>
        /// Walk to <paramref name="target"/>, stay <paramref name="wait"/> s, then leave. With a robot
        /// (<see cref="keepAwayFrom"/>) the person steps aside, walks past the paused robot and away
        /// behind it, so it leaves the lidar cone naturally instead of vanishing in front of the robot.
        /// Otherwise it walks to <paramref name="exit"/>.
        /// </summary>
        public IEnumerator Scenario(Vector3 target, float wait, Vector3 exit)
        {
            yield return WalkTo(target);
            yield return new WaitForSeconds(wait);
            if (keepAwayFrom) yield return WalkPast(keepAwayFrom);
            else yield return WalkTo(exit);
            Destroy(gameObject);
        }

        /// <summary>Steps to the side with more room, passes the robot, then walks ~6 m behind it.</summary>
        private IEnumerator WalkPast(Transform robot)
        {
            Vector3 c = robot.position;
            Vector3 fwd = robot.forward; fwd.y = 0f; fwd.Normalize();
            Vector3 right = robot.right; right.y = 0f; right.Normalize();

            float roomR = Room(c, right), roomL = Room(c, -right);
            Vector3 side = roomR >= roomL ? right : -right;
            float lateral = Mathf.Clamp(Mathf.Max(roomR, roomL) - radius, 0.3f, 0.75f);

            Vector3 ahead = c + side * lateral + fwd * 0.6f;   // already outside the 40 deg lidar cone
            Vector3 beside = c + side * lateral - fwd * 0.8f;
            Vector3 far = ClipOnNavMesh(beside, beside - fwd * 6f);

            keepAwayFrom = null;   // the person walks past the paused robot on purpose
            yield return WalkTo(ahead);
            yield return WalkTo(beside);
            yield return WalkTo(far);
        }

        /// <summary>Free NavMesh distance from <paramref name="from"/> in direction <paramref name="dir"/> (max 1.5 m).</summary>
        private static float Room(Vector3 from, Vector3 dir)
        {
            return NavMesh.Raycast(from, from + dir * 1.5f, out NavMeshHit hit, NavMesh.AllAreas) ? hit.distance : 1.5f;
        }

        /// <summary>Last walkable point on the straight line from <paramref name="a"/> to <paramref name="b"/>.</summary>
        private Vector3 ClipOnNavMesh(Vector3 a, Vector3 b)
        {
            if (NavMesh.SamplePosition(a, out NavMeshHit onMesh, 0.6f, NavMesh.AllAreas)) a = onMesh.position;
            if (!NavMesh.Raycast(a, b, out NavMeshHit hit, NavMesh.AllAreas)) return b;
            Vector3 dir = (b - a).normalized;
            return hit.position - dir * radius;
        }

        private IEnumerator WalkTo(Vector3 target)
        {
            _walking = true;
            target.y = transform.position.y;
            while ((target - transform.position).sqrMagnitude > 0.0004f)
            {
                if (keepAwayFrom)
                {
                    Vector3 toOther = keepAwayFrom.position - transform.position;
                    toOther.y = 0f;
                    // Only stop when walking towards it (walking away must stay possible)
                    if (toOther.magnitude < keepDistance && Vector3.Dot(toOther, target - transform.position) > 0f) break;
                }
                Vector3 dir = target - transform.position;
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(dir.normalized), 8f * Time.deltaTime);
                transform.position = Vector3.MoveTowards(transform.position, target, walkSpeed * Time.deltaTime);
                yield return null;
            }
            _walking = false;
        }

        private void Update()
        {
            // Simple walk cycle: legs and arms swing in opposition
            _walkPhase = _walking ? _walkPhase + Time.deltaTime * walkSpeed * 7f : Mathf.Lerp(_walkPhase, 0f, 5f * Time.deltaTime);
            float a = _walking ? Mathf.Sin(_walkPhase) * 28f : 0f;
            if (_legL) _legL.localRotation = Quaternion.Euler(a, 0, 0);
            if (_legR) _legR.localRotation = Quaternion.Euler(-a, 0, 0);
            if (_armL) _armL.localRotation = Quaternion.Euler(-a * 0.8f, 0, 0);
            if (_armR) _armR.localRotation = Quaternion.Euler(a * 0.8f, 0, 0);
        }
    }
}
