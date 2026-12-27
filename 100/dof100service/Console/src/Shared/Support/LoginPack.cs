using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace Dnf100;

/// <summary>只打包可分发的服务器地址和展示信息；个人设置、密码、GM 配置均不属于此对象。</summary>
[DataContract] internal sealed class LoginPack
{
    public const string ConfigFile = "DNF100登录器.dnfconfig";
    public static string ConfigPath(string exe) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exe))!, ConfigFile);
    [DataMember(Name = "madeAt")] public long MadeAt { get; set; }
    [DataMember(Name = "server")] public string Server { get; set; } = "";
    [DataMember(Name = "httpPort")] public int HttpPort { get; set; } = 7000;
    [DataMember(Name = "name")] public string Name { get; set; } = "";
    [DataMember(Name = "subtitle")] public string Subtitle { get; set; } = "";
    [DataMember(Name = "notices")] public string[] Notices { get; set; } = new string[0];
    /// <summary>局域网登录器连不上更新服务器也能玩；公网的必须先查过更新。</summary>
    [DataMember(Name = "strictUpdate")] public bool StrictUpdate { get; set; }
    /// <summary>登录器启动游戏时释放并加载的插件（Plugins 里的 Key）。旧配置没有这一项，按默认。</summary>
    [DataMember(Name = "plugins")] public string[]? Plugins { get; set; }
    [IgnoreDataMember] public byte[]? Background { get; set; }
    [IgnoreDataMember] public bool External { get; private set; }

    // 格式：原 exe + JSON + 底图 + 两段长度（各 4 字节）+ 8 字节标记，追加在 exe 末尾，不影响运行。
    static readonly byte[] Mark = Encoding.ASCII.GetBytes("DNF100LP");

    /// <summary>所有服使用同一份程序。服务器信息在旁边的配置中，更新 exe 不会覆盖它。</summary>
    public void Build(string template, string target)
    {
        byte[] config = Encode();
        string output = ConfigPath(target);
        string suffix = "." + Guid.NewGuid().ToString("N") + ".tmp";
        string temp = target + suffix, settings = output + suffix;
        try
        {
            File.WriteAllBytes(settings, config);
            using (var to = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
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
            Replace(temp, target);
            Replace(settings, output);
        }
        finally { UpdateFeed.TryDelete(temp); UpdateFeed.TryDelete(settings); }
    }

    static void Replace(string temp, string target)
    {
        if (File.Exists(target)) File.Replace(temp, target, null);
        else File.Move(temp, target);
    }

    public static LoginPack? Load(string exe)
    {
        string path = ConfigPath(exe);
        if (File.Exists(path))
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (file.Length > MaxSize) throw new InvalidDataException();
                return Decode(Take(file, (int)file.Length));
            }
            catch (Exception e) when (e is InvalidDataException or IOException or CryptographicException or UnauthorizedAccessException)
            {
                // 外置配置损坏时不能静默退回另一台服务器并提交已记住的密码。
                throw new InvalidDataException("登录器配置损坏或无法读取，请向服主重新获取 " + ConfigFile + "。", e);
            }
        }
        // 旧版登录器把 JSON 和背景附在 exe 后；仅无外置配置时读取。
        try
        {
            using var file = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long at = Locate(file, out int json, out int image);
            if (at == file.Length || (long)json + image > MaxSize) return null;
            file.Position = at;
            var pack = Json.Read<LoginPack>(Take(file, json));
            if (pack != null && image > 0) pack.Background = Take(file, image);
            return pack;
        }
        catch { return null; }
    }

    // 跨机配置 v1：标识、随机 IV、AES-CBC 密文（JSON 长度、JSON、底图）、HMAC-SHA256。
    // 两端都能自动读取，内置材料不是服主私钥；此格式不能用来保管秘密或证明发布者身份。
    const int MaxSize = 16 << 20;
    static readonly byte[] Header = Encoding.ASCII.GetBytes("DNF100C1");
    static byte[] Key(string purpose, byte[] iv)
    {
        using var hmac = new HMACSHA256(Encoding.ASCII.GetBytes("DNF100/portable-profile/v1/" + purpose));
        return hmac.ComputeHash(iv);
    }

    byte[] Encode()
    {
        byte[] json = Json.Write(this), image = Background ?? Array.Empty<byte>();
        if ((long)json.Length + image.Length + 80 > MaxSize) throw new InvalidDataException("登录器配置过大，请缩小底图。");
        using var aes = Aes.Create();
        aes.GenerateIV();
        aes.Key = Key("encryption", aes.IV);
        using var output = new MemoryStream();
        output.Write(Header, 0, Header.Length);
        output.Write(aes.IV, 0, 16);
        using (var stream = new CryptoStream(output, aes.CreateEncryptor(), CryptoStreamMode.Write, leaveOpen: true))
        {
            stream.Write(BitConverter.GetBytes(json.Length), 0, 4);
            stream.Write(json, 0, json.Length);
            stream.Write(image, 0, image.Length);
        }
        using var mac = new HMACSHA256(Key("authentication", aes.IV));
        byte[] tag = mac.ComputeHash(output.GetBuffer(), 0, (int)output.Length);
        output.Write(tag, 0, tag.Length);
        return output.ToArray();
    }

    static LoginPack Decode(byte[] config)
    {
        int end = config.Length - 32, begin = Header.Length + 16;
        if (end <= begin || (end - begin) % 16 != 0 || !config.Take(Header.Length).SequenceEqual(Header))
            throw new InvalidDataException();
        using var aes = Aes.Create();
        aes.IV = config.Skip(Header.Length).Take(16).ToArray();
        using var mac = new HMACSHA256(Key("authentication", aes.IV));
        byte[] tag = mac.ComputeHash(config, 0, end);
        int diff = 0;
        for (int i = 0; i < tag.Length; i++) diff |= tag[i] ^ config[end + i];
        if (diff != 0) throw new InvalidDataException();
        aes.Key = Key("encryption", aes.IV);
        using var decrypt = aes.CreateDecryptor();
        using var plain = new MemoryStream(decrypt.TransformFinalBlock(config, begin, end - begin));
        int length = BitConverter.ToInt32(Take(plain, 4), 0);
        if (length <= 0 || length > plain.Length - 4) throw new InvalidDataException();
        var pack = Json.Read<LoginPack>(Take(plain, length));
        if (pack == null || pack.HttpPort is < 1 or > 65535 || Uri.CheckHostName(pack.Server) is not (UriHostNameType.IPv4 or UriHostNameType.Dns))
            throw new InvalidDataException();
        if (plain.Position < plain.Length) pack.Background = Take(plain, (int)(plain.Length - plain.Position));
        pack.External = true;
        return pack;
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
