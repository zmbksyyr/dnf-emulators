using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// 37.9.13 图片和音效索引（整合自 S9A1 v3.2.0 的客户端加速补丁）。
/// 各目录独立生成，保留原始条目顺序和重名项。
/// 本文件同时被 net48 控制台编译，因此只使用 .NET Framework 4.8 可用的 API；
/// zlib 外壳由 DeflateStream + Adler-32 手工封装，索引格式与 S9A1 版本一致。
/// </summary>
internal static class NpkIndexCache
{
    private const string IndexName = "NpkIndex.etc";
    private const string Version = "S9A1-NPK-1";
    private const int MaxRaw = 128 * 1024 * 1024;
    private static readonly byte[] NameMask = Encoding.ASCII.GetBytes(
        "puchikon@neople dungeon and fighter " + string.Concat(Enumerable.Repeat("DNF", 74)));
    private static readonly byte[] PackSignature = Encoding.ASCII.GetBytes("NeoplePack_Bill\0");

    internal static bool Prepare(string clientDirectory, Action<string> log, bool force = false) =>
        Update(clientDirectory, log, force, clear: false);

    internal static bool Clear(string clientDirectory, Action<string> log) =>
        Update(clientDirectory, log, force: false, clear: true);

    internal static int RunCommand(string[] args)
    {
        // WinExe 没有控制台句柄时设置编码会抛 IOException；命令行诊断仍然可用，只是不输出文字。
        try { Console.OutputEncoding = new UTF8Encoding(false); }
        catch (IOException) { }
        catch (System.Security.SecurityException) { }
        if (args.Length != 3 || args[1] is not ("prepare" or "rebuild" or "clear") ||
            !File.Exists(Path.Combine(args[2], "DNF.exe")) || !Directory.Exists(Path.Combine(args[2], "ImagePacks2")))
        {
            Console.Error.WriteLine("--npk-index prepare|rebuild|clear <包含 DNF.exe 和 ImagePacks2 的客户端目录>");
            return 2;
        }
        try
        {
            int games = 0;
            foreach (var game in Process.GetProcessesByName("DNF"))
                using (game) if (FromHere(game, Path.GetFullPath(Path.Combine(args[2], "DNF.exe")))) games++;
            if (games != 0 && args[1] != "prepare")
            {
                Console.Error.WriteLine("请先关闭游戏，再重建或清除资源索引。");
                return 2;
            }
            bool ready = args[1] == "clear" ? Clear(args[2], Console.WriteLine)
                : Update(args[2], Console.WriteLine, args[1] == "rebuild", clear: false, keepExisting: games != 0);
            return ready ? 0 : 1;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }

    /// <summary>是不是从这个客户端打开的游戏；读不到路径时按是处理。</summary>
    private static bool FromHere(Process game, string exe)
    {
        try { return string.Equals(game.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase); } catch { return true; }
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
        string lockId = Hex(Sha256(Encoding.UTF8.GetBytes(dir.ToUpperInvariant())));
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
                        if (Hex(Sha256(input)) == state[2]) previous = state[1];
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

            var snapshot = Snapshot(dir);
            if (!force && previous == snapshot.Fingerprint)
            {
                log($"命中{label}索引，{snapshot.Packs.Length} 个 NPK，检查耗时 {timer.ElapsedMilliseconds} ms。");
                return true;
            }

            // 旧索引失效后先撤下。构建失败或进程中断时让游戏回到原生扫描。
            if (exists && keepExisting) { log($"游戏运行中，未替换现有{label}索引。"); return false; }
            if (exists) File.Delete(index);
            if (snapshot.Packs.Length == 0) throw new InvalidDataException("没有找到 NPK。");
            log($"正在生成{label}索引，共 {snapshot.Packs.Length} 个 NPK…");
            byte[] bytes = Build(folder, snapshot.Packs, out int entries);
            if (Snapshot(dir).Fingerprint != snapshot.Fingerprint)
                throw new IOException($"生成过程中{label}包发生变化。");

            string digest = Hex(Sha256(bytes));
            // 同目录发布，先记录归属，最后一步才让客户端看见完整文件。
            Publish(stamp, Encoding.ASCII.GetBytes($"{Version}\n{snapshot.Fingerprint}\n{digest}\n"), overwrite: true);
            Publish(index, bytes, overwrite: false);
            log($"已生成{label}索引，{snapshot.Packs.Length} 个 NPK，{entries} 条记录，{bytes.Length} 字节，耗时 {timer.ElapsedMilliseconds} ms。");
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

    private sealed class SnapshotResult
    {
        public FileInfo[] Packs = new FileInfo[0];
        public string Fingerprint = "";
    }

    private static SnapshotResult Snapshot(string dir)
    {
        var packs = new DirectoryInfo(dir).EnumerateFiles("*.npk", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true))
        {
            foreach (var pack in packs)
            {
                writer.Write(pack.Name);
                writer.Write(pack.Length);
                writer.Write(pack.LastWriteTimeUtc.Ticks);
            }
        }
        return new SnapshotResult { Packs = packs, Fingerprint = Hex(Sha256(data.ToArray())) };
    }

    private static byte[] Build(string folder, FileInfo[] packs, out int entries)
    {
        byte[] raw;
        using (var rawStream = new MemoryStream())
        {
            using (var writer = new BinaryWriter(rawStream, Encoding.ASCII, leaveOpen: true))
            {
                entries = 0;
                foreach (var pack in packs) entries += AppendPack(folder, pack, writer);
            }
            raw = rawStream.ToArray();
        }
        if (entries == 0) throw new InvalidDataException("资源目录为空。");
        byte[] compressed = ZlibCompress(raw);
        byte[] bytes = new byte[8 + compressed.Length];
        WriteInt32(bytes, 0, raw.Length);
        WriteInt32(bytes, 4, compressed.Length);
        Buffer.BlockCopy(compressed, 0, bytes, 8, compressed.Length);
        // 客户端 NpkIndex 的位置相关字节编码，序号从 zlib 正文第一个字节开始。
        for (int i = 0; i < bytes.Length - 8; i++)
            bytes[i + 8] = unchecked((byte)(((bytes[i + 8] ^ 0xaa) + 7 * i) ^ 0xaa));
        return bytes;
    }

    private static byte[] ZlibCompress(byte[] raw)
    {
        using var output = new MemoryStream();
        // zlib 头：CMF=0x78（deflate, 32K window），FLG=0x9C（默认压缩级别，非字典）。
        output.WriteByte(0x78);
        output.WriteByte(0x9C);
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(raw, 0, raw.Length);
        uint a = 1, b = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            a += raw[i];
            if (a >= 65521) a -= 65521;
            b += a;
            if (b >= 65521) b -= 65521;
        }
        uint adler = (b << 16) | a;
        output.WriteByte((byte)(adler >> 24));
        output.WriteByte((byte)(adler >> 16));
        output.WriteByte((byte)(adler >> 8));
        output.WriteByte((byte)adler);
        return output.ToArray();
    }

    private static int AppendPack(string folder, FileInfo pack, BinaryWriter writer)
    {
        byte[] nameBytes = Encoding.ASCII.GetBytes(pack.Name);
        foreach (byte c in nameBytes)
            if (c > 127) throw new InvalidDataException($"包名含非 ASCII 字符，保留原生加载方式。{pack.Name}");
        using var file = new FileStream(pack.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] prefix = new byte[20];
        ReadExactly(file, prefix, 0, prefix.Length);
        int count = ReadInt32(prefix, 16);
        long headerSize = 20L + 264L * count;
        if (!BytesEqual(prefix, 0, PackSignature, 16) || count < 0 ||
            headerSize > 32 * 1024 * 1024 || headerSize + 32 > file.Length)
            throw new InvalidDataException($"包头错误。{pack.Name}");
        byte[] header = new byte[(int)headerSize];
        Buffer.BlockCopy(prefix, 0, header, 0, 20);
        ReadExactly(file, header, 20, (int)headerSize - 20);
        byte[] expected = new byte[32];
        ReadExactly(file, expected, 0, expected.Length);
        using (var sha = SHA256.Create())
        {
            byte[] actual = sha.ComputeHash(header, 0, header.Length / 17 * 17);
            if (!BytesEqual(actual, 0, expected, 32))
                throw new InvalidDataException($"目录校验失败。{pack.Name}");
        }

        byte[] path = Encoding.ASCII.GetBytes(folder + "/" + pack.Name);
        writer.Write(count);
        writer.Write(path.Length);
        writer.Write(path);
        byte[] row = new byte[264];
        for (int n = 0; n < count; n++)
        {
            Buffer.BlockCopy(header, 20 + n * 264, row, 0, 264);
            long offset = ReadUInt32(row, 0);
            long size = ReadUInt32(row, 4);
            int length = 0;
            while (length < 256 && (row[8 + length] ^= NameMask[length]) != 0) length++;
            if (length is 0 or 256 || offset < headerSize + 32 || offset + size > file.Length)
                throw new InvalidDataException($"资源条目错误。{pack.Name} #{n}");
            writer.Write(length);
            writer.Write(row, 8, length);
            writer.Write(row, 0, 8);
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
                file.Write(data, 0, data.Length);
                file.Flush(flushToDisk: true);
            }
            if (overwrite && File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        finally { File.Delete(tmp); }
    }

    private static void ReadExactly(Stream stream, byte[] buffer, int offset, int count)
    {
        while (count > 0)
        {
            int read = stream.Read(buffer, offset, count);
            if (read <= 0) throw new EndOfStreamException("资源包意外结束。");
            offset += read;
            count -= read;
        }
    }

    private static bool BytesEqual(byte[] left, int leftOffset, byte[] right, int count)
    {
        for (int i = 0; i < count; i++)
            if (left[leftOffset + i] != right[i]) return false;
        return true;
    }

    private static int ReadInt32(byte[] data, int offset) =>
        data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);

    private static uint ReadUInt32(byte[] data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

    private static void WriteInt32(byte[] data, int offset, int value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }

    private static byte[] Sha256(byte[] data)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(data);
    }

    private static byte[] Sha256(Stream stream)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(stream);
    }

    private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");
}
