using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dnf115;

// 清单不接受下载地址、目标文件名或命令。
internal sealed record UpdateRelease(string Version, long Size, string Sha256, byte[] Signature, int Format = 1)
{
    internal byte[] SigningData() => Encoding.UTF8.GetBytes(FormattableString.Invariant(
        $"DNF115-console-update-v{Format}\n{Version}\n{Size}\n{Sha256}\n"));

    public System.Version Verify(byte[] key)
    {
        if (Format is not (1 or 2) || !System.Version.TryParse(Version, out var v) || v.Build < 0 || v.ToString(3) != Version ||
            Size is <= 0 or > 128 * 1024 * 1024 || Sha256?.Length != 64 || !Sha256.All(char.IsAsciiHexDigitUpper) ||
            Signature?.Length != 64) throw new InvalidDataException();
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key, out _);
        if (!verifier.VerifyData(SigningData(), Signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) throw new CryptographicException();
        return v;
    }
}

internal sealed class ConsoleUpdate(Uri root, byte[] verifyKey, HttpClient http, Version current, int format = 1)
{
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    // 旧版过渡包固定三项，保留给离线兼容测试。1.0.8 起只检查 v2。
    internal static readonly string[] Files =
        ["Server/DNF115CN.Game.dll", "Console/登录器模板/DNF115登录器.exe", "DNF115控制台.exe"];

    public static ConsoleUpdate? Open()
    {
        using var key = typeof(ConsoleUpdate).Assembly.GetManifestResourceStream("update.verify");
        using var address = typeof(ConsoleUpdate).Assembly.GetManifestResourceStream("update.cdn");
        if (key == null || address == null) return null;
        using var reader = new StreamReader(address);
        if (!Uri.TryCreate(reader.ReadToEnd().Trim(), UriKind.Absolute, out var cdn) ||
            cdn.Scheme is not ("http" or "https") || cdn.HostNameType != UriHostNameType.Dns || cdn.IsLoopback ||
            cdn.AbsolutePath is not ("/dnf115/updates/" or "/dnf115/updates/v2/") || cdn.UserInfo.Length != 0 ||
            cdn.Query.Length != 0 || cdn.Fragment.Length != 0) return null;
        using var bytes = new MemoryStream();
        key.CopyTo(bytes);
        return new(new Uri(cdn, "/dnf115/updates/v2/"), bytes.ToArray(), Client, new Version(ZipUpdate.CurrentText), 2);
    }

    public async Task<UpdateRelease> CheckAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var ct = timeout.Token;
        var uri = new Uri(root, "latest.json?v=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60);
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new Trouble("尚未发布更新", "更新源还没有版本清单。");
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > 4096)
            throw new InvalidDataException();
        await response.Content.LoadIntoBufferAsync(4096, ct).ConfigureAwait(false);
        var data = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var release = JsonSerializer.Deserialize<UpdateRelease>(data) ?? throw new InvalidDataException();
        if (release.Format != format) throw new InvalidDataException();
        release.Verify(verifyKey);
        return release;
    }

    public bool IsNew(UpdateRelease release) => new Version(release.Version) > current;

    public async Task InstallAsync(UpdateRelease release, AppPaths paths, Action ensureStopped,
        IProgress<int> progress, CancellationToken token)
    {
        if (release.Format != format || release.Verify(verifyKey) <= current) throw new InvalidDataException();
        string stage = Path.Combine(paths.Root, ".dnf115-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            using var zip = new FileStream(Path.Combine(stage, "package.zip"), FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            var uri = new Uri(root, $"DNF115-{release.Version}.zip");
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is long size && size != release.Size)
                throw new InvalidDataException();
            using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[81920];
            int last = -1, n;
            while ((n = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (zip.Position + n > release.Size) throw new InvalidDataException();
                await zip.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                int percent = (int)(zip.Position * 100 / release.Size);
                if (percent != last) progress.Report(last = percent);
            }
            if (zip.Position != release.Size) throw new InvalidDataException();
            zip.Position = 0;
            if (Convert.ToHexString(await SHA256.HashDataAsync(zip, token).ConfigureAwait(false)) != release.Sha256)
                throw new InvalidDataException();
            zip.Position = 0;
            if (format == 2)
            {
                ZipUpdate.Install(paths, zip, release, stage, ensureStopped, token);
                return;
            }
            Extract(zip, stage, release.Version);
            token.ThrowIfCancellationRequested();
            ensureStopped();
            token.ThrowIfCancellationRequested();
            Replace(paths, stage);
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static void Extract(Stream stream, string stage, string version)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8);
        if (zip.Entries.Count != Files.Length) throw new InvalidDataException();
        long remaining = 192 * 1024 * 1024;
        foreach (string name in Files)
        {
            var entry = zip.GetEntry(name);
            if (entry == null || entry.Length <= 0 || entry.Length > remaining) throw new InvalidDataException();
            remaining -= entry.Length;
            string output = Path.Combine(stage, Path.GetFileName(name));
            entry.ExtractToFile(output);
            if (new FileInfo(output).Length != entry.Length) throw new InvalidDataException();
            if (name.EndsWith(".exe", StringComparison.Ordinal))
            {
                string? v = FileVersionInfo.GetVersionInfo(output).FileVersion;
                if (v != version && v != version + ".0") throw new InvalidDataException();
            }
        }
    }

    // 同卷重命名允许替换正在运行的单文件控制台。保留可直接覆盖还原的旧文件，失败时倒序恢复。
    internal static void Replace(AppPaths paths, string stage)
    {
        foreach (string name in Files)
        {
            var file = new FileInfo(Path.Combine(paths.Root, name));
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            for (var d = file.Directory; d != null && d.FullName != paths.Root; d = d.Parent)
                if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        }
        var backup = Path.Combine(paths.Root, "更新备份-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        var moved = new Stack<(string Old, string Target)>();
        try
        {
            foreach (string name in Files)
            {
                var old = Path.Combine(backup, name);
                var target = Path.Combine(paths.Root, name);
                Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                File.Move(target, old);
                moved.Push((old, target));
                File.Move(Path.Combine(stage, Path.GetFileName(name)), target);
            }
        }
        catch
        {
            bool restored = true;
            foreach (var (old, target) in moved)
                try { File.Move(old, target, overwrite: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { restored = false; }
            if (!restored) throw new Trouble("需要手动还原", $"请先关闭控制台，再将「{Path.GetFileName(backup)}」内的文件覆盖回程序目录。");
            throw new Trouble("未能替换程序", "原版本已保留。请检查文件是否被占用、目录是否可写，再重试。");
        }
    }
}
