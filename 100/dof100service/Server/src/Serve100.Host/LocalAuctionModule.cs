using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record LocalAuctionOutcome(string Status,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Account is not null&&Assets is not null?[Account,Assets]:[];
}

public sealed class LocalAuctionExecutor(SqliteStateStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAuctionAction action)return await inner.ExecuteAsync(command,context,token);
        static CommandEffect Reject(string reason)=>new("LocalAuction",new LocalAuctionOutcome(reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Selected:not null}||!LocalEntryRules.Owns(account,context.SessionId,account.Account)
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject("Scene");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            var write=await store.PrepareAuctionAsync(account,before,action,token);
            if(write is null)return new("LocalAuction",new LocalAuctionOutcome("Unchanged"));
            return new("LocalAuction",Prepared:new Prepared(write));
        }
        catch(LocalEntryLeaseException){return Reject("Lease");}
        catch(LocalEntryPersistenceException){return Reject("Persistence");}
        catch(InvalidDataException ex){return Reject(ex.Message);}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalAuction",new LocalAuctionOutcome("Applied",write.ProposedAccount,write.ProposedAssets));
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return new("LocalAuction",new LocalAuctionOutcome("Commit"));}
        }
        public void Dispose()=>write.Dispose();
    }
}

public static class LocalAuctionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,SqliteStateStore store)
    {
        foreach(var route in inner)yield return route;
        var handler=new Handler(store);
        foreach(ushort opcode in new ushort[]{182,183,184,185,186,187,188,189,190,334})
        {
            BodyProbes.Register(opcode,handler);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),handler);
        }
    }

    // CN100 S186 0x1433B7C40, S188 0x1433B75D0. Both copy 208-byte rows.
    // S186 explicitly checks the template at +27 and the stack count at +32.
    public static byte[] Page(LocalAuctionPage page,bool mine,byte mode=0)
    {
        int header=mine?4:8;
        var result=new byte[header+208*page.Rows.Count];
        result[0]=1;result[1]=mode;
        if(mine)result[3]=checked((byte)page.Rows.Count);
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2),page.Count);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6),checked((ushort)page.Rows.Count));
        }
        foreach(var lot in page.Rows)
        {
            var row=result.AsSpan(header,208);header+=208;
            BinaryPrimitives.WriteInt64LittleEndian(row,lot.Id);
            // 0x1449BCB6D projects S188 fields +8,+12,+200,+29 into
            // the common S186 view at +12,+16,+20,+24 respectively.
            Prices(row,lot,page.Now,mine?8:12,mine?200:20,mine?29:24);
            Item(row[(mine?30:25)..],lot);
        }
        return result;
    }

    // S189 0x1433B73F0 initializes the item at +17 of each 192-byte row.
    public static byte[] Bids(LocalAuctionPage page,byte mode=0)
    {
        var result=new byte[4+192*page.Rows.Count];
        result[0]=1;result[1]=mode;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2),checked((ushort)page.Rows.Count));
        int offset=4;
        foreach(var lot in page.Rows)
        {
            var row=result.AsSpan(offset,192);offset+=192;
            BinaryPrimitives.WriteInt64LittleEndian(row,lot.Id);
            // Same projection for S189 at 0x1449BCD3D.
            Prices(row,lot,page.Now,8,188,16);
            Item(row[17..],lot);
        }
        return result;
    }

    // S190：成功字节、U16 条数，每条 21 字节（类别、道具、数量、金币、点券、时间）。
    public static byte[] History(IReadOnlyList<LocalAuctionLogRow> rows)
    {
        var writer=new PacketWriter().U8(1).U16(checked((ushort)rows.Count));
        foreach(var row in rows)writer.U8((byte)row.Kind).U32(row.Template).U32(row.Quantity).U32(row.Gold).U32(row.Cera).U32(checked((uint)row.At));
        return writer.Bytes();
    }

    private static void Prices(Span<byte> row,LocalAuctionLot lot,long now,int bid,int unit,int hours)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(row[bid..],lot.Bid>0?lot.Bid:lot.Opening>0?lot.Opening:uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(row[(bid+4)..],lot.Total);
        BinaryPrimitives.WriteUInt32LittleEndian(row[unit..],lot.Total==uint.MaxValue?uint.MaxValue:lot.Total/lot.Quantity);
        row[hours]=(byte)Math.Clamp((lot.Expires-now+3599)/3600,0,255);
    }

    private static void Item(Span<byte> item,LocalAuctionLot lot)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(item[2..],lot.Template);
        var a=lot.Equipment?.Attributes;
        BinaryPrimitives.WriteUInt32LittleEndian(item[7..],a?.QualitySeed??lot.Quantity);
        if(a==null)return;
        item[6]=a.Reinforcement;
        BinaryPrimitives.WriteUInt16LittleEndian(item[11..],a.Durability);
        BinaryPrimitives.WriteUInt32LittleEndian(item[13..],a.Enchantment);
        item[0]=a.Binding;
        item[17]=a.VisibleAmplificationType;
        BinaryPrimitives.WriteUInt16LittleEndian(item[18..],a.VisibleAmplificationValue);
        item[59]=a.Forge;
        item[65]=a.EnchantUpgradeCount;
    }

    public static bool ValidLength(ushort opcode,ReadOnlySpan<byte> body)=>opcode==190||body.Length>0&&(opcode==334||body[0]<=1)&&opcode switch
    {
        182=>body[0]==0?body.Length is 12 or 13:body.Length==6,
        183=>body.Length==(body[0]==0?37:28),
        184=>body.Length==9,
        185=>body.Length==17,
        186=>body.Length>=10&&body[7]<=40&&body.Length==(body[0]==0?183+8*body[7]:10+4*body[7]),
        187=>body.Length==(body[0]==0?185:12),
        188 or 189=>body.Length==1,
        334=>body.Length==20,
        _=>false
    };

    private sealed record Search(ushort Character,byte Mode,uint[] Templates,int Offset,LocalAuctionFilter Filter);
    private sealed class Handler(SqliteStateStore store):IFrameHandler,IBodyProbe
    {
        private readonly ConditionalWeakTable<GameSession,Search> _searches=new();
        public bool Accepts(WirePacket packet)=>ValidLength(packet.Opcode,packet.Body);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var body=packet.Body;
            ushort op=packet.Opcode,reply=op==187?(ushort)186:op;
            byte mode=op!=334&&body.Length>0&&body[0]==1?(byte)1:(byte)0;
            ValueTask Send(ushort opcode,byte[] data)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,data),token);
            async ValueTask<RouteResult> Fail(string reason)
            {
                await Send(reply,op==334?[0,20,0]:[0,20,0,mode]);
                return new("LocalAuctionRejected",reason);
            }
            var session=context.Session;var account=session.Snapshot.Get<LocalAccountSnapshot>();
            if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}||!LocalEntryRules.Owns(account,session.Id,account.Account)
                ||!Accepts(packet))return await Fail("Unsupported auction request or scene");
            ushort U16(int offset)=>BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset));
            uint U32(int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset));
            long I64(int offset)=>BinaryPrimitives.ReadInt64LittleEndian(body.AsSpan(offset));
            async ValueTask SearchPage(Search search)
            {
                var page=search.Mode==1?await store.GoldPageAsync(null,search.Templates,search.Offset,token):
                    await store.AuctionPageAsync(null,search.Templates,search.Offset,token,filter:search.Filter);
                await Send(186,Page(page,false,search.Mode));
            }
            switch(op)
            {
                case 190:await Send(190,History(await store.AuctionLogAsync(actor.Id,token)));return new("LocalAuctionHistory");
                case 182:
                {
                    var price=await store.AuctionQuoteAsync(U32(1),token,mode==1);
                    byte[] quote=new byte[58];quote[0]=1;quote[1]=mode;
                    BinaryPrimitives.WriteUInt32LittleEndian(quote.AsSpan(2),price.Price);
                    for(int i=0;i<6;i++)
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(quote.AsSpan(10+4*i),price.Prices[i]);
                        BinaryPrimitives.WriteUInt32LittleEndian(quote.AsSpan(34+4*i),price.Volumes[i]);
                    }
                    await Send(182,quote);return new("LocalAuctionPrice");
                }
                case 186:case 187:
                {
                    if(U32(1)>int.MaxValue)return await Fail("Invalid auction offset");
                    ushort category=U16(op==186?8:5);
                    uint[] templates=op==186?Enumerable.Range(0,body[7]).Select(i=>U32(10+i*(mode==1?4:8))).ToArray():[];
                    if(mode==1&&category is >=40101 and <=40115)templates=[LocalGoldAction.Tier(category)];
                    int tail=16+8*templates.Length;
                    var filter=mode==1?new LocalAuctionFilter():op==186?
                        new(category,8,body[5],body[6],MinForge:body[tail],MaxForge:body[tail+1]):
                        new(category,body[7],body[8],body[9],body[10],body[11],body[18],body[19]);
                    var query=new Search(actor.Id,mode,templates.Where(t=>t!=0).ToArray(),(int)U32(1),filter);
                    _searches.AddOrUpdate(session,query);
                    await SearchPage(query);return new("LocalAuctionSearch");
                }
            }
            LocalAuctionAction? action=op switch
            {
                183 when mode==0=>new LocalAuctionList(U16(2),U32(4),U32(8),U32(16),U32(12)==uint.MaxValue?0:U32(12),U32(24),body[1]),
                183 when body[1]==0&&U16(2)==0&&U32(8)==1&&U32(12)==uint.MaxValue&&U32(20)==0=>new LocalGoldList(U32(4),U32(16),U32(24)),
                184 when mode==1=>new LocalGoldCancel(I64(1)),
                184=>new LocalAuctionCancel(I64(1)),
                185 when mode==1=>new LocalGoldBuy(I64(5),U32(13),U32(1)),
                185=>new LocalAuctionBid(I64(5),U32(13),U32(1)),
                188 or 189 when mode==1=>new LocalGoldCollect(),
                188 or 189=>new LocalAuctionCollect(),
                334=>new LocalAuctionBuy(I64(8),U32(16),U32(4),U32(0)),
                _=>null
            };
            if(action is null)return await Fail("Invalid auction listing");
            var effect=await session.SubmitAsync(action,token);
            if(effect.Outcome is not LocalAuctionOutcome outcome)return await Fail("No auction executor");
            if(outcome.Status is not ("Applied" or "Unchanged"))return await Fail(outcome.Status);
            if(op==188)await Send(188,Page(mode==1?await store.GoldPageAsync(actor.Id,[],0,token):
                await store.AuctionPageAsync(actor.Id,[],0,token),true,mode));
            else if(op==189)await Send(189,Bids(mode==1?new(0,[],0):await store.AuctionPageAsync(null,[],0,token,bidder:actor.Id),mode));
            else await Send(op,op==334?[1]:[1,mode]);
            if(outcome.Assets is {} assets)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets)),token);
                if(mode==1)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,53,packet.Sequence,LocalEntryPackets.AccountWallet(assets.Cera,assets.EventCera)),token);
            }
            if(op is 185 or 334&&_searches.TryGetValue(session,out var last)&&last.Character==actor.Id&&last.Mode==mode)await SearchPage(last);
            return new(action.GetType().Name,outcome.Status);
        }
    }
}
