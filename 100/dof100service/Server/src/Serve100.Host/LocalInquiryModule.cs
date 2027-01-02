using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>只读查询：瞬移区域预检（C745）、顺序副本信息（C863）、团本入口次数（C1361）、
/// 查看其他玩家的称号簿（C415）和决斗战绩（C375）。客户端等到回包才继续打开窗口。</summary>
public static class LocalInquiryModule
{
    private const int TitleCategories=5;
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalPartyWorld? world,Func<GameSession,LocalCharacter,int,byte[]> titles,
        ILocalDuelRecordStore records)
    {
        foreach(var (opcode,length) in new (ushort,int)[]{(375,0),(415,2),(745,17),(863,4),(1361,0)})
        {
            if(length>0)BodyProbes.Register(opcode,new ParseBodyProbe(body=>{if(body.Length!=length)throw new ProtocolException("Inquiry body size is invalid");}));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(length,world,titles,records));
        }
    }

    // N589：入口 U32、当前步骤 U8、已通关掩码 U32、可进入次数 U32、其余次数为 0。
    public static byte[] Sequence(uint gate)=>new PacketWriter().U32(gate).U8(0).U32(0).U32(1).U32(0).Bytes();

    // 1/375：角色 U16、页签 U8、是否本人 U8、段位、胜场和连胜，本人再加负场与最近战绩。
    public static byte[] Duel(ushort character,byte view,bool self,LocalDuelRecord score)
    {
        static uint Count(long value)=>(uint)Math.Clamp(value,0,999999999);
        var result=new PacketWriter().U8(1).U16(character).U8(view).U8((byte)(self?1:0))
            .U16(0).U32(Count(score.Wins)).Raw(new byte[23]);
        if(self)result.U32(Count(score.Losses)).Raw(new byte[25]);
        return result.Bytes();
    }

    private sealed class Handler(int length,LocalPartyWorld? world,Func<GameSession,LocalCharacter,int,byte[]> titles,
        ILocalDuelRecordStore records):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>length==0||packet.Body.Length==length;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
            var character=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            ushort Target()=>packet.Body.Length>=2?BinaryPrimitives.ReadUInt16LittleEndian(packet.Body):(ushort)0;
            switch(packet.Opcode)
            {
                case 745:
                    // 目的地能否进入由随后的 C36 判断；不完整请求在参考服回空结果。
                    if(packet.Body.Length<17){await Send(1,745,LocalEntryPackets.Failure(0));break;}
                    await Send(1,745,character is not null&&packet.Body[16]==3?[1]:LocalEntryPackets.Failure(19));
                    break;
                case 863:
                    if(BinaryPrimitives.ReadUInt32LittleEndian(packet.Body) is >0 and var gate)await Send(0,589,Sequence(gate));
                    break;
                case 1361:
                    await Send(1,1361,[1]);
                    await Send(0,LocalRaidPackets.CountersOpcode,LocalRaidPackets.Counters());
                    break;
                case 375 when character is not null:
                    bool self=packet.Body.Length<3||packet.Body[2]!=0||Target() is 0||Target()==character.Id;
                    ushort actor=self?character.Id:Target();
                    if(world is not null)await world.FlushDuelRecordsAsync(token);
                    var score=await records.ReadDuelRecordAsync(actor,token);
                    await Send(1,375,score is {} value?Duel(actor,packet.Body.Length>=4?packet.Body[3]:(byte)0,self,value):[0]);
                    break;
                case 415 when world is not null:
                    var peer=(await world.OnlinePeersAsync(token)).FirstOrDefault(p=>p.Actor==Target());
                    if(peer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} other)break;
                    for(int category=0;category<TitleCategories;category++)
                    {
                        // 首字节 1 表示查看他人，后接对方角色编号。
                        var page=titles(peer.Session,other,category);
                        page[0]=1;
                        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(1),peer.Actor);
                        await Send(0,LocalTitleQuestPackets.Category,page);
                    }
                    break;
            }
            return new("LocalInquiry",packet.Opcode.ToString());
        }
    }
}
