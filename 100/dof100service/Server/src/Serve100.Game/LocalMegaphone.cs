using System.Collections.Immutable;

namespace Serve100.Game;

public readonly record struct LocalMegaphoneLink(uint Template,uint Quality,byte Reinforcement,ushort Durability)
{
    public bool Matches(LocalItemAsset item)=>item.Template.TemplateId==Template
        &&(item.Template.Kind==LocalItemKind.Stackable||item.Attributes.QualitySeed==Quality
            &&item.Attributes.Reinforcement==Reinforcement&&item.Attributes.Durability==Durability);
}
public sealed record LocalMegaphoneCommand(ushort Actor,ushort Slot,Guid InstanceId,ushort Sequence,byte Mode,
    ImmutableArray<LocalMegaphoneLink> Links=default):SessionCommand;
public sealed record LocalMegaphoneReceipt(ushort Actor,long Selection,ImmutableArray<ushort> Recent):IModuleState;
public sealed record LocalMegaphoneDelivery(LocalMegaphoneReceipt Receipt,string Team,ImmutableHashSet<ushort> BlockedBy)
{
    public ImmutableArray<ushort> SpentSlots {get;init;}=[];
}

public static class LocalMegaphone
{
    public const uint ServerItem=490709218;
    public const uint MaterialHorn=10000844,Material=10015553;
    public const byte ChannelMode=13,ExpeditionMode=77;
    public const uint ExpeditionHorn=490019630;
    // Native N118 uses the mode to select the sender's consumable. Keep GM,
    // occupation support and event-only horns outside the ordinary town route.
    public static bool Matches(byte mode,uint template)=>mode switch
    {
        11=>template==36,
        12=>template==898,
        ChannelMode=>template is 37 or 490709219,
        ExpeditionMode=>template==ExpeditionHorn,
        61=>template is ServerItem or MaterialHorn,
        _=>false
    };
    internal static async Task<(LocalAssetsSnapshot,LocalMegaphoneDelivery)> PlanAsync(ILocalAssetsStore store,CommandContext context,
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMegaphoneCommand request,CancellationToken token)
    {
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(account.Selected is not {Level:>=50} actor||actor.Id!=request.Actor
            ||channel is {Kind:not LocalChannelKind.Town}
            ||request.Mode==ExpeditionMode&&actor.Town!=LocalAeternaEncounter.Town
            ||request.Mode!=ExpeditionMode&&context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||!LocalAssetsRules.CanMove(account,null,context.Snapshot.Get<LocalTownRecovery>())
            ||store is not ILocalSocialStore social||store is not ILocalAdventureStore adventure)
            throw new InvalidDataException("Megaphone requires a ready town owner");
        long selection=channel?.SelectionGeneration??0;
        var receipt=context.Snapshot.Get<LocalMegaphoneReceipt>();
        ImmutableArray<ushort> recent=receipt?.Actor==actor.Id&&receipt.Selection==selection?receipt.Recent:[];
        if(recent.Contains(request.Sequence))throw new InvalidDataException("Repeated megaphone request");
        var row=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
        if(row is null||row.InstanceId!=request.InstanceId||request.InstanceId==Guid.Empty
            ||row.Template.Kind!=LocalItemKind.Stackable||!Matches(request.Mode,row.Template.TemplateId)||actor.Level<row.Template.MinimumLevel)
            throw new InvalidDataException("Megaphone source changed");
        if(!request.Links.IsDefaultOrEmpty)
        {
            var owned=LocalItemRules.All(before);
            foreach(var link in request.Links)
                if(!owned.Any(link.Matches))throw new InvalidDataException("Linked item changed");
        }
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        debits.Add(new(row.InstanceId,1,row));
        if(row.Template.TemplateId==MaterialHorn)
        {
            // 该版 10000844 的 [need material] 另扣四份 10015553，按背包格顺序跨栈扣。
            uint left=4;
            foreach(var stack in before.Items.Where(x=>x.Location==0&&x.Template.TemplateId==Material
                &&x.Template.Kind==LocalItemKind.Stackable&&!x.Attributes.Locked
                &&LocalItemQuickSlots.OpenInventory(x,before)
                &&(x.Attributes.ExpiresAt is null||x.Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds())).OrderBy(x=>x.Slot))
            {
                uint take=Math.Min(left,stack.Count);
                debits.Add(new(stack.InstanceId,take,stack));
                left-=take;
                if(left==0)break;
            }
            if(left!=0)throw new InvalidDataException("Megaphone materials are insufficient");
        }
        var after=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new());
        var profile=await adventure.ReadAdventureAsync(account,false,token);
        var blocked=await social.BlockedByAsync(actor.Id,token);
        if(recent.Length>=32)recent=recent.RemoveAt(0);
        return (after,new(new(actor.Id,selection,recent.Add(request.Sequence)),profile.Profile.Name,blocked.ToImmutableHashSet())
            {SpentSlots=[..debits.Select(d=>d.Expected!.Slot)]});
    }
}
