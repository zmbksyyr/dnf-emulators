using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

// C43 keeps the original ground object in its input. Its result records the
// actual list-46 destinations and instance ids instead of a fictional bag item.
public sealed record LocalExileRuneGrant(ushort Slot,uint Template,Guid Instance);

internal sealed record LocalExileRunePickup(LocalTalismanState State,LocalTalismanChange Change)
{
    internal const uint Box=10317433;
    public ImmutableArray<LocalExileRuneGrant> Grants=>Change.Put.Select(r=>
        new LocalExileRuneGrant(r.Slot,r.Template,Guid.Parse(r.Instance))).ToImmutableArray();

    // The boss receipt was committed with the C39 death, before any C43s.
    // Do not infer eligibility merely from the item template, current week,
    // or a different challenge's weekly allowance.
    internal static bool Eligible(LocalAccountSnapshot account,LocalAssetsSnapshot assets,SessionSnapshot snapshot,
        LocalDungeonState run,LocalDungeonRoom room,LocalDungeonDropRules.GroundOrigin source,LocalDungeonGroundDrop drop)
    {
        if(run.Gate!=LocalExileRules.Gate||run.Definition is not {Id:100000381 or 100000386 or 100002668} map
            ||map.BossX!=room.X||map.BossY!=room.Y||!IsBox(drop)||drop.DeathKey!=source.Receipt.Key
            ||snapshot.Get<LocalExileState>() is not {} exile||!exile.Current(account,snapshot.Get<LocalChannelState>())
            ||exile.Challenge==Guid.Empty||!exile.Nodes.Any(n=>n.Dungeon==map.Id&&n.Kind==2))return false;
        long count=source.Drops.Where(IsBox).Sum(d=>(long)d.Reward.StackCount);
        if(count is <1 or >16)return false;
        string suffix=$":{exile.Challenge:N}",item=$"{Box}x{count}";
        return assets.Receipts.Any(p=>p.Key.StartsWith("exile-boss:",StringComparison.Ordinal)&&p.Key.EndsWith(suffix,StringComparison.Ordinal)
            &&p.Value.Key==p.Key&&p.Value.Revision==source.Receipt.Revision&&p.Value.Input=="exile:boss-drop"
            &&p.Value.Result.Split(',').Contains(item,StringComparer.Ordinal));
    }
    private static bool IsBox(LocalDungeonGroundDrop drop)=>drop.Reward is
        {PvfDungeonReward:true,Template:{TemplateId:Box,Kind:LocalItemKind.Stackable},StackCount:>0 and <=16};

    internal static async ValueTask<LocalExileRunePickup?> PlanAsync(ILocalTalismanStore store,ILocalTalismanCatalog catalog,
        LocalAccountSnapshot account,LocalDungeonGroundDrop drop,CancellationToken token)
    {
        var (rows,assets)=await store.ReadTalismanRowsAsync(account,true,token);
        if(assets is null)return null; // legacy storage: keep the original box
        if(!assets.Current(account))throw new LocalEntryLeaseException();
        int used=rows.Count(r=>r.List==46&&r.Slot is >=LocalTalismanRow.FirstRune and <LocalTalismanRow.FirstSocket);
        if(used+drop.Reward.StackCount>LocalTalismanRow.FirstSocket-LocalTalismanRow.FirstRune)return null;
        try
        {
            if(catalog.Box(Box) is not {Template:Box,Family:0,Mode:8} box)return null;
            var list=rows.ToList();
            for(int i=0;i<drop.Reward.StackCount;i++)
                catalog.Rules.DrawSemiRaidBox(list,box,account.Selected!,()=>BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)));
            var state=new LocalTalismanState(account.OwnerGuid,account.Epoch,account.Selected!.Id,list.ToImmutableArray());
            return new(state,new([],state.Rows[rows.Length..]));
        }
        catch(LocalTalismanException){return null;}
        catch(Exception e) when(e is InvalidDataException or KeyNotFoundException or FileNotFoundException){return null;}
    }

    internal static void Validate(ImmutableArray<LocalExileRuneGrant> grants,ushort first,LocalDungeonGroundDrop drop)
    {
        if(!IsBox(drop)||grants.IsDefaultOrEmpty||grants.Length!=drop.Reward.StackCount
            ||grants.Any(g=>g is null||g.Slot is <LocalTalismanRow.FirstRune or >=LocalTalismanRow.FirstSocket
                ||g.Template is 0 or Box or uint.MaxValue||g.Instance==Guid.Empty)
            ||first!=grants[0].Slot
            ||grants.DistinctBy(g=>g.Slot).Count()!=grants.Length||grants.DistinctBy(g=>g.Instance).Count()!=grants.Length)
            throw new InvalidDataException("Exile rune pickup differs from its frozen reward");
    }
}
