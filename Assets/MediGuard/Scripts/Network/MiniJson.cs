using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MediGuard.Network
{
    /// <summary>
    /// Small, dependency-free JSON reader (objects, arrays, strings, numbers, booleans, null).
    /// Unity's JsonUtility cannot read nested arrays such as the "path": [[x,y],...] of the
    /// MediGuard protocol v1, so incoming messages are parsed with this reader into
    /// Dictionary&lt;string, object&gt; / List&lt;object&gt; / string / double / bool / null.
    /// </summary>
    public static class MiniJson
    {
        public static Dictionary<string, object> ParseObject(string json)
        {
            int i = 0;
            SkipWs(json, ref i);
            return ParseValue(json, ref i) as Dictionary<string, object>;
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) throw new FormatException("unexpected end");
            char c = s[i];
            switch (c)
            {
                case '{': return ParseObj(s, ref i);
                case '[': return ParseArr(s, ref i);
                case '"': return ParseStr(s, ref i);
                case 't': Expect(s, ref i, "true"); return true;
                case 'f': Expect(s, ref i, "false"); return false;
                case 'n': Expect(s, ref i, "null"); return null;
                default: return ParseNum(s, ref i);
            }
        }

        private static Dictionary<string, object> ParseObj(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++; // {
            SkipWs(s, ref i);
            if (s[i] == '}') { i++; return d; }
            while (true)
            {
                SkipWs(s, ref i);
                string key = ParseStr(s, ref i);
                SkipWs(s, ref i);
                if (s[i] != ':') throw new FormatException("':' expected");
                i++;
                d[key] = ParseValue(s, ref i);
                SkipWs(s, ref i);
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return d; }
                throw new FormatException("',' or '}' expected");
            }
        }

        private static List<object> ParseArr(string s, ref int i)
        {
            var l = new List<object>();
            i++; // [
            SkipWs(s, ref i);
            if (s[i] == ']') { i++; return l; }
            while (true)
            {
                l.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return l; }
                throw new FormatException("',' or ']' expected");
            }
        }

        private static string ParseStr(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("string expected");
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber));
                        i += 4;
                        break;
                    default: sb.Append(e); break;   // \" \\ \/
                }
            }
            throw new FormatException("unterminated string");
        }

        private static double ParseNum(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static void Expect(string s, ref int i, string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw new FormatException(word + " expected");
            i += word.Length;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        // ------------------------------------------------------------------ Typed accessors

        public static string Str(this Dictionary<string, object> d, string key, string def = "") =>
            d != null && d.TryGetValue(key, out var v) && v != null ? v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture) : def;

        public static double Num(this Dictionary<string, object> d, string key, double def = 0) =>
            d != null && d.TryGetValue(key, out var v) && v is double n ? n : def;

        public static bool Bool(this Dictionary<string, object> d, string key, bool def = false) =>
            d != null && d.TryGetValue(key, out var v) && v is bool b ? b : def;

        public static Dictionary<string, object> Obj(this Dictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out var v) ? v as Dictionary<string, object> : null;

        public static List<object> Arr(this Dictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out var v) ? v as List<object> : null;

        public static bool Has(this Dictionary<string, object> d, string key) => d != null && d.ContainsKey(key);
    }
}
