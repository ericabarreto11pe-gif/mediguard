using MediGuard.Faults;
using MediGuard.Network;
using MediGuard.Robot;
using UnityEngine;
using UnityEngine.UI;

namespace MediGuard.UI
{
    /// <summary>
    /// Real-time chart of the QNX response time against the 500 ms safety limit (log scale).
    /// One sample every 100 ms: the heartbeat round-trip latency, or — when QNX is silent for
    /// longer than one period — the current silence, so a link loss visibly crosses the red line.
    /// </summary>
    public class LatencyChart : MaskableGraphic
    {
        public const float MinMs = 1f, MaxMs = 2000f;
        public float limitMs => QnxLinkState.WatchdogMs;

        private const int N = 150;
        private readonly float[] _v = new float[N];
        private int _count, _head;
        private float _next;

        public float Last { get; private set; } = -1f;

        /// <summary>Normalised vertical position (0..1) of a value on the log axis.</summary>
        public static float Norm(float ms) =>
            Mathf.InverseLerp(Mathf.Log10(MinMs), Mathf.Log10(MaxMs), Mathf.Log10(Mathf.Clamp(ms, MinMs, MaxMs)));

        private void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.1f;
            float v = -1f;                                       // -1 = no link (gap in the curve)
            if (QnxLinkState.LastRxTime > 0f)
            {
                float silence = QnxLinkState.SilenceMs;
                v = silence > 150f ? silence : QnxLinkState.LatencyMs;
            }
            Last = v;
            _v[_head] = v;
            _head = (_head + 1) % N;
            _count = Mathf.Min(_count + 1, N);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            var r = GetPixelAdjustedRect();
            // Grid lines (1, 10, 100 ms) and the red safety limit
            foreach (float g in new[] { 1f, 10f, 100f, 1000f })
                HLine(vh, r, g, 1f, new Color(1f, 1f, 1f, 0.08f));
            HLine(vh, r, limitMs, 2.5f, new Color(0.95f, 0.25f, 0.25f, 0.95f));

            // Curve
            Vector2 prev = default;
            bool hasPrev = false;
            for (int i = 0; i < _count; i++)
            {
                int idx = (_head - _count + i + N) % N;
                float v = _v[idx];
                if (v < 0f) { hasPrev = false; continue; }
                var p = new Vector2(r.xMin + r.width * (N - _count + i) / (N - 1f), r.yMin + r.height * Norm(v));
                if (hasPrev)
                {
                    Color c = v < limitMs * 0.5f ? Pal.Green : v < limitMs ? Pal.Orange : Pal.Red;
                    Segment(vh, prev, p, 2f, c);
                }
                prev = p;
                hasPrev = true;
            }
        }

        private static void HLine(VertexHelper vh, Rect r, float ms, float th, Color c)
        {
            float y = r.yMin + r.height * Norm(ms);
            Segment(vh, new Vector2(r.xMin, y), new Vector2(r.xMax, y), th, c);
        }

        private static void Segment(VertexHelper vh, Vector2 a, Vector2 b, float th, Color c)
        {
            Vector2 n = (b - a).normalized;
            n = new Vector2(-n.y, n.x) * th * 0.5f;
            int i = vh.currentVertCount;
            var v = UIVertex.simpleVert;
            v.color = c;
            v.position = a - n; vh.AddVert(v);
            v.position = a + n; vh.AddVert(v);
            v.position = b + n; vh.AddVert(v);
            v.position = b - n; vh.AddVert(v);
            vh.AddTriangle(i, i + 1, i + 2);
            vh.AddTriangle(i, i + 2, i + 3);
        }
    }

    /// <summary>
    /// Bottom overlay of the 3D view: latency chart + double verification checklist + fault
    /// injection bar, and the "who decided, how fast" banner at the top of the view.
    /// </summary>
    public class DemoOverlay : HudPanel
    {
        private LatencyChart _chart;
        private Text _chartTitle;
        private readonly Text[] _checks = new Text[5];
        private Text _checksTitle;

        private CanvasGroup _banner;
        private Image _bannerBg;
        private Text _bannerTitle, _bannerBody;
        private float _bannerUntil;
        private MediGuardRobot _robot;

        /// <summary>Builds the bottom area (chart, checks, fault bar) inside <paramref name="root"/>.</summary>
        protected override void OnBuild(RectTransform root)
        {
            var v = UIFactory.VLayout(root, 6, 0, 0, 0, 0);
            v.childForceExpandHeight = false;

            // ---- Row: latency chart + double verification
            var row = UIFactory.Rect("ChartAndChecks", root);
            UIFactory.Size(row, -1, -1, -1, 1);
            UIFactory.HLayout(row, 6, 0, false);   // chart takes the free width, checks keep 330 px

            var chartCard = UIFactory.Panel("LatencyCard", row, Pal.Bg);
            UIFactory.Size(chartCard, -1, -1, 1);
            _chartTitle = UIFactory.Label(chartCard.transform, "QNX RESPONSE TIME", 12, Pal.Muted, TextAnchor.UpperLeft, FontStyle.Bold);
            UIFactory.Stretch(_chartTitle.rectTransform, 10, 6, 10, 0);
            var plot = UIFactory.Rect("Plot", chartCard.transform);
            UIFactory.Stretch(plot, 44, 26, 10, 8);
            var plotBg = plot.gameObject.AddComponent<Image>();
            plotBg.color = new Color(0, 0, 0, 0.25f);
            var curve = UIFactory.Rect("Curve", plot);
            UIFactory.Stretch(curve);
            curve.gameObject.AddComponent<CanvasRenderer>();   // not added automatically for custom Graphics
            _chart = curve.gameObject.AddComponent<LatencyChart>();
            _chart.raycastTarget = false;
            float wd = QnxLinkState.WatchdogMs;
            foreach (float ms in new[] { 1f, 10f, 100f, wd })
            {
                var l = UIFactory.Label(chartCard.transform, ms >= wd ? $"{wd:0} watchdog" : $"{ms:0}", 10,
                                        ms >= wd ? Pal.Red : Pal.Muted, TextAnchor.MiddleRight);
                var lr = l.rectTransform;
                // position the label at the height of the grid line, left of the plot
                lr.anchorMin = lr.anchorMax = new Vector2(0f, 0f);
                lr.pivot = new Vector2(1f, 0.5f);
                lr.sizeDelta = new Vector2(70, 14);
                _labels.Add((lr, ms));
            }

            var checks = UIFactory.Panel("ChecksCard", row, Pal.Bg);
            UIFactory.Size(checks, -1, 330, 0);
            UIFactory.VLayout(checks, 2, 12, 10, 8, 8);
            _checksTitle = UIFactory.Label(checks.transform, "DOUBLE VERIFICATION", 12, Pal.Muted, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIFactory.Size(_checksTitle, 18);
            for (int i = 0; i < _checks.Length; i++)
            {
                _checks[i] = UIFactory.Label(checks.transform, "", 12, Pal.Text);
                _checks[i].lineSpacing = 0.85f;
                UIFactory.Size(_checks[i], 26);
            }

            // ---- Fault injection bar
            var bar = UIFactory.Panel("FaultBar", root, Pal.Bg);
            UIFactory.Size(bar, 46);
            UIFactory.HLayout(bar, 6, 6);
            var lbl = UIFactory.Label(bar.transform, "FAULT\nINJECTION", 10, Pal.Orange, TextAnchor.MiddleCenter, FontStyle.Bold);
            UIFactory.Size(lbl, -1, 64, 0);
            FaultButton(bar.transform, "SENSOR FREEZE", f => f.InjectSensorStuck());
            FaultButton(bar.transform, "NETWORK LOSS", f => f.InjectNetworkLoss());
            FaultButton(bar.transform, "WRONG BOX", f => f.InjectWrongBox());
            FaultButton(bar.transform, "OBSTACLE", f => f.InjectPersonEnters());
            FaultButton(bar.transform, "PATIENT ALARM", f => f.InjectPatientAlarm());
            FaultButton(bar.transform, "WRONG PATIENT", f => f.InjectWrongPatient());
            FaultButton(bar.transform, "PACKAGE DROP", f => f.InjectPackageDrop());
            FaultButton(bar.transform, "UNSTABLE", f => f.InjectPackageUnstable());
            var reset = UIFactory.Button(bar.transform, "RESET", Pal.CardHi, Pal.Text, 11,
                                         () => { if (FaultInjector.Instance) FaultInjector.Instance.ResetFaults(); });
            UIFactory.Size(reset, -1, 56, 0);
            var mute = UIFactory.Button(bar.transform, "SOUND", Pal.CardHi, Pal.Text, 11,
                                        () => { if (MediGuard.Core.AlarmSound.Instance) MediGuard.Core.AlarmSound.Instance.ToggleMute(); });
            UIFactory.Size(mute, -1, 56, 0);
            _muteLabel = UIFactory.ButtonLabel(mute);
        }

        private readonly System.Collections.Generic.List<(RectTransform rt, float ms)> _labels = new();
        private Text _muteLabel;

        private static void FaultButton(Transform parent, string text, System.Action<FaultInjector> act)
        {
            var b = UIFactory.Button(parent, text, new Color(0.45f, 0.22f, 0.08f), Color.white, 10,
                                     () => { if (FaultInjector.Instance) act(FaultInjector.Instance); });
            UIFactory.Size(b, -1, -1, 1);
        }

        /// <summary>Builds the decision banner (top of the 3D view).</summary>
        public void BuildBanner(RectTransform root)
        {
            _bannerBg = UIFactory.Panel("DecisionBanner", root, Pal.Blue);
            _banner = _bannerBg.gameObject.AddComponent<CanvasGroup>();
            _banner.alpha = 0f;
            _banner.blocksRaycasts = false;
            UIFactory.Stretch(_bannerBg.rectTransform);
            UIFactory.VLayout(_bannerBg, 0, 16, 16, 8, 8).childAlignment = TextAnchor.MiddleCenter;
            _bannerTitle = UIFactory.Label(_bannerBg.transform, "", 22, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            UIFactory.Size(_bannerTitle, 30);
            _bannerBody = UIFactory.Label(_bannerBg.transform, "", 14, Color.white, TextAnchor.MiddleCenter);
            UIFactory.Size(_bannerBody, 38);
        }

        private void Start()
        {
            _robot = Robot;
            if (_robot) _robot.OnStateChanged += OnStateChanged;
        }

        private void OnDestroy()
        {
            if (_robot) _robot.OnStateChanged -= OnStateChanged;
        }

        // ------------------------------------------------------------------ Decision banner

        private void OnStateChanged(RobotState from, RobotState to)
        {
            var r = Robot;
            var fault = FaultInjector.Instance;
            double onset = fault ? fault.OnsetMs : -1;
            double now = QnxClock.NowMs;
            string chain = onset > 0 && now - onset < 15000 ? $"hazard -> robot stopped in {now - onset:0} ms" : "";

            if (to == RobotState.SAFE_STOP)
            {
                switch (r.SafeStopSource)
                {
                    case "QNX":
                        string dec = QnxLinkState.LastDecision.Contains("<-")
                            ? $"QNX decision time {QnxLinkState.LastDecisionMs:0.0} ms"
                            : $"detected by QNX telemetry monitoring (link {QnxLinkState.LatencyMs:0.0} ms)";
                        Show("QNX DECISION:  SAFE STOP", $"{r.SafeStopReason}\n{Join(dec, chain)}", Pal.Red);
                        break;
                    case "WATCHDOG":
                        Show("WATCHDOG:  SAFE STOP", $"QNX silent for more than {QnxLinkState.WatchdogMs:0} ms - robot frozen until QNX authorises\n{chain}", Pal.Red);
                        break;
                    case "UNITY":
                    case "ROBOT":
                        Show("LOCAL FAIL-SAFE:  SAFE STOP", r.SafeStopReason, Pal.Orange);
                        break;
                    default:
                        Show($"EMERGENCY STOP  ({r.SafeStopSource})", "Executed locally, instantly - safety never waits for the network", Pal.Red);
                        break;
                }
            }
            else if (from == RobotState.SAFE_STOP)
            {
                string who = QnxLinkState.IsLinked ? "QNX DECISION:  RESUME" : "RESUME";
                string body = QnxLinkState.LastDecision.StartsWith("RESUME")
                    ? $"{QnxLinkState.LastDecision} - {QnxLinkState.LastDecisionMs:0.0} ms"
                    : $"Mission continues in state {to}";
                Show(who, body, Pal.Green);
            }
        }

        private static string Join(string a, string b) => string.IsNullOrEmpty(b) ? a : $"{a}   |   {b}";

        private void Show(string title, string body, Color c)
        {
            if (!_banner) return;
            _bannerTitle.text = title;
            _bannerBody.text = body;
            _bannerBg.color = new Color(c.r * 0.75f, c.g * 0.75f, c.b * 0.75f, 0.95f);
            _bannerUntil = Time.unscaledTime + 5f;
        }

        // ------------------------------------------------------------------ Refresh

        protected override void Update()
        {
            base.Update();
            if (_banner)
            {
                float target = Time.unscaledTime < _bannerUntil ? 1f : 0f;
                _banner.alpha = Mathf.MoveTowards(_banner.alpha, target, Time.unscaledDeltaTime * 3f);
            }
        }

        protected override void Refresh()
        {
            // Axis labels follow the plot rect (log scale)
            var plot = _chart.rectTransform;
            var parent = (RectTransform)_chartTitle.transform.parent;
            foreach (var (rt, ms) in _labels)
            {
                float y = plot.offsetMin.y + (parent.rect.height - plot.offsetMin.y + plot.offsetMax.y) * LatencyChart.Norm(ms);
                rt.anchoredPosition = new Vector2(40f, y);
            }

            float last = _chart.Last;
            string margin = last > 0f && last < _chart.limitMs ? $"   safety margin x{_chart.limitMs / Mathf.Max(0.1f, last):0}" : "";
            _chartTitle.text = last < 0f
                ? "QNX HEARTBEAT INTERVAL (ms, log)  -  no link"
                : $"QNX HEARTBEAT INTERVAL (ms, log)   now <b>{last:0} ms</b>   watchdog {_chart.limitMs:0} ms";

            var snd = MediGuard.Core.AlarmSound.Instance;
            if (_muteLabel) _muteLabel.text = snd && snd.muted ? "MUTED" : "SOUND";

            var r = Robot;
            if (!r) return;
            _checksTitle.text = r.CurrentMission != null
                ? $"DOUBLE VERIFICATION  -  {r.CurrentMission.patientId}"
                : "DOUBLE VERIFICATION";
            for (int i = 0; i < _checks.Length; i++)
            {
                var c = r.Checks[i];
                string icon = c.status switch
                {
                    CheckStatus.Ok => $"<color=#{UIFactory.Hex(Pal.Green)}><b>[ OK ]</b></color>",
                    CheckStatus.Failed => $"<color=#{UIFactory.Hex(Pal.Red)}><b>[FAIL]</b></color>",
                    _ => $"<color=#{UIFactory.Hex(Pal.Muted)}>[ .. ]</color>"
                };
                string detail = string.IsNullOrEmpty(c.detail) ? "" : $"\n      <color=#{UIFactory.Hex(Pal.Muted)}><size=10>{c.detail}</size></color>";
                _checks[i].text = $"{icon} {c.label}{(c.status == CheckStatus.Pending ? "" : detail)}";
            }
        }
    }
}
