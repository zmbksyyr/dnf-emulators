using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

/// <summary>37.9.13 图片和音效索引。各目录独立生成，保留原始条目顺序和重名项。</summary>
internal static class NpkIndexCache
{
    private const string IndexName = "NpkIndex.etc";
    private const string Version = "S9A1-NPK-1";
    private const int MaxRaw = 128 * 1024 * 1024;
    private static readonly byte[] NameMask = Encoding.ASCII.GetBytes(
        "puchikon@neople dungeon and fighter " + string.Concat(Enumerable.Repeat("DNF", 74)));

    internal static bool Prepare(string clientDirectory, Action<string> log, bool force = false) =>
        Update(clientDirectory, log, force, clear: false);

    internal static bool Clear(string clientDirectory, Action<string> log) =>
        Update(clientDirectory, log, force: false, clear: true);

    internal static int RunCommand(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length != 3 || args[1] is not ("prepare" or "rebuild" or "clear") ||
            !File.Exists(Path.Combine(args[2], "DNF.exe")) || !Directory.Exists(Path.Combine(args[2], "ImagePacks2")))
        {
            Console.Error.WriteLine("--npk-index prepare|rebuild|clear <包含 DNF.exe 和 ImagePacks2 的客户端目录>");
            return 2;
        }
        try
        {
            var games = Process.GetProcessesByName("DNF");
            foreach (var game in games) game.Dispose();
            if (games.Length != 0 && args[1] != "prepare")
            {
                Console.Error.WriteLine("请先关闭游戏，再重建或清除资源索引。");
                return 2;
            }
            bool ready = args[1] == "clear" ? Clear(args[2], Console.WriteLine)
                : Update(args[2], Console.WriteLine, args[1] == "rebuild", clear: false, keepExisting: games.Length != 0);
            return ready ? 0 : 1;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }

    private static bool Update(string clientDirectory, Action<string> log, bool force, bool clear, bool keepExisting = false)
    {
        bool ready = UpdatePacks("ImagePacks2", "图片");
        // 旧客户端可能没有音效包。即使图片索引已停用或为外部文件，仍独立处理音效。
        if (Directory.Exists(Path.Combine(clientDirectory, "SoundPacks")))
            ready &= UpdatePacks("SoundPacks", "音效");
        return ready;

        bool UpdatePacks(string folder, string label) =>
            UpdateDirectory(Path.GetFullPath(Path.Combine(clientDirectory, folder)), folder, label, log, force, clear, keepExisting);
    }

    private static bool UpdateDirectory(string dir, string folder, string label, Action<string> log, bool force, bool clear, bool keepExisting)
    {
        var timer = Stopwatch.StartNew();
        string index = Path.Combine(dir, IndexName);
        string stamp = index + ".s9a1";
        string lockId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dir.ToUpperInvariant())));
        using var gate = new Mutex(false, @"Local\S9A1.NpkIndex." + lockId);
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(90))) throw new IOException($"另一个启动器仍在更新{label}索引。");
        }
        catch (AbandonedMutexException) { /* 上次生成中断，重新核对文件。 */ }
        try
        {
            bool exists = File.Exists(index);
            bool disabled = File.Exists(Path.Combine(dir, "NpkIndex.s9a1.off"));
            string? previous = null;
            if (exists)
            {
                // 同名手工索引或第三方替换的文件不能按本程序的缓存处理。
                if (File.Exists(stamp) && new FileInfo(stamp).Length <= 256)
                {
                    string[] state = File.ReadAllLines(stamp);
                    if (state.Length == 3 && state[0] == Version && state[1].Length == 64)
                    {
                        using var input = File.OpenRead(index);
                        if (Convert.ToHexString(SHA256.HashData(input)) == state[2]) previous = state[1];
                    }
                }
                if (previous == null)
                {
                    log($"{label}索引与 S9A1 记录不符，已保留原文件。请核对 {folder}/{IndexName} 的来源。");
                    return false;
                }
            }

            if (clear || disabled)
            {
                if (exists && keepExisting) { log($"游戏运行中，未清除现有{label}索引。"); return false; }
                if (exists)
                {
                    File.Delete(index);
                    File.Delete(stamp);
                }
                log(disabled ? $"{label}索引已停用，使用客户端扫描。" : $"已清除 S9A1 {label}索引。");
                return clear;
            }

            var (packs, fingerprint) = Snapshot(dir);
            if (!force && previous == fingerprint)
            {
                log($"命中{label}索引，{packs.Length} 个 NPK，检查耗时 {timer.ElapsedMilliseconds} ms。");
                return true;
            }

            // 旧索引失效后先撤下。构建失败或进程中断时让游戏回到原生扫描。
            if (exists && keepExisting) { log($"游戏运行中，未替换现有{label}索引。"); return false; }
            if (exists) File.Delete(index);
            if (packs.Length == 0) throw new InvalidDataException("没有找到 NPK。");
            log($"正在生成{label}索引，共 {packs.Length} 个 NPK…");
            byte[] bytes = Build(folder, packs, out int entries);
            if (Snapshot(dir).Fingerprint != fingerprint)
                throw new IOException($"生成过程中{label}包发生变化。");

            string digest = Convert.ToHexString(SHA256.HashData(bytes));
            // 同目录发布，先记录归属，最后一步才让客户端看见完整文件。
            Publish(stamp, Encoding.ASCII.GetBytes($"{Version}\n{fingerprint}\n{digest}\n"), overwrite: true);
            Publish(index, bytes, overwrite: false);
            log($"已生成{label}索引，{packs.Length} 个 NPK，{entries} 条记录，{bytes.Length} 字节，耗时 {timer.ElapsedMilliseconds} ms。");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (File.Exists(index))
                throw new IOException($"无法安全更新现有{label}索引，请检查文件占用和目录权限。", e);
            log($"{label}索引未生成，使用客户端扫描。{e.Message}");
            return false;
        }
        finally { gate.ReleaseMutex(); }
    }

    private static (FileInfo[] Packs, string Fingerprint) Snapshot(string dir)
    {
        var packs = new DirectoryInfo(dir).EnumerateFiles("*.npk", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
        foreach (var pack in packs)
        {
            writer.Write(pack.Name);
            writer.Write(pack.Length);
            writer.Write(pack.LastWriteTimeUtc.Ticks);
        }
        return (packs, Convert.ToHexString(SHA256.HashData(data.GetBuffer().AsSpan(0, (int)data.Length))));
    }

    private static byte[] Build(string folder, FileInfo[] packs, out int entries)
    {
        using var raw = new MemoryStream();
        using var writer = new BinaryWriter(raw, Encoding.ASCII, leaveOpen: true);
        entries = 0;
        foreach (var pack in packs) entries += AppendPack(folder, pack, writer);
        if (entries == 0) throw new InvalidDataException("资源目录为空。");
        using var output = new MemoryStream();
        output.Position = 8;
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            raw.WriteTo(zlib);
        byte[] bytes = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes, (int)raw.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        // 客户端 NpkIndex 的位置相关字节编码，序号从 zlib 正文第一个字节开始。
        for (int i = 0; i < bytes.Length - 8; i++)
            bytes[i + 8] = unchecked((byte)(((bytes[i + 8] ^ 0xaa) + 7 * i) ^ 0xaa));
        return bytes;
    }

    private static int AppendPack(string folder, FileInfo pack, BinaryWriter writer)
    {
        if (!System.Text.Ascii.IsValid(pack.Name))
            throw new InvalidDataException($"包名含非 ASCII 字符，保留原生加载方式。{pack.Name}");
        using var file = new FileStream(pack.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> prefix = stackalloc byte[20];
        file.ReadExactly(prefix);
        int count = BinaryPrimitives.ReadInt32LittleEndian(prefix[16..]);
        long headerSize = 20L + 264L * count;
        if (!prefix[..16].SequenceEqual("NeoplePack_Bill\0"u8) || count < 0 ||
            headerSize > 32 * 1024 * 1024 || headerSize + 32 > file.Length)
            throw new InvalidDataException($"包头错误。{pack.Name}");
        byte[] header = new byte[(int)headerSize];
        prefix.CopyTo(header);
        file.ReadExactly(header.AsSpan(20));
        Span<byte> expected = stackalloc byte[32];
        file.ReadExactly(expected);
        if (!SHA256.HashData(header.AsSpan(0, header.Length / 17 * 17)).AsSpan().SequenceEqual(expected))
            throw new InvalidDataException($"目录校验失败。{pack.Name}");

        byte[] path = Encoding.ASCII.GetBytes(folder + "/" + pack.Name);
        writer.Write(count);
        writer.Write(path.Length);
        writer.Write(path);
        for (int n = 0; n < count; n++)
        {
            Span<byte> row = header.AsSpan(20 + n * 264, 264);
            long offset = BinaryPrimitives.ReadUInt32LittleEndian(row);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
            Span<byte> name = row[8..];
            int length = 0;
            while (length < name.Length && (name[length] ^= NameMask[length]) != 0) length++;
            if (length is 0 or 256 || offset < headerSize + 32 || offset + size > file.Length)
                throw new InvalidDataException($"资源条目错误。{pack.Name} #{n}");
            writer.Write(length);
            writer.Write(name[..length]);
            writer.Write(row[..8]);
            if (writer.BaseStream.Length > MaxRaw) throw new InvalidDataException("资源索引超过 128 MiB。");
        }
        return count;
    }

    private static void Publish(string path, byte[] data, bool overwrite)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data);
                file.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite);
        }
        finally { File.Delete(tmp); }
    }
}
