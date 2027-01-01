using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>离开未央后结算那张票：没打完退损坏司南，用组队票打完发司南碎片。</summary>
public sealed record LocalWeiyangReturnCommand:SessionCommand;

public static class LocalWeiyangReturn
{
    // v1 的入场收据没有退票约定，不补发。
    public const string Source="Weiyang/v2";
    /// <summary>司南碎片 A、S、SS、SSS，进账号通用栏。</summary>
    public static readonly ImmutableArray<uint> Fragments=[490017334,490017335,490017336,490017337];
    private const string EntryPrefix="weiyang-entry:";
    public static string Key(Guid run)=>$"weiyang-return:{run:N}";
    public sealed record Admission(string Source,ushort Character,Guid RunId,uint Template,string Core,bool Follower=false);

    public static ImmutableArray<Admission> Open(LocalAssetsSnapshot assets,ushort character,Guid active)
    {
        var rows=ImmutableArray.CreateBuilder<Admission>();
        foreach(var (key,receipt) in assets.Receipts)
        {
            if(!key.StartsWith(EntryPrefix,StringComparison.Ordinal)||!receipt.Input.Contains(Source,StringComparison.Ordinal))continue;
            if(JsonSerializer.Deserialize<Admission>(receipt.Input) is {Source:Source} row&&row.Character==character&&row.RunId!=active
                &&key==$"{EntryPrefix}{row.RunId:N}"&&!assets.Receipts.ContainsKey(Key(row.RunId)))rows.Add(row);
        }
        return rows.ToImmutable();
    }

    /// <summary>已提交的死亡收据就是进度：返回是否通关和扣掉已击败怪物后的司南。</summary>
    public static (bool Cleared,byte[]? Core) Settle(LocalAssetsSnapshot assets,Admission admission,ushort slot)
    {
        var info=LocalWeiyangTicket.Find(admission.Template)??throw new InvalidDataException("Unknown admitted compass");
        var core=Convert.FromHexString(admission.Core);
        var (common,follower,power)=LocalWeiyangCompassCore.Population(info,core);
        var options=LocalWeiyangCompassCore.Lines(LocalWeiyangCompassCore.Options(core)).ToList();
        int beasts=options.Select(LocalWeiyangRules.Villain).Count(code=>code!=0);
        foreach(var (key,receipt) in assets.Receipts)
        {
            if(!key.StartsWith($"dungeon-death:{admission.RunId:N}:",StringComparison.Ordinal))continue;
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
            if(JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!.DungeonCleared)return (true,null);
            if(input.Type==2&&LocalWeiyangRules.IsVillain(input.Code))options.RemoveAll(id=>LocalWeiyangRules.Villain(id)==input.Code);
            else if(input.Type==2&&follower>0)follower--;
            // 藏宝房自带的宝箱怪不占普通怪名额。
            else if(input is {Type:0,Code:<407001240}&&common>0)common--;
        }
        if(admission.Follower||info.Returned==0)return (false,null);
        // 被恶兽占掉的祭坛不会在退回的票上补成随从。
        if(beasts>0)follower=(byte)Math.Min(follower,Math.Max(0,info.Altars-beasts));
        ulong lines=0;
        for(int i=0;i<options.Count;i++)lines|=(ulong)options[i]<<(8*i);
        var result=LocalWeiyangCompass.Create(info.Returned,slot,Guid.NewGuid(),lines).Core.ToArray();
        if(!info.Special)LocalWeiyangCompassCore.WritePopulation(result,common,follower,power);
        return (false,result);
    }
}

public sealed partial class LocalWeiyangCraftExecutor
{
    private async ValueTask<CommandEffect> ReturnAsync(CommandContext context,CancellationToken token)
    {
        static CommandEffect Done(string status)=>new("LocalWeiyangReturn",new LocalWeiyangCraftOutcome(status));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay.Initialized:true} character}
            ||!LocalEntryRules.Owns(account,context.SessionId))return Done("Scene");
        var run=context.Snapshot.Get<LocalDungeonState>();
        if(run is {Phase:not LocalDungeonPhase.Idle}&&context.Snapshot.Get<LocalWeiyangAdmission>()?.RunId==run.RunId)return Done("Running");
        try
        {
            var (rows,before)=await store.ReadWeiyangRowsAsync(account,true,token);
            if(before is null)return Done("Inventory");
            foreach(var admission in LocalWeiyangReturn.Open(before,character.Id,run?.RunId??Guid.Empty))
            {
                int slot=Enumerable.Range(0,100).FirstOrDefault(n=>rows.All(x=>x.List!=48||x.Slot!=n),-1);
                var (cleared,core)=LocalWeiyangReturn.Settle(before,admission,(ushort)Math.Max(0,slot));
                var info=LocalWeiyangTicket.Find(admission.Template)!.Value;
                ImmutableArray<LocalAssetGrant> grants=[];
                string result="closed";
                LocalWeiyangRow? row=null;
                if(cleared&&info is {Party:true})
                {
                    uint fragment=info.Floor switch {<=5=>490017334,<=8=>490017335,<=13=>490017336,_=>490017337};
                    int count=1;
                    if(!info.Special)
                    {
                        count=RandomNumberGenerator.GetInt32(1,3);
                        ulong options=LocalWeiyangCompassCore.Options(Convert.FromHexString(admission.Core));
                        for(int i=LocalWeiyangDropTable.ExtraRolls(options,fragment,Random.Shared);i>0;i--)count+=RandomNumberGenerator.GetInt32(1,3);
                    }
                    if(items.Get(fragment) is not {} template)return Done("Fragment");
                    grants=[new(template,(uint)count,new(0,0))];
                    result=$"fragment:{fragment}:{count}";
                }
                else if(core is not null)
                {
                    // 栏位满时不关闭这次入场，腾出位置后下次回城或登录再退。
                    if(slot<0)return Done("Full");
                    row=new(48,(ushort)slot,info.Returned,Guid.NewGuid().ToString("N"),core.ToImmutableArray(),"return");
                    result=$"returned:{row.Template}:{row.Identity}";
                }
                string input=JsonSerializer.Serialize(new {Source="WeiyangReturn/v1",admission.RunId,admission.Template});
                var next=LocalAssetMutations.PlanChange(account,before,[],grants,new(),new(LocalWeiyangReturn.Key(admission.RunId),input,result),preferQuickSlots:false);
                var write=row is null?await store.PrepareWeiyangSettlementAsync(account,before,next,token)
                    :await store.PrepareWeiyangChangeAsync(account,before,next,new([],[row]),token);
                try
                {
                    LocalPreparedGameplayProof.Validate(write,account,before,character,next);
                    var outcome=new LocalWeiyangCraftOutcome(row is null?grants.IsEmpty?"Closed":"Fragment":"Returned",write.ProposedAccount,
                        write.ProposedAssets,new([],row is null?[]:[row]),LocalAssetMutations.Granted(before,write.ProposedAssets));
                    return new("LocalWeiyangReturn",Prepared:new Prepared(write,outcome,Done("Commit")));
                }
                catch{write.Dispose();throw;}
            }
            return context.Snapshot.Get<LocalWeiyangAdmission>() is {} last
                ?new("LocalWeiyangReturn",new LocalWeiyangCraftOutcome("None"){Settled=new(last.RunId)}):Done("None");
        }
        catch(LocalEntryPersistenceException){return Done("Persistence");}
        catch(LocalEntryLeaseException){return Done("Lease");}
        catch(Exception e) when(e is InvalidDataException or JsonException or FormatException){return Done("Invalid");}
    }
}
