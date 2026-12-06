using MediGuard.Robot;
using UnityEngine;
using UnityEngine.UI;

namespace MediGuard.UI
{
    /// <summary>
    /// Base class of the HUD panels: builds its widgets once (<see cref="Build"/>) and refreshes
    /// them at a fixed rate (10 Hz by default) instead of every frame.
    /// </summary>
    public abstract class HudPanel : MonoBehaviour
    {
        protected static MediGuardRobot Robot => MediGuardRobot.Instance;

        protected virtual float RefreshInterval => 0.1f;
        private float _nextRefresh;
        protected bool Built { get; private set; }

        /// <summary>Creates every widget of the panel under <paramref name="root"/>.</summary>
        public void Build(RectTransform root)
        {
            OnBuild(root);
            Built = true;
        }

        protected abstract void OnBuild(RectTransform root);
        protected abstract void Refresh();

        protected virtual void Update()
        {
            if (!Built || Time.unscaledTime < _nextRefresh) return;
            _nextRefresh = Time.unscaledTime + RefreshInterval;
            Refresh();
        }

        // ------------------------------------------------------------------ Shared helpers

        /// <summary>Panel header: big title + subtitle.</summary>
        protected static void Header(Transform parent, string title, string subtitle, Color accent)
        {
            var row = UIFactory.Rect("Header", parent);
            UIFactory.Size(row, 44);
            var v = UIFactory.VLayout(row, 0, 2, 2, 0, 0);
            v.childAlignment = TextAnchor.MiddleLeft;
            var t = UIFactory.Label(row, title, 20, accent, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIFactory.Size(t, 24);
            var s = UIFactory.Label(row, subtitle, 12, Pal.Muted);
            UIFactory.Size(s, 16);
        }

        /// <summary>"Label .......... value" row; returns the value text.</summary>
        protected static Text KeyValue(Transform parent, string key, string value = "-", int size = 14)
        {
            var row = UIFactory.Rect("Row_" + key, parent);
            UIFactory.Size(row, size + 6);
            UIFactory.HLayout(row, 6);
            var k = UIFactory.Label(row, key, size, Pal.Muted);
            UIFactory.Size(k, -1, -1, 1);
            var v = UIFactory.Label(row, value, size, Pal.Text, TextAnchor.MiddleRight, FontStyle.Bold);
            UIFactory.Size(v, -1, -1, 1.4f);
            return v;
        }

        /// <summary>Colored chip (status badge). Returns its background image; the label is its child.</summary>
        protected static Image Chip(Transform parent, string text, Color color, int size = 12)
        {
            var img = UIFactory.Panel("Chip_" + text, parent, color);
            var l = UIFactory.Label(img.transform, text, size, Pal.Dark, TextAnchor.MiddleCenter, FontStyle.Bold);
            UIFactory.Stretch(l.rectTransform, 4, 0, 4, 0);
            return img;
        }

        protected static void SetChip(Image chip, string text, Color color)
        {
            chip.color = color;
            var l = chip.GetComponentInChildren<Text>();
            if (l) l.text = text;
        }

        /// <summary>Friendly, patient-facing description of a robot state.</summary>
        protected static string FriendlyState(RobotState s) => s switch
        {
            RobotState.IDLE          => "Ready at its dock",
            RobotState.GO_TO_CABINET => "Going to the pharmacy",
            RobotState.PICK          => "Picking the medication",
            RobotState.VERIFY        => "Double-checking the medication",
            RobotState.DELIVER       => "On its way to the bed",
            RobotState.HANDOVER      => "Checking wristband & handing over",
            RobotState.RETURN        => "Returning to its dock",
            RobotState.SAFE_STOP     => "Stopped for safety",
            _ => s.ToString()
        };

        protected static Color StateColor(RobotState s) => s switch
        {
            RobotState.IDLE => Pal.Green,
            RobotState.SAFE_STOP => Pal.Red,
            _ => Pal.Orange
        };
    }
}
