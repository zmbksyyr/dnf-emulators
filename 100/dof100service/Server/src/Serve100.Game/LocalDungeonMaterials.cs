using System.Buffers.Binary;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalDungeonMaterialSource(uint Code,int Slot,uint Item,int Weight);
public enum LocalMaterialDelivery { Miss, Bag, Mail, Full }

internal static class LocalDungeonMaterials
{
    private const string Version="LocalSpecialMaterial/v1";

    internal static async ValueTask<CommandEffect> CollectAsync(ILocalAssetsStore store,Func<uint,LocalItemTemplate?>? items,
        LocalDungeonDeathCommand report,LocalAccountSnapshot account,LocalAssetsSnapshot? assets,LocalDungeonState run,
        LocalDungeonRoom room,DateTimeOffset now,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeonCombat",new LocalDungeonCombatOutcome(
            LocalDungeonCombatStatus.Rejected,account,assets,run,Reason:reason){ProvenanceVersion=Version});
        if(report.GmAuthorized||report.ReportedOwnerKey!=ushort.MaxValue||report.CompleteBody.Length!=74
            ||report.CompleteBody.AsSpan(6,30).IndexOfAnyExcept((byte)0)>=0||report.CompleteBody[37]!=1)
            return Reject("Invalid special object report");
        var frozen=LocalDungeonNavigation.OrderedRooms(run.Definition!).SingleOrDefault(r=>r.X==room.X&&r.Y==room.Y);
        if(run.RunId==Guid.Empty||frozen is null||frozen.MapId!=room.MapId||!frozen.SpecialMaterials.SequenceEqual(room.SpecialMaterials)
            ||room.PassiveObjectCodes.Contains(report.ActorKey))
            return Reject("Special object source differs from its room");

        // C39 carries a template and a report stamp, not a map ordinal. Distinct reports
        // consume matching placements in script order, including rolls awarding nothing.
        ushort stamp=BinaryPrimitives.ReadUInt16LittleEndian(report.CompleteBody.AsSpan()[39..]);
        string prefix=$"special-material:v1:{run.RunId:N}:{room.X}:{room.Y}:{room.MapId}:{report.ActorKey}:";
        string key=prefix+stamp;
        assets=await store.ReadAssetsAsync(account,token);
        if(assets.Receipts.ContainsKey(key))
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,account,assets,run)
                {ProvenanceVersion=Version,PassiveObjectCode=report.ActorKey,MaterialDelivery=LocalMaterialDelivery.Miss});
        int used=assets.Receipts.Keys.Count(k=>k.StartsWith(prefix,StringComparison.Ordinal));
        var source=frozen.SpecialMaterials.Where(s=>s.Code==report.ActorKey).Skip(used).FirstOrDefault();
        if(run.DungeonCleared||source is null||source.Weight is <0 or >10000)
            return Reject("No remaining special object placement");
        var template=items?.Invoke(source.Item);
        if(template is not {Kind:LocalItemKind.Stackable,FirstBagSlot:121}||template.TemplateId!=source.Item
            ||template.CashPackage||template.CashPackageReward||!LocalItemRules.ValidTemplate(template))
            return Reject("Special object material unavailable");

        var character=account.Selected!;
        var grant=new LocalAssetGrant(template,1,new(0,0));
        int roll=new Random(HashCode.Combine(run.RunId,account.OwnerGuid,character.Id,room.X,room.Y,room.MapId,source.Slot)).Next(10000);
        var delivery=roll<source.Weight?LocalMaterialDelivery.Bag:LocalMaterialDelivery.Miss;
        string input=JsonSerializer.Serialize(new {Version,run.RunId,run.CharacterId,run.Definition!.ResourceHash,room.X,room.Y,room.MapId,source,stamp});
        LocalAssetsSnapshot Plan()=>LocalAssetMutations.PlanChange(account,assets,[],
            delivery==LocalMaterialDelivery.Bag?[grant]:[],new(),new(key,input,JsonSerializer.Serialize(new {roll,delivery})),character);
        LocalAssetsSnapshot next;
        IPreparedLocalAssetsWrite write;
        try
        {
            try{next=Plan();}
            catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason)
            {
                if(LocalMailboxRules.ActiveCount(character.Gameplay.Mailbox)>=100)delivery=LocalMaterialDelivery.Full;
                else
                {
                    var mail=LocalMailboxRules.Deliver(character.Id,character.Gameplay.Mailbox,key,
                        new("冒险家公会","地下城材料","材料栏已满，请领取本次地下城材料。",0,[grant]),checked((uint)now.ToUnixTimeSeconds()));
                    if(!mail.Created)return Reject("Special object mail already exists");
                    character=character with {Gameplay=character.Gameplay with {Mailbox=mail.Next}};
                    delivery=LocalMaterialDelivery.Mail;
                }
                next=Plan();
            }
            write=await store.PrepareGameplayChangeAsync(account,assets,character,next,token);
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(LocalEntryPersistenceException){return Reject("Special object preparation rolled back");}
        try
        {
            if(delivery==LocalMaterialDelivery.Mail)
            {
                // SQLite assigns the pending mail attachment its instance ID. Keep
                // the original plan for every other field when proving the write.
                var attachment=write.ProposedAccount.Selected!.Gameplay.Mailbox.Mails
                    .Single(m=>m.DeliveryKey==key).Attachments.Single();
                Guid identity=attachment.Asset.InstanceId;
                if(identity==Guid.Empty)throw new InvalidDataException("Special object mail has no attachment identity");
                character=character with {Gameplay=character.Gameplay.MaterializePendingAssets(()=>identity)};
            }
            LocalPreparedGameplayProof.Validate(write,account,assets,character,next);
            var success=new CommandEffect("LocalDungeonCombat",new LocalDungeonCombatOutcome(
                LocalDungeonCombatStatus.Accepted,write.ProposedAccount,write.ProposedAssets,run,Apply:true)
                {ProvenanceVersion=Version,PassiveObjectCode=report.ActorKey,MaterialDelivery=delivery});
            return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Special object commit rolled back")));
        }
        catch{write.Dispose();throw;}
    }
}
