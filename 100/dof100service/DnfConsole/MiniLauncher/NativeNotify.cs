using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static partial class MiniLauncherHost
{
    private const string NativeNotifyBlocksResource = "MiniLauncher.NativeNotify.Blocks.bin";

    // Installs the native-notify adaptations without loading DNF100CN.Launcher.Kernel.dll.
    // The blocks and site patches are the exact output the finished launcher's kernel produces for
    // this pinned client; the payload is embedded in this assembly and pinned by SHA256.
    // The resourcePath block redirects imagepacks2/soundpacks/video/music/replay to an absolute
    // client directory stored at ResourceBaseRva as a uint32 UTF-16 length plus the characters
    // (with trailing backslash). The block code ignores lengths of 0 or >= 0x3FF.
    private const int ResourceBaseRva = 0x15030A20;
    private const int ResourceBaseMaxChars = 0x3FE;

    private static bool WriteResourceBaseDirectory(byte[] blockBlob, string clientDirectory, out string error)
    {
        error = "";
        int offset = 0, blockIndex = -1;
        for (int i = 0; i < NativeNotifyPayload.Blocks.Length; i++)
        {
            var b = NativeNotifyPayload.Blocks[i];
            if (ResourceBaseRva >= b.rva && ResourceBaseRva < b.rva + b.length) { blockIndex = i; offset += ResourceBaseRva - b.rva; break; }
            offset += b.length;
        }
        if (blockIndex < 0) { error = "resource base slot is outside the native-notify blocks"; return false; }
        var block = NativeNotifyPayload.Blocks[blockIndex];
        int blockEnd = offset - (ResourceBaseRva - block.rva) + block.length;

        string directory = Path.GetFullPath(clientDirectory).TrimEnd('\\', '/') + "\\";
        int capacity = Math.Min(ResourceBaseMaxChars, (blockEnd - offset - 4) / 2 - 1);
        if (directory.Length > capacity)
        {
            error = $"client directory is too long for the resource path slot ({directory.Length} > {capacity} chars)";
            return false;
        }

        uint oldLength = BitConverter.ToUInt32(blockBlob, offset);
        Array.Clear(blockBlob, offset, 4 + (int)Math.Max(oldLength + 1, (uint)directory.Length + 1) * 2);
        BitConverter.GetBytes((uint)directory.Length).CopyTo(blockBlob, offset);
        System.Text.Encoding.Unicode.GetBytes(directory).CopyTo(blockBlob, offset + 4);
        Log("Native-notify resource directory: " + directory);
        return true;
    }

    private static bool ApplyNativeNotify(int pid, string expectedImagePath, out string error)
    {
        error = "";
        IntPtr handle = OpenProcess(0x1C38, false, pid);
        if (handle == IntPtr.Zero)
        {
            error = "OpenProcess failed (Win32 " + Marshal.GetLastWin32Error() + ")";
            return false;
        }

        try
        {
            if (!PathEquals(GetImagePath(handle), expectedImagePath))
            {
                error = "not the target client image";
                return false;
            }

            long imageBase = GetMainModuleBase(handle, pid);
            if (imageBase != NativeNotifyPayload.ImageBase)
            {
                error = $"unexpected client image base 0x{imageBase:X}; the built-in native-notify payload " +
                        $"requires 0x{NativeNotifyPayload.ImageBase:X}";
                return false;
            }

            byte[] blockBlob = ReadNativeNotifyBlocks();
            string actualHash = Convert.ToHexString(SHA256.HashData(blockBlob));
            if (!string.Equals(actualHash, NativeNotifyPayload.BlocksSha256, StringComparison.OrdinalIgnoreCase))
            {
                error = "built-in native-notify block payload hash mismatch";
                return false;
            }

            int totalLength = 0;
            foreach (NativeNotifyPayload.BlockSpec block in NativeNotifyPayload.Blocks)
                totalLength += block.length;
            if (totalLength != blockBlob.Length)
            {
                error = "built-in native-notify block payload length mismatch";
                return false;
            }

            if (!WriteResourceBaseDirectory(blockBlob, Path.GetDirectoryName(expectedImagePath)!, out error))
                return false;

            var patches = new (int Rva, byte[] Before, byte[] After)[NativeNotifyPayload.Patches.Length];
            for (int i = 0; i < patches.Length; i++)
            {
                NativeNotifyPayload.PatchSpec spec = NativeNotifyPayload.Patches[i];
                patches[i] = (spec.rva, Convert.FromHexString(spec.beforeHex), Convert.FromHexString(spec.afterHex));
                if (patches[i].Before.Length != patches[i].After.Length)
                {
                    error = $"native-notify patch 0x{spec.rva:X} has mismatched before/after lengths";
                    return false;
                }
            }

            if (!VerifyNativeNotifyPatches(handle, imageBase, patches, out error))
                return false;

            int suspend = NtSuspendProcess(handle);
            if (suspend != 0)
            {
                error = "NtSuspendProcess failed (status 0x" + suspend.ToString("X") + ")";
                return false;
            }

            var allocated = new List<(long Address, int Length)>();
            var applied = new List<(long Address, byte[] Before)>();
            bool success = false;
            try
            {
                if (!VerifyNativeNotifyPatches(handle, imageBase, patches, out error))
                    return false;

                int blobOffset = 0;
                foreach (NativeNotifyPayload.BlockSpec block in NativeNotifyPayload.Blocks)
                {
                    long address = imageBase + block.rva;
                    IntPtr memory = VirtualAllocEx(handle, (IntPtr)address, (UIntPtr)block.length,
                        MemCommitReserve, PageExecuteReadWrite);
                    if (memory == IntPtr.Zero)
                        throw new InvalidOperationException(
                            $"VirtualAllocEx failed at 0x{address:X} (Win32 {Marshal.GetLastWin32Error()})");
                    if (memory.ToInt64() != address)
                    {
                        VirtualFreeEx(handle, memory, UIntPtr.Zero, MemRelease);
                        throw new InvalidOperationException(
                            $"VirtualAllocEx returned 0x{memory.ToInt64():X} instead of 0x{address:X}");
                    }
                    allocated.Add((address, block.length));

                    var blockBytes = new byte[block.length];
                    Buffer.BlockCopy(blockBlob, blobOffset, blockBytes, 0, block.length);
                    blobOffset += block.length;
                    if (!WriteProcessMemory(handle, (IntPtr)address, blockBytes, (UIntPtr)block.length,
                            out UIntPtr written) || written != (UIntPtr)block.length)
                        throw new InvalidOperationException(
                            $"writing native-notify block at 0x{address:X} failed (Win32 {Marshal.GetLastWin32Error()})");
                    if (!VirtualProtectEx(handle, (IntPtr)address, (UIntPtr)block.length,
                            PageExecuteRead, out _))
                        throw new InvalidOperationException(
                            $"protecting native-notify block at 0x{address:X} failed (Win32 {Marshal.GetLastWin32Error()})");
                    if (!FlushInstructionCache(handle, (IntPtr)address, (UIntPtr)block.length))
                        throw new InvalidOperationException(
                            $"flushing native-notify block at 0x{address:X} failed (Win32 {Marshal.GetLastWin32Error()})");
                    byte[]? readBack = ReadBytes(handle, address, block.length);
                    if (readBack is null || !readBack.AsSpan().SequenceEqual(blockBytes))
                        throw new InvalidOperationException($"native-notify block at 0x{address:X} read-back mismatch");
                }

                foreach (var patch in patches)
                {
                    long address = imageBase + patch.Rva;
                    applied.Add((address, patch.Before));
                    WriteCode(handle, address, patch.After);
                }

                foreach (var patch in patches)
                {
                    if (!BytesEqual(handle, imageBase + patch.Rva, patch.After))
                        throw new InvalidOperationException($"native-notify patch 0x{patch.Rva:X} read-back mismatch");
                }
                success = true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
            }
            finally
            {
                if (!success)
                {
                    for (int i = applied.Count - 1; i >= 0; i--)
                    {
                        try { WriteCode(handle, applied[i].Address, applied[i].Before); } catch { }
                    }
                    for (int i = allocated.Count - 1; i >= 0; i--)
                    {
                        try { VirtualFreeEx(handle, (IntPtr)allocated[i].Address, UIntPtr.Zero, MemRelease); } catch { }
                    }
                }
                NtResumeProcess(handle);
            }

            if (!success) return false;

            Log($"Native-notify: built-in payload installed (no kernel DLL); blocks={NativeNotifyPayload.Blocks.Length} " +
                $"patches={patches.Length}");
            Log($"Native-notify applied: stub=0x{imageBase + NativeNotifyPayload.Blocks[0].rva:X} " +
                $"visibility=0x{imageBase + NativeNotifyPayload.Blocks[1].rva:X} " +
                $"deathReport=0x{imageBase + NativeNotifyPayload.Blocks[2].rva:X} " +
                $"resourcePath=0x{imageBase + NativeNotifyPayload.Blocks[3].rva:X}");
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool VerifyNativeNotifyPatches(IntPtr handle, long imageBase,
        (int Rva, byte[] Before, byte[] After)[] patches, out string error)
    {
        error = "";
        foreach (var patch in patches)
        {
            if (!BytesEqual(handle, imageBase + patch.Rva, patch.Before))
            {
                error = $"native-notify patch site 0x{patch.Rva:X} does not match the expected client build";
                return false;
            }
        }
        return true;
    }

    private static byte[] ReadNativeNotifyBlocks()
    {
        using Stream stream = typeof(NativeNotifyPayload).Assembly
            .GetManifestResourceStream(NativeNotifyBlocksResource)
            ?? throw new InvalidOperationException("built-in native-notify block payload is missing");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
