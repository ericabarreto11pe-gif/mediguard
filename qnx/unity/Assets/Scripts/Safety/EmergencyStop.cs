// MediGuard - local emergency stop and operator keys.
//
// Esc            : EMERGENCY STOP (immediate local freeze + emergency_stop request to QNX)
// H              : operator hold   (local freeze + operator_hold request to QNX)
// R              : request resume  (recovery_request RESUME; QNX checks S1-S6 and decides)
// The public methods can also be wired to UI Buttons (OnClick).
using UnityEngine;

namespace MediGuard.Safety
{
    public class EmergencyStop : MonoBehaviour
    {
        public SafetyManager safety;

        [Header("Keys")]
        public KeyCode emergencyStopKey = KeyCode.Escape;
        public KeyCode operatorHoldKey = KeyCode.H;
        public KeyCode resumeRequestKey = KeyCode.R;

        private void Awake()
        {
            if (safety == null) safety = FindFirstObjectByType<SafetyManager>();
        }

        private void Update()
        {
            if (safety == null) return;
            if (Input.GetKeyDown(emergencyStopKey)) PressEmergencyStop();
            if (Input.GetKeyDown(operatorHoldKey)) PressOperatorHold();
            if (Input.GetKeyDown(resumeRequestKey)) PressResume();
        }

        public void PressEmergencyStop() => safety.TriggerEmergencyStop("Unity station");
        public void PressOperatorHold() => safety.RequestOperatorHold();
        public void PressResume() => safety.RequestResume("RESUME");
        public void PressAbortAndReturn() => safety.RequestResume("ABORT_RETURN");
    }
}
