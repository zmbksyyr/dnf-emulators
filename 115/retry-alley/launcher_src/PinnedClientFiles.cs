using System.Diagnostics;
using System.Security.Cryptography;

namespace NativeLauncher;

internal static class PinnedClientFiles
{
    internal const string RequiredVersion = "56.2.17.0";
    private static readonly (string Name, long Length, string Hash)[] Required =
    [
        ("DNF.exe", 299823104L, "36BA391EB239B31BB6C1083A9D06D162727D82A751B0FD503FA7CF08A10FA3C8"),
        ("Script.pvf", 849197648L, "2A13C00B3B1F310F3BA987AF5B4E3A06AC9F564ADC55A353345A4D074C247ECC"),
        ("sk.dat", 2944L, "C3AAADEA3EDC580C2A2ECC87DCE3328976CB53216BA9DAE61E3758EA79BE4379")
    ];

    internal static void Validate(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new IOException("请选择客户端目录。");
        string root = Path.GetFullPath(directory);
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException("请选择本机客户端目录。");
        foreach (var file in Required)
            if (!File.Exists(Path.Combine(root, file.Name)))
                throw new FileNotFoundException($"客户端缺少 {file.Name}，请检查 {RequiredVersion} 目录。", file.Name);

        var version = FileVersionInfo.GetVersionInfo(Path.Combine(root, "DNF.exe"));
        if ($"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}.{version.FilePrivatePart}" != RequiredVersion)
            throw new InvalidDataException($"DNF.exe 文件版本不符，需要 {RequiredVersion}。");
        foreach (var file in Required)
        {
            using var reader = new FileStream(Path.Combine(root, file.Name), FileMode.Open, FileAccess.Read,
                FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
            if (reader.Length != file.Length || !StringComparer.Ordinal.Equals(Convert.ToHexString(SHA256.HashData(reader)), file.Hash))
                throw new InvalidDataException($"{file.Name} 与 {RequiredVersion} 基线校验值不符，请更换完整的客户端目录。");
        }
    }

    // This command only reads local files. It never creates a client, opens a session or changes settings.
    internal static int CheckOnly(string[] args)
    {
        if (args.Length != 2 || !Path.IsPathFullyQualified(args[1])) return 2;
        try { Validate(args[1]); return 0; }
        catch (FileNotFoundException) { return 3; }
        catch (InvalidDataException) { return 4; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return 5; }
    }
}
