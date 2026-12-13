// MediGuard - touches de démo quand Unity est piloté par la VRAIE VM QNX
// (MessageDispatcher.mode = Qnx). En mode Simulation, SimulationMode gère déjà ces touches.
//   M : demander une livraison (QNX valide la mission puis envoie LOAD, MOVE_PATH, RELEASE...)
//   G : le personnel a remis le colis dans la pince (recovery_action RESECURE_PAYLOAD)
//   B : reprise en abandonnant la mission et retour à la base (recovery_request ABORT_RETURN)
using UnityEngine;

namespace MediGuard.Communication
{
    public class QnxMissionKeys : MonoBehaviour
    {
        public MessageDispatcher dispatcher;
        [Tooltip("Point de livraison (chambre). Vide = (32, 16.5) comme dans PROTOCOL.md.")]
        public Transform destination;
        [Tooltip("Point de retour. Vide = position du robot au début de la mission.")]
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
            // Reprend les points déjà réglés sur SimulationMode s'il y en a.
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
            Debug.Log("[MediGuard] Mission demandée à QNX");
        }

        public void Resecure() =>
            dispatcher.SendRequest("recovery_action", operatorName, ("action", "RESECURE_PAYLOAD"));

        public void AbortAndReturn() =>
            dispatcher.SendRequest("recovery_request", operatorName, ("decision", "ABORT_RETURN"), ("confirmed", true));
    }
}
