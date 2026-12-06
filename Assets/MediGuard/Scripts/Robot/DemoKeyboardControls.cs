using MediGuard.Core;
using MediGuard.Network;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MediGuard.Robot
{
    /// <summary>
    /// Keyboard shortcuts + clickable buttons to test the robot without the full UI (demo rehearsal):
    ///   M = mission (Paracetamol 1g -> DUPONT Martin)   S = SAFE_STOP   R = resume
    ///   X = abort mission                               1/2/3 = animation speed x1 / x2 / x4
    /// Keyboard input requires the Game View to have focus (click inside it first);
    /// the on-screen buttons always work.
    /// </summary>
    public class DemoKeyboardControls : MonoBehaviour
    {
        public MediGuardRobot robot;
        public bool showOverlay = true;

        private void Update()
        {
            var kb = Keyboard.current;
            if (kb == null || !robot) return;

            if (kb.mKey.wasPressedThisFrame) DoMission();
            if (kb.sKey.wasPressedThisFrame) DoSafeStop();
            if (kb.rKey.wasPressedThisFrame) QnxLink.RequestResume("NURSE");
            if (kb.xKey.wasPressedThisFrame) QnxLink.RequestAbort("NURSE");
            if (kb.digit1Key.wasPressedThisFrame) robot.animSpeed = 1f;
            if (kb.digit2Key.wasPressedThisFrame) robot.animSpeed = 2f;
            if (kb.digit3Key.wasPressedThisFrame) robot.animSpeed = 4f;
        }

        private void DoMission() => QnxLink.RequestMission(new MissionRequest
        {
            patientId = "P-012", boxId = "MED-001", medication = "PARACETAMOL 1g",
            dose = "1 tab - 08:00", requestedBy = "NURSE"
        });

        private void DoSafeStop() => QnxLink.EmergencyStop("NURSE", "Emergency stop (test)");

        private void OnGUI()
        {
            if (!showOverlay || !robot) return;
            GUILayout.BeginArea(new Rect(10, 10, 430, 240), GUI.skin.box);
            // Clickable buttons: work even if the keyboard is not captured by the Game View
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Mission")) DoMission();
            if (GUILayout.Button("Safe stop")) DoSafeStop();
            if (GUILayout.Button("Resume")) QnxLink.RequestResume("NURSE");
            if (GUILayout.Button("Abort")) QnxLink.RequestAbort("NURSE");
            if (GUILayout.Button($"x{robot.animSpeed:0}")) robot.animSpeed = robot.animSpeed >= 4f ? 1f : robot.animSpeed * 2f;
            GUILayout.EndHorizontal();
            GUILayout.Label($"<b>MediGuard</b>  state: <b>{robot.State}</b>   battery {robot.battery:0}%",
                            new GUIStyle(GUI.skin.label) { richText = true });
            GUILayout.Label($"Speed {robot.Speed:0.00} m/s   Gripper load {robot.LoadGrams:0.0} g");
            if (robot.State == RobotState.SAFE_STOP) GUILayout.Label($"Reason: {robot.SafeStopReason}");
            var log = EventLog.Entries;
            for (int i = Mathf.Max(0, log.Count - 3); i < log.Count; i++) GUILayout.Label(log[i].ToString());
            GUILayout.Label("[M] mission  [S] safe stop  [R] resume  [X] abort  [1/2/3] speed");
            GUILayout.EndArea();
        }
    }
}
