using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>副职业：进城下发 N205，学习配方、提取器分解共用 44/26，其余为专用请求。</summary>
public static class LocalExpertJobModule
{
    private static readonly ushort[] Opcodes=[LocalExpertJobPackets.SelfDisassemblyOpcode,LocalExpertJobPackets.RepairOpcode,LocalExpertJobPackets.ProduceOpcode,
        LocalExpertJobPackets.GiveUpOpcode,LocalExpertJobPackets.UpgradeOpcode,LocalExpertJobPackets.EnchantOpcode,LocalExpertJobPackets.EnchanterRepairOpcode,
        LocalExpertJobPackets.ExtractOpcode];
    private static readonly ushort[] StallOpcodes=[LocalExpertJobPackets.StallOpenOpcode,LocalExpertJobPackets.StallVisitOpcode,LocalExpertJobPackets.StallCloseOpcode];

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalExpertJobCatalog catalog,ILocalQuestCatalog quests,LocalPartyWorld? world=null)
    {
        var module=new Module(catalog,quests,world);
        foreach(var route in inner)
        {
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1})yield return route;
            else if(route.Key.Opcode is 120 or 143)yield return new(route.Key,new Login(route.Value,module));
            else if(route.Key.Opcode is 26 or 34 or 44)yield return new(route.Key,new Shared(route.Value,module));
            else yield return route;
        }
        foreach(ushort opcode in Opcodes)
        {
            BodyProbes.Register(opcode,new ParseBodyProbe(body=>Read(opcode,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(module));
        }
        foreach(ushort opcode in StallOpcodes)
        {
            BodyProbes.Register(opcode,new ParseBodyProbe(body=>
            {
                switch(opcode)
                {
                    case LocalExpertJobPackets.StallOpenOpcode:LocalExpertJobPackets.ReadStall(body);break;
                    case LocalExpertJobPackets.StallVisitOpcode:LocalExpertJobPackets.ReadStallOwner(body);break;
                    default:LocalExpertJobPackets.ReadEmpty(body);break;
                }
            }));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new StallHandler(world));
        }
    }

    internal static byte[] Details(ILocalExpertJobCatalog catalog,LocalCharacter character)
    {
        var state=LocalExpertJobRules.State(character.Gameplay);
        if(state.Job==0)return LocalExpertJobPackets.Details(new(state.Abandoned,0,[],0,0));
        var table=catalog.Table(state.Job);
        return LocalExpertJobPackets.Details(new(state.Abandoned,state.Job,LocalExpertJobRules.Recipes(state,character.Level,table),
            (uint)LocalExpertJobRules.Grade(state,character.Level,table),(uint)state.Endurance)
            {CardGrades=LocalExpertJobRules.CardGrades(state,character.Level,table)});
    }

    private static LocalExpertCommand Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        switch(opcode)
        {
            case LocalExpertJobPackets.ProduceOpcode:
                var produce=LocalExpertJobPackets.ReadProduce(body);
                return new(LocalExpertAction.Produce){Recipe=produce.Recipe,Count=produce.Count,Other=produce.Catalyst};
            case LocalExpertJobPackets.EnchantOpcode:
                var enchant=LocalExpertJobPackets.ReadEnchant(body);
                if(enchant.EquipmentList!=0||enchant.CardList!=0)throw new ProtocolException("Expert enchant requires ordinary inventory");
                return new(LocalExpertAction.Enchant){Recipe=enchant.RecipeItemId,Slot=enchant.CardSlot,Other=enchant.EquipmentSlot,Owner=enchant.OwnerUserId};
            case LocalExpertJobPackets.SelfDisassemblyOpcode:
                var self=LocalExpertJobPackets.ReadSelfDisassembly(body);
                return new(LocalExpertAction.SelfDisassemble){Owner=self.Owner,Slots=self.Slots.ToImmutableArray()};
            case LocalExpertJobPackets.ExtractOpcode:
                var extract=LocalExpertJobPackets.ReadExtract(body);
                return new(LocalExpertAction.Extract){ExtractionJob=extract.Job,Slot=extract.Tool,Slots=[extract.Source]};
        }
        LocalExpertJobPackets.ReadEmpty(body);
        return new(opcode switch
        {
            LocalExpertJobPackets.RepairOpcode=>LocalExpertAction.Repair,LocalExpertJobPackets.UpgradeOpcode=>LocalExpertAction.Upgrade,
            LocalExpertJobPackets.GiveUpOpcode=>LocalExpertAction.GiveUp,_=>LocalExpertAction.EnchanterRepair
        });
    }

    private static ValueTask Send(RouteContext context,WirePacket packet,byte @class,ushort opcode,byte[] body,CancellationToken token,bool compressed=false)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,@class,opcode,packet.Sequence,body,compressed:compressed),token);

    private sealed class Module(ILocalExpertJobCatalog catalog,ILocalQuestCatalog quests,LocalPartyWorld? world)
    {
        public ILocalExpertJobCatalog Catalog=>catalog;
        public byte[] Details(LocalCharacter character)=>LocalExpertJobModule.Details(catalog,character);
        public static bool Practicing(LocalCharacter? character)=>character is not null&&LocalExpertJobRules.Routes.Any(r=>
            character.Gameplay.Quests.Active.TryGetValue(r.Final,out var active)&&active.Remaining is [>0]);

        public async ValueTask<RouteResult> RunAsync(WirePacket packet,RouteContext context,LocalExpertCommand command,Func<byte[]>? rejected,
            Func<LocalExpertResult,byte[]>? accepted,CancellationToken token)
        {
            bool practicing=Practicing(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected);
            var beforeAssets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var outcome=(await context.Session.SubmitAsync(command,token)).Outcome as LocalExpertOutcome??new("Unavailable");
            if(outcome.Status=="Lease")throw new ProtocolException("Expert job account owner is retired");
            await context.RecordResultAsync("LocalExpertJob"+outcome.Status,System.Text.Json.JsonSerializer.Serialize(new
                {Action=command.Action.ToString(),command.Recipe,command.Count,Slots=command.Slots.ToArray(),outcome.Reason,
                    outcome.Result?.Successes,outcome.Result?.Experience,ClientUI="NOT_OBSERVED"}));
            if(outcome is not {Status:"Applied",Account.Selected:{} character,Assets:{} assets,Result:{} result})
            {
                await Send(context,packet,1,packet.Opcode,rejected?.Invoke()??(packet.Opcode==LocalExpertJobPackets.ProduceOpcode
                    ?LocalExpertJobPackets.RejectedProduce(outcome.Error):LocalExpertJobPackets.Rejected(outcome.Error)),token);
                if(outcome.Status=="Replay"&&outcome.Assets is {} current)
                    await Send(context,packet,0,13,LocalAssetsModule.BagPacket(current),token);
                if(!string.IsNullOrWhiteSpace(outcome.Reason))
                    await Send(context,packet,0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(outcome.Reason),token);
                return new("LocalExpertJob"+outcome.Status,outcome.Reason);
            }
            var state=LocalExpertJobRules.State(character.Gameplay);
            uint gold=checked((uint)assets.Gold),endurance=(uint)state.Endurance;
            await Send(context,packet,1,packet.Opcode,accepted?.Invoke(result)??command.Action switch
            {
                LocalExpertAction.Produce=>LocalExpertJobPackets.Produced(result.Item,result.Quantity,result.Successes,result.Failed,(byte)Math.Min(255,result.Experience)),
                LocalExpertAction.Repair=>LocalExpertJobPackets.Repaired(gold,endurance),
                LocalExpertAction.EnchanterRepair=>LocalExpertJobPackets.EnchanterRepaired(),
                LocalExpertAction.Upgrade=>LocalExpertJobPackets.MachineUpgraded(gold,(uint)state.Grade,endurance),
                LocalExpertAction.GiveUp=>LocalExpertJobPackets.GaveUp(gold,state.Abandoned),
                LocalExpertAction.Enchant=>Enchanted(result,gold,character),
                LocalExpertAction.Extract=>LocalExpertJobPackets.Extracted(command.Slots[0],result.Rewards),
                _=>LocalExpertJobPackets.SelfDisassembled(command.Owner,command.Slots,result.Rewards,gold,endurance)
            },token);
            await SendBagAsync(context,packet,command.Action,beforeAssets,assets,token);
            await Send(context,packet,0,LocalExpertJobPackets.DetailsOpcode,Details(character),token);
            // 副职业编号与经验在 Mode0；放弃会移除技能并重新开放接取。
            await Send(context,packet,0,2,LocalActorProjection.Mode0(context,LocalEntryModule.View(character)),token);
            if(command.Action==LocalExpertAction.GiveUp)await LocalSkillsModule.ProjectAsync(context,packet.Sequence,character,token);
            if(command.Action==LocalExpertAction.GiveUp||practicing&&!Practicing(character))
                foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,quests))
                    await Send(context,packet,0,projection.Opcode,projection.Body,token,projection.Opcode==356);
            if(world is not null)await world.RefreshStallAsync(context.Session,token);
            return new("LocalExpertJobApplied");
        }
        // 机器数据取自机器主人，金币是操作者自己的余额。
        private byte[] Enchanted(LocalExpertResult result,uint gold,LocalCharacter owner)
        {
            var state=LocalExpertJobRules.State(owner.Gameplay);var table=catalog.Table(1);
            return LocalExpertJobPackets.Enchanted(result.Succeeded,gold,(uint)state.Endurance,(uint)LocalExpertJobRules.Rank(state,owner.Level,table),
                LocalExpertJobRules.CardGrades(state,owner.Level,table).LastOrDefault());
        }
        /// <summary>使用别人摊位的机器；自己不需要有副职业。</summary>
        public async ValueTask<RouteResult> GuestAsync(WirePacket packet,RouteContext context,LocalExpertCommand command,CancellationToken token)
        {
            var beforeAssets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var reply=world is null?new(null,null,null,19,"这里不能使用摊位。"):await world.UseStallAsync(context.Session,command,token);
            if(reply is not {Result:{} result,Assets:{} assets,Owner:{} owner})
            {
                await Send(context,packet,1,packet.Opcode,LocalExpertJobPackets.Rejected(reply.Error),token);
                if(!string.IsNullOrWhiteSpace(reply.Reason))
                    await Send(context,packet,0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(reply.Reason),token);
                return new("LocalExpertServiceRejected",reply.Reason);
            }
            uint gold=checked((uint)assets.Gold);
            await Send(context,packet,1,packet.Opcode,command.Action==LocalExpertAction.Enchant?Enchanted(result,gold,owner)
                :LocalExpertJobPackets.SelfDisassembled(command.Owner,command.Slots,result.Rewards,gold,(uint)LocalExpertJobRules.State(owner.Gameplay).Endurance),token);
            await SendBagAsync(context,packet,command.Action,beforeAssets,assets,token);
            return new("LocalExpertServiceApplied",$"owner={command.Owner}");
        }
        // C593 附魔用 N14 差量保留客户端已打开的装备对象；其余副职业动作仍发 N13 全量。
        private static ValueTask SendBagAsync(RouteContext context,WirePacket packet,LocalExpertAction action,LocalAssetsSnapshot? before,LocalAssetsSnapshot assets,CancellationToken token)
        {
            if(action==LocalExpertAction.Enchant&&before is not null)
            {
                var oldRows=LocalItemRules.All(before).Where(r=>r.Location==0)
                    .ToDictionary(r=>r.Slot,r=>LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(r)));
                var current=LocalItemRules.All(assets).Where(r=>r.Location==0).ToDictionary(r=>r.Slot);
                var changes=current.Values.Select(LocalAssetsModule.ItemView)
                    .Where(row=>!oldRows.TryGetValue(row.Slot,out var old)||!old.AsSpan().SequenceEqual(LocalAssetsPackets.ItemRow(row))).ToArray();
                return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,
                    LocalAssetsPackets.OrdinaryBagDelta(null,changes,oldRows.Keys.Except(current.Keys).ToArray())),token);
            }
            return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                LocalAssetsModule.BagPacket(assets)),token);
        }
    }

    private sealed class Login(IFrameHandler inner,Module module):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            // 换角色时要覆盖上一名角色的副职业，没有副职业也下发。
            if(result.Outcome=="LocalEntryTownReady"&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} character)
                await Send(context,packet,0,LocalExpertJobPackets.DetailsOpcode,module.Details(character),token);
            return result;
        }
    }

    private sealed class Shared(IFrameHandler inner,Module module):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            switch(packet.Opcode)
            {
                case 26:
                    // 容器 47 是玉荣、碧血玉，走未央分解，格式与普通装备栏不同。
                    if(packet.Body.Length>0&&packet.Body[0]==47)break;
                    var dis=LocalCommercePackets.ReadDisassembly(packet.Body);
                    if(dis.ToolSlot==ushort.MaxValue)break;
                    return await module.RunAsync(packet,context,new(LocalExpertAction.Extract){Slot=dis.ToolSlot,Npc=dis.Npc,Slots=dis.Slots.ToImmutableArray()},
                        null,result=>LocalCommercePackets.Disassembled(dis.List,dis.ToolSlot,dis.Slots,result.Rewards),token);
                case 44:
                    var use=LocalPotionPackets.Read(packet.Body);
                    if(use.List!=0||module.Catalog.Formula(use.TemplateId) is null)break;
                    return await module.RunAsync(packet,context,new(LocalExpertAction.Learn){Slot=use.Slot,Recipe=use.TemplateId},
                        ()=>LocalPotionPackets.Rejected(use),_=>LocalExpertJobPackets.RecipeLearned(use.Slot,use.NativeReference,use.TemplateId),token);
                case 34:
                    byte before=Job(context);
                    var result=await inner.HandleAsync(packet,context,token);
                    if(Job(context)!=before&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} character)
                        await Send(context,packet,0,LocalExpertJobPackets.DetailsOpcode,module.Details(character),token);
                    return result;
            }
            return await inner.HandleAsync(packet,context,token);
        }
        private static byte Job(RouteContext context)=>context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} c?LocalExpertJobRules.State(c.Gameplay).Job:(byte)0;
    }

    private sealed class Handler(Module module):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalExpertCommand command;
            try{command=Read(packet.Opcode,packet.Body);}
            catch(ProtocolException) when(packet.Opcode==LocalExpertJobPackets.ExtractOpcode)
            {
                await Send(context,packet,1,packet.Opcode,LocalExpertJobPackets.Rejected(),token);
                return new("LocalExpertJobRejected","无效的提取器或装备位置。");
            }
            if(command.ExtractionJob!=0)command=command with {Sequence=packet.Sequence};
            return command.Action is LocalExpertAction.SelfDisassemble or LocalExpertAction.Enchant
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} me&&me.Id!=command.Owner
                ?await module.GuestAsync(packet,context,command,token):await module.RunAsync(packet,context,command,null,null,token);
        }
    }

    /// <summary>C590 开摊、C591 访问、C592 收摊。客户端发 C590 后会锁住界面直到收到回包，因此任何拒绝都必须回复。</summary>
    private sealed class StallHandler(LocalPartyWorld? world):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==LocalExpertJobPackets.StallCloseOpcode)
            {
                if(world is not null)await world.CloseStallAsync(context.Session,token);
                return new("LocalExpertStallClosed");
            }
            bool open=packet.Opcode==LocalExpertJobPackets.StallOpenOpcode;
            string? reason="联机功能没有启用，不能使用摊位。";
            if(world is not null)
                try
                {
                    reason=open?await world.OpenStallAsync(context.Session,LocalExpertJobPackets.ReadStall(packet.Body),packet.Sequence,token)
                        :await world.VisitStallAsync(context.Session,LocalExpertJobPackets.ReadStallOwner(packet.Body),packet.Sequence,token);
                }
                catch(ProtocolException){reason="摊位请求无效。";}
            if(reason is null)return new(open?"LocalExpertStallOpened":"LocalExpertStallVisited");
            await Send(context,packet,1,packet.Opcode,LocalExpertJobPackets.Rejected(open?(ushort)7:(ushort)18),token);
            await Send(context,packet,0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(reason),token);
            return new("LocalExpertStallRejected",reason);
        }
    }
}
