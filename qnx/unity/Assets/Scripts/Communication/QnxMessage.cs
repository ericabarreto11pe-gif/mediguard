// MediGuard - protocol messages exchanged between Unity and the QNX safety
// controller (directly, or through the Node.js bridge).
//
// Transport: TCP, newline-delimited JSON (one object per line).
// Envelope : {"v":1, "type":"...", "t_ms":123, "src":"unity", ...fields}
//
// All message and field names live in Protocol below, so that aligning with
// the shared spec (mediguard/protocol/PROTOCOL.md) only touches this file.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace MediGuard.Communication
{
    public static class Protocol
    {
        public const int Version = 1;
        public const string Source = "unity";

        // ---- QNX / bridge -> Unity
        public const string Heartbeat = "heartbeat";
        // {ctrl_state, hold_reason, hold_rule, speed_limit, payload_status, payload_severity, active_mission_id}
        public const string ControllerState = "controller_state";
        public const string RobotCommand = "robot_command";     // {id, command, path?, purpose?, factor?}
        public const string Verdict = "verdict";                // {id, request, accepted, rule, reason}
        public const string FaultApply = "fault_apply";         // {fault, active}
        // Forwarded by QNX for the Unity dashboard (PROTOCOL.md §6 fields):
        public const string Alert = "alert";                    // {alert_id, severity, code, title, message, active, acked}
        public const string MissionUpdate = "mission_update";   // {mission:{mission_id, item, room, patient_name, status, ...}}
        public const string EventLog = "event";                 // {seq, level INFO|WARNING|CRITICAL|SUCCESS, src, msg}
        // Simulation-only extra (not in PROTOCOL.md v1):
        public const string PatientVitals = "patient_vitals";   // {hr, spo2, sys, dia, temp_c, alert}


        // ---- Unity -> QNX / bridge
        public const string Hello = "hello";
        public const string RobotTelemetry = "robot_telemetry";
        public const string PayloadTelemetry = "payload_telemetry";
        public const string Obstacle = "obstacle";
        public const string Ack = "ack";                          // {id} optional, ignored by QNX
        // Operator requests (same messages as the React Command Center, src "unity"),
        // each with an "id" and answered by a "verdict".
        public const string ReqEmergencyStop = "emergency_stop";  // {id, operator}
        public const string ReqOperatorHold = "operator_hold";    // {id, operator}
        public const string ReqRecovery = "recovery_request";     // {id, decision: RESUME | ABORT_RETURN, operator, confirmed}

        // ---- robot_command.command values
        public const string CmdLoad = "LOAD";
        public const string CmdMovePath = "MOVE_PATH";
        public const string CmdSetSpeedLimit = "SET_SPEED_LIMIT";
        public const string CmdPause = "PAUSE";
        public const string CmdHold = "HOLD";
        public const string CmdResume = "RESUME";
        public const string CmdRelease = "RELEASE";
        public const string CmdRegrip = "REGRIP";
        public const string CmdClearPayload = "CLEAR_PAYLOAD";
        public const string CmdEmergencyStop = "EMERGENCY_STOP";

        // ---- robot_telemetry values
        public const string ArmStowed = "STOWED";
        public const string ArmActive = "ACTIVE";
        public const string ActionLoad = "LOAD";
        public const string ActionRelease = "RELEASE";
        public const string ActionArrived = "ARRIVED";
        public const string ActionArrivedHome = "ARRIVED_HOME";

        // ---- controller (QNX) safety states
        public const string StStarting = "STARTING";
        public const string StActive = "ACTIVE";
        public const string StWarning = "WARNING";
        public const string StSafeHold = "SAFE_HOLD";
        public const string StEmergencyStop = "EMERGENCY_STOP";
        public const string StRecovery = "RECOVERY";

        // ---- physical faults applied in Unity (fault_apply.fault)
        public const string FaultPackageUnstable = "PACKAGE_UNSTABLE";
        public const string FaultPackageDrop = "PACKAGE_DROP";
        public const string FaultPackageLost = "PACKAGE_LOST";
        public const string FaultSensorFreeze = "SENSOR_FREEZE";
        public const string FaultObstacle = "OBSTACLE";
        public const string FaultUnityCrash = "UNITY_CRASH";
        public const string FaultCommLoss = "COMM_LOSS"; // normally done by the bridge
    }

    /// <summary>
    /// A received (or outgoing) protocol message: a thin wrapper around the
    /// parsed JSON object with typed, default-safe accessors.
    /// </summary>
    public sealed class QnxMessage
    {
        public readonly Dictionary<string, object> Fields;
        public string Type => Str("type");
        public long TimeMs => (long)Num("t_ms");

        public QnxMessage(Dictionary<string, object> fields)
        {
            Fields = fields ?? new Dictionary<string, object>();
        }

        public static bool TryParse(string line, out QnxMessage msg, out string error)
        {
            msg = null;
            error = null;
            try
            {
                if (MiniJson.Parse(line) is Dictionary<string, object> d && d.ContainsKey("type"))
                {
                    msg = new QnxMessage(d);
                    return true;
                }
                error = "not a JSON object with a \"type\" field";
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            return false;
        }

        public bool Has(string key) => Fields.ContainsKey(key) && Fields[key] != null;

        public string Str(string key, string def = "")
        {
            return Fields.TryGetValue(key, out var v) && v != null ? v.ToString() : def;
        }

        public double Num(string key, double def = 0)
        {
            if (!Fields.TryGetValue(key, out var v) || v == null) return def;
            if (v is double d) return d;
            if (v is bool b) return b ? 1 : 0;
            return double.TryParse(v.ToString(), System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : def;
        }

        public float F(string key, float def = 0f) => (float)Num(key, def);

        public bool Bool(string key, bool def = false)
        {
            if (!Fields.TryGetValue(key, out var v) || v == null) return def;
            if (v is bool b) return b;
            if (v is double d) return d != 0;
            return def;
        }

        /// <summary>Reads "path":[[x,y],[x,y],...] (metres) as world points.</summary>
        public List<Vector2> Path(string key = "path")
        {
            var result = new List<Vector2>();
            if (!Fields.TryGetValue(key, out var v) || !(v is List<object> pts)) return result;
            foreach (var p in pts)
            {
                if (p is List<object> xy && xy.Count >= 2 && xy[0] is double x && xy[1] is double y)
                    result.Add(new Vector2((float)x, (float)y));
                else if (p is Dictionary<string, object> o && o.TryGetValue("x", out var ox) && o.TryGetValue("y", out var oy)
                         && ox is double dx && oy is double dy)
                    result.Add(new Vector2((float)dx, (float)dy));
            }
            return result;
        }

        /// <summary>Nested object as a message wrapper (e.g. mission_update.mission). Empty if missing.</summary>
        public QnxMessage Obj(string key) =>
            new QnxMessage(Fields.TryGetValue(key, out var v) ? v as Dictionary<string, object> : null);

        public string ToJson() => MiniJson.Serialize(Fields);

        public override string ToString() => ToJson();

        // ------------------------------------------------------------ builder
        /// <summary>Creates an outgoing message with the standard envelope.</summary>
        public static QnxMessage Create(string type)
        {
            var d = new Dictionary<string, object>
            {
                ["v"] = Protocol.Version,
                ["type"] = type,
                ["t_ms"] = NowMs(),
                ["src"] = Protocol.Source,
            };
            return new QnxMessage(d);
        }

        public QnxMessage With(string key, object value)
        {
            Fields[key] = value;
            return this;
        }

        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>Monotonic milliseconds since the application started (thread-safe).</summary>
        public static long NowMs() => Clock.ElapsedMilliseconds;
    }
}
