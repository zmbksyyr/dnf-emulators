using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class NativeInventorySocialProbeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native pet and disguise probes keep real slots, name boundaries and identifiers",PetAndDisguise);
        yield return("Native avatar probes keep complete fields even when the selected option is zero",Avatar);
        yield return("Native friend and party search probes preserve declared names and observed selectors",Social);
    }

    private static Task Native(Action test)
    {
        bool previous=NativeGameCodec.Enabled;
        try{NativeGameCodec.Enabled=true;test();}
        finally{NativeGameCodec.Enabled=previous;}
        return Task.CompletedTask;
    }
    private static WirePacket Decode(byte[] raw)=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
    private static byte[] Frame(ushort op,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,1,body);
    private static IBodyProbe Probe(ushort op)=>BodyProbes.For(op)??throw new InvalidOperationException("Missing probe for "+op);
    private static void Reject(ushort op,byte[] body)=>Check.True(!Probe(op).Accepts(Decode(Frame(op,body))),"Unexpected acceptance for "+op);
    private static WirePacket[] Candidates(ushort op,byte[] body)
    {
        int block=Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(op)].BlockSize;
        var padded=new byte[(body.Length+block-1)/block*block];
        body.CopyTo(padded,0);
        return NativeGameCodec.LengthCandidates(Frame(op,padded)).Select(Decode).ToArray();
    }
    private static void Fixed(ushort op,byte[] body)
    {
        var candidates=Candidates(op,body);
        Check.Bytes(body,candidates.Single(Probe(op).Accepts).Body);
        for(int n=0;n<body.Length;n++)Reject(op,body[..n]);
        Reject(op,[..body,0]);Reject(op,[..body,1]);
    }
    private static Task PetAndDisguise()=>Native(()=>
    {
        _=LocalPetHatchModule.Routes([]).ToArray();
        _=LocalPetRenameModule.Routes([]).ToArray();
        _=LocalDisguiseModule.Routes([]).ToArray();
        Check.Equal(1,Candidates(102,[7,0,0])[0].Body.Length);
        Fixed(102,[7,0,0]);Fixed(102,[7,100,0]);
        Fixed(211,Convert.FromHexString("028A1300009E9C3F1D"));
        Fixed(211,[2,1,0,0,0,2,0,0,0]);
        Reject(211,[2,1,0,0,0,0,0,0,0]);
        var rename=new PacketWriter().U16(70).U8(7).Block("local"u8).Bytes();
        Fixed(100,rename);
        Reject(100,[70,0,7,0,0,0]);
        Reject(100,new PacketWriter().U16(70).U8(7).Block(new byte[20]).Bytes());
    });
    private static Task Avatar()=>Native(()=>
    {
        _=LocalAvatarCompoundModule.Routes((_,_)=>{}).ToArray();
        _=LocalAvatarDisassemblyModule.Routes((_,_,_)=>{}).ToArray();
        _=LocalAvatarDyeModule.Routes([]).ToArray();
        _=LocalAvatarAbilityChangeModule.Routes([]).ToArray();
        Fixed(99,Convert.FromHexString("41000000640000000100650000002C01000004000000"));
        Fixed(202,Convert.FromHexString("18009FC91900"));
        Fixed(490,[65,0,0,0]);
        Fixed(451,Convert.FromHexString("410022001A0002006400000000"));
        Reject(490,[65,0,224,1]);
        Reject(451,Convert.FromHexString("410022001A00020064000000FF"));
        Reject(202,[24,0,0,0,0,0]);
    });
    private static Task Social()=>Native(()=>
    {
        _=LocalSocialModule.Routes([]).ToArray();
        var add=new PacketWriter().U16(ushort.MaxValue).U8(1).Block("local"u8).Bytes();
        foreach(var (op,body) in new (ushort,byte[])[]{(290,add),(291,add),(291,add[2..])})
        {
            Check.Bytes(body,Candidates(op,body).First(Probe(op).Accepts).Body);
            Reject(op,body[..^1]);Reject(op,[..body,1]);Reject(op,[..body[..^1],0]);
        }
        var search=new byte[64];search[0]=search[2]=1;search[29]=7;
        var candidates=Candidates(1396,search);
        Check.Equal(61,candidates[0].Body.Length);
        Check.Bytes(search[..61],candidates.First(Probe(1396).Accepts).Body);
        Check.True(Probe(1396).Accepts(Decode(Frame(1396,search))));
        Reject(1396,search[..29]);Reject(1396,[..search,0]);
        search[2]=0;Reject(1396,search);
    });
}
