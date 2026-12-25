using System.Runtime.Serialization;
using System.Text;

namespace Dnf115;

/// <summary>
/// 服主写进登录器的信息，加在 exe 末尾，发给玩家的只有一个文件。
/// 格式：原 exe + 数据 + 数据长度（8 字节）+ 标记（8 字节）。
/// 公开版仅打包公开元数据和用户选择的底图，不读写账号密码或服务端密钥。
/// 使用独立的格式标记，不解析旧版私有配置。
/// </summary>
[DataContract] internal sealed class LoginPack
{
    [DataMember(Name = "server")] public string Server { get; set; } = "";
    [DataMember(Name = "httpPort")] public int HttpPort { get; set; } = 7000;
    [DataMember(Name = "name")] public string Name { get; set; } = "";
    [DataMember(Name = "subtitle")] public string Subtitle { get; set; } = "";
    [DataMember(Name = "notices")] public string[] Notices { get; set; } = new string[0];
    /// <summary>服务器对玩家开放了网页 GM，登录器上显示入口。</summary>
    [DataMember(Name = "gm")] public bool Gm { get; set; }
    [IgnoreDataMember] public byte[]? Background { get; set; }

    const int MaxSize = 16 << 20;
    static readonly byte[] Mark = Encoding.ASCII.GetBytes("CN56PUB1");

    public void Build(string template, string target)
    {
        byte[] data = Encode();
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var to = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            using (var from = new FileStream(template, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                from.CopyTo(to);
                to.Write(data, 0, data.Length);
                to.Write(BitConverter.GetBytes((long)data.Length), 0, 8);
                to.Write(Mark, 0, 8);
            }
            if (File.Exists(target)) File.Replace(temp, target, null); else File.Move(temp, target);
        }
        finally { AppInfo.TryDelete(temp); }
    }

    /// <summary>没有附加信息返回 null；有但是坏了就抛 InvalidDataException。</summary>
    public static LoginPack? Load(string exe)
    {
        using var file = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length < 16) return null;
        file.Position = file.Length - 16;
        var tail = Take(file, 16);
        if (!tail.Skip(8).SequenceEqual(Mark)) return null;
        long length = BitConverter.ToInt64(tail, 0);
        try
        {
            if (length <= 0 || length > MaxSize || length > file.Length - 16) throw new InvalidDataException();
            file.Position = file.Length - 16 - length;
            return Decode(Take(file, (int)length));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or SerializationException)
        {
            throw new InvalidDataException("登录器文件已损坏，请向服主重新获取。", e);
        }
    }

    byte[] Encode()
    {
        byte[] json = Json.Write(this), image = Background ?? new byte[0];
        if ((long)json.Length + image.Length + 4 > MaxSize) throw new InvalidDataException("登录器信息太大。");
        return BitConverter.GetBytes(json.Length).Concat(json).Concat(image).ToArray();
    }

    static LoginPack Decode(byte[] data)
    {
        using var plain = new MemoryStream(data);
        int length = BitConverter.ToInt32(Take(plain, 4), 0);
        if (length <= 0 || length > plain.Length - 4) throw new InvalidDataException();
        var pack = Json.Read<LoginPack>(Take(plain, length));
        if (pack == null || pack.HttpPort is < 1 or > 65535 || Uri.CheckHostName(pack.Server) != UriHostNameType.IPv4) throw new InvalidDataException();
        if (plain.Position < plain.Length) pack.Background = Take(plain, (int)(plain.Length - plain.Position));
        return pack;
    }

    static byte[] Take(Stream s, int n)
    {
        var data = new byte[n];
        for (int at = 0; at < n;) { int r = s.Read(data, at, n - at); if (r <= 0) throw new EndOfStreamException(); at += r; }
        return data;
    }
}
