using System.Collections.Generic;
using UnityEngine;

namespace MediGuard.Network
{
    public enum QnxMode
    {
        Offline,     // no link and simulation disabled
        Connecting,  // TCP connection attempt in progress
        Connected,   // real QNX target connected
        Simulation   // built-in QNX simulator (demo without network)
    }

    /// <summary>
    /// Shared, read-only view of the QNX link status, written by the network client (phase 4)
    /// and read by the UI panels. Static so panels do not depend on the client implementation.
    /// </summary>
    public static class QnxLinkState
    {
        public static QnxMode Mode = QnxMode.Offline;
        public static string Host = "10.228.190.155";
        public static int Port = 9090;

        /// <summary>Last measured round-trip latency Unity -> QNX -> Unity (ms).</summary>
        public static float LatencyMs;
        /// <summary>Unity local watchdog: no QNX heartbeat for this long freezes the robot (ms).</summary>
        public static float WatchdogMs = 250f;

        public static long HeartbeatsSent;
        public static long HeartbeatsReceived;
        /// <summary>Time.realtimeSinceStartup of the last message received from QNX.</summary>
        public static float LastRxTime = -1f;

        /// <summary>Recent latency samples (ms) for the real-time chart (phase 5).</summary>
        public static readonly List<float> LatencyHistory = new();
        public const int HistoryLength = 200;

        /// <summary>Last decision taken by QNX (shown in the UI with its reaction time).</summary>
        public static string LastDecision = "";
        public static float LastDecisionMs;

        // ---- QNX safety controller (MediGuard Shared Protocol v1, "controller_state")
        /// <summary>STARTING, ACTIVE, WARNING, SAFE_HOLD, EMERGENCY_STOP, RECOVERY ("" = unknown).</summary>
        public static string CtrlState = "";
        public static string HoldReason = "";
        public static string HoldRule = "";
        /// <summary>Speed factor imposed by QNX (0..1).</summary>
        public static float SpeedLimit = 1f;
        public static string PayloadStatus = "NONE";
        public static string PayloadSeverity = "NORMAL";
        public static string ActiveMissionId = "";
        /// <summary>True while Unity froze itself because QNX heartbeats stopped (local watchdog).</summary>
        public static bool LocalWatchdog;

        public static float SilenceMs =>
            LastRxTime < 0f ? float.PositiveInfinity : (Time.realtimeSinceStartup - LastRxTime) * 1000f;

        public static bool IsLinked => Mode == QnxMode.Connected || Mode == QnxMode.Simulation;

        public static void PushLatency(float ms)
        {
            LatencyMs = ms;
            LatencyHistory.Add(ms);
            if (LatencyHistory.Count > HistoryLength) LatencyHistory.RemoveAt(0);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Mode = QnxMode.Offline;
            LatencyMs = 0f;
            HeartbeatsSent = HeartbeatsReceived = 0;
            LastRxTime = -1f;
            LatencyHistory.Clear();
            LastDecision = "";
            LastDecisionMs = 0f;
            CtrlState = HoldReason = HoldRule = ActiveMissionId = "";
            SpeedLimit = 1f;
            PayloadStatus = "NONE";
            PayloadSeverity = "NORMAL";
            LocalWatchdog = false;
        }
    }
}
