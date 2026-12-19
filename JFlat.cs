using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace FriendRooms
{
    /// <summary>Tiny flat-JSON builder (all values are string/number; no nesting).</summary>
    internal sealed class JObj
    {
        private readonly StringBuilder _sb = new StringBuilder(192);
        private bool _first = true;

        public JObj() { _sb.Append('{'); }

        private void Key(string k)
        {
            if (!_first) _sb.Append(',');
            _first = false;
            _sb.Append('"').Append(k).Append("\":");
        }

        public JObj S(string k, string v)
        {
            Key(k);
            _sb.Append('"');
            if (v != null)
            {
                foreach (char c in v)
                {
                    switch (c)
                    {
                        case '"': _sb.Append("\\\""); break;
                        case '\\': _sb.Append("\\\\"); break;
                        case '\n': _sb.Append("\\n"); break;
                        case '\r': _sb.Append("\\r"); break;
                        case '\t': _sb.Append("\\t"); break;
                        default:
                            if (c < 0x20) _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            else _sb.Append(c);
                            break;
                    }
                }
            }
            _sb.Append('"');
            return this;
        }

        public JObj N(string k, long v)
        {
            Key(k);
            _sb.Append(v.ToString(CultureInfo.InvariantCulture));
            return this;
        }

        public override string ToString() { return _sb.ToString() + "}"; }
    }

    /// <summary>Flat JSON parser: {"k":"v","n":123,...} → dictionary of raw string values.</summary>
    internal static class JFlat
    {
        public static Dictionary<string, string> Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            int i = 0, n = s.Length;
            while (i < n && char.IsWhiteSpace(s[i])) i++;
            if (i >= n || s[i] != '{') return null;
            i++;
            var d = new Dictionary<string, string>();
            while (true)
            {
                while (i < n && char.IsWhiteSpace(s[i])) i++;
                if (i >= n) return null;
                if (s[i] == '}') return d;
                if (s[i] != '"') return null;
                i++;
                var key = new StringBuilder();
                while (i < n && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < n) { key.Append(s[i + 1]); i += 2; }
                    else { key.Append(s[i]); i++; }
                }
                if (i >= n) return null;
                i++; // closing quote
                while (i < n && char.IsWhiteSpace(s[i])) i++;
                if (i >= n || s[i] != ':') return null;
                i++;
                while (i < n && char.IsWhiteSpace(s[i])) i++;
                if (i >= n) return null;

                string val;
                if (s[i] == '"')
                {
                    i++;
                    var vb = new StringBuilder();
                    while (i < n && s[i] != '"')
                    {
                        if (s[i] == '\\' && i + 1 < n)
                        {
                            char e = s[i + 1];
                            if (e == 'n') vb.Append('\n');
                            else if (e == 'r') vb.Append('\r');
                            else if (e == 't') vb.Append('\t');
                            else if (e == 'u' && i + 5 < n &&
                                     ushort.TryParse(s.Substring(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort cp))
                            {
                                vb.Append((char)cp);
                                i += 4;
                            }
                            else vb.Append(e);
                            i += 2;
                        }
                        else { vb.Append(s[i]); i++; }
                    }
                    if (i >= n) return null;
                    i++;
                    val = vb.ToString();
                }
                else
                {
                    int st = i;
                    while (i < n && s[i] != ',' && s[i] != '}' && !char.IsWhiteSpace(s[i])) i++;
                    val = s.Substring(st, i - st);
                }
                d[key.ToString()] = val;
                while (i < n && char.IsWhiteSpace(s[i])) i++;
                if (i >= n) return null;
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') return d;
                return null;
            }
        }

        public static string G(Dictionary<string, string> d, string k)
        {
            return d != null && d.TryGetValue(k, out string v) ? v : null;
        }

        public static long GL(Dictionary<string, string> d, string k, long def)
        {
            string v = G(d, k);
            return v != null && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : def;
        }
    }
}
