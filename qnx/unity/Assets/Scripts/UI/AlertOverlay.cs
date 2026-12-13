// MediGuard - full-screen red alert shown while the robot is in SAFE_HOLD
// or EMERGENCY_STOP, with the reason and the resume controls.
//
// Resume never unlocks the robot directly: it sends a recovery_request,
// QNX runs its checks and answers with a verdict (shown here).
// Put it on the Canvas; overlayRoot is a full-screen Panel, disabled by default.
using MediGuard.Safety;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MediGuard.UI
{
    public class AlertOverlay : MonoBehaviour
    {
        public SafetyManager safety;
        public EmergencyStop emergencyStop;

        [Header("SAFE_HOLD / EMERGENCY_STOP overlay")]
        [Tooltip("Full-screen Panel (Image) shown while the robot is held.")]
        public GameObject overlayRoot;
        public Image overlayBackground;
        public TMP_Text titleText;
        public TMP_Text reasonText;
        public TMP_Text verdictText;
        public Button resumeButton;
        public Button abortReturnButton;

        [Header("WARNING banner (optional)")]
        public GameObject warningBanner;
        public TMP_Text warningText;

        [Header("Always-visible emergency stop button (optional)")]
        public Button emergencyStopButton;

        [Header("Look")]
        public Color holdColor = new Color(0.75f, 0.08f, 0.1f, 0.55f);
        public Color estopColor = new Color(0.55f, 0f, 0f, 0.7f);
        public float pulseSpeed = 4f;

        private void Awake()
        {
            if (safety == null) safety = FindFirstObjectByType<SafetyManager>();
            if (emergencyStop == null) emergencyStop = FindFirstObjectByType<EmergencyStop>();
            if (resumeButton != null) resumeButton.onClick.AddListener(() => safety.RequestResume("RESUME"));
            if (abortReturnButton != null) abortReturnButton.onClick.AddListener(() => safety.RequestResume("ABORT_RETURN"));
            if (emergencyStopButton != null) emergencyStopButton.onClick.AddListener(() => safety.TriggerEmergencyStop("UI button"));
        }

        private void OnEnable()
        {
            if (safety == null) return;
            safety.OnStateChanged += HandleState;
            safety.OnVerdictReceived += HandleVerdict;
            HandleState(safety.State, safety.Reason);
        }

        private void OnDisable()
        {
            if (safety == null) return;
            safety.OnStateChanged -= HandleState;
            safety.OnVerdictReceived -= HandleVerdict;
        }

        private void HandleState(RobotState state, string reason)
        {
            bool held = state == RobotState.SAFE_HOLD || state == RobotState.EMERGENCY_STOP;
            if (overlayRoot != null) overlayRoot.SetActive(held);
            if (held)
            {
                if (titleText != null) titleText.text = state == RobotState.EMERGENCY_STOP ? "EMERGENCY STOP" : "SAFE HOLD - ROBOT STOPPED";
                if (reasonText != null) reasonText.text = "Reason: " + reason;
                if (verdictText != null) verdictText.text = "Resume requires explicit authorization (R or Resume button). QNX checks the conditions.";
            }

            bool warning = state == RobotState.WARNING;
            if (warningBanner != null) warningBanner.SetActive(warning);
            if (warning && warningText != null) warningText.text = "WARNING: " + reason;
        }

        private void HandleVerdict(bool accepted, string text)
        {
            if (verdictText == null) return;
            verdictText.text = text;
            verdictText.color = accepted ? new Color(0.6f, 1f, 0.7f) : Color.white;
        }

        private void Update()
        {
            if (overlayBackground == null || overlayRoot == null || !overlayRoot.activeSelf || safety == null) return;
            Color c = safety.State == RobotState.EMERGENCY_STOP ? estopColor : holdColor;
            float pulse = 0.75f + 0.25f * Mathf.Sin(Time.unscaledTime * pulseSpeed);
            c.a *= pulse;
            overlayBackground.color = c;
        }
    }
}
