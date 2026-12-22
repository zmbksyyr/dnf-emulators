using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalLostLandChestPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,long MailId,bool Replay)
{
    public bool Queued {get;init;}
}

public sealed partial record LocalLostLandRun
{
    // The stamp is client-generated: it filters duplicate reports but must
    // neither choose the loot nor let a failed transaction reroll the chest.
    private readonly int chestSeed=Random.Shared.Next();
    internal Random ChestRandom(uint code,int ordinal)=>new(HashCode.Combine(chestSeed,Room.MapId,code,ordinal));

    internal void RequireChest(LocalAccountSnapshot account,uint code)
    {
        Require(account,Visit);
        if(code==37224)return;
        uint guardian=Room.MapId switch
        {
            11251=>59812,11219=>69646,11232=>69619,38000=>69625,38020=>69634,
            38045=>69584,38047=>69591,38062=>69660,_=>0
        };
        if(guardian==0||!Room.Monsters.Select((monster,index)=>(monster.Code,Id:checked((ushort)(ActorFirst+index))))
            .Any(row=>row.Code==guardian&&Dead.Contains(row.Id)))
            throw new InvalidDataException("Lost Land chest requires its own defeated guardian");
    }
}

public static class LocalLostLandChest
{
    private const string Prefix="lost-land-chest:v1:";
    private sealed record Source(ushort Character,Guid Run,uint Map,uint Code,int Ordinal,ushort Stamp)
    {
        public string Key()=>FormattableString.Invariant($"{Prefix}{Run:N}:{Map}:{Code}:{Ordinal}");
    }
    private sealed record Result(ImmutableArray<uint> Items,long MailId,ImmutableArray<LocalAssetGrant> Pending);

    // CN100 fun_test2: quantities limit a whole run, even across revisits.
    private static int Capacity(uint map,uint code)=>(map,code) switch
    {
        (11250,37224)=>4,(38010,37224)=>3,
        (11214 or 11232 or 38003 or 38046 or 38048,37224)=>2,
        (11205 or 11207 or 11228 or 11230 or 11231 or 38005 or 38013 or 38017 or 38035,37224)=>1,
        (11251,37271)=>1,
        (11219 or 11232 or 38000 or 38020 or 38045 or 38047 or 38062,37279)=>1,
        _=>0
    };
    // One draw in [0,10000) per pool. Some pools intentionally have empty tails.
    private static readonly (uint Id,int Weight)[][] Pools=
    [
        [(10092844,770),(10092845,770),(10092846,770),(10092847,770),(10092848,770),(10092849,1150),
         (10093469,500),(10093471,500),(10092850,223),(10092851,223),(10092852,167),(10092853,167),
         (10092854,110),(10092855,110),(10093456,1000)],
        [(10092844,230),(10092845,230),(10092846,230),(10092847,230),(10092848,230),(10092849,350),
         (10093469,2500),(10093471,2500),(10093342,400),(10093343,400),(10093344,400),(10093345,400),
         (10093346,400),(10093456,1500)],
        [(10093342,100),(10093343,100),(10093344,100),(10093345,100),(10093346,100),(10093456,1000),(10093341,500)],
        [(10092850,667),(10092851,667),(10092852,500),(10092853,500),(10092854,333),(10092855,333),
         (10093342,200),(10093343,200),(10093344,200),(10093345,200),(10093346,200),(10092856,3000),
         (10093341,1000),(10093456,2000)],
        [(100321908,25),(100321909,25),(100300143,25),(10092904,100),(10092906,100),(10092905,100),
         (10092907,100),(10092909,100),(10092908,100),(10092910,100),(10092912,100),(10092911,100),
         (10092855,5025),(10092856,4000)],
        [(10093470,3000),(10093472,3000),(10093342,400),(10093343,400),(10093344,400),(10093345,400),
         (10093346,400),(10092856,2000)],
        [(10093456,5000),(10093341,5000)],
        [(10093456,2000)],
        [(10093473,500),(10093456,5000)]
    ];
    public static IEnumerable<uint> TemplateIds=>Pools.SelectMany(pool=>pool).Select(row=>row.Id).Distinct();
    public static bool Handles(uint actor)=>actor is 37224 or 37271 or 37279;

    private static ImmutableArray<uint> Draw(uint code,Random random)
    {
        var items=ImmutableArray.CreateBuilder<uint>();
        var (first,end)=code==37279?(3,9):(0,3);
        for(int i=first;i<end;i++)
        {
            int value=random.Next(10000);
            foreach(var row in Pools[i])
            {
                if(value<row.Weight){items.Add(row.Id);break;}
                value-=row.Weight;
            }
        }
        return items.ToImmutable();
    }

    private static ImmutableArray<LocalAssetGrant> Grants(ImmutableArray<uint> items,Random random,
        Func<uint,LocalItemTemplate?> template,DateTimeOffset now)
    {
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(var group in items.GroupBy(id=>id))
        {
            var row=template(group.Key);
            bool gear=group.Key is 100321908 or 100321909 or 100300143;
            if(row is null||row.TemplateId!=group.Key||row.Kind!=(gear?LocalItemKind.Equipment:LocalItemKind.Stackable)
                ||!LocalItemRules.ValidTemplate(row))
                throw new InvalidDataException("Lost Land chest requires a prepared reward template");
            for(uint left=(uint)group.Count();left>0;)
            {
                uint quantity=Math.Min(row.StackLimit,left);
                var grant=LocalGiftBoxRules.Grant(row,quantity,now,gear?(uint)random.Next(1,999999999):0u);
                grants.Add(grant with {Detail=[]});left-=quantity;
            }
        }
        return grants.ToImmutable();
    }

    private static T Parse<T>(string json) where T:class
    {
        try{return JsonSerializer.Deserialize<T>(json)??throw new InvalidDataException("Lost Land chest receipt absent");}
        catch(JsonException ex){throw new InvalidDataException("Lost Land chest receipt malformed",ex);}
    }

    public static LocalLostLandChestPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalLostLandRun run,
        LocalDungeonDeathCommand command,Func<uint,LocalItemTemplate?> template,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before,account);
        uint code=command.ActorKey;
        var body=command.CompleteBody.AsSpan();
        // The native action spends its map key before reporting object destruction.
        // A normal monster kill (including the guardian) must never open a chest.
        if(!Handles(code)||command.GmAuthorized||command.ReportedOwnerKey!=ushort.MaxValue
            ||body.Length!=74||BinaryPrimitives.ReadUInt32LittleEndian(body)!=code
            ||BinaryPrimitives.ReadUInt16LittleEndian(body[4..])!=ushort.MaxValue
            ||body.Slice(6,30).IndexOfAnyExcept((byte)0)>=0||body[37]!=1)
            throw new InvalidDataException("Lost Land chest requires an object destruction report");
        run.RequireChest(account,code);
        var character=account.Selected!;
        string entryKey=$"lost-land:v1:{run.Visit.RunId:N}";
        if(!before.Receipts.TryGetValue(entryKey,out var entry)||entry.Key!=entryKey
            ||entry.Revision<=0||entry.Revision>before.Revision
            ||before.Receipts.Any(p=>p.Key.StartsWith("lost-land:v1:",StringComparison.Ordinal)&&p.Value.Revision>entry.Revision))
            throw new InvalidDataException("Lost Land chest lacks its current admission");
        ushort stamp=BinaryPrimitives.ReadUInt16LittleEndian(body[39..]);
        int capacity=Capacity(run.Room.MapId,code);
        for(int ordinal=0;ordinal<capacity;ordinal++)
        {
            var source=new Source(character.Id,run.Visit.RunId,run.Room.MapId,code,ordinal,stamp);
            string key=source.Key();
            if(before.Receipts.TryGetValue(key,out var paid))
            {
                var old=Parse<Source>(paid.Input);
                if(paid.Key!=key||paid.Revision<=entry.Revision||paid.Revision>before.Revision||old.Key()!=key
                    ||old.Character!=character.Id)throw new InvalidDataException("Lost Land chest source changed");
                if(old.Stamp==stamp)return new(character,before,0,true);
                continue;
            }
            var random=run.ChestRandom(code,ordinal);
            var items=Draw(code,random);
            var grants=Grants(items,random,template,now);
            LocalRewardReceipt Receipt(long mail,ImmutableArray<LocalAssetGrant> pending)
                =>new(key,JsonSerializer.Serialize(source),JsonSerializer.Serialize(new Result(items,mail,pending)));
            try
            {
                var assets=LocalAssetMutations.PlanChange(account,before,[],grants,new(),Receipt(0,[]));
                return new(character,assets,0,false);
            }
            catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason
                ||ex.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Weight)
            {
                // Start from the original inventory, never a partial bag grant.
                // The profile, all attachments and the reward receipt commit together.
                bool queue=!CanMail(character.Gameplay.Mailbox,grants.Length);
                long mailId=LocalMailboxRules.StableId($"mail:{character.Id}:{key}");
                var next=queue?character:Deliver(character,key,grants,now);
                var assets=LocalAssetMutations.PlanChange(account,before,[],[],new(),Receipt(mailId,queue?grants:[]),next);
                return new(next,assets,queue?0:mailId,false){Queued=queue};
            }
        }
        throw new InvalidDataException("Lost Land chest absent or already exhausted on this map");
    }

    private static bool CanMail(LocalMailboxState mailbox,int attachments)
        =>mailbox.Mails.Count(m=>!m.Deleted)<100
            &&mailbox.Mails.Sum(m=>m.Deleted?0:Math.Max(1,m.Attachments.Count(a=>!a.Claimed)))+attachments<=255;

    // The permanent mailbox delivery receipt is the completion marker. It
    // survives attachment claims and deletion, so no queue row is mutated.
    public static LocalLostLandChestPlan? RetryMail(LocalAccountSnapshot account,LocalAssetsSnapshot before,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected!;
        var mailbox=character.Gameplay.Mailbox;
        if(!CanMail(mailbox,1))return null;
        foreach(var pair in before.Receipts.Where(pair=>pair.Key.StartsWith(Prefix,StringComparison.Ordinal)
            &&!mailbox.DeliveryReceipts.ContainsKey(pair.Key)).OrderBy(pair=>pair.Value.Revision))
        {
            var receipt=pair.Value;
            var result=Parse<Result>(receipt.Result);
            if(result.MailId==0)continue;
            var source=Parse<Source>(receipt.Input);
            if(receipt.Key!=pair.Key||receipt.Revision<=0||receipt.Revision>before.Revision||!receipt.Grants.IsEmpty
                ||source.Key()!=pair.Key||source.Character!=character.Id||source.Run==Guid.Empty
                ||source.Ordinal<0||source.Ordinal>=Capacity(source.Map,source.Code)
                ||!before.Receipts.TryGetValue($"lost-land:v1:{source.Run:N}",out var admission)
                ||admission.Revision<=0||admission.Revision>=receipt.Revision
                ||result.MailId!=LocalMailboxRules.StableId($"mail:{character.Id}:{pair.Key}")
                ||result.Pending.IsDefaultOrEmpty||result.Pending.Length>6||result.Items.IsDefaultOrEmpty||result.Items.Length>6
                ||result.Items.Any(id=>!TemplateIds.Contains(id))
                ||result.Pending.Any(row=>row is null||row.Template is null||row.Count is 0 or >6)
                ||!result.Pending.SelectMany(row=>Enumerable.Repeat(row.Template.TemplateId,(int)row.Count)).Order()
                    .SequenceEqual(result.Items.Order()))
                throw new InvalidDataException("Lost Land pending chest lacks its frozen contents");
            if(!CanMail(mailbox,result.Pending.Length))continue;
            return new(Deliver(character,pair.Key,result.Pending,now),before,result.MailId,false);
        }
        return null;
    }

    private static LocalCharacter Deliver(LocalCharacter character,string key,ImmutableArray<LocalAssetGrant> grants,DateTimeOffset now)
    {
        var mailbox=LocalMailboxRules.DeliverLostLandChest(character.Id,character.Gameplay.Mailbox,key,grants,
            checked((uint)now.ToUnixTimeSeconds()));
        return character with {Gameplay=character.Gameplay with {Mailbox=mailbox}};
    }
}

public static partial class LocalMailboxRules
{
    // Only the prepared chest rewards may carry their PVF-derived binding and
    // expiry fields; claims use the existing, identity-preserving mailbox path.
    internal static LocalMailboxState DeliverLostLandChest(ushort recipient,LocalMailboxState before,string key,
        ImmutableArray<LocalAssetGrant> grants,uint created)
    {
        var delivery=DeliverCore(recipient,before,key,new("乔安·费雷诺","遗忘之地宝箱",
            "开箱时背包空间不足，宝箱内的物品已随信寄出。请腾出空间再领取。",0,grants),created,false,true);
        if(!delivery.Created)throw new InvalidDataException("Lost Land chest mail already delivered");
        return delivery.Next;
    }
}
