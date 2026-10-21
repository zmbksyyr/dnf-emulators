using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalExperienceItemModule(ILocalExperienceItemCatalog catalog,ILocalQuestCatalog quests)
{
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:44}
                ?new(route.Key,new Handler(catalog,quests,route.Value)):route;
    }
    private sealed class Handler(ILocalExperienceItemCatalog catalog,ILocalQuestCatalog quests,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=LocalPotionPackets.Read(packet.Body);
            if(catalog.GetExperienceItem(use.TemplateId) is null)return await inner.HandleAsync(packet,context,token);
            var result=await context.Session.SubmitAsync(new LocalExperienceItemCommand(packet.Sequence,use.Slot,use.List,
                use.NativeReference,use.TemplateId,use.Reserved),token);
            var outcome=result.Outcome as LocalExperienceItemOutcome??throw new ProtocolException("Experience item owner omitted its result");
            if(outcome.Result==LocalExperienceItemStatus.LeaseLost)throw new ProtocolException("Experience item account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body,bool Compressed)>
                {(1,44,outcome.Result==LocalExperienceItemStatus.Used?LocalPotionPackets.Accepted(use):LocalPotionPackets.Rejected(use),false)};
            if(outcome.Result is LocalExperienceItemStatus.Used or LocalExperienceItemStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Experience item omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                if(outcome.InDungeon)
                {
                    var progress=character.Gameplay.Progression;
                    bodies.Add((0,37,LocalDungeonPackets.Loaded(character.Level,progress.Experience,progress.Sp,progress.Tp),false));
                    bodies.Add((0,13,LocalAssetsModule.BagPacket(assets),false));
                }
                else
                {
                    var actor=LocalEntryModule.View(character);
                    bodies.Add((0,2,LocalEntryPackets.Mode0(LocalDisguiseModule.Decorate(context,actor)),false));
                    bodies.Add((0,2,LocalEntryPackets.Mode1(actor,true),false));
                    bodies.Add((0,19,LocalSkillsModule.SkillsBody(character),false));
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
                {use.TemplateId,use.Slot,outcome.ExperienceAward,outcome.InDungeon,outcome.Reason,
                    Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalExperienceItem"+outcome.Result,outcome.Reason);
        }
    }
}
