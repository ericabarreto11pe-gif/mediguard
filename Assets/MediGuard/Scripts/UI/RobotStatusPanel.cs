using System.Collections.Generic;
using MediGuard.Core;
using MediGuard.Network;
using MediGuard.Robot;
using UnityEngine;
using UnityEngine.UI;

namespace MediGuard.UI
{
    /// <summary>
    /// PANEL 3 — Robot / QNX supervision.
    /// State machine, telemetry (battery, speed, position, gripper load), QNX link status
    /// (connection, latency, watchdog heartbeat) and the live event log.
    /// </summary>
    public class RobotStatusPanel : HudPanel
    {
        private const float LogLineHeight = 13.5f;

        private readonly Dictionary<RobotState, Image> _stateChips = new();
        private Text _stateInfo;
        private Image _batteryFill;
        private Text _battery, _speed, _position, _load;
        private Image _qnxChip;
        private Text _qnxEndpoint, _latency, _heartbeat, _decision, _ctrl;
        private InputField _hostInput, _portInput;
        private Image _latencyFill, _hbDot;
        private Text _logText;
        private readonly System.Text.StringBuilder _sb = new();
        private long _lastHbCount;
        private float _hbFlash;

        protected override void OnBuild(RectTransform root)
        {
            var bg = UIFactory.Panel("RobotStatusPanel", root, Pal.Bg);
            UIFactory.Stretch(bg.rectTransform);
            UIFactory.VLayout(bg, 8, 14, 14, 12, 12);

            Header(bg.transform, "ROBOT  /  QNX", "Real-time supervision of the digital twin", Pal.Accent);

            // ---- State machine: 2 rows of 4 chips
            var sm = UIFactory.Card(bg.transform, "STATE MACHINE", out _, 5);
            var states = (RobotState[])System.Enum.GetValues(typeof(RobotState));
            for (int r = 0; r < 2; r++)
            {
                var row = UIFactory.Rect("States_" + r, sm);
                UIFactory.Size(row, 24);
                UIFactory.HLayout(row, 4);
                for (int i = r * 4; i < r * 4 + 4 && i < states.Length; i++)
                    _stateChips[states[i]] = Chip(row, states[i].ToString(), Pal.CardHi, 10);
            }
            _stateInfo = UIFactory.Label(sm, "", 12, Pal.Text);
            UIFactory.Size(_stateInfo, 34);
            _stateInfo.verticalOverflow = VerticalWrapMode.Overflow;

            // ---- Telemetry
            var tel = UIFactory.Card(bg.transform, "TELEMETRY", out _, 3);
            var batRow = UIFactory.Rect("BatteryRow", tel);
            UIFactory.Size(batRow, 18);
            UIFactory.HLayout(batRow, 8, 0, false).childAlignment = TextAnchor.MiddleLeft;
            var bl = UIFactory.Label(batRow, "Battery", 13, Pal.Muted);
            UIFactory.Size(bl, -1, 70, 0);
            var barHolder = UIFactory.Rect("BarHolder", batRow);
            UIFactory.Size(barHolder, -1, -1, 1);
            UIFactory.VLayout(barHolder, 0, 0, 0, 4, 4);
            _batteryFill = UIFactory.Bar(barHolder, Pal.Green, 10);
            _battery = UIFactory.Label(batRow, "-", 13, Pal.Text, TextAnchor.MiddleRight, FontStyle.Bold);
            UIFactory.Size(_battery, -1, 48, 0);
            _speed = KeyValue(tel, "Speed", "-", 12);
            _position = KeyValue(tel, "Position (x, z)  /  heading", "-", 12);
            _load = KeyValue(tel, "Gripper load", "-", 12);

            // ---- QNX link
            var qnx = UIFactory.Card(bg.transform, "QNX LINK", out _, 3);
            var stRow = UIFactory.Rect("StatusRow", qnx);
            UIFactory.Size(stRow, 22);
            UIFactory.HLayout(stRow, 8, 0, false);
            _qnxChip = Chip(stRow, "OFFLINE", Pal.Red, 11);
            UIFactory.Size(_qnxChip, 22, 120, 0);
            _qnxEndpoint = UIFactory.Label(stRow, "-", 12, Pal.Muted, TextAnchor.MiddleRight);
            UIFactory.Size(_qnxEndpoint, -1, -1, 1);
            // Endpoint editing: IP / port + connect to the real target, or switch to the simulator
            var epRow = UIFactory.Rect("EndpointRow", qnx);
            UIFactory.Size(epRow, 26);
            UIFactory.HLayout(epRow, 5, 0, false);
            _hostInput = UIFactory.Input(epRow, QnxLinkState.Host, 12, "HostInput");
            UIFactory.Size(_hostInput, -1, -1, 1);
            _portInput = UIFactory.Input(epRow, QnxLinkState.Port.ToString(), 12, "PortInput");
            _portInput.contentType = InputField.ContentType.IntegerNumber;
            UIFactory.Size(_portInput, -1, 62, 0);
            var connect = UIFactory.Button(epRow, "CONNECT", Pal.Accent, Color.white, 11, ConnectClicked);
            UIFactory.Size(connect, -1, 78, 0);
            var sim = UIFactory.Button(epRow, "SIM", Pal.Blue, Pal.Dark, 11, () => { if (QnxLink.Instance) QnxLink.Instance.UseSimulation(); });
            UIFactory.Size(sim, -1, 46, 0);

            _ctrl = KeyValue(qnx, "QNX controller", "-", 12);
            _latency = KeyValue(qnx, $"Heartbeat interval (watchdog {QnxLinkState.WatchdogMs:0} ms)", "-", 12);
            var latHolder = UIFactory.Rect("LatencyBar", qnx);
            UIFactory.Size(latHolder, 8);
            UIFactory.VLayout(latHolder, 0, 0, 0, 0, 0);
            _latencyFill = UIFactory.Bar(latHolder, Pal.Green, 8);
            var hbRow = UIFactory.Rect("HeartbeatRow", qnx);
            UIFactory.Size(hbRow, 18);
            UIFactory.HLayout(hbRow, 8, 0, false).childAlignment = TextAnchor.MiddleLeft;
            var hbHolder = UIFactory.Rect("DotHolder", hbRow);
            UIFactory.Size(hbHolder, 18, 18, 0);
            _hbDot = UIFactory.Panel("HeartbeatDot", hbHolder, Pal.Muted);
            _hbDot.rectTransform.anchorMin = _hbDot.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            _hbDot.rectTransform.sizeDelta = new Vector2(12, 12);
            _heartbeat = UIFactory.Label(hbRow, "-", 13, Pal.Text);
            UIFactory.Size(_heartbeat, -1, -1, 1);
            _decision = UIFactory.Label(qnx, "", 12, Pal.Muted, TextAnchor.MiddleLeft, FontStyle.Normal, "Decision");
            UIFactory.Size(_decision, 17);

            // ---- Event log (takes the remaining height)
            var log = UIFactory.Card(bg.transform, "EVENT LOG", out _, 1);
            UIFactory.Size(log, -1, -1, -1, 1);
            log.gameObject.AddComponent<RectMask2D>();   // never draw outside the card
            // A single text block filling the remaining height; Refresh() only writes the lines that fit.
            _logText = UIFactory.Label(log, "", 11, Pal.Text, TextAnchor.UpperLeft, FontStyle.Normal, "LogText");
            _logText.horizontalOverflow = HorizontalWrapMode.Overflow;
            _logText.verticalOverflow = VerticalWrapMode.Truncate;
            _logText.lineSpacing = 1.05f;
            UIFactory.Size(_logText, 0, -1, -1, 1);   // preferred 0 + flexible: fills the space left, never grows
        }

        protected override void Update()
        {
            base.Update();
            if (!Built) return;
            // Heartbeat dot flashes on every heartbeat (evaluated every frame)
            if (QnxLinkState.HeartbeatsReceived != _lastHbCount)
            {
                _lastHbCount = QnxLinkState.HeartbeatsReceived;
                _hbFlash = 1f;
            }
            _hbFlash = Mathf.MoveTowards(_hbFlash, 0f, Time.unscaledDeltaTime * 8f);
            var baseCol = QnxLinkState.IsLinked ? Pal.Green : Pal.Muted;
            _hbDot.color = Color.Lerp(baseCol * 0.45f + new Color(0, 0, 0, 0.55f), Color.white, _hbFlash);
        }

        protected override void Refresh()
        {
            var r = Robot;
            if (r)
            {
                // State machine
                foreach (var kv in _stateChips)
                {
                    bool cur = kv.Key == r.State;
                    bool prev = r.State == RobotState.SAFE_STOP && kv.Key == r.StateBeforeSafeStop;
                    kv.Value.color = cur ? StateColor(kv.Key) : prev ? new Color(0.45f, 0.3f, 0.1f) : Pal.CardHi;
                    var l = kv.Value.GetComponentInChildren<Text>();
                    l.color = cur ? Pal.Dark : Pal.Muted;
                }
                float inState = Time.time - r.StateEnterTime;
                _stateInfo.text = r.State == RobotState.SAFE_STOP
                    ? $"<color=#{UIFactory.Hex(Pal.Red)}><b>SAFE_STOP by {r.SafeStopSource}</b></color> ({inState:0.0} s)\n{r.SafeStopReason}"
                    : $"{FriendlyState(r.State)}  -  {inState:0.0} s" +
                      (r.CurrentMission != null ? $"\nMission {r.CurrentMission.missionId}: {r.CurrentMission.medication} -> {r.CurrentMission.patientId}" : "");

                // Telemetry
                float bat = r.battery / 100f;
                UIFactory.SetBar(_batteryFill, bat, bat > 0.3f ? Pal.Green : bat > 0.15f ? Pal.Orange : Pal.Red);
                _battery.text = $"{r.battery:0}%";
                _speed.text = $"{r.Speed:0.00} m/s";
                _position.text = $"{r.Position.x:0.00} , {r.Position.z:0.00} m  /  {r.HeadingDeg:0} deg";
                var held = r.arm ? r.arm.HeldBox : null;
                string stuck = r.arm && r.arm.LoadSensorStuck ? "  <color=#E5484D>STUCK</color>" : "";
                _load.text = held ? $"{r.LoadGrams:0.0} g  ({held.boxId}){stuck}" : $"{r.LoadGrams:0.0} g  (empty){stuck}";
            }

            // QNX link
            (string label, Color col) = QnxLinkState.Mode switch
            {
                QnxMode.Connected  => ("CONNECTED", Pal.Green),
                QnxMode.Simulation => ("SIMULATION", Pal.Blue),
                QnxMode.Connecting => ("CONNECTING", Pal.Orange),
                _                  => ("OFFLINE", Pal.Red)
            };
            SetChip(_qnxChip, label, col);
            _qnxEndpoint.text = QnxLinkState.Mode == QnxMode.Simulation ? "built-in QNX simulator"
                                                                         : $"{QnxLinkState.Host}:{QnxLinkState.Port}";
            string cs = QnxLinkState.CtrlState;
            Color csCol = cs switch { "ACTIVE" => Pal.Green, "WARNING" or "RECOVERY" or "STARTING" => Pal.Orange, "" => Pal.Muted, _ => Pal.Red };
            string rule = string.IsNullOrEmpty(QnxLinkState.HoldRule) ? "" : $" [{QnxLinkState.HoldRule}]";
            _ctrl.text = string.IsNullOrEmpty(cs) ? "-"
                : $"<color=#{UIFactory.Hex(csCol)}>{cs}{rule}</color>  speed {QnxLinkState.SpeedLimit * 100f:0}%";
            float lat = QnxLinkState.LatencyMs;
            float limit = QnxLinkState.WatchdogMs;
            bool linked = QnxLinkState.IsLinked;
            _latency.text = linked ? $"{lat:0.0} ms" : "-";
            UIFactory.SetBar(_latencyFill, linked ? lat / limit : 0f,
                             lat < limit * 0.4f ? Pal.Green : lat < limit * 0.8f ? Pal.Orange : Pal.Red);
            _decision.text = string.IsNullOrEmpty(QnxLinkState.LastDecision)
                ? "Last QNX decision: -"
                : $"Last QNX decision: <color=#{UIFactory.Hex(Pal.Blue)}><b>{QnxLinkState.LastDecision}</b></color> in <b>{QnxLinkState.LastDecisionMs:0.0} ms</b>";
            float silence = QnxLinkState.SilenceMs;
            _heartbeat.text = linked
                ? $"Heartbeat  #{QnxLinkState.HeartbeatsReceived}   last {silence:0} ms ago"
                : "Heartbeat  -  no QNX link";

            // Event log: as many of the latest entries as fit in the card (latest at the bottom)
            var entries = EventLog.Entries;
            int fit = Mathf.Max(1, Mathf.FloorToInt(_logText.rectTransform.rect.height / LogLineHeight));
            int start = Mathf.Max(0, entries.Count - fit);
            _sb.Clear();
            for (int idx = start; idx < entries.Count; idx++)
            {
                var e = entries[idx];
                Color c = e.level switch
                {
                    LogLevel.Error => Pal.Red,
                    LogLevel.Warning => Pal.Orange,
                    LogLevel.Success => Pal.Green,
                    _ => Pal.Text
                };
                if (_sb.Length > 0) _sb.Append('\n');
                _sb.Append($"<color=#{UIFactory.Hex(Pal.Muted)}>{e.time:HH:mm:ss}</color> ")
                   .Append($"<color=#{UIFactory.Hex(SourceColor(e.source))}><b>{e.source}</b></color> ")
                   .Append($"<color=#{UIFactory.Hex(c)}>{e.message}</color>");
            }
            _logText.text = _sb.ToString();
        }

        private void ConnectClicked()
        {
            var link = QnxLink.Instance;
            if (!link) return;
            int.TryParse(_portInput.text, out int port);
            link.UseRealTarget(_hostInput.text, port > 0 ? port : QnxLinkState.Port);
        }

        private static Color SourceColor(string source) => source switch
        {
            "QNX" => Pal.Blue,
            "WATCHDOG" => Pal.Red,
            "UNITY" => Pal.Muted,
            "ROBOT" => Pal.Accent,
            "NURSE" => new Color(0.75f, 0.6f, 1f),
            "PATIENT" => new Color(1f, 0.75f, 0.45f),
            "VITALS" => Pal.Red,
            "FAULT" => Pal.Orange,
            _ => Pal.Muted
        };
    }
}
