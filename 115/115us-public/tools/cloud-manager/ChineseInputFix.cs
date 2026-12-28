using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SshManager
{
    // Keep this class compatible with the standalone .NET Framework utility.
    internal static class ChineseInputFix
    {
        const string PluginHash = "9B4FBB05126A87688A5D8595033C8D30D98080185D56D66B621B9949392802EB";
        const string TemplateHash = "43B4D2E76A91C318F6CB47C9158FF83E65916EF8282EF8ECE2071277E3EE5014";
        const int MaxBytes = 16383; // plugin's input buffer minus the trailing NUL
        static string Digest(byte[] data)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }

        internal static byte[] DefaultSettings()
        {
            using (var stream = typeof(ChineseInputFix).Assembly.GetManifestResourceStream("ChineseInput.default.ini"))
            using (var buffer = new MemoryStream())
            {
                if (stream == null) throw new IOException("找不到内置配置。");
                stream.CopyTo(buffer);
                byte[] bytes = buffer.ToArray();
                if (Digest(bytes) != TemplateHash) throw new IOException("内置配置校验失败。");
                return bytes;
            }
        }

        // ISO-8859-1 maps bytes 1:1, including legacy Chinese text, BOM and CR/LF.
        static byte[] Edit(byte[] bytes)
        {
            if (bytes.Length > MaxBytes || Array.IndexOf(bytes, (byte)0) >= 0)
                throw new IOException("配置过大或编码不受支持，已保留原文件。");
            var encoding = Encoding.GetEncoding(28591);
            string text = encoding.GetString(bytes);
            const RegexOptions opts = RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant;
            // Corresponds to ini_int: only keys at the start of a line and the first match count.
            var key = Regex.Match(text, @"^name_diag=", opts);
            if (key.Success)
            {
                var match = Regex.Match(text.Substring(key.Index + key.Length), @"\A[ \t]*([01])(?=[ \t]*(?:[#;]|\r?$))", opts);
                if (!match.Success) throw new IOException("name_diag 的值无法识别，已保留原文件。");
                if (match.Groups[1].Value == "0") return bytes;
                byte[] changed = (byte[])bytes.Clone();
                changed[key.Index + key.Length + match.Groups[1].Index] = (byte)'0';
                return changed;
            }
            string newline = text.Contains("\r\n") ? "\r\n" : "\n";
            string added = (text.Length == 0 || text.EndsWith("\n", StringComparison.Ordinal) ? "" : newline)
                + "name_diag=0" + newline;
            if (bytes.Length + added.Length > MaxBytes) throw new IOException("配置接近插件读取上限。");
            return encoding.GetBytes(text + added);
        }

        internal static string Apply(string client)
        {
            string mods = Path.Combine(client, ".115us-mods");
            string plugin = Path.Combine(mods, "ChineseInputProbe.dll");
            if (!File.Exists(Path.Combine(client, "DFO.exe")) || !File.Exists(Path.Combine(client, "Script.pvf")))
                throw new IOException("请选择包含 DFO.exe 和 Script.pvf 的客户端目录。");
            if (!File.Exists(plugin)) throw new IOException("缺少 ChineseInputProbe.dll，请检查客户端是否完整解压。");
            if ((File.GetAttributes(mods) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(plugin) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("插件目录或文件为链接，已跳过。");
            if (new FileInfo(plugin).Length != 236544 || Digest(File.ReadAllBytes(plugin)) != PluginHash)
                throw new IOException("中文插件与配套的 2.4.3 版本不一致，已保留原设置。");
            return ApplySettings(mods);
        }

        internal static string ApplySettings(string mods)
        {
            string file = Path.Combine(mods, "chinese-input.ini");
            bool exists = File.Exists(file);
            if (exists && ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 ||
                           new FileInfo(file).Length > MaxBytes)) throw new IOException("配置为链接或过大。");
            byte[] original = exists ? File.ReadAllBytes(file) : new byte[0];
            byte[] next = exists ? Edit(original) : DefaultSettings();
            if (original.SequenceEqual(next)) return "中文输入补丁已生效，无需重复写入。";
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string backup = file + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff") + ".bak";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(next, 0, next.Length);
                if (!File.ReadAllBytes(temp).SequenceEqual(next)) throw new IOException("写入校验失败。");
                if (!exists)
                {
                    File.Move(temp, file);
                    return "已补齐中文输入配置。";
                }
                if (!File.ReadAllBytes(file).SequenceEqual(original)) throw new IOException("配置刚被修改，请重试。");
                File.Replace(temp, file, backup);
                return "中文输入补丁已应用。原配置已备份到\n" + backup;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
