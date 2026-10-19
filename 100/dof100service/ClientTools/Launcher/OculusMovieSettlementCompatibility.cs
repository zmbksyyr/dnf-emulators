using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using static Native;

internal static class OculusMovieSettlementCompatibility
{
    internal static bool NativeRequested(string? value)=>value switch
    {null or "" or "0"=>false,"1"=>true,_=>throw new InvalidDataException("SERVE100_NATIVE_OCULUS_MOVIE must be 0 or 1.")};
    internal static bool Ready(bool native,bool patched,bool verified)=>native?verified&&!patched:patched;
    internal static readonly (int Rva,string Bytes)[] Entries =
    [
        (0x33D9D10,"488BC4574881EC00010000"),
        (0x2B55BA0,"40534883EC20")
    ];
    internal static void Validate(Func<int,int,byte[]?> read)
    {
        foreach(var entry in Entries)
            if(read(entry.Rva,entry.Bytes.Length/2)?.SequenceEqual(Convert.FromHexString(entry.Bytes))!=true)
                throw new InvalidDataException("洞察剧情与结算入口版本不匹配。");
    }
    internal static bool HasActiveFrame(long image,long ip,ReadOnlySpan<byte> stack)
    {
        bool Inside(long address)=>address>=image+0x33D9D10&&address<image+0x33DA2D1
            ||address>=image+0x2B55BA0&&address<image+0x2B55C30;
        if(Inside(ip))return true;
        for(int at=0;at+8<=stack.Length;at+=8)
            if(Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[at..])))return true;
        return false;
    }
    internal static void Apply(byte[][] patches,Action<int,byte[]> write,Func<int,byte[]?> read)
    {
        if(patches.Length!=Entries.Length)throw new InvalidDataException("Incomplete movie settlement bridge");
        Validate((rva,_)=>read(Array.FindIndex(Entries,e=>e.Rva==rva)));
        try
        {
            for(int index=0;index<Entries.Length;index++)
            {
                if(patches[index].Length!=Entries[index].Bytes.Length/2||patches[index][0]!=0xE9)
                    throw new InvalidDataException("Incomplete movie settlement jump");
                write(index,patches[index]);
                if(read(index)?.SequenceEqual(patches[index])!=true)throw new IOException("Movie settlement bridge readback failed");
            }
        }
        catch(Exception failure)
        {
            List<Exception> errors=[failure];
            for(int index=Entries.Length-1;index>=0;index--)
                try
                {
                    byte[] original=Convert.FromHexString(Entries[index].Bytes);
                    write(index,original);
                    if(read(index)?.SequenceEqual(original)!=true)throw new IOException("Movie settlement rollback readback failed");
                }
                catch(Exception rollback){errors.Add(rollback);}
            if(errors.Count>1)throw new VideoAbsolutePathRollbackException(failure,new AggregateException(errors.Skip(1)));
            throw;
        }
    }
}

internal static partial class Program
{
    static bool OculusMovieReady(Target target)=>OculusMovieSettlementCompatibility.Ready(NativeOculusMovie,target.OculusMovieSettlement,target.NativeOculusMovieVerified);
    static void CheckNativeOculusMovie(Target target)
    {
        if(!target.SceneCompat)return;
        foreach(var (rva,bytes) in OculusMovieSettlementCompatibility.Entries)
        {
            var actual=Read(target.Handle,target.Base+rva,bytes.Length/2);
            if(actual is null)return;
            if(!actual.SequenceEqual(Convert.FromHexString(bytes)))
                throw new InvalidDataException("Native Oculus movie verification requires the original unpatched entries.");
        }
        if(target.NativeOculusMovieVerified)return;
        target.NativeOculusMovieVerified=true;
        Log("OCULUS_NATIVE_MOVIE_VERIFIED pid="+target.Process.Id+"; original N31 and movie-update bytes verified; movie settlement memory patch disabled; UI=NOT_OBSERVED");
    }
    static void TryPatchOculusMovieSettlement(Target target)
    {
        const string ready="OCULUS_MOVIE_SETTLEMENT_READY";
        if(target.OculusMovieSettlement||!OculusMovieSettlementCompatibility.Entries.All(e=>
            Read(target.Handle,target.Base+e.Rva,e.Bytes.Length/2)?.SequenceEqual(Convert.FromHexString(e.Bytes))==true))return;
        Suspend(target);
        long block=0;bool installed=false,resume=true,safeToFree=true;
        try
        {
            OculusMovieSettlementCompatibility.Validate((rva,size)=>Read(target.Handle,target.Base+rva,size));
            if(!IsOwnedCompatibilityIdle(target,(image,ip,stack)=>OculusMovieSettlementCompatibility.HasActiveFrame(image,ip,stack)))return;
            for(long near=target.Base+0x1B000000;near<target.Base+0x70000000;near+=0x10000)
            {
                block=VirtualAllocEx(target.Handle,(nint)near,0x2000,0x3000,0x04).ToInt64();
                if(block!=0)break;
            }
            if(block==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Allocate Oculus movie settlement bridge");
            byte[] code=Convert.FromHexString(OculusMovieSettlementStub.Code);
            code=Bind(code,0x1111111111111111,target.Base);
            code=Bind(code,0x2222222222222222,block+0x1000);
            code=Bind(code,0x3333333333333333,target.Base+0x33D9D1B);
            code=Bind(code,0x4444444444444444,target.Base+0x2B55BA6);
            Write(target.Handle,block,code);Protect(target.Handle,block,0x1000,0x20);
            if(!FlushInstructionCache(target.Handle,(nint)block,(nuint)code.Length)||Read(target.Handle,block,code.Length)?.SequenceEqual(code)!=true)
                throw new IOException("洞察剧情结算桥复验失败。");
            byte[][] patches=OculusMovieSettlementCompatibility.Entries.Select((entry,index)=>
            {
                byte[] jump=RelativeCall(target.Base+entry.Rva,block+(index==0?0:OculusMovieSettlementStub.Update));
                jump[0]=0xE9;
                byte[] bytes=Enumerable.Repeat((byte)0x90,entry.Bytes.Length/2).ToArray();jump.CopyTo(bytes,0);return bytes;
            }).ToArray();
            uint?[] protections=new uint?[patches.Length];
            void WriteEntry(int index,byte[] bytes)
            {
                long site=target.Base+OculusMovieSettlementCompatibility.Entries[index].Rva;
                uint old=Protect(target.Handle,site,bytes.Length,0x40);
                protections[index]??=old;
                Write(target.Handle,site,bytes);
                if(!FlushInstructionCache(target.Handle,(nint)site,(nuint)bytes.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
                Protect(target.Handle,site,bytes.Length,protections[index]!.Value);
            }
            try{OculusMovieSettlementCompatibility.Apply(patches,WriteEntry,index=>Read(target.Handle,target.Base+OculusMovieSettlementCompatibility.Entries[index].Rva,patches[index].Length));}
            catch(VideoAbsolutePathRollbackException)
            {
                safeToFree=false;resume=false;
                if(!TerminateProcess(target.Handle,1))throw new Win32Exception(Marshal.GetLastWin32Error(),"Terminate owned client after unverified movie bridge rollback");
                throw;
            }
            installed=true;target.OculusMovieSettlement=true;target.Seen.Add(ready);
            Log(ready+" pid="+target.Process.Id+" data="+(block+0x1000).ToString("X")+"; Oculus native movie completion precedes N31/C46; one UI-thread pending record");
        }
        finally
        {
            if(!installed&&safeToFree&&block!=0)VirtualFreeEx(target.Handle,(nint)block,0,0x8000);
            if(resume)Resume(target);
        }
    }
}
