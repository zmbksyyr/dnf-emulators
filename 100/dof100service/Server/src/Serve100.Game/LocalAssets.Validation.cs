using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalAssetsRules
{
    public static void ValidateGameplayPlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        var previous=account.Selected!;
        LocalSpecialAssetsRules.ValidateSpecialTransition(previous.Gameplay,character.Gameplay);
        if((character with {Level=previous.Level,Stats=previous.Stats,Gameplay=previous.Gameplay,Revision=previous.Revision,Weapon=previous.Weapon,Worn=previous.Worn,State=previous.State})!=previous
            || character.State!=previous.State && character.State!=0
            || character.Level==0 || next.Revision!=before.Revision && next.Revision!=checked(before.Revision+1)
            || next.AccountRevision!=before.AccountRevision)
            throw new InvalidDataException("Gameplay mutation changes unrelated character facts or revision");
        foreach(var pair in before.Receipts)
            if(!next.Receipts.TryGetValue(pair.Key,out var receipt)||!LocalItemRules.SameReceipt(pair.Value,receipt))
                throw new InvalidDataException("A permanent reward receipt cannot be removed or overwritten");
        foreach(var pair in next.Receipts.Where(p=>!before.Receipts.ContainsKey(p.Key)))
            if(pair.Key!=pair.Value.Key || string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length>256 || pair.Value.Input.Length>65536
                || pair.Value.Result.Length>65536 || pair.Value.Revision!=0 || !pair.Value.Grants.IsEmpty)
                throw new InvalidDataException("New receipt must contain a bounded frozen input/result and no uncommitted identities");
        var oldItems=LocalItemRules.All(before);var oldReserved=previous.Gameplay.ReservedAssets();
        var original=oldItems.Concat(oldReserved).ToDictionary(x=>x.InstanceId);
        var inventory=LocalItemRules.All(next);var reserved=character.Gameplay.ReservedAssets();
        var future=inventory.Concat(reserved).ToArray();
        if(future.Where(x=>x.InstanceId!=Guid.Empty).Select(x=>x.InstanceId).Distinct().Count()!=future.Count(x=>x.InstanceId!=Guid.Empty))
            throw new InvalidDataException("Gameplay mutation duplicates a reserved or inventory identity");
        foreach(var row in future)
        {
            LocalItemRules.Validate(row,next,pending:true);
            if(row.InstanceId==Guid.Empty)
            {
                bool split=oldItems.Any(old=>old.Template.Kind==LocalItemKind.Stackable && Frozen(old,row) && row.Count<=old.Count);
                if(!LocalItemRules.OrdinaryNew(row)&&!split)throw new InvalidDataException("New asset has unsupported special attributes, opaque core or detail");
            }
            else if(!original.TryGetValue(row.InstanceId,out var old) || !Frozen(old,row)
                || oldReserved.Any(x=>x.InstanceId==row.InstanceId) && row.Count!=old.Count)
                throw new InvalidDataException("Gameplay mutation forges an identity or changes a frozen asset");
        }
        foreach(var old in oldReserved)
            if(!reserved.Any(x=>LocalItemRules.Same(old,x))
                && !inventory.Any(x=>x.InstanceId==old.InstanceId && Frozen(old,x) && x.Count==old.Count))
                throw new InvalidDataException("An unclaimed reserved asset must remain saved or transfer in full to inventory");
        foreach(var old in original.Values.Where(row=>!LocalItemRules.OrdinaryNew(row)))
            if(future.Where(row=>Frozen(old,row)).Sum(row=>(long)row.Count)>original.Values.Where(row=>Frozen(old,row)).Sum(row=>(long)row.Count))
                throw new InvalidDataException("A preserved special asset cannot be duplicated by a new grant or stack split");
    }

    // Plans keep pending identities internal; only a prepared transaction may materialize them.
    public static bool MatchesMaterialization(LocalAssetsSnapshot before,LocalAssetsSnapshot planned,LocalAssetsSnapshot actual)
    {
        var candidates=LocalItemRules.All(actual).ToList();
        foreach(var row in LocalItemRules.All(planned))
        {
            int index=candidates.FindIndex(other=>LocalItemRules.Same(row.InstanceId==Guid.Empty?row with {InstanceId=other.InstanceId}:row,other));
            if(index<0)return false;candidates.RemoveAt(index);
        }
        if(candidates.Count!=0 || actual.Revision!=checked(before.Revision+1) || actual.Owner!=planned.Owner || actual.Epoch!=planned.Epoch
            || actual.CharacterId!=planned.CharacterId || actual.Gold!=planned.Gold || actual.Coin!=planned.Coin || actual.Cera!=planned.Cera
            || actual.PersonalCargoCapacity!=planned.PersonalCargoCapacity || actual.AccountCargoCapacity!=planned.AccountCargoCapacity
            || actual.Receipts.Count!=planned.Receipts.Count || actual.LastMove!=planned.LastMove)return false;
        bool shared=before.Cera!=planned.Cera || before.AccountCargoCapacity!=planned.AccountCargoCapacity
            || !Cargo(before).SequenceEqual(Cargo(planned));
        if(actual.AccountRevision!=before.AccountRevision+(shared?1:0))return false;
        var grants=LocalAssetMutations.Granted(before,actual);
        return planned.Receipts.All(pair=>actual.Receipts.TryGetValue(pair.Key,out var receipt)
            && (before.Receipts.ContainsKey(pair.Key)?LocalItemRules.SameReceipt(pair.Value,receipt):
                pair.Value.Key==receipt.Key && pair.Value.Input==receipt.Input && pair.Value.Result==receipt.Result
                && receipt.Revision==actual.Revision && receipt.Grants.SequenceEqual(grants)));
        static IEnumerable<string> Cargo(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Where(x=>x.Location==12)
            .OrderBy(x=>x.Slot).Select(x=>System.Text.Json.JsonSerializer.Serialize(x));
    }
    private static bool Frozen(LocalItemAsset a,LocalItemAsset b)=>a.Template==b.Template && a.Attributes==b.Attributes
        && LocalItemRules.Bytes(a.Raw119,b.Raw119) && LocalItemRules.Bytes(a.Detail,b.Detail);
}
