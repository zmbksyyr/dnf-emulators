using System.Runtime.Serialization;
using System.Text;

namespace Dnf100;

/// <summary>服主制作登录器时写进 exe 里的内容。</summary>
[DataContract] internal sealed class LoginPack
{
    [DataMember(Name = "madeAt")] public long MadeAt { get; set; }
    [DataMember(Name = "server")] public string Server { get; set; } = "";
    [DataMember(Name = "httpPort")] public int HttpPort { get; set; } = 7000;
    [DataMember(Name = "name")] public string Name { get; set; } = "";
    [DataMember(Name = "subtitle")] public string Subtitle { get; set; } = "";
    [DataMember(Name = "notices")] public string[] Notices { get; set; } = new string[0];
    /// <summary>局域网登录器连不上更新服务器也能玩；公网的必须先查过更新。</summary>
    [DataMember(Name = "strictUpdate")] public bool StrictUpdate { get; set; }
    [IgnoreDataMember] public byte[]? Background { get; set; }

    // 格式：原 exe + JSON + 底图 + 两段长度（各 4 字节）+ 8 字节标记，追加在 exe 末尾，不影响运行。
    static readonly byte[] Mark = Encoding.ASCII.GetBytes("DNF100LP");

    /// <summary>把内容写进登录器，生成一个可以直接发给玩家的 exe。模板里已有旧内容时先去掉。</summary>
    public void Build(string template, string target)
    {
        byte[] json = Json.Write(this), image = Background ?? new byte[0];
        string temp = target + ".tmp";
        using (var to = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            using (var from = new FileStream(template, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long length = Locate(from, out _, out _);
                from.Position = 0;
                var buffer = new byte[1 << 16];
                while (length > 0)
                {
                    int n = from.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                    if (n <= 0) throw new EndOfStreamException();
                    to.Write(buffer, 0, n); length -= n;
                }
            }
            foreach (var part in new[] { json, image, BitConverter.GetBytes(json.Length), BitConverter.GetBytes(image.Length), Mark }) to.Write(part, 0, part.Length);
        }
        File.Delete(target);
        File.Move(temp, target);
    }

    public static LoginPack? Load(string exe)
    {
        try
        {
            using var file = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long at = Locate(file, out int json, out int image);
            if (at == file.Length) return null;
            file.Position = at;
            var pack = Json.Read<LoginPack>(Take(file, json));
            if (pack != null && image > 0) pack.Background = Take(file, image);
            return pack;
        }
        catch { return null; }
    }

    static byte[] Take(Stream s, int n)
    {
        var data = new byte[n];
        for (int at = 0; at < n;) { int r = s.Read(data, at, n - at); if (r <= 0) throw new EndOfStreamException(); at += r; }
        return data;
    }

    /// <summary>返回原 exe 的长度；没有附加内容时就是文件长度。</summary>
    static long Locate(FileStream file, out int json, out int image)
    {
        json = image = 0;
        if (file.Length < 16) return file.Length;
        file.Position = file.Length - 16;
        var tail = Take(file, 16);
        for (int i = 0; i < 8; i++) if (tail[8 + i] != Mark[i]) return file.Length;
        json = BitConverter.ToInt32(tail, 0); image = BitConverter.ToInt32(tail, 4);
        long at = file.Length - 16 - json - image;
        return json > 0 && image >= 0 && at > 0 ? at : file.Length;
    }
}
