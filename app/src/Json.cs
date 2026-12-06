// Json.cs - the one tiny JSON reader of Perifericious (C# 5, no references beyond the BCL). Factored out of Updates.cs.
// Parse() returns Dictionary<string, object> for objects, List<object> for arrays, string, double, bool or null.
// Malformed input always throws FormatException (with the character offset), never IndexOutOfRangeException.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Perifericious
{
    public static class Json
    {
        public static object Parse(string s)
        {
            if (s == null) throw new FormatException("JSON: no text");
            int i = 0;
            if (s.Length > 0 && s[0] == '\uFEFF') i = 1;          // tolerate a UTF-8 BOM decoded as text
            try
            {
                var v = Value(s, ref i);
                Ws(s, ref i);
                if (i < s.Length) throw new FormatException("JSON: unexpected text after the value at offset " + i);
                return v;
            }
            catch (IndexOutOfRangeException) { throw new FormatException("JSON ended early"); }
            catch (ArgumentOutOfRangeException) { throw new FormatException("JSON ended early"); }
        }

        public static object Get(Dictionary<string, object> o, string k) { object v; return o != null && o.TryGetValue(k, out v) ? v : null; }
        public static string Str(object o) { return o == null ? null : (o as string ?? Convert.ToString(o, CultureInfo.InvariantCulture)); }
        public static double Num(object o) { return o is double ? (double)o : (o is string ? double.Parse((string)o, CultureInfo.InvariantCulture) : 0); }

        /// <summary>Integer from a JSON number or a string ("42", "0x2A08"). Throws FormatException when it is neither.</summary>
        public static int Int(object o)
        {
            if (o is double)
            {
                double d = (double)o;
                if (d != Math.Floor(d) || d < int.MinValue || d > int.MaxValue) throw new FormatException("not a whole number: " + d.ToString(CultureInfo.InvariantCulture));
                return (int)d;
            }
            var s = o as string;
            if (s != null)
            {
                s = s.Trim();
                int v;
                if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return v;
                if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            }
            throw new FormatException("not a number: " + (o == null ? "null" : Str(o)));
        }

        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON ended early");
            char c = s[i];
            if (c == '{')
            {
                var o = new Dictionary<string, object>(); i++; Ws(s, ref i);
                if (s[i] == '}') { i++; return o; }
                while (true)
                {
                    Ws(s, ref i);
                    if (s[i] != '"') throw new FormatException("JSON: expected a quoted name at offset " + i);
                    var k = (string)Value(s, ref i); Ws(s, ref i);
                    if (s[i] != ':') throw new FormatException("JSON: expected ':' at offset " + i); i++;
                    o[k] = Value(s, ref i); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == '}') { i++; return o; }
                    throw new FormatException("JSON: expected ',' or '}' at offset " + i);
                }
            }
            if (c == '[')
            {
                var a = new List<object>(); i++; Ws(s, ref i);
                if (s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref i)); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == ']') { i++; return a; }
                    throw new FormatException("JSON: expected ',' or ']' at offset " + i);
                }
            }
            if (c == '"')
            {
                var sb = new StringBuilder(); i++;
                while (s[i] != '"')
                {
                    if (s[i] == '\\')
                    {
                        i++;
                        switch (s[i])
                        {
                            case 'n': sb.Append('\n'); break; case 't': sb.Append('\t'); break; case 'r': sb.Append('\r'); break;
                            case 'b': sb.Append('\b'); break; case 'f': sb.Append('\f'); break;
                            case 'u': sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; break;
                            default: sb.Append(s[i]); break;
                        }
                        i++;
                    }
                    else sb.Append(s[i++]);
                }
                i++; return sb.ToString();
            }
            if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == st) throw new FormatException("JSON: unexpected '" + c + "' at offset " + i);
            double d;
            if (!double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                throw new FormatException("JSON: bad number at offset " + st);
            return d;
        }
    }
}
