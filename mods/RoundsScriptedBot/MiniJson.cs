using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RoundsScriptedBot
{
    /// <summary>
    /// Minimal zero-dependency JSON parser compatible with .NET Standard 2.1 / Unity Mono.
    /// Used for loading card-synergies.json for smart card drafting.
    /// </summary>
    internal sealed class MiniJson
    {
        private readonly string _src;
        private int _pos;

        private MiniJson(string src)
        {
            _src = src;
            _pos = 0;
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            var p = new MiniJson(json);
            p.SkipWhitespace();
            return p.ReadValue() as Dictionary<string, object>;
        }

        public static string GetString(Dictionary<string, object> obj, string key, string fallback = "")
        {
            if (obj != null && obj.TryGetValue(key, out var v) && v != null)
                return v.ToString();
            return fallback;
        }

        public static int GetInt(Dictionary<string, object> obj, string key, int fallback = 0)
        {
            if (obj != null && obj.TryGetValue(key, out var v) && v != null)
            {
                try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            return fallback;
        }

        public static double GetDouble(Dictionary<string, object> obj, string key, double fallback = 0.0)
        {
            if (obj != null && obj.TryGetValue(key, out var v) && v != null)
            {
                try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            return fallback;
        }

        private void SkipWhitespace()
        {
            int len = _src.Length;
            while (_pos < len)
            {
                char c = _src[_pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                    _pos++;
                else
                    break;
            }
        }

        private object ReadValue()
        {
            SkipWhitespace();
            if (_pos >= _src.Length) return null;
            char c = _src[_pos];
            switch (c)
            {
                case '{': return ReadObject();
                case '[': return ReadArray();
                case '"': return ReadString();
                case 't':
                    ExpectLiteral("true");
                    return true;
                case 'f':
                    ExpectLiteral("false");
                    return false;
                case 'n':
                    ExpectLiteral("null");
                    return null;
                default:
                    return ReadNumber();
            }
        }

        private Dictionary<string, object> ReadObject()
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            _pos++; // '{'
            SkipWhitespace();
            if (_pos < _src.Length && _src[_pos] == '}')
            {
                _pos++;
                return dict;
            }

            while (_pos < _src.Length)
            {
                SkipWhitespace();
                string key = ReadString();
                SkipWhitespace();
                if (_pos >= _src.Length || _src[_pos] != ':')
                    throw new FormatException($"Expected ':' after key '{key}' at pos {_pos}");
                _pos++;
                dict[key] = ReadValue();
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                if (_pos < _src.Length && _src[_pos] == '}')
                {
                    _pos++;
                    return dict;
                }
                throw new FormatException($"Expected ',' or '}}' at pos {_pos}");
            }

            throw new FormatException("Unterminated JSON object.");
        }

        private List<object> ReadArray()
        {
            var list = new List<object>();
            _pos++; // '['
            SkipWhitespace();
            if (_pos < _src.Length && _src[_pos] == ']')
            {
                _pos++;
                return list;
            }

            while (_pos < _src.Length)
            {
                list.Add(ReadValue());
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                if (_pos < _src.Length && _src[_pos] == ']')
                {
                    _pos++;
                    return list;
                }
                throw new FormatException($"Expected ',' or ']' at pos {_pos}");
            }

            throw new FormatException("Unterminated JSON array.");
        }

        private string ReadString()
        {
            if (_src[_pos] != '"')
                throw new FormatException($"Expected '\"' at pos {_pos}");
            _pos++;
            var sb = new StringBuilder();
            while (_pos < _src.Length)
            {
                char c = _src[_pos++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && _pos < _src.Length)
                {
                    char esc = _src[_pos++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_pos + 4 <= _src.Length)
                            {
                                string hex = _src.Substring(_pos, 4);
                                sb.Append((char)Convert.ToInt32(hex, 16));
                                _pos += 4;
                            }
                            break;
                        default:
                            sb.Append(esc);
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            throw new FormatException("Unterminated JSON string.");
        }

        private object ReadNumber()
        {
            int start = _pos;
            while (_pos < _src.Length)
            {
                char c = _src[_pos];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                    _pos++;
                else
                    break;
            }
            string token = _src.Substring(start, _pos - start);
            if (token.IndexOf('.') >= 0 || token.IndexOf('e') >= 0 || token.IndexOf('E') >= 0)
                return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lv))
                return lv;
            return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private void ExpectLiteral(string lit)
        {
            if (_pos + lit.Length > _src.Length || string.CompareOrdinal(_src, _pos, lit, 0, lit.Length) != 0)
                throw new FormatException($"Expected '{lit}' at pos {_pos}");
            _pos += lit.Length;
        }
    }
}
