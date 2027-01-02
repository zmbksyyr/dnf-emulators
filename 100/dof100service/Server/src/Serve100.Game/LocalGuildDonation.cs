namespace Serve100.Game;

public readonly record struct LocalGuildDonationTotal(uint Guild,long Created,long Total);
public interface ILocalGuildDonationStore
{
    ValueTask<IReadOnlyList<LocalGuildDonationTotal>> ReadGuildDonationsAsync(CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDonationAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalGuildDonationTotal previous,uint amount,CancellationToken token);
}

public sealed record LocalGuildDonationCommand(ushort Actor,long Epoch,long Generation,LocalGuildDonationTotal Previous,uint Amount):SessionCommand
{
    internal async ValueTask<CommandEffect> PrepareAsync(ILocalAssetsStore store,CommandContext context,CancellationToken token)
    {
        var owner=context.Snapshot.Get<LocalAccountSnapshot>();
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        var channel=context.Snapshot.Get<LocalChannelState>();
        var failed=new CommandEffect("GuildDonationRejected");
        if(store is not ILocalGuildDonationStore storage||owner is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}
            ||actor.Id!=Actor||owner.Epoch!=Epoch||(channel?.SelectionGeneration??0)!=Generation
            ||!LocalEntryRules.Owns(owner,context.SessionId)||assets is null||!assets.Current(owner)
            ||channel is {Kind:not LocalChannelKind.Town}||context.Snapshot.Get<LocalFateState>()?.Current(owner)==true
            ||!LocalAssetsRules.CanMove(owner,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
            ||Previous.Guild==0||Amount==0||assets.Gold<Amount)return failed;
        try
        {
            var next=LocalAssetsRules.PlanChange(owner,assets,[],[],new(Gold:-(long)Amount),nextCharacter:actor);
            var debit=await storage.PrepareGuildDonationAsync(owner,assets,next,Previous,Amount,token);
            try
            {
                LocalPreparedGameplayProof.Validate(debit,owner,assets,actor,next);
                return new("GuildDonation",Prepared:new LocalDungeonPreparedEffect(debit,
                    new("GuildDonation",new LocalGuildFeeOutcome(true,debit.ProposedAccount,debit.ProposedAssets)),failed));
            }
            catch{debit.Dispose();throw;}
        }
        catch(Exception e) when(e is InvalidDataException or LocalEntryPersistenceException or LocalEntryLeaseException){return failed;}
    }
}
