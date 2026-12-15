// MediGuard - demo keys when Unity is driven by the REAL QNX VM
// (MessageDispatcher.mode = Qnx). In Simulation mode, SimulationMode already handles these keys.
//   M: request a delivery (QNX validates the mission, then sends LOAD, MOVE_PATH, RELEASE...)
//   G: staff put the package back in the gripper (recovery_action RESECURE_PAYLOAD)
//   B: resume by aborting the mission and returning to the dock (recovery_request ABORT_RETURN)
using UnityEngine;

namespace MediGuard.Communication
{
    public class QnxMissionKeys : MonoBehaviour
    {
        public MessageDispatcher dispatcher;
        [Tooltip("Delivery point (room). Empty = (32, 16.5) as in PROTOCOL.md.")]
        public Transform destination;
        [Tooltip("Return point. Empty = robot position at the start of the mission.")]
        public Transform home;
        public string room = "204";
        public string item = "MedicalBox";
        public string operatorName = "unity-station";

        public KeyCode missionKey = KeyCode.M;
        public KeyCode resecureKey = KeyCode.G;
        public KeyCode abortReturnKey = KeyCode.B;

        private void Awake()
        {
            if (dispatcher == null) dispatcher = FindFirstObjectByType<MessageDispatcher>();
            // Reuse the points already set on SimulationMode, if any.
            var sim = FindFirstObjectByType<SimulationMode>(FindObjectsInactive.Include);
            if (sim != null)
            {
                if (destination == null) destination = sim.room204Point;
                if (home == null) home = sim.homePoint;
            }
        }

        private void Update()
        {
            if (dispatcher == null || dispatcher.mode != LinkMode.Qnx) return;
            if (Input.GetKeyDown(missionKey)) RequestMission();
            if (Input.GetKeyDown(resecureKey)) Resecure();
            if (Input.GetKeyDown(abortReturnKey)) AbortAndReturn();
        }

        public void RequestMission()
        {
            Vector2 t = destination != null ? (Vector2)destination.position : new Vector2(32f, 16.5f);
            var f = new System.Collections.Generic.List<(string, object)>
            {
                ("room", room), ("item", item), ("priority", "URGENT"),
                ("target_x", t.x), ("target_y", t.y),
            };
            if (home != null) { f.Add(("home_x", home.position.x)); f.Add(("home_y", home.position.y)); }
            dispatcher.SendRequest("mission_create", operatorName, f.ToArray());
            Debug.Log("[MediGuard] Mission requested from QNX");
        }

        public void Resecure() =>
            dispatcher.SendRequest("recovery_action", operatorName, ("action", "RESECURE_PAYLOAD"));

        public void AbortAndReturn() =>
            dispatcher.SendRequest("recovery_request", operatorName, ("decision", "ABORT_RETURN"), ("confirmed", true));
    }
}
