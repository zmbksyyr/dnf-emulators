using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static Native;

// The native parser replaces complete-NPC -1 with the start NPC. Therefore the
// raw no-NPC policy cannot be inferred from runtime NPC equality in general.
// Only frozen quests 3204 and 3206 with their individual NPC shapes are admitted.
// Quest 3206 uses the existing server combat-claim policy despite complete-NPC 11.
internal static class QuestDungeonCompletionCompatibility
{
    internal const int Site = 0x3177CC4;
    internal const string Original = "E807428D00";
    internal static readonly (int Rva, string Bytes)[] Signatures =
    [
        (Site, Original + "83F8037520"),
        (0x3177C21, "E8BA041500488BF04885C0"), // resource returned into RSI
        (0x3177CE2, "83F80A7407B9619C0000EB6F"), // native dungeon rejection
        (0x3A4BED0, "40534883EC20488BD9488B0D10AD7E064885C9741E"),
        (0x597F266, "41C7878004000003000000"), // clear-map kind 3
        (0x597D496, "418987B0040000"), // native subtype
        (0x597C7FE, "4189B798050000"), // item reward 0 (ESI=0)
        (0x596951B, "4489A39C020000"), // absent job-change type is 0
        (0x5981E87, "4183BFAC020000FF750E418B87A8020000418987AC020000")
    ];

    internal static void Validate(Func<int, int, byte[]?> read)
    {
        foreach (var signature in Signatures)
        {
            byte[] expected = Convert.FromHexString(signature.Bytes);
            if (read(signature.Rva, expected.Length)?.AsSpan().SequenceEqual(expected) != true)
                throw new InvalidDataException("副本任务领取入口版本不匹配。");
        }
    }

    internal static bool HasActiveFrame(long imageBase, long ip, ReadOnlySpan<byte> stack)
    {
        bool Inside(long value) => value >= imageBase + 0x3177BD0 && value < imageBase + 0x3177DCE;
        if (Inside(ip)) return true;
        for (int offset = 0; offset + 8 <= stack.Length; offset += 8)
            if (Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[offset..]))) return true;
        return false;
    }
}

internal static partial class Program
{
    static void TryPatchQuestDungeonCompletion(Target target)
    {
        if (!QuestDungeonCompletionCompatibility.Signatures.All(signature =>
            Read(target.Handle, target.Base + signature.Rva, signature.Bytes.Length / 2)
                ?.SequenceEqual(Convert.FromHexString(signature.Bytes)) == true)) return;
        Suspend(target);
        long block = 0;
        bool installed = false, safeToFree = true, resume = true;
        try
        {
            QuestDungeonCompletionCompatibility.Validate((rva, size) => Read(target.Handle, target.Base + rva, size));
            if (!IsQuestCompletionIdle(target)) return;
            byte[] code = Bind(Convert.FromHexString(QuestDungeonCompletionStub.Code), 0x1111111111111111, target.Base);
            for (long near = target.Base + 0x1B000000; near < target.Base + 0x70000000; near += 0x10000)
            {
                block = VirtualAllocEx(target.Handle, (nint)near, (nuint)code.Length, 0x3000, 0x04).ToInt64();
                if (block != 0) break;
            }
            if (block == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate quest completion entry");
            Write(target.Handle, block, code);
            Protect(target.Handle, block, code.Length, 0x20);
            if (!FlushInstructionCache(target.Handle, (nint)block, (nuint)code.Length) ||
                Read(target.Handle, block, code.Length)?.SequenceEqual(code) != true)
                throw new IOException("副本任务领取代码复验失败。");
            long site = target.Base + QuestDungeonCompletionCompatibility.Site;
            byte[] patch = RelativeCall(site, block);
            try
            {
                WriteCode(target.Handle, site, patch);
                if (Read(target.Handle, site, patch.Length)?.SequenceEqual(patch) != true)
                    throw new IOException("副本任务领取入口复验失败。");
            }
            catch (Exception originalFailure)
            {
                try
                {
                    byte[] original = Convert.FromHexString(QuestDungeonCompletionCompatibility.Original);
                    WriteCode(target.Handle, site, original);
                    if (Read(target.Handle, site, original.Length)?.SequenceEqual(original) != true)
                        throw new IOException("副本任务领取入口回滚复验失败。");
                }
                catch (Exception rollbackFailure)
                {
                    safeToFree = false;
                    resume = false;
                    if (!TerminateProcess(target.Handle, 1))
                        throw new AggregateException(originalFailure, rollbackFailure, new Win32Exception(Marshal.GetLastWin32Error()));
                    throw new AggregateException(originalFailure, rollbackFailure);
                }
                throw;
            }
            installed = target.QuestDungeonCompletion = true;
            Log("QUEST_DUNGEON_COMPLETION_ENTRY: frozen clear-map quests 3204/3206 open native completion window; active checks and C34 validation retained");
        }
        finally
        {
            if (!installed && safeToFree && block != 0) VirtualFreeEx(target.Handle, (nint)block, 0, 0x8000);
            if (resume) Resume(target);
        }
    }

    static bool IsQuestCompletionIdle(Target target)
    {
        foreach (ProcessThread thread in target.Process.Threads)
        {
            using (thread)
            {
                IntPtr handle = OpenThread(0x48, false, checked((uint)thread.Id));
                if (handle == IntPtr.Zero)
                {
                    int error=Marshal.GetLastWin32Error();
                    if(error==87)return false;
                    throw new Win32Exception(error);
                }
                IntPtr allocation = Marshal.AllocHGlobal(0x4E0);
                try
                {
                    bool active=OwnedThreadInspection.HasActiveFrame(
                        () => ReadOwnedThreadExitCode(handle,thread.Id), () => {
                    if (GetProcessIdOfThread(handle) != target.Process.Id)
                        throw new InvalidDataException("任务线程不属于当前客户端。");
                    IntPtr context = (IntPtr)((allocation.ToInt64() + 15) & ~15L);
                    Marshal.Copy(new byte[0x4D0], 0, context, 0x4D0);
                    Marshal.WriteInt32(context, 0x30, 0x100001);
                    if (!GetThreadContext(handle, context)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    long ip = Marshal.ReadInt64(context, 0xF8), sp = Marshal.ReadInt64(context, 0x98);
                    byte[] basic = new byte[48];
                    if (NtQueryInformationThread(handle, 0, basic, basic.Length, out int returned) != 0 || returned != basic.Length)
                        throw new InvalidDataException("无法核对任务线程栈边界。");
                    long teb = BitConverter.ToInt64(basic, 8);
                    byte[] bounds = Read(target.Handle, checked(teb + 8), 16)
                        ?? throw new InvalidDataException("无法读取任务线程栈边界。");
                    long top = BitConverter.ToInt64(bounds), bottom = BitConverter.ToInt64(bounds, 8);
                    if (sp < bottom || sp > top || top - sp > int.MaxValue)
                        throw new InvalidDataException("任务线程栈指针越界。");
                    byte[] stack = Read(target.Handle, sp, checked((int)(top - sp)))
                        ?? throw new InvalidDataException("无法核对活动任务调用。");
                    return QuestDungeonCompletionCompatibility.HasActiveFrame(target.Base, ip, stack);
                    });
                    if(active)return false;
                }
                finally { Marshal.FreeHGlobal(allocation); CloseHandle(handle); }
            }
        }
        return true;
    }
}
