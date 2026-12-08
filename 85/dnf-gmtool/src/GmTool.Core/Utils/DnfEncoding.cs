using System;
using System.Collections.Generic;
using System.Text;

namespace GmTool.Core.Utils
{
    /// <summary>
    /// 1:1 port of sqlManager2.py's DNF latin1 / windows-1252 / UTF-8 mojibake codec helpers.
    /// </summary>
    public static class DnfEncoding
    {
        public static readonly string[] SupportedModes = new string[]
        {
            "混合", "windows-1252", "latin1", "big5", "gbk", "utf-8"
        };

        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        private static readonly Encoding Win1252 = Encoding.GetEncoding(1252);
        private static readonly Encoding Big5 = Encoding.GetEncoding(950);
        private static readonly Encoding Gbk = Encoding.GetEncoding(936);

        private static readonly Dictionary<char, char> Latin1ToWin1252Map = new Dictionary<char, char>
        {
            { '\u0080', '\u20AC' }, { '\u0082', '\u201A' }, { '\u0083', '\u0192' },
            { '\u0084', '\u201E' }, { '\u0085', '\u2026' }, { '\u0086', '\u2020' },
            { '\u0087', '\u2021' }, { '\u0088', '\u02C6' }, { '\u0089', '\u2030' },
            { '\u008A', '\u0160' }, { '\u008B', '\u2039' }, { '\u008C', '\u0152' },
            { '\u008E', '\u017D' }, { '\u0091', '\u2018' }, { '\u0092', '\u2019' },
            { '\u0093', '\u201C' }, { '\u0094', '\u201D' }, { '\u0095', '\u2022' },
            { '\u0096', '\u2013' }, { '\u0097', '\u2014' }, { '\u0098', '\u02DC' },
            { '\u0099', '\u2122' }, { '\u009A', '\u0161' }, { '\u009B', '\u203A' },
            { '\u009C', '\u0153' }, { '\u009E', '\u017E' }, { '\u009F', '\u0178' }
        };

        public static string DecodeMixed(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] >= '\u4E00' && text[i] <= '\u9FFF')
                {
                    return text;
                }
            }

            byte[] s1 = EncodeLossy(Latin1, text);
            byte[] s2 = EncodeLossy(Win1252, text);
            byte[] merged = new byte[Math.Min(s1.Length, s2.Length)];
            for (int i = 0; i < merged.Length; i++)
            {
                merged[i] = (s1[i] == (byte)'?' && text[i] != '?') ? s2[i] : s1[i];
            }

            return Encoding.UTF8.GetString(merged);
        }

        public static string DecodeWithMode(string text, int modeIndex)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            if (modeIndex <= 0 || modeIndex >= SupportedModes.Length)
            {
                return DecodeMixed(text);
            }
            string mode = SupportedModes[modeIndex];
            if (mode == "utf-8") return text;
            Encoding srcEnc = GetEncodingByName(mode);
            byte[] raw = EncodeLossy(srcEnc, text);
            return Encoding.UTF8.GetString(raw);
        }

        public static string DecodeRawBytes(byte[] rawBytes, string modeName = "混合")
        {
            if (rawBytes == null || rawBytes.Length == 0) return string.Empty;
            if (modeName == "混合" || modeName == "utf-8")
            {
                string utf8 = Encoding.UTF8.GetString(rawBytes);
                return DecodeMixed(utf8);
            }
            Encoding enc = GetEncodingByName(modeName);
            return enc.GetString(rawBytes);
        }

        public static string ToMojibake(string utf8Text)
        {
            if (string.IsNullOrEmpty(utf8Text)) return utf8Text;
            byte[] raw = Encoding.UTF8.GetBytes(utf8Text);
            char[] chars = new char[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                char c = (char)raw[i];
                char mapped;
                chars[i] = Latin1ToWin1252Map.TryGetValue(c, out mapped) ? mapped : c;
            }
            return new string(chars);
        }

        public static string ToLatin1RawString(string utf8Text, int maxUtf8Bytes = 0)
        {
            if (string.IsNullOrEmpty(utf8Text)) return string.Empty;
            byte[] raw = Encoding.UTF8.GetBytes(utf8Text);
            if (maxUtf8Bytes > 0 && raw.Length > maxUtf8Bytes)
            {
                byte[] trimmed = new byte[maxUtf8Bytes];
                Buffer.BlockCopy(raw, 0, trimmed, 0, maxUtf8Bytes);
                raw = trimmed;
            }
            return Latin1.GetString(raw);
        }

        public static List<string> BuildSearchVariants(string query)
        {
            var list = new List<string>();
            if (StringHelper.IsNullOrWhiteSpace(query)) return list;
            string trimmed = query.Trim();
            AddUnique(list, trimmed);
            AddUnique(list, StringHelper.ToSimplifiedChinese(trimmed));
            AddUnique(list, StringHelper.ToTraditionalChinese(trimmed));

            int baseCount = list.Count;
            for (int i = 0; i < baseCount; i++)
            {
                AddUnique(list, ToMojibake(list[i]));
            }
            return list;
        }

        private static void AddUnique(List<string> list, string val)
        {
            if (!string.IsNullOrEmpty(val) && !list.Contains(val))
            {
                list.Add(val);
            }
        }

        public static Encoding GetEncodingByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return Encoding.UTF8;
            switch (name.ToLowerInvariant())
            {
                case "windows-1252":
                case "cp1252":
                    return Win1252;
                case "latin1":
                case "iso-8859-1":
                    return Latin1;
                case "big5":
                    return Big5;
                case "gbk":
                case "gb2312":
                case "gb18030":
                    return Gbk;
                default:
                    return Encoding.UTF8;
            }
        }

        private static byte[] EncodeLossy(Encoding enc, string text)
        {
            Encoding fallbackEnc = Encoding.GetEncoding(
                enc.CodePage,
                new EncoderReplacementFallback("?"),
                new DecoderReplacementFallback("?"));
            return fallbackEnc.GetBytes(text);
        }
    }
}
