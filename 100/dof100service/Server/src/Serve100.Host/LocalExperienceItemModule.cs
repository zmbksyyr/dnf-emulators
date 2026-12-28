using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalExperienceItemModule(ILocalExperienceItemCatalog catalog,ILocalQuestCatalog quests)
{
    internal static string BookFailure(LocalExperienceItemOutcome outcome)
    {
        if(outcome.Result==LocalExperienceItemStatus.PersistenceFailure)return "道具保存失败，请稍后重试。";
        return outcome.SourceTemplateId switch
        {
            80003=>"暂不支持使用这本 SP 技能书，道具未消耗。",
            uint id when LocalExperienceBookRules.Amount(id)!=0&&outcome.Account.Selected?.Level>=LocalProgressionRules.MaximumLevel
                =>"角色已满级，无法使用经验书。",
            _=>"暂时无法使用该道具，请确认物品栏位置、锁定状态和使用条件。"
        };
    }

    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:44 or LocalQuestTicketPackets.UseOpcode}
                ?new(route.Key,new Handler(catalog,quests,route.Value)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,30),new Handler(catalog,quests,null,true));
    }
    private sealed class Handler(ILocalExperienceItemCatalog catalog,ILocalQuestCatalog quests,IFrameHandler? inner,bool book=false):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // 带动作类型的药剂由客户端走 C507，只给出格子和动作码，道具以背包为准。
            var action=packet.Opcode==LocalQuestTicketPackets.UseOpcode?LocalQuestTicketPackets.Read(packet.Body):null;
            LocalPotionUseRequest? use=null;
            if(action is not null)
            {
                if(action.List!=0||context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==action.Slot) is not {} item)
                    return await inner!.HandleAsync(packet,context,token);
                use=new(action.Slot,action.List,0,item.Template.TemplateId,0);
            }
            else if(!book)use=LocalPotionPackets.Read(packet.Body);
            ushort slot=book?LocalExperienceBookPackets.Read(packet.Body):use!.Slot;
            if(!book&&catalog.GetExperienceItem(use!.TemplateId) is null)return await inner!.HandleAsync(packet,context,token);
            SessionCommand command=book?new LocalExperienceBookCommand(packet.Sequence,slot):new LocalExperienceItemCommand(packet.Sequence,use!.Slot,use.List,
                use.NativeReference,use.TemplateId,use.Reserved);
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalExperienceItemOutcome??throw new ProtocolException("Experience item owner omitted its result");
            if(outcome.Result==LocalExperienceItemStatus.LeaseLost)throw new ProtocolException("Experience item account owner is retired");
            var skill=book&&outcome.SourceTemplateId is {} template?LocalExperienceBookRules.SkillAward(template):null;
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body,bool Compressed)>
                {(1,packet.Opcode,action is not null
                    ?outcome.Result==LocalExperienceItemStatus.Used?LocalQuestTicketPackets.Accepted(action):LocalQuestTicketPackets.Rejected(action)
                    :book
                    ?outcome.Result==LocalExperienceItemStatus.Used
                        ?skill is {} award
                            ?LocalExperienceBookPackets.SkillAccepted(slot,LocalExperienceBookRules.NativeKind(award.Kind),award.Amount)
                            :LocalExperienceBookPackets.Accepted(slot,outcome.ExperienceAward)
                        :LocalExperienceBookPackets.Rejected()
                    :outcome.Result==LocalExperienceItemStatus.Used?LocalPotionPackets.Accepted(use!):LocalPotionPackets.Rejected(use!),false)};
            if(outcome.Result is LocalExperienceItemStatus.Rejected or LocalExperienceItemStatus.PersistenceFailure)
                bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(book?BookFailure(outcome):LocalUseItemRules.Notice(outcome.Reason)),false));
            if(outcome.Result is LocalExperienceItemStatus.Used or LocalExperienceItemStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Experience item omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                if(outcome.InDungeon)
                {
                    bodies.Add((0,37,LocalActorProjection.Experience(context,character),false));
                    bodies.Add((0,13,LocalAssetsModule.BagPacket(assets),false));
                }
                else
                {
                    var actor=LocalEntryModule.View(character);
                    bodies.Add((0,2,LocalActorProjection.Mode0(context,actor),false));
                    bodies.Add((0,2,LocalActorProjection.Mode1(context,actor,true),false));
                    bodies.Add((0,19,LocalSkillsModule.SkillsBody(character),false));
                    foreach(var combo in LocalSkillsModule.ComboProjection(character,context.Skills))
                        bodies.Add((0,combo.Opcode,combo.Body,false));
                    foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,quests).OrderBy(p=>p.Opcode==356?0:1))
                        bodies.Add((0,projection.Opcode,projection.Body,projection.Opcode==356));
                    foreach(var projection in LocalAssetsModule.GameplayPackets(assets,context.CashPurchaseLimits,outcome.Account.Selected,context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies))
                        bodies.Add((0,projection.Opcode,projection.Body,false));
                }
            }
            // ACK44 consumes the old native source once; it does not grant EXP for kind0B.
            // Freeze committed views before writing. Replays release pending through failure, then resync.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body,compressed:p.Compressed)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalExperienceItem"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {TemplateId=outcome.SourceTemplateId,Slot=slot,NativeBook=book,outcome.ExperienceAward,outcome.InDungeon,outcome.Reason,
                    Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalExperienceItem"+outcome.Result,outcome.Reason);
        }
    }
}
