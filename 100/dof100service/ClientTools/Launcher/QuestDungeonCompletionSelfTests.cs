using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class QuestDungeonCompletionSelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void Probe(IntPtr resource, IntPtr state, int quest);

    internal static int Run()
    {
        int count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidDataException("副本任务领取自测失败：" + name);
            count++;
        }
        try
        {
            var signatures = QuestDungeonCompletionCompatibility.Signatures.ToDictionary(s => s.Rva, s => Convert.FromHexString(s.Bytes));
            QuestDungeonCompletionCompatibility.Validate((rva, size) => signatures[rva]);
            Check(true, "matched native entry and resource layout accepted");
            foreach (var entry in signatures)
                for (int index = 0; index < entry.Value.Length; index++)
                {
                    byte[] corrupt = entry.Value.ToArray(); corrupt[index] ^= 1;
                    bool rejected = false;
                    try { QuestDungeonCompletionCompatibility.Validate((rva, size) => rva == entry.Key ? corrupt : signatures[rva]); }
                    catch (InvalidDataException) { rejected = true; }
                    Check(rejected, "every signature byte rejects mismatch");
                }
            bool unreadable = false;
            try { QuestDungeonCompletionCompatibility.Validate((rva, size) => null); }
            catch (InvalidDataException) { unreadable = true; }
            Check(unreadable, "unreadable entry rejects installation");
            const long image = 0x140000000;
            Check(QuestDungeonCompletionCompatibility.HasActiveFrame(image, image + 0x3177BD0, []), "entry frame defers installation");
            Check(QuestDungeonCompletionCompatibility.HasActiveFrame(image, image + 0x3177DCD, []), "last return defers installation");
            byte[] stack = new byte[24];
            BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8), image + 0x3177CC9);
            Check(QuestDungeonCompletionCompatibility.HasActiveFrame(image, image + 0x3A4BED0, stack), "callee returning into completion defers installation");
            BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8), image + 0x3177DCE);
            Check(!QuestDungeonCompletionCompatibility.HasActiveFrame(image, image + 0x3177DCE, stack), "completed frame permits installation");
            Execute(Check);
            Console.WriteLine($"Quest dungeon completion self-test: {count}/{count}; clear-map/hunt-enemy objectives, native CALL/CMP/JNE and Win64 ABI; no game launched");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static void Execute(Action<bool, string> check)
    {
        IntPtr process = new(-1);
        IntPtr memory = Native.VirtualAllocEx(process, IntPtr.Zero, 4096, 0x3000, 4);
        if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr resource = Marshal.AllocHGlobal(0x600), state = Marshal.AllocHGlobal(0x100);
        try
        {
            const int predicateOffset = 0x200, getterOffset = 0x800;
            long image = memory.ToInt64() + getterOffset - 0x3A4BED0;
            byte[] code = Convert.FromHexString(QuestDungeonCompletionStub.Code);
            byte[] placeholder = BitConverter.GetBytes(0x1111111111111111L);
            for (int offset = 0; offset + 8 <= code.Length; offset++)
                if (code.AsSpan(offset, 8).SequenceEqual(placeholder)) BitConverter.GetBytes(image).CopyTo(code, offset);
            byte[] probe = Convert.FromHexString(QuestDungeonCompletionStub.Probe);
            byte[] getter = Convert.FromHexString(QuestDungeonCompletionStub.Getter);
            check(probe.Length < predicateOffset && predicateOffset + code.Length < getterOffset && getterOffset + getter.Length < 4096,
                "synthetic code regions do not overlap");
            Marshal.Copy(probe, 0, memory, probe.Length);
            Marshal.Copy(code, 0, memory + predicateOffset, code.Length);
            Marshal.Copy(getter, 0, memory + getterOffset, getter.Length);
            if (!Native.VirtualProtectEx(process, memory, 4096, 0x20, out _) ||
                !Native.FlushInstructionCache(process, memory, 4096)) throw new Win32Exception();
            var run = Marshal.GetDelegateForFunctionPointer<Probe>(memory);
            int site = QuestDungeonCompletionStub.ProbeSiteOffset;
            byte[] original = probe.AsSpan(site, 5).ToArray();
            byte[] patch = [0xE8, .. BitConverter.GetBytes(predicateOffset - site - 5)];
            check(probe.AsSpan(site + 5, 5).SequenceEqual(Convert.FromHexString("83F8037506")),
                "original scene CMP and conditional branch follow the replaced CALL");

            void Reset(int quest = 3204)
            {
                Marshal.Copy(new byte[0x600], 0, resource, 0x600);
                Marshal.WriteInt32(resource, 0x480, 3);
                Marshal.WriteInt32(resource, 0x4B0, -1);
                Marshal.WriteInt32(resource, 0x2A8, quest == 3206 ? 308 : 358);
                Marshal.WriteInt32(resource, 0x2AC, quest == 3206 ? 11 : 358);
            }
            void WriteSite(byte[] bytes)
            {
                if (!Native.VirtualProtectEx(process, memory, 4096, 4, out uint previous)) throw new Win32Exception();
                Marshal.Copy(bytes, 0, memory + site, bytes.Length);
                if (!Native.VirtualProtectEx(process, memory, 4096, previous, out _) ||
                    !Native.FlushInstructionCache(process, memory, 4096)) throw new Win32Exception();
            }
            void Case(string name, int scene = 3, int quest = 3204, bool admitted = false, bool nullResource = false)
            {
                byte[] before = new byte[0x600]; Marshal.Copy(resource, before, 0, before.Length);
                IntPtr input = nullResource ? IntPtr.Zero : resource;
                void Run(byte[] siteBytes)
                {
                    Marshal.Copy(new byte[0x100], 0, state, 0x100);
                    Marshal.WriteInt32(state, scene);
                    Marshal.Copy(Enumerable.Repeat((byte)0xA5, 16).ToArray(), 0, state + 0x40, 16);
                    WriteSite(siteBytes); run(input, state, quest);
                }
                Run(original);
                byte[] native = new byte[0x100]; Marshal.Copy(state, native, 0, native.Length);
                Run(patch);
                check(Marshal.ReadInt32(state, 0x60) == 1 && Marshal.ReadIntPtr(state, 0x68) == input,
                    name + " original getter called exactly once with original RCX");
                check(Marshal.ReadInt64(state, 8) == (admitted ? 1 : (long)(uint)scene) &&
                    (Marshal.ReadByte(state, 4) == 1) == (scene != 3 || admitted), name + " native branch or qualified dungeon entry");
                check(Marshal.ReadInt64(state, 0x10) == Marshal.ReadInt64(state, 0x28) &&
                    Marshal.ReadIntPtr(state, 0x18) == Marshal.ReadIntPtr(state, 0x30) &&
                    Marshal.ReadInt64(state, 0x20) == Marshal.ReadInt64(state, 0x38),
                    name + " stack, shadow slots, alignment and nonvolatile inputs retained");
                byte[] after = new byte[0x600]; Marshal.Copy(resource, after, 0, after.Length);
                check(before.SequenceEqual(after), name + " resource read only");
                byte[] actual = new byte[0x100]; Marshal.Copy(state, actual, 0, actual.Length);
                check(native.AsSpan(0x50, 16).SequenceEqual(actual.AsSpan(0x50, 16)) &&
                    native.AsSpan(0x70, 40).SequenceEqual(actual.AsSpan(0x70, 40)),
                    name + " getter volatile register and XMM effects retained");
            }

            foreach (int kind in new[] { 3, 6 })
            {
                const int supported = 3205;
                void ResetCombat() { Reset(supported); Marshal.WriteInt32(resource, 0x480, kind); }
                foreach (int quest in new[] { 1,3145,3197,3198,3199,3200,3201,3202,3203,3204,3205,3206,3210,3211,29999 })
                { ResetCombat(); Case($"combat kind{kind} quest{quest} entry", quest: quest, admitted: true); }
                foreach (int scene in new[] { -1, 0, 1, 2, 4, 9, 10, 11, 13, int.MaxValue })
                { ResetCombat(); Case("native scene " + scene, scene, supported); }
                foreach (int quest in new[] { -1, 0, 30000, int.MaxValue })
                { ResetCombat(); Case("invalid quest " + quest, quest: quest); }
                ResetCombat(); Case("missing quest resource", quest: supported, nullResource: true);
                foreach (var (offset, values) in new (int, int[])[]
                {
                    (0x480, [0,1,2,4,5,7,10,int.MaxValue]), (0x4B0, [0,2,6,11]),
                    (0x598, [-1,1,2,3]), (0x29C, [-1,1,2])
                })
                    foreach (int value in values)
                    {
                        ResetCombat();
                        if (Marshal.ReadInt32(resource, offset) == value) continue;
                        Marshal.WriteInt32(resource, offset, value);
                        Case($"{supported} resource +{offset:X} mismatch {value}", quest: supported);
                    }
                foreach (int npc in new[] { -1,0,11,308,358,595 })
                {
                    ResetCombat(); Marshal.WriteInt32(resource, 0x2AC, npc);
                    Case($"kind{kind} retains completion NPC{npc}", quest: supported, admitted: true);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(state); Marshal.FreeHGlobal(resource);
            Native.VirtualFreeEx(process, memory, 0, 0x8000);
        }
    }
}
