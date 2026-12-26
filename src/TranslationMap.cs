using System;
using System.Collections.Generic;
using System.Text;

namespace Oathforge
{
    // A narrow path for flat JSON dictionaries with string values. The normal
    // parser handles surrogate escapes, duplicate keys and every other shape.
    internal static class TranslationMap
    {
        private const int MaxLength = 1024 * 1024;
        private const int MaxEntries = 8192;
        internal static Dictionary<string,object> Read(string text)
        {
            if (text == null || text.Length < 2 || text.Length > MaxLength) return null;
            int pos = 0;
            if (!Take(text, ref pos, '{')) return null;
            var map = new Dictionary<string,object>(Math.Min(2048, text.Length / 80));
            if (!Take(text, ref pos, '}'))
            {
                do
                {
                    if (map.Count >= MaxEntries) return null;
                    string key = Quoted(text, ref pos);
                    if (key == null || !Take(text, ref pos, ':') || map.ContainsKey(key)) return null;
                    string value = Quoted(text, ref pos);
                    if (value == null) return null;
                    map.Add(key, value);
                    if (Take(text, ref pos, '}')) break;
                    if (!Take(text, ref pos, ',')) return null;
                } while (true);
            }
            Space(text, ref pos);
            return pos == text.Length ? map : null;
        }

        private static void Space(string text, ref int pos)
        {
            while (pos < text.Length)
            {
                char c = text[pos];
                if (c != ' ' && c != '\n' && c != '\t' && c != '\r') return;
                pos++;
            }
        }

        private static bool Take(string text, ref int pos, char token)
        {
            Space(text, ref pos);
            if (pos >= text.Length || text[pos] != token) return false;
            ++pos;
            return true;
        }

        private static string Quoted(string text, ref int pos)
        {
            if (!Take(text, ref pos, '"')) return null;
            int start = pos;
            StringBuilder parts = null;
            while (pos < text.Length)
            {
                char ch = text[pos++];
                if (ch < ' ') return null;
                if (ch == '"')
                {
                    if (parts == null) return text.Substring(start, pos - start - 1);
                    return parts.Append(text, start, pos - start - 1).ToString();
                }
                if (ch != '\\') continue;
                if (pos == text.Length) return null;
                if (parts == null) parts = new StringBuilder();
                parts.Append(text, start, pos - start - 1);
                switch (ch = text[pos++])
                {
                    case '\\': case '/': case '"': parts.Append(ch); break;
                    case 'b': parts.Append('\b'); break;
                    case 'f': parts.Append('\f'); break;
                    case 'r': parts.Append('\r'); break;
                    case 'n': parts.Append('\n'); break;
                    case 't': parts.Append('\t'); break;
                    case 'u':
                        if(text.Length-pos<4)return null;
                        int unit=0;
                        for(int j=0;j<4;j++)
                        {
                            char hex=text[pos++];
                            if(hex>='0' && hex<='9')unit=unit*16+hex-'0';
                            else if(hex>='a' && hex<='f')unit=unit*16+hex-'a'+10;
                            else if(hex>='A' && hex<='F')unit=unit*16+hex-'A'+10;
                            else return null;
                        }
                        if(char.IsSurrogate((char)unit))return null;
                        parts.Append((char)unit);
                        break;
                    default: return null;
                }
                start = pos;
            }
            return null;
        }
    }
}
