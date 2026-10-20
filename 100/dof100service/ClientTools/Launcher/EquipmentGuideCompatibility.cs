using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using static Native;

internal sealed class EquipmentGuideRollbackException(Exception original,Exception rollback)
    : AggregateException("Equipment guide entry rollback could not be verified",original,rollback);

// Only the equipment-guide dungeon-navigation CALL is replaced. Native quest
// qualification, successful routes and same-target cancellation remain unchanged.
internal static class EquipmentGuideCompatibility
{
    internal const int Site=0xFF620B, NativeNavigation=0x4F0B0B0;
    internal const string Original="E8A04EF103";
    internal static readonly (int Rva,string Bytes)[] Signatures=
    [
        (Site,Original+"84C00F840E010000"),
        (0xFF61BD,"8B5034E8FB370202488B8B8000000084C00F84EB0000008B11"),
        (0xFF6204,"488B0D3DA65309"),
        (0xFF619D,"488B0D2C0F2409"),
        (0xFF630F,"488B0DD20C2409"),
        (0x30199C0,"48895C24084C8B99C00100004C8BD148BBB3010000000100"),
        (0x4979FD0,"488BC44C8948204C8940185556574154415541564157488D"),
        (NativeNavigation,"4883EC284883B9702B070000448BD2762A4C8B81682B07004D8B08498B51184885D27417833A02751244395208750CE84C0C000032C04883C428C341B8FFFFFFFF418BD24883C428E943F6FFFF")
    ];
    internal static void Validate(Func<int,int,byte[]?> read)
    {
        foreach(var signature in Signatures)
        {
            byte[] expected=Convert.FromHexString(signature.Bytes);
            if(read(signature.Rva,expected.Length)?.AsSpan().SequenceEqual(expected)!=true)
                throw new InvalidDataException("装备指南导航入口版本不匹配。");
        }
    }
    internal static bool HasActiveFrame(long image,long ip,ReadOnlySpan<byte> stack)
    {
        bool Inside(long value)=>value>=image+0xFF6140&&value<image+0xFF6347
            ||value>=image+0x4F0B0B0&&value<image+0x4F0B0FD;
        if(Inside(ip))return true;
        for(int at=0;at+8<=stack.Length;at+=8)
            if(Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[at..])))return true;
        return false;
    }
    internal static void ApplyPatch(byte[] patch,Action<byte[]> write,Func<byte[]?> read)
    {
        byte[] original=Convert.FromHexString(Original);
        if(patch.Length!=5||patch[0]!=0xE8||read()?.SequenceEqual(original)!=true)
            throw new InvalidDataException("Equipment guide call is not its complete original entry");
        try
        {
            write(patch);
            if(read()?.SequenceEqual(patch)!=true)throw new IOException("Equipment guide call readback failed");
        }
        catch(Exception failure)
        {
            try
            {
                write(original);
                if(read()?.SequenceEqual(original)!=true)throw new IOException("Equipment guide rollback readback failed");
            }
            catch(Exception rollback){throw new EquipmentGuideRollbackException(failure,rollback);}
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }
}

internal static partial class Program
{
    static void TryPatchEquipmentGuide(Target target)
    {
        const string ready="EQUIPMENT_GUIDE_FEEDBACK_READY";
        if(target.Seen.Contains(ready)||!EquipmentGuideCompatibility.Signatures.All(s=>
            Read(target.Handle,target.Base+s.Rva,s.Bytes.Length/2)?.SequenceEqual(Convert.FromHexString(s.Bytes))==true))return;
        Suspend(target);
        long block=0;bool installed=false,resume=true,safeToFree=true;
        try
        {
            EquipmentGuideCompatibility.Validate((rva,size)=>Read(target.Handle,target.Base+rva,size));
            if(!IsChatCompatibilityIdle(target,(image,ip,stack)=>EquipmentGuideCompatibility.HasActiveFrame(image,ip,stack)))return;
            byte[] code=Bind(Convert.FromHexString(EquipmentGuideStub.Code),0x1111111111111111,target.Base);
            for(long near=target.Base+0x1B000000;near<target.Base+0x70000000;near+=0x10000)
            {
                block=VirtualAllocEx(target.Handle,(nint)near,(nuint)code.Length,0x3000,0x04).ToInt64();
                if(block!=0)break;
            }
            if(block==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Allocate equipment guide bridge");
            Write(target.Handle,block,code);Protect(target.Handle,block,code.Length,0x20);
            if(!FlushInstructionCache(target.Handle,(nint)block,(nuint)code.Length)||Read(target.Handle,block,code.Length)?.SequenceEqual(code)!=true)
                throw new IOException("装备指南桥复验失败。");
            long site=target.Base+EquipmentGuideCompatibility.Site;byte[] patch=RelativeCall(site,block);
            uint? protection=null;
            void WriteEntry(byte[] bytes)
            {
                Write(target.Handle,site,bytes);
                if(!FlushInstructionCache(target.Handle,(nint)site,(nuint)bytes.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            try
            {
                protection=Protect(target.Handle,site,patch.Length,0x40);
                EquipmentGuideCompatibility.ApplyPatch(patch,WriteEntry,()=>Read(target.Handle,site,patch.Length));
                Protect(target.Handle,site,patch.Length,protection.Value);protection=null;
            }
            catch(Exception failure)
            {
                try
                {
                    if(protection is {} originalProtection)
                    {
                        // Restore both bytes and the first captured page protection,
                        // including failure of the initial protection restoration.
                        Protect(target.Handle,site,patch.Length,0x40);
                        WriteEntry(Convert.FromHexString(EquipmentGuideCompatibility.Original));
                        if(Read(target.Handle,site,patch.Length)?.SequenceEqual(Convert.FromHexString(EquipmentGuideCompatibility.Original))!=true)
                            throw new IOException("装备指南入口回滚复验失败。");
                        Protect(target.Handle,site,patch.Length,originalProtection);
                    }
                }
                catch(Exception rollback)
                {
                    safeToFree=false;resume=false;
                    if(!TerminateProcess(target.Handle,1))throw new AggregateException(failure,rollback,new Win32Exception(Marshal.GetLastWin32Error()));
                    throw new AggregateException(failure,rollback);
                }
                throw;
            }
            installed=true;target.Seen.Add(ready);
            Log(ready+"; Ghent route failure identifies prerequisite quests; native routes and cancellation retained");
        }
        finally
        {
            if(!installed&&safeToFree&&block!=0)VirtualFreeEx(target.Handle,(nint)block,0,0x8000);
            if(resume)Resume(target);
        }
    }

}
