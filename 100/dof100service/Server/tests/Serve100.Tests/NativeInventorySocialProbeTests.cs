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
        yield return("Native activity, revival, arcade and service probes preserve zero operands and reject missing fields",Gameplay);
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
        _=LocalAvatarCompoundModule.Routes((_,_,_)=>{}).ToArray();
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
    private static Task Gameplay()=>Native(()=>
    {
        _=LocalFateModule.Routes(LocalCommerceModule.Routes(),null!).ToArray();
        _=LocalAbaddonModule.Routes([]).ToArray();
        _=LocalArcadeModule.Routes([]).ToArray();
        _=LocalHpMpModule.Routes(LocalSevenBuffModule.Routes()).ToArray();
        _=LocalBattlePassModule.Routes([],()=>null).ToArray();
        foreach(var body in new byte[][]{[4,0,0,0,16,0,32,0,0],
            Convert.FromHexString("1200000010001A0C0801102B18CFD5E9BE012001200000")})
            Check.Bytes(body,Candidates(18,body).First(Probe(18).Accepts).Body);
        Check.True(Probe(18).Accepts(Decode(Frame(18,new byte[16]))));
        Reject(18,[4,0,0,0,16,0,32,0]);Reject(18,[4,0,0,0,16,0,32,0,2]);
        Fixed(41,[14,0]);
        foreach(var (action,slot) in new (byte,byte)[]{(1,3),(1,4),(4,4)})
        {
            var service=new byte[76];service[0]=action;service[2]=slot;
            Fixed(897,service);
        }
        Fixed(1279,new PacketWriter().U8(1).U32(120).U8(3).U8(2).U32(300).U8(0).U8(0).U16(0).U32(0).Bytes());
        Fixed(1703,new PacketWriter().U16(1).U32(23).U32(1234).U32(20).U32(0).Bytes());
        var social=Convert.FromHexString("07000000000000000000000000020000");
        Check.True(Probe(1772).Accepts(Decode(Frame(1772,social))));
        social[^1]=1;Reject(1772,social);
    });
    private static Task Social()=>Native(()=>
    {
        _=LocalSocialModule.Routes([]).ToArray();
        Fixed(798,new PacketWriter().U8(0).Block("12312123123"u8).Bytes());
        Fixed(798,new PacketWriter().U8(7).Block("local"u8).Bytes());
        Reject(798,[0,0,0,0,0]);
        Reject(798,[250,1,0,0,0,65]);
        Reject(798,[0,2,0,0,0,65,0]);
        var add=new PacketWriter().U16(ushort.MaxValue).U8(1).Block("local"u8).Bytes();
        foreach(var (op,body) in new (ushort,byte[])[]{(290,add),(291,add),(291,add[2..])})
        {
            Check.Bytes(body,Candidates(op,body).First(Probe(op).Accepts).Body);
            Reject(op,body[..^1]);Reject(op,[..body,1]);Reject(op,[..body[..^1],0]);
        }
        var search=new byte[64];search[0]=search[2]=1;search[29]=7;
        var candidates=Candidates(1396,search);
        Check.Equal(61,candidates[0].Body.Length);
        Check.Bytes(search[..62],candidates.First(Probe(1396).Accepts).Body);
        Check.True(Probe(1396).Accepts(Decode(Frame(1396,search))));
        Reject(1396,[]);Reject(1396,search[..61]);Reject(1396,[..search,0]);Reject(1396,[..search[..62],1]);
        // 首个 U16 是玩家自己的编号，类型 2 只有 22 字节；两者都是客户端真实写法，不能拒绝。
        search[0]=0x34;search[1]=0x12;Check.True(Probe(1396).Accepts(Decode(Frame(1396,search))));
        Check.True(LocalSocialPackets.ReadPartySearch(search));
        search[2]=2;Check.True(!LocalSocialPackets.ReadPartySearch(search.AsSpan(0,22)));
    });
}
