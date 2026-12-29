using System.Security.Cryptography;

namespace Dnf115;

/// <summary>只读检查旧三合一写在游戏目录中的 1.1 辅助文件。不安装、加载或更改客户端。</summary>
internal sealed class AssistFiles
{
    // 与 tools/launcher 中 OfficialAssistLaunch.Hashes 的 9 个版本一致。
    static readonly Dictionary<string, string> Manifest = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gf115_official_assist.dll"] = "E77F7A4E552F67988748B405E8DFAD80205AD7E076A73846D236BF2FEBDC0DD4",
        ["rpc_kit.dll"] = "F7D1FC5ED48245594A7DEDC498FABF6114887190A2ABF3090BE67C7AD871C336",
        ["OneupIngame.exe"] = "50E873DEDE55746A47636241F78C83E23A32DECCD46CDF0DB9C2768407BA107A",
        ["OneupIngameSdk.dll"] = "A42D6552F7FCECAF7DA9B15EC803216542FBE2C4DFF6518DD161F22E94156085",
        ["OneupDnfHelper.dll"] = "93B7316CF982CA32540CEB92EBEF9741FD8387128114C073FE88F7C4F5001803",
        ["ACE-GDPClient64.dll"] = "7C1F271A21342D1605E86FB32F7B446D60B363C0C5CF99AE573645C511A683D4",
        ["ACE-GDPOpenProtocol64.tdr"] = "E6E756CD30AE7DD1F475F9007FA23E82D1C2155B066513CDA46CE1E9380F3B6D",
        ["GameBabyConfig64.dat"] = "EB0884BEE8F648578ACB73CFD7AB5463ED250E5703F091D12BB039AC3168177D",
        ["CrashSight64.dll"] = "2637FB55519D02FF39B1E7C596B534FDFAEB62E704CB431AD9508B814AEC572F",
    };

    public string? Client { get; }
    public string? Scripts { get; }
    public bool Catalog { get; }
    public int Found { get; }
    public int Verified { get; }
    public bool Inaccessible { get; }

    static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    static bool Folder(string path) => Directory.Exists(path) && Plain(path);
    static bool FileAt(string path) => File.Exists(path) && Plain(path);

    // 不读注册清单内容，不把存有包、清单或匹配版本认作“已启用”。
    public AssistFiles(string? client, bool verify)
    {
        if (string.IsNullOrWhiteSpace(client)) return;
        try
        {
            string root = Path.GetFullPath(client!);
            if (!Folder(root) || !FileAt(Path.Combine(root, "DNF.exe"))) return;
            Client = root;
            string mods = Path.Combine(root, "Mods"), scripts = Path.Combine(mods, "Scripts");
            if (Folder(mods) && Folder(scripts)) Scripts = scripts;
            string registry = Path.Combine(root, ".dnf115-mods");
            Catalog = Folder(registry) && FileAt(Path.Combine(registry, "state.json"));
            string assist = Path.Combine(root, "OfficialAssist");
            if (!Folder(assist)) return;
            foreach (var entry in Manifest)
            {
                string path = Path.Combine(assist, entry.Key);
                if (!FileAt(path)) continue;
                Found++;
                if (!verify) continue;
                using var stream = File.OpenRead(path);
                if (stream.Length > 32 * 1024 * 1024) continue;
                using var sha = SHA256.Create();
                if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") == entry.Value) Verified++;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Inaccessible = true;
        }
    }
}
