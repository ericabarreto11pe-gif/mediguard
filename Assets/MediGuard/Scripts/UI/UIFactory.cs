using System;
using UnityEngine;
using UnityEngine.UI;

namespace MediGuard.UI
{
    /// <summary>Color palette of the MediGuard HUD (dark clinical theme).</summary>
    public static class Pal
    {
        public static readonly Color Bg      = new(0.055f, 0.075f, 0.10f, 0.94f);
        public static readonly Color Card    = new(0.10f, 0.13f, 0.17f, 1f);
        public static readonly Color CardHi  = new(0.14f, 0.18f, 0.23f, 1f);
        public static readonly Color Border  = new(0.22f, 0.28f, 0.34f, 1f);
        public static readonly Color Accent  = new(0.12f, 0.64f, 0.66f, 1f);
        public static readonly Color Green   = new(0.24f, 0.84f, 0.55f, 1f);
        public static readonly Color Orange  = new(0.96f, 0.65f, 0.14f, 1f);
        public static readonly Color Red     = new(0.90f, 0.28f, 0.30f, 1f);
        public static readonly Color Blue    = new(0.35f, 0.62f, 0.98f, 1f);
        public static readonly Color Text    = new(0.90f, 0.93f, 0.95f, 1f);
        public static readonly Color Muted   = new(0.55f, 0.60f, 0.65f, 1f);
        public static readonly Color Dark    = new(0.03f, 0.04f, 0.06f, 1f);
    }

    /// <summary>
    /// Code-only uGUI helpers: every HUD element is created at runtime, so the UI needs
    /// no prefab and no imported asset (built-in font + procedurally generated rounded sprite).
    /// </summary>
    public static class UIFactory
    {
        private static Font _font;
        private static Sprite _rounded;

        public static Font Font => _font ? _font : (_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));

        /// <summary>9-sliced rounded rectangle sprite generated once (radius 10 px).</summary>
        public static Sprite Rounded
        {
            get
            {
                if (_rounded) return _rounded;
                const int size = 32, r = 10;
                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    // distance to the nearest rounded corner centre
                    float cx = Mathf.Clamp(x + 0.5f, r, size - r);
                    float cy = Mathf.Clamp(y + 0.5f, r, size - r);
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                    float a = Mathf.Clamp01(r - d + 0.5f);
                    tex.SetPixel(x, y, new Color(1, 1, 1, a));
                }
                tex.Apply();
                _rounded = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                                         SpriteMeshType.FullRect, new Vector4(r + 1, r + 1, r + 1, r + 1));
                _rounded.name = "MediGuardRounded";
                return _rounded;
            }
        }

        // ------------------------------------------------------------------ Basic elements

        public static RectTransform Rect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        /// <summary>Rounded panel/card with a background color.</summary>
        public static Image Panel(string name, Transform parent, Color color, bool rounded = true)
        {
            var rt = Rect(name, parent);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            if (rounded)
            {
                img.sprite = Rounded;
                img.type = Image.Type.Sliced;
                img.pixelsPerUnitMultiplier = 1f;
            }
            return img;
        }

        public static Text Label(Transform parent, string text, int size, Color color,
                                 TextAnchor anchor = TextAnchor.MiddleLeft, FontStyle style = FontStyle.Normal,
                                 string name = "Label")
        {
            var rt = Rect(name, parent);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = Font;
            t.text = text;
            t.fontSize = size;
            t.color = color;
            t.alignment = anchor;
            t.fontStyle = style;
            t.supportRichText = true;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.raycastTarget = false;
            return t;
        }

        /// <summary>Rounded button with a centered label.</summary>
        public static Button Button(Transform parent, string text, Color bg, Color fg, int size, Action onClick,
                                    string name = "Button")
        {
            var img = Panel(name, parent, bg);
            var btn = img.gameObject.AddComponent<Button>();
            var colors = btn.colors;
            colors.normalColor = new Color(0.9f, 0.9f, 0.9f, 1f);
            colors.highlightedColor = Color.white;
            colors.selectedColor = new Color(0.9f, 0.9f, 0.9f, 1f);
            colors.pressedColor = new Color(0.65f, 0.65f, 0.65f, 1f);
            colors.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.6f);
            btn.colors = colors;
            var lbl = Label(img.transform, text, size, fg, TextAnchor.MiddleCenter, FontStyle.Bold);
            Stretch(lbl.rectTransform, 4, 2, 4, 2);
            if (onClick != null) btn.onClick.AddListener(() => onClick());
            return btn;
        }

        public static Text ButtonLabel(Button b) => b.GetComponentInChildren<Text>();

        /// <summary>Single-line text input (legacy uGUI InputField, works with the Input System UI module).</summary>
        public static InputField Input(Transform parent, string value, int size, string name = "Input")
        {
            var bg = Panel(name, parent, Pal.Dark);
            var text = Label(bg.transform, value, size, Pal.Text, TextAnchor.MiddleLeft, FontStyle.Normal, "Text");
            text.supportRichText = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            Stretch(text.rectTransform, 8, 1, 8, 1);
            var field = bg.gameObject.AddComponent<InputField>();
            field.textComponent = text;
            field.targetGraphic = bg;
            field.lineType = InputField.LineType.SingleLine;
            field.caretColor = Pal.Accent;
            field.selectionColor = new Color(Pal.Accent.r, Pal.Accent.g, Pal.Accent.b, 0.4f);
            field.text = value;
            return field;
        }

        // ------------------------------------------------------------------ Layout

        public static VerticalLayoutGroup VLayout(Component c, float spacing, int padL, int padR, int padT, int padB,
                                                  bool expandHeight = false)
        {
            var g = c.gameObject.AddComponent<VerticalLayoutGroup>();
            g.spacing = spacing;
            g.padding = new RectOffset(padL, padR, padT, padB);
            g.childControlWidth = true; g.childControlHeight = true;
            g.childForceExpandWidth = true; g.childForceExpandHeight = expandHeight;
            return g;
        }

        public static HorizontalLayoutGroup HLayout(Component c, float spacing, int pad = 0, bool expandWidth = true)
        {
            var g = c.gameObject.AddComponent<HorizontalLayoutGroup>();
            g.spacing = spacing;
            g.padding = new RectOffset(pad, pad, pad, pad);
            g.childControlWidth = true; g.childControlHeight = true;
            g.childForceExpandWidth = expandWidth; g.childForceExpandHeight = true;
            return g;
        }

        /// <summary>Adds / updates a LayoutElement. Negative values are ignored.</summary>
        public static LayoutElement Size(Component c, float prefHeight = -1, float prefWidth = -1,
                                         float flexWidth = -1, float flexHeight = -1)
        {
            var le = c.GetComponent<LayoutElement>();
            if (!le) le = c.gameObject.AddComponent<LayoutElement>();
            // A fixed size also means "do not stretch": layout groups with childForceExpand report a
            // flexible size of 1, which would otherwise steal the free space from flexible elements.
            if (prefHeight >= 0) { le.preferredHeight = prefHeight; le.minHeight = prefHeight; if (flexHeight < 0) le.flexibleHeight = 0; }
            if (prefWidth >= 0) { le.preferredWidth = prefWidth; le.minWidth = prefWidth; if (flexWidth < 0) le.flexibleWidth = 0; }
            if (flexWidth >= 0) le.flexibleWidth = flexWidth;
            if (flexHeight >= 0) le.flexibleHeight = flexHeight;
            return le;
        }

        /// <summary>Stretches a RectTransform over its parent with margins (left, top, right, bottom).</summary>
        public static void Stretch(RectTransform rt, float l = 0, float t = 0, float r = 0, float b = 0)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(l, b);
            rt.offsetMax = new Vector2(-r, -t);
        }

        /// <summary>Card with a title row and a vertical content area. Returns the content transform.</summary>
        public static RectTransform Card(Transform parent, string title, out Text titleText, float spacing = 6f)
        {
            var card = Panel("Card_" + title, parent, Pal.Card);
            VLayout(card, spacing, 12, 12, 10, 12);
            titleText = Label(card.transform, title, 13, Pal.Muted, TextAnchor.MiddleLeft, FontStyle.Bold, "Title");
            Size(titleText, 18);
            return (RectTransform)card.transform;
        }

        /// <summary>Horizontal progress bar. Returns the fill image (use SetBar to update).</summary>
        public static Image Bar(Transform parent, Color fill, float height = 10f)
        {
            var bg = Panel("Bar", parent, Pal.Dark);
            Size(bg, height);
            var f = Panel("Fill", bg.transform, fill);
            f.rectTransform.anchorMin = Vector2.zero;
            f.rectTransform.anchorMax = new Vector2(0.5f, 1f);
            f.rectTransform.offsetMin = Vector2.zero;
            f.rectTransform.offsetMax = Vector2.zero;
            return f;
        }

        public static void SetBar(Image fill, float value01, Color? color = null)
        {
            fill.rectTransform.anchorMax = new Vector2(Mathf.Clamp01(value01), 1f);
            if (color.HasValue) fill.color = color.Value;
        }

        /// <summary>Small colored dot (status indicator).</summary>
        public static Image Dot(Transform parent, Color c, float size = 12f)
        {
            var d = Panel("Dot", parent, c);
            Size(d, size, size, 0, 0);
            return d;
        }

        public static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);
    }
}
