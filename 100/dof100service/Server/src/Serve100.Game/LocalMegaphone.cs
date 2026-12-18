using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalMegaphoneCommand(ushort Actor,ushort Slot,Guid InstanceId,ushort Sequence):SessionCommand;
public sealed record LocalMegaphoneReceipt(ushort Actor,long Selection,ImmutableArray<ushort> Recent):IModuleState;
public sealed record LocalMegaphoneDelivery(LocalMegaphoneReceipt Receipt,string Team,ImmutableHashSet<ushort> BlockedBy);

public static class LocalMegaphone
{
    public const uint ServerItem=490709218;
    internal static async Task<(LocalAssetsSnapshot,LocalMegaphoneDelivery)> PlanAsync(ILocalAssetsStore store,CommandContext context,
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMegaphoneCommand request,CancellationToken token)
    {
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(account.Selected is not {Level:>=50} actor||actor.Id!=request.Actor
            ||channel is {Kind:not LocalChannelKind.Town}
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||!LocalAssetsRules.CanMove(account,null,context.Snapshot.Get<LocalTownRecovery>())
            ||store is not ILocalSocialStore social||store is not ILocalAdventureStore adventure)
            throw new InvalidDataException("Megaphone requires a ready town owner");
        long selection=channel?.SelectionGeneration??0;
        var receipt=context.Snapshot.Get<LocalMegaphoneReceipt>();
        ImmutableArray<ushort> recent=receipt?.Actor==actor.Id&&receipt.Selection==selection?receipt.Recent:[];
        if(recent.Contains(request.Sequence))throw new InvalidDataException("Repeated megaphone request");
        var row=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
        if(row is null||row.InstanceId!=request.InstanceId||request.InstanceId==Guid.Empty
            ||row.Template.Kind!=LocalItemKind.Stackable||row.Template.TemplateId!=ServerItem||actor.Level<row.Template.MinimumLevel)
            throw new InvalidDataException("Server megaphone source changed");
        var after=LocalAssetMutations.PlanChange(account,before,[new(row.InstanceId,1,row)],[],new());
        var profile=await adventure.ReadAdventureAsync(account,false,token);
        var blocked=await social.OwnersOfAsync(actor.Id,LocalSocialKind.Blacklist,token);
        if(recent.Length>=32)recent=recent.RemoveAt(0);
        return (after,new(new(actor.Id,selection,recent.Add(request.Sequence)),profile.Profile.Name,blocked.ToImmutableHashSet()));
    }
}
