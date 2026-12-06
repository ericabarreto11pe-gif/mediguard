using System;
using System.Diagnostics;

namespace MediGuard.Network
{
    /// <summary>
    /// Envelope of every message received FROM QNX. JsonUtility fills only the fields present
    /// in the JSON line; the others keep their default values. See PROTOCOL_UNITY.md.
    /// </summary>
    [Serializable]
    public class QnxInbound
    {
        public string type = "";
        public long seq;
        public double t_unity_ms;     // echoed by heartbeat_ack (round-trip latency)
        public double t_qnx_ms;       // QNX monotonic clock (informative)
        public int cmd_id = -1;       // id of a command, to be acknowledged by Unity
        public int in_reply_to = -1;  // event_id / request_id this decision answers
        public string reason = "";
        public string mission_id = "";
        public string patient_id = "";
        public string box_id = "";
        public string medication = "";
        public string dose = "";
        public string requested_by = "";
    }

    /// <summary>
    /// Envelope of every message sent BY UNITY (used by the built-in QNX simulator to parse
    /// what Unity sends, exactly like the real QNX node does).
    /// </summary>
    [Serializable]
    public class UnityOutbound
    {
        public string type = "";
        public long seq;
        public double t_unity_ms;
        // telemetry
        public string state = "";
        public string mission_id = "";
        public float battery;
        public float speed;
        public float load_g;
        public string held_box = "";
        public float obstacle_m = 99f;
        public string safe_stop_source = "";
        public string vitals_alarm = "";
        // event
        public int event_id = -1;
        public string code = "";
        public string detail = "";
        // mission_request / operator
        public int request_id = -1;
        public string action = "";
        public string patient_id = "";
        public string box_id = "";
        public string medication = "";
        public string dose = "";
        public string requested_by = "";
        public string source = "";
    }

    /// <summary>Thread-safe monotonic clock in milliseconds (usable from network threads).</summary>
    public static class QnxClock
    {
        private static readonly Stopwatch _sw = Stopwatch.StartNew();
        public static double NowMs => _sw.Elapsed.TotalMilliseconds;
    }
}
