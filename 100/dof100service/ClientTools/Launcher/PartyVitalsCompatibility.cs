using System.ComponentModel;
using System.Runtime.InteropServices;
using static Native;

internal static class PartyVitalsCompatibility
{
    internal const int Site=0x36811FB,End=0x3681208;
    internal const string Original="E8B02B90008B983C0400008BFB";
    internal static bool NativeRequested(string? value)=>value switch
    {null or "" or "0"=>false,"1"=>true,_=>throw new InvalidDataException("SERVE100_NATIVE_PARTY_VITALS must be 0 or 1.")};
    internal static bool Ready(bool native,bool patched,bool verified)=>native?verified&&!patched:patched;
    internal static readonly (int Rva,string Bytes)[] Anchors=
    [
        (Site,Original),
        (0x3F83DB0,"488D4150C3"),
        (0x3F83230,"488B81D0060000C3"),
        (0x3C76390,"4883EC28488B01BA03000000FF90880F0000"),
        (0x3C77970,"4883EC28488B01BA03000000FF90880F0000"),
        (0x5079770,"4D3BC17C038BC2C3"),
        (0x5079720,"660F6ED2660F6ED9")
    ];
    internal static void Validate(Func<int,int,byte[]?> read)
    {
        foreach(var (rva,bytes) in Anchors)
            if(read(rva,bytes.Length/2)?.SequenceEqual(Convert.FromHexString(bytes))!=true)
                throw new InvalidDataException("队伍血蓝条入口版本不匹配。");
    }
    internal static bool HasActiveFrame(long image,long ip,ReadOnlySpan<byte> stack)
    {
        bool Inside(long value)=>value>=image+0x3680B60&&value<image+0x3681779;
        if(Inside(ip))return true;
        for(int at=0;at+8<=stack.Length;at+=8)
            if(Inside(System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(stack[at..])))return true;
        return false;
    }
    internal static void Apply(byte[] patch,Action<byte[]> write,Func<byte[]?> read)
    {
        byte[] original=Convert.FromHexString(Original);
        if(patch.Length!=original.Length||patch[0]!=0xE9||read()?.SequenceEqual(original)!=true)
            throw new InvalidDataException("队伍血蓝条入口已变化。");
        try
        {
            write(patch);
            if(read()?.SequenceEqual(patch)!=true)throw new IOException("队伍血蓝条写入复核失败。");
        }
        catch(Exception failure)
        {
            try
            {
                write(original);
                if(read()?.SequenceEqual(original)!=true)throw new IOException("队伍血蓝条恢复复核失败。");
            }
            catch(Exception rollback){throw new PartyVitalsRollbackException(failure,rollback);}
            throw;
        }
    }
}

internal sealed class PartyVitalsRollbackException(Exception failure,Exception rollback)
    : IOException("队伍血蓝条入口无法确认恢复。",new AggregateException(failure,rollback));

internal static partial class Program
{
    static bool PartyVitalsReady(Target target)=>PartyVitalsCompatibility.Ready(NativePartyVitals,target.PartyVitals,target.NativePartyVitalsVerified);
    static void CheckNativePartyVitals(Target target)
    {
        if(!target.SceneCompat)return; // Wait for the paired native image/layout to finish loading.
        var bytes=Read(target.Handle,target.Base+PartyVitalsCompatibility.Site,PartyVitalsCompatibility.Original.Length/2);
        if(bytes is null)return;
        if(!bytes.SequenceEqual(Convert.FromHexString(PartyVitalsCompatibility.Original)))
            throw new InvalidDataException("Native party vitals verification requires the original unpatched HUD entry.");
        if(target.NativePartyVitalsVerified)return;
        PartyVitalsCompatibility.Validate((rva,size)=>Read(target.Handle,target.Base+rva,size));
        target.NativePartyVitalsVerified=true;
        Log("PARTY_NATIVE_VITALS_VERIFIED pid="+target.Process.Id+"; original HUD bytes verified; party vitals memory patch disabled; UI=NOT_OBSERVED");
    }
    static void TryPatchPartyVitals(Target target)
    {
        if(target.PartyVitals||!PartyVitalsCompatibility.Anchors.All(e=>Read(target.Handle,target.Base+e.Rva,e.Bytes.Length/2)?.SequenceEqual(Convert.FromHexString(e.Bytes))==true))return;
        Suspend(target);
        long block=0;bool installed=false,resume=true,safeToFree=true;
        try
        {
            PartyVitalsCompatibility.Validate((rva,size)=>Read(target.Handle,target.Base+rva,size));
            if(!IsOwnedCompatibilityIdle(target,(image,ip,stack)=>PartyVitalsCompatibility.HasActiveFrame(image,ip,stack)))return;
            for(long near=target.Base+0x1B000000;near<target.Base+0x70000000;near+=0x10000)
            {
                block=VirtualAllocEx(target.Handle,(nint)near,0x1000,0x3000,0x04).ToInt64();
                if(block!=0)break;
            }
            if(block==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Allocate party vitals bridge");
            byte[] code=Bind(Convert.FromHexString(PartyVitalsStub.Code),0x1111111111111111,target.Base);
            code=Bind(code,0x2222222222222222,target.Base+PartyVitalsCompatibility.End);
            Write(target.Handle,block,code);Protect(target.Handle,block,0x1000,0x20);
            if(!FlushInstructionCache(target.Handle,(nint)block,(nuint)code.Length)||Read(target.Handle,block,code.Length)?.SequenceEqual(code)!=true)
                throw new IOException("队伍血蓝条桥复核失败。");
            byte[] patch=Enumerable.Repeat((byte)0x90,PartyVitalsCompatibility.Original.Length/2).ToArray();
            byte[] jump=RelativeCall(target.Base+PartyVitalsCompatibility.Site,block);jump[0]=0xE9;jump.CopyTo(patch,0);
            long site=target.Base+PartyVitalsCompatibility.Site;uint? protection=null;
            void WriteEntry(byte[] bytes)
            {
                uint old=Protect(target.Handle,site,bytes.Length,0x40);protection??=old;
                Write(target.Handle,site,bytes);
                if(!FlushInstructionCache(target.Handle,(nint)site,(nuint)bytes.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
                Protect(target.Handle,site,bytes.Length,protection.Value);
            }
            try{PartyVitalsCompatibility.Apply(patch,WriteEntry,()=>Read(target.Handle,site,patch.Length));}
            catch(PartyVitalsRollbackException)
            {
                safeToFree=false;resume=false;
                if(!TerminateProcess(target.Handle,1))throw new Win32Exception(Marshal.GetLastWin32Error(),"Terminate owned client after unverified party HUD rollback");
                throw;
            }
            installed=true;target.PartyVitals=true;
            Log("PARTY_LOCAL_VITALS_READY pid="+target.Process.Id+"; local actor HP/MP use separate native ratios; remote member cache retained");
        }
        finally
        {
            if(!installed&&safeToFree&&block!=0)VirtualFreeEx(target.Handle,(nint)block,0,0x8000);
            if(resume)Resume(target);
        }
    }
}
