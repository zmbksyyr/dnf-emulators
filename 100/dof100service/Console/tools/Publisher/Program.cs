// 发布新版本用的签名工具，只在发布者的电脑上运行。不联网、不上传：生成好文件，自己放到更新服务器上。
//
//   dotnet run --project Console/tools/Publisher -- keygen <私钥文件>
//   dotnet run --project Console/tools/Publisher -- sign <login|console> <文件> <版本号> <更新服务器地址> <私钥文件> <输出文件夹> [更新说明]
//
// sign 会在输出文件夹里生成和服务器一样的目录：
//   dnf100-login/bootstrap.json、dnf100-login/releases/<版本>/DNF100Login.exe
//   dnf100-console-v4/bootstrap.json、dnf100-console-v4/releases/<版本>/DNF100Console.zip
// 先传 releases，再传 bootstrap.json，玩家才不会拿到还没传完的版本。
//
// 协议从登录器 1.0.0 起冻结：{"payload":"base64(JSON)","sig":"base64(RSA-SHA256 PKCS#1 v1.5)"}。
// 登录器一律强制更新（minVersion = 新版本号）；控制台只提醒，由用户自己点。

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

try
{
    switch (args.FirstOrDefault())
    {
        case "keygen" when args.Length == 2:
        {
            if (File.Exists(args[1])) throw new Exception("这个文件已经有了，不覆盖：" + args[1]);
            using var rsa = RSA.Create(3072);
            File.WriteAllText(args[1], rsa.ToXmlString(true));
            Console.WriteLine("私钥已写入 " + args[1] + "，自己保管好，不要放进仓库。");
            Console.WriteLine("公钥（填到 Console/update.local.props 的 UpdatePublicKey）：");
            Console.WriteLine(Convert.ToBase64String(rsa.ExportParameters(false).Modulus!));
            return 0;
        }
        case "sign" when args.Length is 7 or 8: return Sign(args[1], args[2], args[3], args[4].TrimEnd('/'), args[5], args[6], args.Length > 7 ? args[7] : "");
        default:
            Console.WriteLine("用法：keygen <私钥文件> | sign <login|console> <文件> <版本号> <更新服务器地址> <私钥文件> <输出文件夹> [更新说明]");
            return 2;
    }
}
catch (Exception e) { Console.Error.WriteLine("失败：" + e.Message); return 1; }

static int Sign(string product, string file, string version, string baseUrl, string keyFile, string output, string notes)
{
    if (product is not ("login" or "console")) throw new Exception("产品只能是 login 或 console");
    if (!Version.TryParse(version, out _)) throw new Exception("版本号要像 4.1.0 这样");
    byte[] data = File.ReadAllBytes(file);
    string magic = product == "login" ? "MZ" : "PK";
    if (data.Length < 32 || data[0] != magic[0] || data[1] != magic[1]) throw new Exception(product == "login" ? "登录器要给 exe" : "控制台要给 zip");
    string folder = product == "login" ? "dnf100-login" : "dnf100-console-v4", release = $"{folder}/releases/{version}/{(product == "login" ? "DNF100Login.exe" : "DNF100Console.zip")}";
    byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
    {
        v = 1, issued = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), minVersion = product == "login" ? version : "",
        latest = new { version, url = baseUrl + "/" + release, sha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), size = data.LongLength, notes },
    });
    using var rsa = RSA.Create();
    rsa.FromXmlString(File.ReadAllText(keyFile));
    string target = Path.Combine(output, release);
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    File.WriteAllBytes(target, data);
    File.WriteAllText(Path.Combine(output, folder, "bootstrap.json"), JsonSerializer.Serialize(new
    {
        payload = Convert.ToBase64String(payload), sig = Convert.ToBase64String(rsa.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)),
    }), new UTF8Encoding(false));
    Console.WriteLine("生成好了：" + Path.GetFullPath(Path.Combine(output, folder)));
    return 0;
}
