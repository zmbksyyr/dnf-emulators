using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GmTool.Core.Utils
{
    public static class StringHelper
    {
        private const uint LCMAP_SIMPLIFIED_CHINESE = 0x02000000;
        private const uint LCMAP_TRADITIONAL_CHINESE = 0x04000000;
        private const uint LOCALE_ZH_CN = 0x0804;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int LCMapStringW(
            uint Locale,
            uint dwMapFlags,
            string lpSrcStr,
            int cchSrc,
            [Out] char[] lpDestStr,
            int cchDest);

        public static bool IsNullOrWhiteSpace(string value)
        {
            if (string.IsNullOrEmpty(value)) return true;
            for (int i = 0; i < value.Length; i++)
            {
                if (!char.IsWhiteSpace(value[i])) return false;
            }
            return true;
        }

        public static string ToSimplifiedChinese(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            return MapChinese(text, LCMAP_SIMPLIFIED_CHINESE);
        }

        /// <summary>
        /// 批量转简体：把要转的字符串拼成一段只调一次系统接口（PVF 字符串表几十万条，逐条调要几百毫秒）。
        /// 繁→简是逐字映射、长度不变，按原长度切回去；万一长度变了就退回逐条转。原数组就地修改。
        /// </summary>
        public static void ToSimplifiedChineseInPlace(string[] arr, IList<int> indexes)
        {
            if (arr == null || indexes == null || indexes.Count == 0) return;
            const int chunkChars = 1 << 20;
            int start = 0;
            while (start < indexes.Count)
            {
                var sb = new StringBuilder();
                int end = start;
                while (end < indexes.Count && (end == start || sb.Length + (arr[indexes[end]] ?? "").Length <= chunkChars))
                {
                    sb.Append(arr[indexes[end]] ?? "");
                    end++;
                }
                string joined = sb.ToString();
                string mapped = joined.Length == 0 ? joined : MapChinese(joined, LCMAP_SIMPLIFIED_CHINESE);
                if (mapped.Length == joined.Length)
                {
                    int pos = 0;
                    for (int k = start; k < end; k++)
                    {
                        int len = (arr[indexes[k]] ?? "").Length;
                        arr[indexes[k]] = mapped.Substring(pos, len);
                        pos += len;
                    }
                }
                else
                {
                    for (int k = start; k < end; k++)
                        arr[indexes[k]] = ToSimplifiedChinese(arr[indexes[k]]);
                }
                start = end;
            }
        }

        public static string ToTraditionalChinese(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            return MapChinese(text, LCMAP_TRADITIONAL_CHINESE);
        }

        private static string MapChinese(string text, uint flags)
        {
            char[] buf = new char[text.Length];
            int len = LCMapStringW(LOCALE_ZH_CN, flags, text, text.Length, buf, buf.Length);
            if (len <= 0) return text;
            return new string(buf, 0, len);
        }

        public static string CombinePath(params string[] parts)
        {
            if (parts == null || parts.Length == 0) return string.Empty;
            string current = parts[0] ?? string.Empty;
            for (int i = 1; i < parts.Length; i++)
            {
                current = Path.Combine(current, parts[i] ?? string.Empty);
            }
            return current;
        }

        public static int AsInt(object val, int fallback = 0)
        {
            if (val == null || val == DBNull.Value) return fallback;
            if (val is int) return (int)val;
            if (val is long) return (int)(long)val;
            if (val is uint) return (int)(uint)val;
            if (val is short) return (short)val;
            if (val is byte) return (byte)val;
            if (val is bool) return (bool)val ? 1 : 0;
            string s = val.ToString().Trim();
            if (s.Length == 0) return fallback;
            int n;
            if (int.TryParse(s, out n)) return n;
            double d;
            if (double.TryParse(s, out d)) return (int)d;
            return fallback;
        }

        public static long AsLong(object val, long fallback = 0)
        {
            if (val == null || val == DBNull.Value) return fallback;
            if (val is long) return (long)val;
            if (val is int) return (int)val;
            if (val is ulong) return (long)(ulong)val;
            if (val is uint) return (uint)val;
            if (val is bool) return (bool)val ? 1L : 0L;
            string s = val.ToString().Trim();
            if (s.Length == 0) return fallback;
            long n;
            if (long.TryParse(s, out n)) return n;
            double d;
            if (double.TryParse(s, out d)) return (long)d;
            return fallback;
        }

        public static string AsText(object val)
        {
            return AsText(val, string.Empty);
        }

        public static string AsText(object val, string fallback)
        {
            if (val == null || val == DBNull.Value) return fallback ?? string.Empty;
            if (val is byte[]) return Encoding.UTF8.GetString((byte[])val);
            string s = val.ToString();
            return string.IsNullOrEmpty(s) ? (fallback ?? string.Empty) : s;
        }

        public static bool AsBool(object val)
        {
            return AsBool(val, false);
        }

        public static bool AsBool(object val, bool fallback)
        {
            if (val == null || val == DBNull.Value) return fallback;
            if (val is bool) return (bool)val;
            if (val is int) return (int)val != 0;
            if (val is long) return (long)val != 0;
            string s = val.ToString().Trim().ToLowerInvariant();
            if (s.Length == 0) return fallback;
            if (s == "1" || s == "true" || s == "yes" || s == "y" || s == "on" || s == "是") return true;
            if (s == "0" || s == "false" || s == "no" || s == "n" || s == "off" || s == "否") return false;
            return fallback;
        }

        public static string SafeFileName(string text)
        {
            return SafeFileName(text, "char");
        }

        public static string SafeFileName(string text, string fallback)
        {
            if (IsNullOrWhiteSpace(text)) return string.IsNullOrEmpty(fallback) ? "char" : fallback;
            char[] invalid = new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool bad = c < 32;
                for (int j = 0; !bad && j < invalid.Length; j++)
                {
                    if (c == invalid[j]) bad = true;
                }
                sb.Append(bad ? '_' : c);
            }
            return sb.ToString();
        }

        public static string ToHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2"));
            }
            return sb.ToString();
        }

        public static byte[] FromHex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return new byte[0];
            string clean = hex.Replace(" ", "").Replace("\r", "").Replace("\n", "").Replace("\t", "");
            if ((clean.Length & 1) != 0) throw new FormatException("十六进制长度必须是偶数");
            byte[] outBytes = new byte[clean.Length / 2];
            for (int i = 0; i < outBytes.Length; i++)
            {
                outBytes[i] = Convert.ToByte(clean.Substring(i * 2, 2), 16);
            }
            return outBytes;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = { "B", "KB", "MB", "GB" };
            double num = bytes;
            int idx = 0;
            while (num >= 1024 && idx < units.Length - 1)
            {
                num /= 1024.0;
                idx++;
            }
            return idx == 0 ? string.Format("{0} B", (long)num) : string.Format("{0:F1} {1}", num, units[idx]);
        }

        public static bool IsAllDigits(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9') return false;
            }
            return true;
        }
    }
}
