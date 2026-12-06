using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MediGuard.Network
{
    /// <summary>
    /// Minimal allocation-light JSON object writer used for outgoing protocol messages
    /// (one JSON object per line). Numbers always use the invariant culture ("." decimal separator),
    /// so the messages parse identically on QNX, Windows and macOS.
    /// </summary>
    public sealed class JsonLine
    {
        private readonly StringBuilder _sb = new(256);
        private readonly Stack<bool> _first = new();

        /// <summary>Starts a message with its "type" field.</summary>
        public static JsonLine Msg(string type)
        {
            var j = new JsonLine();
            j._sb.Append('{');
            j._first.Push(true);
            return j.Str("type", type);
        }

        public JsonLine Str(string key, string value)
        {
            Key(key);
            _sb.Append('"');
            foreach (char c in value ?? "")
            {
                switch (c)
                {
                    case '"': _sb.Append("\\\""); break;
                    case '\\': _sb.Append("\\\\"); break;
                    case '\n': _sb.Append("\\n"); break;
                    case '\r': _sb.Append("\\r"); break;
                    case '\t': _sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) _sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else _sb.Append(c);
                        break;
                }
            }
            _sb.Append('"');
            return this;
        }

        public JsonLine Num(string key, double value, string format = "0.###")
        {
            Key(key);
            _sb.Append(value.ToString(format, CultureInfo.InvariantCulture));
            return this;
        }

        public JsonLine Int(string key, long value)
        {
            Key(key);
            _sb.Append(value.ToString(CultureInfo.InvariantCulture));
            return this;
        }

        /// <summary>Inserts an already serialised JSON value (e.g. a nested array).</summary>
        public JsonLine Raw(string key, string json)
        {
            Key(key);
            _sb.Append(json);
            return this;
        }

        public JsonLine Null(string key)
        {
            Key(key);
            _sb.Append("null");
            return this;
        }

        /// <summary>String value, or JSON null when the value is null / empty.</summary>
        public JsonLine StrOrNull(string key, string value) => string.IsNullOrEmpty(value) ? Null(key) : Str(key, value);

        public JsonLine Bool(string key, bool value)
        {
            Key(key);
            _sb.Append(value ? "true" : "false");
            return this;
        }

        /// <summary>Opens a nested object; close it with <see cref="End"/>.</summary>
        public JsonLine Begin(string key)
        {
            Key(key);
            _sb.Append('{');
            _first.Push(true);
            return this;
        }

        public JsonLine End()
        {
            _sb.Append('}');
            _first.Pop();
            return this;
        }

        /// <summary>Closes the root object and returns the single-line JSON text (without newline).</summary>
        public string Build()
        {
            while (_first.Count > 0) End();
            return _sb.ToString();
        }

        private void Key(string key)
        {
            if (_first.Peek()) { _first.Pop(); _first.Push(false); }
            else _sb.Append(',');
            _sb.Append('"').Append(key).Append("\":");
        }
    }
}
