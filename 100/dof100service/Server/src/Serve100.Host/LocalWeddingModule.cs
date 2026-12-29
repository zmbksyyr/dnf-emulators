using System.Runtime.CompilerServices;
using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 婚礼：在城镇聊天输入固定短句办理订婚、婚礼和离婚；婚房（城镇 101）、心意点商店、婚戒升级、家具、爱情树和成长胶囊走客户端原生界面。
/// </summary>
public static class LocalWeddingModule
{
    private const uint PriestTown=39;
    private static readonly ConditionalWeakTable<GameSession,LocalWeddingFlight> Flights=[];
    private static readonly ushort[] Requests=[LocalWeddingPackets.Application,LocalWeddingPackets.Answer,LocalWeddingPackets.GuestMoney,LocalWeddingPackets.Partner,
        LocalWeddingPackets.Ring,LocalWeddingPackets.Point,1032,1033,1034,1035,1036,
        LocalWeddingPackets.Cabinet,LocalWeddingPackets.Move,LocalWeddingPackets.Discard,LocalWeddingPackets.Plant,LocalWeddingPackets.Water,
        LocalWeddingPackets.Harvest,LocalWeddingPackets.Clear,LocalWeddingPackets.CapsuleMake,LocalWeddingPackets.CapsuleGive,LocalWeddingPackets.CapsuleTake];

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalWeddingCatalog catalog,Func<LocalDungeonDefinition> couple)
    {
        IFrameHandler? town=null;
        foreach(var route in inner)
        {
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:16 or 17 or 21 or 36 or 39 or 46 or 120 or 143 or 520})
            {yield return route;continue;}
            var handler=new Handler(route.Value,catalog,couple,()=>town);
            if(route.Key.Opcode==36)town=handler;
            yield return new(route.Key,handler);
        }
        foreach(ushort op in Requests)
        {
            if(LocalWeddingPackets.Length(op) is >0 and var length)
                BodyProbes.Register(op,new ParseBodyProbe(body=>{if(body.Length!=length)throw new ProtocolException("Wedding request size is invalid");}));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(null,catalog,couple,()=>town));
        }
    }

    /// <summary>聊天短句对应的操作；普通聊天返回空。</summary>
    public static LocalWeddingCommand? Words(string text)
    {
        var words=text.Trim().Split(' ',2,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        string rest=words.Length==2?words[1]:"";
        int delay=rest switch {"" or "5"=>0,"10"=>1,"15"=>2,_=>-1};
        return (words.FirstOrDefault(),rest) switch
        {
            ("婚礼指引" or "婚约查询","")=>new(LocalWeddingAction.Guide),
            ("申请订婚",not "")=>new(LocalWeddingAction.Offer,rest),
            ("同意订婚",not "")=>new(LocalWeddingAction.Accept,rest),
            ("撤回订婚","")=>new(LocalWeddingAction.Withdraw),
            ("普通婚礼",_) when delay>=0=>new(LocalWeddingAction.Request,A:0,B:delay),
            ("高级婚礼",_) when delay>=0=>new(LocalWeddingAction.Request,A:1,B:delay),
            ("豪华婚礼",_) when delay>=0=>new(LocalWeddingAction.Request,A:2,B:delay),
            ("婚礼宣誓","")=>new(LocalWeddingAction.Vow),
            ("确认成婚","")=>new(LocalWeddingAction.Marry),
            ("确认退婚","")=>new(LocalWeddingAction.Separate,A:5),
            ("确认离婚","")=>new(LocalWeddingAction.Separate,A:6),
            ("解除失效婚姻","")=>new(LocalWeddingAction.Widow),
            _=>null
        };
    }

    private sealed class Handler(IFrameHandler? inner,ILocalWeddingCatalog catalog,Func<LocalDungeonDefinition> couple,Func<IFrameHandler?> town):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is null?LocalWeddingPackets.Length(packet.Opcode) is not {} length||packet.Body.Length==length
            :inner is not IBodyProbe probe||probe.Accepts(packet);

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
            ValueTask Tell(string text)=>Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(text.StartsWith("婚房 · ",StringComparison.Ordinal)?text:"大司祭 · "+text));
            async Task<LocalWeddingOutcome> Submit(LocalWeddingCommand command)
            {
                var done=(await context.Session.SubmitAsync(command,token)).Outcome as LocalWeddingOutcome??throw new ProtocolException("Wedding owner omitted its result");
                if(done.BagChanged&&done.Assets is {} bag)await Send(0,13,LocalAssetsModule.BagPacket(bag));
                if(done.Mailed&&done.Account is {} mailed)await LocalCommerceModule.ProjectMailAlarmAsync(context,packet.Sequence,mailed,token);
                return done;
            }
            if(packet.Opcode is 39 or 520&&context.Session.Snapshot.Get<LocalDungeonState>() is {Definition.Id:LocalWeddingRules.Dungeon} voyage)
            {
                if(!Flights.TryGetValue(context.Session,out var flight)||flight.Run!=voyage.RunId)
                    Flights.AddOrUpdate(context.Session,flight=new(voyage.RunId));
                if(packet.Opcode==520)
                {
                    var wave=LocalLostLandPackets.ReadSummon(packet.Body);
                    var actor=voyage.DungeonCleared?null:flight.Summon(wave.Token,wave.Monster,wave.Source,wave.Count);
                    await Send(1,520,actor is {} start?LocalLostLandPackets.Summoned(wave.Token,start,wave.Monster,LocalWeddingFlight.MinionLevel,wave.Count)
                        :LocalLostLandPackets.Reject(wave.Token));
                    return new(actor is null?"LocalWeddingRejected":"LocalWeddingSummoned",$"{wave.Monster} x{wave.Count}");
                }
                if(packet.Body.Length>=4&&BitConverter.ToUInt32(packet.Body) is var fallen&&flight.Minion(fallen))
                {
                    await Send(0,38,LocalDungeonPackets.DeathNotice((ushort)fallen));
                    return new("LocalWeddingMinion",fallen.ToString());
                }
            }
            var self=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            async Task Home(LocalWeddingBook book)
            {
                await Send(0,LocalWeddingPackets.Room,RoomBody(book.Married(self!.Id)));
                await Send(0,LocalWeddingPackets.CabinetRows,LocalWeddingPackets.CabinetBody(
                    [..(book.Married(self.Id)?.Cabinet??[]).OrderBy(s=>s.Slot).Select(s=>(s.Slot,s.Item,s.Count))]));
            }
            async Task Publish(LocalWeddingBook book)
            {
                // 先清空上一个角色留下的婚房，再发当前角色的关系。
                var member=book.Member(self!.Id);
                var couple=book.Of(self.Id) is {Stage:not LocalWeddingStage.Offered} known?known:null;
                bool married=couple?.Stage==LocalWeddingStage.Married;
                await Send(0,LocalWeddingPackets.CabinetRows,LocalWeddingPackets.CabinetBody([]));
                if(married)await Send(0,LocalWeddingPackets.Points,LocalWeddingPackets.PointsBody(self.Id,(uint)member.Points));
                await Send(0,LocalWeddingPackets.Relation,couple is null?LocalWeddingPackets.RelationBody(null)
                    :LocalWeddingPackets.RelationBody(couple.First,married,couple.Tier,(uint)couple.MarriedAt,(uint)member.Points,couple.Ring));
                await Send(0,LocalWeddingPackets.RoomChange,LocalWeddingPackets.RoomCleared());
                await Send(0,LocalWeddingPackets.Room,RoomBody(couple));
                await Send(0,LocalWeddingPackets.CapsuleState,LocalWeddingPackets.CapsuleBody((uint)member.Energy,(byte)member.Made,(byte)member.Received));
            }
            Task<RouteResult> Travel(uint destination,ushort x,ushort y)
            {
                var body=new PacketWriter(21).U32(destination).U8(0).U16(x).U16(y).U8(5).U32(self!.Town).U8((byte)self.Area).Raw(new byte[6]).Bytes();
                return town()!.HandleAsync(packet with {Opcode=36,Body=body},context,token).AsTask();
            }

            async Task<RouteResult> Couple()
            {
                bool married=(await Submit(new(LocalWeddingAction.Guide))).Book?.Married(self!.Id) is not null;
                var definition=couple();
                var entry=married?(await context.Session.SubmitAsync(new LocalDungeonEnterCommand(definition.Id,true,0)
                    {CoupleEntry=definition,Difficulty=definition.Difficulty},token)).Outcome as LocalDungeonOutcome:null;
                if(entry is not {Result:LocalDungeonStatus.EntryStarted})
                {
                    if(packet.Opcode==16)await Send(1,16,LocalDungeonPackets.EntryRejected());
                    await Tell(!married?"只有已婚角色可以进入爱之摩伽陀。":entry?.Rejection switch
                    {
                        LocalDungeonRejection.MaterialUnavailable=>$"进入爱之摩伽陀需要 {definition.EntryMaterialCount} 张未锁定的邀请函。",
                        LocalDungeonRejection.LevelTooLow=>$"进入爱之摩伽陀需要达到 {definition.MinimumLevel} 级。",
                        _=>"当前状态不能进入爱之摩伽陀，请回到城镇后再试。"
                    });
                    return new("LocalWeddingRejected","Couple: "+entry?.Reason);
                }
                // 从城镇直接入场，没有选图界面的场景准备，需先发 N27。
                await Send(0,27,LocalDungeonPackets.SelectorPreparation47());
                await LocalDungeonFlow.SendEntryAsync(entry,context,packet.Sequence,packet.Opcode==16,token);
                return new("LocalWeddingDungeon",definition.Id.ToString());
            }

            switch(packet.Opcode)
            {
                case 16 when self is not null&&RequestParser.Enter(packet.Body).Dungeon==LocalWeddingRules.Dungeon:return await Couple();
                case 17 when self is not null&&Text(packet.Body)=="进入摩伽陀":return await Couple();
                case 17 when self is not null&&Text(packet.Body) is {} text:
                    if(text=="离开婚房"&&self.Town==LocalWeddingRules.Home)return await Travel(PriestTown,2306,176);
                    if(text=="进入婚房")
                    {
                        if((await Submit(new(LocalWeddingAction.Guide))).Book?.Married(self.Id) is null)
                        {await Tell("请先完成婚礼。输入“婚礼指引”查看当前步骤。");return new("LocalWeddingRejected",text);}
                        return await Travel(LocalWeddingRules.Home,474,234);
                    }
                    if(Words(text) is not {} spoken)break;
                    var said=await Submit(spoken);
                    if(said.Book is {} shown&&spoken.Action!=LocalWeddingAction.Guide)await Publish(shown);
                    await Tell(said.Ok?said.Message??"已办理。":LocalUseItemRules.Notice(said.Message));
                    return new(said.Ok?"LocalWeddingSaved":"LocalWeddingRejected",$"{spoken.Action}; {said.Message}");
                case 21 when self is not null&&packet.Body.Length==17&&LocalCommercePackets.ReadBuy(packet.Body) is var buy&&catalog.Price(buy.Shop,buy.TemplateId) is not null:
                    var bought=await Submit(new(LocalWeddingAction.Buy,Item:buy.TemplateId,A:(int)buy.Shop,Count:buy.Count));
                    if(bought is not {Ok:true,Assets:{} paid})
                    {
                        await Send(1,21,LocalCommercePackets.Rejected());
                        await Tell(LocalUseItemRules.Notice(bought.Message).Replace("使用该道具","购买"));
                        return new("LocalWeddingRejected",bought.Message);
                    }
                    var row=LocalItemRules.All(paid).FirstOrDefault(i=>i.Location==0&&i.Template.TemplateId==buy.TemplateId);
                    var stack=bought.Bought??new(row!.Slot,row.Template.TemplateId,row.Count);
                    await Send(1,21,LocalCommercePackets.Bought(checked((uint)paid.Gold),
                        checked((uint)LocalItemRules.All(paid).Where(i=>i is {Location:0,Slot:2}&&i.Template.TemplateId==2).Sum(i=>(long)i.Count)),checked((uint)paid.Cera),
                        new(stack.Slot,stack.Item,stack.Count,0,bought.Bought is null?LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row!)):new byte[119])));
                    await Send(0,LocalWeddingPackets.Points,LocalWeddingPackets.PointsBody(self.Id,(uint)bought.Book!.Member(self.Id).Points));
                    if(bought.Bought is not null)await Home(bought.Book);
                    return new("LocalWeddingSaved",$"Buy {buy.TemplateId} x{buy.Count}");
                case 36 when self is not null&&packet.Body.Length==21&&LocalEntryPackets.ReadTownChangeRequest(packet.Body) is {Town:LocalWeddingRules.Home} visit:
                    if((await Submit(new(LocalWeddingAction.Guide))).Book is not {} house||house.Married(self.Id) is null)
                    {
                        await Send(1,36,LocalEntryPackets.TownChangeRejected(visit.Town,visit.Area));
                        await Tell("只有已婚角色可以进入自己的婚房。");
                        return new("LocalWeddingRejected","Home");
                    }
                    var entered=await inner!.HandleAsync(packet,context,token);
                    if(entered.Outcome is "LocalEntryTownAreaChanged" or "LocalEntryTownAreaReplay")
                    {
                        await Home(house);
                        await Tell("婚房 · 云清出售装饰物和婚戒升级券。输入“离开婚房”返回大司祭。");
                    }
                    return entered;
                case 46:
                    var settled=await inner!.HandleAsync(packet,context,token);
                    if(self is not null&&await Submit(new(LocalWeddingAction.Charge)) is {Assets:not null,Book:{} charged})
                        await Send(0,LocalWeddingPackets.CapsuleEnergy,new PacketWriter(4).U32((uint)charged.Member(self.Id).Energy).Bytes());
                    return settled;
                case 120 or 143:
                    var ready=await inner!.HandleAsync(packet,context,token);
                    self=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                    if(ready.Outcome=="LocalEntryTownReady"&&self is not null)
                    {
                        if((await Submit(new(LocalWeddingAction.Refresh))).Book is {} current)
                        {
                            await Publish(current);
                            if(self.Town==LocalWeddingRules.Home)await Home(current);
                        }
                    }
                    return ready;
            }
            if(inner is not null)return await inner.HandleAsync(packet,context,token);
            return await Native();

            async Task<RouteResult> Native()
            {
                var body=packet.Body;
                if(packet.Opcode==LocalWeddingPackets.Partner)
                {
                    var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    var couple=self is null?null:(await Submit(new(LocalWeddingAction.Guide))).Book?.Of(self.Id);
                    var other=couple is null or {Stage:LocalWeddingStage.Offered}?null:account!.Characters.FirstOrDefault(c=>c.Id==couple.Other(self!.Id));
                    await Send(1,packet.Opcode,other is null?LocalEntryPackets.Failure(20):LocalWeddingPackets.PartnerBody(couple!.First,other.Name,other.Level,other.Job,
                        other.Gameplay.Progression.GrowType,other.Gameplay.SpecialAssets.Items.Where(x=>x.Location==3&&x.Avatar is not null)
                            .Select(x=>((int)x.Template.WornSlot,x.Template.TemplateId))));
                    return new("LocalWeddingPartner",other?.Name);
                }
                uint Held(ushort slot)=>context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} bag
                    ?LocalItemRules.All(bag).FirstOrDefault(i=>i.Location==0&&i.Slot==slot)?.Template.TemplateId??0:0;
                LocalWeddingCommand? command=null;
                switch(packet.Opcode)
                {
                    // 单方确认：5 退婚，6 离婚。双人同时在线的申请窗口由聊天短句代替。
                    case LocalWeddingPackets.Application when body[17] is 5 or 6:command=new(LocalWeddingAction.Separate,A:body[17]);break;
                    case LocalWeddingPackets.Ring when LocalWeddingPackets.Slot(body) is <=ushort.MaxValue and var ring:
                        command=new(LocalWeddingAction.Ring,Item:Held((ushort)ring),Slot:(ushort)ring);break;
                    case LocalWeddingPackets.Point when LocalWeddingPackets.Slot(body) is <=ushort.MaxValue and var coupon:
                        command=new(LocalWeddingAction.Coupon,Item:Held((ushort)coupon),Slot:(ushort)coupon);break;
                    case LocalWeddingPackets.Cabinet:command=new(LocalWeddingAction.Guide);break;
                    case LocalWeddingPackets.Move:
                        var move=LocalWeddingPackets.ReadMove(body);
                        command=new(LocalWeddingAction.Move,Item:move.Item,Slot:move.From,To:move.To,A:move.Side,B:move.Target);break;
                    case LocalWeddingPackets.Discard:
                        var discard=LocalWeddingPackets.ReadDiscard(body);
                        command=new(LocalWeddingAction.Discard,Item:discard.Item,Slot:discard.Slot,Count:discard.Count);break;
                    case LocalWeddingPackets.Plant or LocalWeddingPackets.Water:
                        var garden=LocalWeddingPackets.ReadGarden(body);
                        command=new(packet.Opcode==LocalWeddingPackets.Plant?LocalWeddingAction.Plant:LocalWeddingAction.Water,Item:garden.Item,Slot:garden.Slot);break;
                    case LocalWeddingPackets.Harvest:
                        command=new(LocalWeddingAction.Harvest);break;
                    case LocalWeddingPackets.Clear:command=new(LocalWeddingAction.Clear);break;
                    case LocalWeddingPackets.CapsuleMake:command=new(LocalWeddingAction.CapsuleMake);break;
                    case LocalWeddingPackets.CapsuleGive:command=new(LocalWeddingAction.CapsuleGive);break;
                    case LocalWeddingPackets.CapsuleTake:command=new(LocalWeddingAction.CapsuleTake);break;
                }
                bool callback=packet.Opcode>=LocalWeddingPackets.Plant;
                if(command is null||self is null)
                {
                    await Send(1,packet.Opcode,LocalEntryPackets.Failure(20));
                    await Tell("请在城镇聊天输入“婚礼指引”，按提示用同账号的两个角色依次办理。");
                    return new("LocalWeddingRejected",packet.Opcode.ToString());
                }
                var done=await Submit(command);
                if(!done.Ok||done.Book is not {} book)
                {
                    await Send(1,packet.Opcode,callback?LocalWeddingPackets.Refused():LocalEntryPackets.Failure(20));
                    await Tell(LocalUseItemRules.Notice(done.Message));
                    return new("LocalWeddingRejected",$"{command.Action}; {done.Message}");
                }
                var pair=book.Of(self.Id);
                var member=book.Member(self.Id);
                switch(packet.Opcode)
                {
                    case LocalWeddingPackets.Application:
                        await Send(1,packet.Opcode,LocalWeddingPackets.Separated(body[17]));
                        await Publish(book);break;
                    case LocalWeddingPackets.Ring:
                        await Send(1,packet.Opcode,[..LocalWeddingPackets.Accepted(),pair!.Ring]);break;
                    case LocalWeddingPackets.Point:
                        await Send(1,packet.Opcode,LocalWeddingPackets.Accepted());
                        await Send(0,LocalWeddingPackets.Points,LocalWeddingPackets.PointsBody(self.Id,(uint)member.Points));break;
                    case LocalWeddingPackets.Cabinet:
                        if(body[13]==0)await Home(book);
                        await Send(1,packet.Opcode,[..LocalWeddingPackets.Accepted(),body[13]]);break;
                    case LocalWeddingPackets.Move:
                        await Send(1,packet.Opcode,LocalWeddingPackets.Accepted());
                        if(command.A==0||command.B==0)
                            await Send(0,LocalWeddingPackets.RoomChange,LocalWeddingPackets.RoomChanged(command.Item,command.A==0?command.Slot:command.To,command.A!=0));
                        await Home(book);break;
                    case LocalWeddingPackets.Discard:
                        await Send(1,packet.Opcode,[1]);
                        await Home(book);break;
                    case LocalWeddingPackets.Plant or LocalWeddingPackets.Water or LocalWeddingPackets.Harvest or LocalWeddingPackets.Clear:
                        await Send(1,packet.Opcode,LocalWeddingPackets.Accepted());
                        await Send(0,LocalWeddingPackets.TreeState,Tree(pair));
                        if(done.Prize is {} prize)await Send(0,LocalWeddingPackets.Prize,LocalWeddingPackets.PrizeBody(prize.Item,prize.Count));
                        break;
                    case LocalWeddingPackets.CapsuleMake:
                        await Send(1,packet.Opcode,new PacketWriter().Raw(LocalWeddingPackets.Accepted()).U32((uint)member.Energy).U8((byte)member.Made).Bytes());break;
                    case LocalWeddingPackets.CapsuleGive:await Send(1,packet.Opcode,[..LocalWeddingPackets.Accepted(),(byte)member.Made]);break;
                    case LocalWeddingPackets.CapsuleTake:await Send(1,packet.Opcode,[..LocalWeddingPackets.Accepted(),(byte)member.Received]);break;
                }
                if(done.Message is {} message&&command.Action!=LocalWeddingAction.Guide)await Tell(message);
                return new("LocalWeddingSaved",command.Action.ToString());
            }
        }

        private static byte[] Tree(LocalWeddingCouple? couple)=>couple?.Tree is not {} tree?LocalWeddingPackets.TreeBody()
            :LocalWeddingPackets.TreeBody(tree.Kind,(uint)tree.Expires,(uint)tree.Growth,(byte)(tree.Day==LocalWeddingRules.Day(DateTimeOffset.UtcNow)?tree.Watered:0));
        private static byte[] RoomBody(LocalWeddingCouple? couple)=>LocalWeddingPackets.RoomBody(
            [..(couple?.Placed??[]).OrderBy(p=>p.Slot).Select(p=>(p.Slot,p.Item))],Tree(couple));
        private static string? Text(byte[] body)
        {
            // 只看普通聊天；其他模式和损坏的包交给原处理器。
            if(body.Length<12||body[0] is not (2 or 3))return null;
            try{return Encoding.GetEncoding(54936).GetString(LocalPartyWorldPackets.ReadChat(body).Text).Trim();}
            catch(ProtocolException){return null;}
        }
    }
}
