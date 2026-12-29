using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidLot(LocalItemTemplate Template,uint Count,int Opening);
public interface ILocalRaidAuctionCatalog
{
    ImmutableArray<LocalRaidLot> DrawAuction(int chaos,Func<int,int> roll);
    /// <summary>希洛克困难通关后的竞拍品。</summary>
    ImmutableArray<LocalRaidLot> DrawSirocoAuction(Func<int,int> roll);
}

public sealed record LocalRaidOffer(ushort Actor,string Name,int Gold);
public sealed record LocalRaidAuctionOutcome(string Status,ImmutableArray<LocalRaidLot> Lots=default,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Account is null?[]:[Account,Assets!];
}

public interface ILocalRaidAuctionStore
{
    Task<LocalRaidAdmission[]> SettleRaidAuctionAsync(LocalRaidSale sale,IReadOnlyList<LocalRaidAdmission> seats,CancellationToken token);
}

public sealed record LocalRaidAuctionCommand(Guid Run,bool Settle=false):SessionCommand
{
    public TaskCompletionSource<(ILocalRaidAuctionStore Store,LocalRaidAdmission Seat)> Ready {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<LocalRaidAdmission?> Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static CommandEffect Result(LocalRaidAuctionOutcome outcome)=>new("LocalRaidAuction",outcome);
    internal async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,CommandContext context,LocalOzmaGuide? guide,CancellationToken token)
    {
        var rejected=Result(new("Rejected"));
        var snapshot=context.Snapshot;
        if(guide?.AuctionCatalog is not {} catalog||store is not ILocalAssetsStore inventory||
            store is not ILocalRaidAuctionStore database||Run==Guid.Empty||
            snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:not null} account||
            !LocalEntryRules.Owns(account,context.SessionId)||snapshot.Get<LocalRaidState>() is not {} raid||
            raid.LastRun!=Run||!LocalRaidAuction.Held(raid)||
            snapshot.Get<LocalChannelState>() is not {Ready:true,Kind:LocalChannelKind.Ozma or LocalChannelKind.Siroco,Position.Area:2}||
            snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})return rejected;
        var assets=await inventory.ReadAssetsAsync(account,token);
        if(!assets.Receipts.ContainsKey(LocalRaidAuction.ClearKey(raid)))return rejected;
        if(!Settle)return Result(new("Drawn",raid.ValidSiroco?catalog.DrawSirocoAuction(Random.Shared.Next)
            :catalog.DrawAuction(LocalRaidAuction.Chaos(raid),Random.Shared.Next)));
        Ready.SetResult((database,new(account,assets)));
        if(await Release.Task.WaitAsync(token) is not {} result)return rejected;
        return Result(new("Settled",Account:result.Account,Assets:result.Assets));
    }
}

public sealed record LocalRaidSale(Guid Run,byte Index,LocalRaidLot Prize,LocalRaidOffer Winner,bool Siroco=false)
{
    public string Key=>$"{(Siroco?"siroco":"ozma")}-bid:{Run:N}:{Index}";
    private string Clear=>Siroco?LocalSirocoRun.Key(Run):LocalOzmaRun.Key(Run);
    private string Raid=>Siroco?"希洛克":"奥兹玛";
    public (LocalCharacter Character,LocalAssetsSnapshot Assets) Plan(LocalRaidAdmission seat,int seats,DateTimeOffset now)
    {
        var (account,assets)=seat;
        var actor=account.Selected!;
        bool won=Winner.Actor==actor.Id;
        if(!assets.Receipts.ContainsKey(Clear)||assets.Receipts.ContainsKey(Key)||
            Winner.Gold<Prize.Opening||won&&assets.Gold<Winner.Gold)
            throw new InvalidDataException("Missing raid qualification, duplicate lot or insufficient bid funds");
        int share=LocalRaidAuction.Split(Winner.Gold,seats).Share;
        var mail=actor.Gameplay.Mailbox;
        if(won)
        {
            var grant=LocalGiftBoxRules.Grant(Prize.Template,Prize.Count,now);
            mail=LocalMailboxRules.DeliverRaidPrize(actor.Id,mail,Key,Raid,grant,now);
        }
        if(share>0)mail=LocalMailboxRules.Deliver(actor.Id,mail,Key+":share",
            new(Raid+"攻坚战",Raid+"竞拍分红",Raid+"竞拍分红",(uint)share,[]),checked((uint)now.ToUnixTimeSeconds())).Next;
        var character=actor with {Gameplay=actor.Gameplay with {Mailbox=mail}};
        var receipt=new LocalRewardReceipt(Key,$"{Winner.Actor}:{Winner.Gold}:{Prize.Template.TemplateId}:{Prize.Count}",$"{seats}:{share}",assets.Revision+1);
        var paid=LocalAssetsRules.PlanChange(account,assets,[],[],new(Gold:won?-Winner.Gold:0),receipt,character);
        return (character,paid);
    }
}

public static partial class LocalMailboxRules
{
    internal static LocalMailboxState DeliverRaidPrize(ushort actor,LocalMailboxState mailbox,string key,string raid,
        LocalAssetGrant grant,DateTimeOffset now)=>DeliverCore(actor,mailbox,key+":prize",
        new(raid+"攻坚战",raid+"竞拍所得",raid+"竞拍所得",0,[grant]),checked((uint)now.ToUnixTimeSeconds()),false,true).Next;
}

public sealed record LocalRaidAuction(ImmutableArray<LocalRaidLot> Lots,DateTimeOffset Deadline,
    byte Index=0,bool Open=false,LocalRaidOffer? Leader=null)
{
    public LocalRaidLot Current=>Lots[Index];
    public bool Finished=>Index==Lots.Length;
    public static int Chaos(LocalRaidState team)=>team is {ValidOzma:true,Guide.Normal:true,Finished:true}
        ?team.Guide.Cleared.Count(id=>id is 100000595 or 100000600 or 100000606):0;

    /// <summary>奥兹玛清过混沌图，或希洛克困难通关时开竞拍。</summary>
    public static bool Held(LocalRaidState team)=>Chaos(team)!=0||team is {ValidSiroco:true,Siroco.Hard:true,Finished:true};
    public static string ClearKey(LocalRaidState team)=>team.ValidSiroco?LocalSirocoRun.Key(team.LastRun):LocalOzmaRun.Key(team.LastRun);

    // CN100 BiddingSystem.cos. A manual bid may exceed the suggested increase.
    public static int? Minimum(int opening,int current)
    {
        if(current==0)return opening;
        long next=Math.Max((long)current+10_000,((long)current*105+99)/100);
        return next>int.MaxValue?null:(int)next;
    }
    public LocalRaidAuction? Bid(ushort actor,string name,bool manual,int gold,long wallet,DateTimeOffset now)
    {
        if(!Open||now>=Deadline||actor==Leader?.Actor||gold>wallet||
            Minimum(Current.Opening,Leader?.Gold??0) is not {} min||gold<min||!manual&&gold!=min)return null;
        return this with {Leader=new(actor,name,gold),Deadline=now.AddSeconds(18)};
    }
    public LocalRaidAuction Advance(DateTimeOffset now)
    {
        if(Finished||now<Deadline)return this;
        return Open?this with {Open=false,Index=checked((byte)(Index+1)),Leader=null,Deadline=now.AddSeconds(15)}
            :this with {Open=true,Deadline=now.AddSeconds(15)};
    }
    // Ozma.json in the supplied multiplayer configuration uses 1,000 basis points.
    public static (int Fee,int Share,int Remainder) Split(int gold,int seats)
    {
        int fee=gold/10;
        return (fee,(gold-fee)/seats,(gold-fee)%seats);
    }
}
