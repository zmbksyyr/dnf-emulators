using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalDungeonSpecialCreditInput(string Version,Guid OperationId,ushort CharacterId,long Day,
    byte Slot,byte BaseLimit,byte UsedBefore,byte Added,long BeforeRevision,string Reason);
public sealed record LocalDungeonSpecialCreditResult(byte LimitBefore,byte LimitAfter,byte RemainingBefore,byte RemainingAfter);

/// <summary>Additional daily allowances from offline maintenance or spent tickets. Original daily claims and
/// their grants remain immutable; each allowance is itself the durable receipt.</summary>
public static class LocalDungeonSpecialRewardCredits
{
    public const string Version="local100-ghent-special-credit/v1";
    public const byte MaximumLimit=32;
    public const string Prefix="dungeon-special-credit:";
    public static string Key(long day,byte slot,uint dungeon=LocalDungeonSpecialRewardRules.Ghent)
        =>$"{Prefix}{LocalDungeonSpecialRewardRules.CounterDungeon(dungeon)}:{day}:{slot}";
    /// <summary>当天追加过的次数，供只看收据的面板抵扣。</summary>
    public static int Added(IReadOnlyDictionary<string,LocalRewardReceipt> receipts,long day,uint dungeon)
    {
        int added=0;
        for(byte slot=1;slot<=MaximumLimit&&receipts.TryGetValue(Key(day,slot,dungeon),out var receipt);slot++)
            added+=JsonSerializer.Deserialize<LocalDungeonSpecialCreditInput>(receipt.Input)!.Added;
        return added;
    }

    public static byte Limit(LocalAssetsSnapshot assets,long day,byte baseLimit,uint dungeon=LocalDungeonSpecialRewardRules.Ghent)
        =>Read(assets,day,baseLimit,dungeon).Limit;

    public static LocalDungeonSpecialRewardCountRow Read(LocalAssetsSnapshot assets,long day,byte baseLimit,uint dungeon=LocalDungeonSpecialRewardRules.Ghent)
    {
        if(day<20000101||baseLimit is 0 or >32)throw new InvalidDataException("Invalid special-credit day or base limit");
        byte used=LocalDungeonSpecialRewardRules.Used(assets,day,dungeon);
        int limit=baseLimit;bool gap=false;long previousRevision=0;var operations=new HashSet<Guid>();
        for(byte slot=1;slot<=32;slot++)
        {
            string key=Key(day,slot,dungeon);
            if(!assets.Receipts.TryGetValue(key,out var receipt)){gap=true;continue;}
            LocalDungeonSpecialCreditInput input;LocalDungeonSpecialCreditResult result;
            try
            {
                input=JsonSerializer.Deserialize<LocalDungeonSpecialCreditInput>(receipt.Input)
                    ??throw new InvalidDataException("Missing special-credit input");
                result=JsonSerializer.Deserialize<LocalDungeonSpecialCreditResult>(receipt.Result)
                    ??throw new InvalidDataException("Missing special-credit result");
            }
            catch(JsonException error){throw new InvalidDataException("Malformed special-credit receipt",error);}
            int usedBefore=0;
            for(int ordinal=1;ordinal<=used;ordinal++)
                if(assets.Receipts[LocalDungeonSpecialRewardRules.Key(day,(byte)ordinal,dungeon)].Revision<receipt.Revision)usedBefore++;
            if(gap||receipt.Key!=key||receipt.Revision<=previousRevision||receipt.Revision>assets.Revision
                ||receipt.Revision!=input.BeforeRevision+1||input.BeforeRevision<0||receipt.Grants.IsDefault||!receipt.Grants.IsEmpty
                ||input.Version!=Version||input.OperationId==Guid.Empty||!operations.Add(input.OperationId)
                ||input.CharacterId!=assets.CharacterId||input.Day!=day||input.Slot!=slot||input.BaseLimit!=baseLimit
                ||input.UsedBefore!=usedBefore||usedBefore>limit||input.Added==0||limit+input.Added>32
                ||string.IsNullOrWhiteSpace(input.Reason)||input.Reason.Length>256
                ||JsonSerializer.Serialize(input)!=receipt.Input||JsonSerializer.Serialize(result)!=receipt.Result
                ||result!=new LocalDungeonSpecialCreditResult((byte)limit,(byte)(limit+input.Added),
                    (byte)(limit-usedBefore),(byte)(limit+input.Added-usedBefore)))
                throw new InvalidDataException("Special-credit receipt conflicts with its historical qualification");
            previousRevision=receipt.Revision;limit+=input.Added;
        }
        if(used>limit)throw new InvalidDataException("Special claims exceed their original and explicit additional allowances");
        return new(dungeon,used,(byte)limit);
    }

    public static LocalRewardReceipt Prepare(LocalAssetsSnapshot assets,long day,byte baseLimit,byte added,Guid operationId,string reason,
        uint dungeon=LocalDungeonSpecialRewardRules.Ghent)
    {
        var (_,used,limit)=Read(assets,day,baseLimit,dungeon);
        if(added==0||limit+added>32||operationId==Guid.Empty||string.IsNullOrWhiteSpace(reason)||reason.Length>256)
            throw new InvalidDataException("Invalid explicit special-credit operation");
        byte slot=1;
        while(slot<=32&&assets.Receipts.TryGetValue(Key(day,slot,dungeon),out var prior))
        {
            if(JsonSerializer.Deserialize<LocalDungeonSpecialCreditInput>(prior.Input)!.OperationId==operationId)
                throw new InvalidDataException("Special-credit operation already exists; recover its receipt instead of granting again");
            slot++;
        }
        if(slot>32)throw new InvalidDataException("Special-credit receipt capacity exhausted");
        var input=new LocalDungeonSpecialCreditInput(Version,operationId,assets.CharacterId,day,slot,baseLimit,used,added,assets.Revision,reason);
        var result=new LocalDungeonSpecialCreditResult(limit,(byte)(limit+added),(byte)(limit-used),(byte)(limit+added-used));
        var receipt=new LocalRewardReceipt(Key(day,slot,dungeon),JsonSerializer.Serialize(input),JsonSerializer.Serialize(result),checked(assets.Revision+1));
        Limit(assets with {Revision=receipt.Revision,Receipts=assets.Receipts.Add(receipt.Key,receipt)},day,baseLimit,dungeon);
        // The existing asset writer binds the actual revision and grants at COMMIT.
        return receipt with {Revision=0};
    }
}
