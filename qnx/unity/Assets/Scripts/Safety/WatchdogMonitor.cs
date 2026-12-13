// MediGuard - Unity-side watchdog on the QNX link.
//
// If nothing arrives from QNX for longer than linkTimeout (250 ms by default,
// as in the shared protocol), the robot freezes itself immediately, without
// waiting for any command. QNX does the same on its side when Unity stops
// sending telemetry, so either side failing leads to a safe state.
using MediGuard.Communication;
using UnityEngine;

namespace MediGuard.Safety
{
    [DefaultExecutionOrder(-150)]
    public class WatchdogMonitor : MonoBehaviour
    {
        public MessageDispatcher dispatcher;
        public SafetyManager safety;

        [Tooltip("Seconds without any QNX message before the robot freezes.")]
        public float linkTimeout = 0.25f;

        [Tooltip("Ignore the first seconds after start-up for logging only (the robot stays frozen anyway).")]
        public float startupGrace = 2f;

        /// <summary>Exposed for robot_telemetry.local_watchdog.</summary>
        public bool Tripped { get; private set; } = true;
        public string LastReason { get; private set; } = "Waiting for QNX connection";

        private void Awake()
        {
            if (dispatcher == null) dispatcher = FindFirstObjectByType<MessageDispatcher>();
            if (safety == null) safety = FindFirstObjectByType<SafetyManager>();
        }

        private void Update()
        {
            if (dispatcher == null || safety == null) return;

            bool connected = dispatcher.Link != null && dispatcher.Link.IsConnected;
            float age = dispatcher.SecondsSinceLastMessage;
            bool healthy = connected && age <= linkTimeout;

            if (!healthy)
            {
                if (!connected)
                    LastReason = dispatcher.HasReceivedAnything ? "QNX connection lost" : "Waiting for QNX connection";
                else
                    LastReason = dispatcher.HasReceivedAnything
                        ? $"Communication timeout (no QNX message for {age * 1000f:F0} ms)"
                        : "Connected, waiting for first QNX message";

                if (!Tripped && Time.unscaledTime > startupGrace)
                    Debug.LogWarning("[MediGuard] Watchdog: " + LastReason + " -> SAFE_HOLD");
            }

            Tripped = !healthy;
            safety.SetLinkHealthy(healthy, LastReason);
        }
    }
}
