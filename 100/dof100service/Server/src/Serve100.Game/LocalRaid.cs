using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalRaidAction { Create, Inspect, Query, Leave, Start, Pulse, Search, Sanity }
public sealed record LocalRaidOptions(byte Raid,string Title,byte Option0,byte Option1,byte Option2,ushort Filter);
public sealed record LocalRaidCommand(LocalRaidAction Action,byte Group,byte Channel,uint Argument=0,
    LocalRaidOptions? Options=null,Func<ushort>? AllocateNumber=null,LocalGmSelection? OperatorTarget=null) : SessionCommand;
public sealed record LocalRaidState(uint Key,LocalRaidOptions? Options) : IModuleState
{
    public Guid Instance {get;init;}
    public LocalRaidTitleOfficers? TitleOpening {get;init;}
    public LocalRaidTitleOfficers? TitleOfficers {get;init;}
    public bool TitleGmClear {get;init;}
    public LocalRaidTimer? Timer {get;init;}
    public LocalOzmaRun Guide {get;init;}=new();
    public uint Sanity {get;init;}=100;
    /// <summary>「毁灭」刻印提高的理智上限。以开战时的刻印为准，中途刻印不影响本次攻坚。</summary>
    public uint SanityBonus {get;init;}
    public uint SanityLimit=>(Guide.Normal&&Guide.Cleared.Contains(100000593)?130u:100u)+SanityBonus;
    public ushort GuideDeaths {get;init;}
    public LocalAssetGrant? PaidGuideTicket {get;init;}
    public uint PaidEntry {get;init;}
    public long PaidClassicWeek {get;init;}
    public bool ResumedGuide {get;init;}
    public bool GuideFailed=>ValidOzma&&!Guide.Normal&&!Finished&&Timer?.Reported==LocalRaidTimer.Duration;
    public LocalSirocoRun? Siroco {get;init;}
    // C656/S656 use [number:u16][channel:u8][server group:u8].
    public byte Channel=>(byte)(Key>>16);
    public LocalClassicRaidRun? Classic {get;init;}
    public byte BoardPhase=>Classic is {} mode?(byte)(mode.Phase-1):Siroco?.Phase??Guide.Phase;
    public bool ValidClassic=>Classic is {} run&&Options is {Option1:0,Option2:0,Filter:>=1 and <=7} options
        &&(Channel,options.Raid,run.Prey) is (45,2,false) or (50,3,true)
        &&options.Option0==(run.Single?1:0)&&(!run.Single||options.Filter==7);
    public bool ValidSiroco=>Options is {Raid:6,Option2:0,Filter:>=1 and <=7}&&Siroco is not null
        &&(!Siroco.Single||Options.Filter==7)&&Siroco.Hard==(Options.Option1==1)
        &&(Channel,Options.Option0,Options.Option1,Siroco.Single) is (67,0,0 or 1,false) or (67 or 68,1,0,true);
    public int Gate=>Classic?.Gate??(ValidSiroco?LocalSirocoRun.Gate:LocalOzmaGuide.Gate);
    public int Limit=>Classic?.Limit??(Siroco is null?Guide.Limit:LocalSirocoRun.PhaseSeconds);
    public int Preparation=>Classic is {Prey:true}?15:3;
    public bool Finished=>Classic?.Finished??Siroco?.Finished??Guide.Finished;
    public Guid LastRun=>Classic?.LastRun??Siroco?.LastRun??Guide.LastRun;
    public IEnumerable<uint> Available(int elapsed)=>Classic?.Available(elapsed)??Siroco?.Available(elapsed)??Guide.Available(elapsed);
    public bool ValidOzma=>Siroco is null&&Options is {Raid:7,Option1:0,Option2:0,Filter:>=1 and <=7}
        &&(Guide.Normal||Options.Filter==7)
        &&((Channel,Options.Option0,Guide.Normal) is (76,0,true) or (78,1,false)
            ||(Channel,Options.Option0,Guide.Normal)==(76,1,false)&&ResumedGuide&&Timer is {Running:true});
    public static LocalRaidState Empty {get;}=new(0,null);
}
public sealed record LocalRaidOutcome(string Status,LocalCharacter? Leader=null,uint Key=0,
    LocalRaidState? Next=null,LocalChannelState? Channel=null) : IModuleOutcome
{
    public bool GuideReady {get;init;}
    public uint TicketCount {get;init;}
    public LocalAccountSnapshot? Account {get;init;}
    public LocalAssetsSnapshot? Assets {get;init;}
    public long SharedMail {get;init;}
    public LocalRaidOptions? Listing {get;init;}
    public bool ListingStarted {get;init;}
    /// <summary>可以直接给玩家看的拒绝原因。</summary>
    public string? Refusal {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Next is null?[]:
        Account is not null&&Assets is not null?[Next,Channel!,Account,Assets]:[Next,Channel!];
}

// 攻坚准备区只随本次选角存在，不能覆盖角色的城镇返回点。
public static class LocalRaid
{
    public const ushort OzmaFinalQuest=12422;
    // Mirror the native selector without completing a quest or changing any reward prerequisites.
    public static ImmutableDictionary<ushort,byte> EntryFlags(LocalCharacter character,bool forQuestBook=false)
    {
        var quests=character.Gameplay.Quests;
        var flags=quests.Cleared;
        if(LocalOperationHope.StoryEntrance(character))flags=flags.Add(LocalOperationHope.Quest,1);
        if(character.Level>=100)
        {
            // 仅在 N21 出现 12312 后撤销虚拟完成已太晚：同次登录中已下发的 1 会让
            // 客户端不再发 C31。自 12301 的前置满足起就按真实主线投影，选角与准入不变。
            bool storyWindow=forQuestBook&&(flags.GetValueOrDefault((ushort)12167)!=0
                ||quests.Active.ContainsKey(12301)||flags.GetValueOrDefault((ushort)12301)!=0
                ||flags.GetValueOrDefault((ushort)12311)!=0||flags.GetValueOrDefault((ushort)12323)!=0);
            if(!storyWindow&&!quests.Active.ContainsKey(12312)&&!flags.ContainsKey(12312))flags=flags.Add(12312,1);
            // 客户端按 12422 的完成标志隐藏夏特利等地的剧情 NPC（100000601 等），
            // 流放者山脉至奥兹玛主线进行中不能投影虚拟完成，否则任务无法交付。
            bool exileStory=forQuestBook&&(quests.Active.Keys.Any(IsExileStory)||quests.Cleared.Keys.Any(IsExileStory));
            if(!exileStory&&!quests.Active.ContainsKey(OzmaFinalQuest)&&!flags.ContainsKey(OzmaFinalQuest))flags=flags.Add(OzmaFinalQuest,1);
        }
        return flags;
    }
    // 12350～12428 的主线及分支；12403～12408 是无主线前置的独立剧情，12422 为终点。
    private static bool IsExileStory(ushort id)=>id is >=12350 and <=12401 or >=12411 and <=12421 or >=12423 and <=12428;
    public static bool IsClassicGate(int gate)=>gate is LocalClassicRaidRun.FiendGate or LocalClassicRaidRun.PreyGate;
    public static bool IsGate(int gate)=>IsClassicGate(gate)||gate is LocalSirocoRun.Gate or LocalOzmaGuide.Gate;
    public static string ClearKey(LocalDungeonState run)=>IsClassicGate(run.Gate)?LocalClassicRewards.Key(run.RunId):run.Gate==LocalSirocoRun.Gate
        ?LocalSirocoRun.Key(run.RunId):LocalOzmaRun.Key(run.RunId);
    private static bool ClassicChannel(LocalChannelKind kind)=>kind is LocalChannelKind.Fiendwar or LocalChannelKind.Prey;
    public static bool IsLobby(LocalChannelKind kind)=>ClassicChannel(kind)||kind is LocalChannelKind.Siroco or LocalChannelKind.Ozma;
    public static bool Eligible(LocalChannelKind kind,LocalCharacter character)
    {
        if(character.Id is 0 or ushort.MaxValue||LocalTutorialRules.Pending(character))return false;
        // 8672、8935 的任务说明明确要求完成后从团队频道进入，不能用满级投影代替。
        if(ClassicChannel(kind))
        {
            ushort quest=kind==LocalChannelKind.Fiendwar?(ushort)8672:(ushort)8935;
            var quests=character.Gameplay.Quests;
            return character.Level>=95&&!quests.Active.ContainsKey(quest)&&quests.Cleared.GetValueOrDefault(quest)!=0;
        }
        return kind is (LocalChannelKind.Siroco or LocalChannelKind.Ozma)&&character.Level>=100;
    }
    public static LocalTownPoint Spawn(LocalChannelKind kind)=>ClassicChannel(kind)?new(Town(kind),0,474,234,0):new(Town(kind),0,439,262,0);
    public static ushort Town(LocalChannelKind kind)=>kind switch
    {
        LocalChannelKind.Fiendwar=>57,LocalChannelKind.Prey=>59,
        LocalChannelKind.Siroco=>83,LocalChannelKind.Ozma=>98,_=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
    private static bool Supported(byte channel,LocalRaidOptions options)=>options is
        {Filter:>=1 and <=7,Title.Length:>0 and <=255}&&(options.Option0==0||options.Filter==7)&&!string.IsNullOrWhiteSpace(options.Title)
        &&!options.Title.Any(char.IsControl)&&(channel,options.Raid,options.Option0,options.Option1,options.Option2) is
            (45,2,0 or 1,0,0) or (50,3,0 or 1,0,0) or (67,6,0 or 1,0,0) or (67,6,0,1,0) or (68,6,1,0,0) or (76,7,0,0,0) or (78,7,1,0,0);

    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalRaidCommand command,
        CommandContext context,CancellationToken token,LocalOzmaGuide? guide=null)
    {
        static CommandEffect Result(LocalRaidOutcome result)=>new("LocalRaid",result);
        var rejected=Result(new("Rejected"));
        static CommandEffect Refused(string? reason,string status="Rejected")=>Result(new LocalRaidOutcome(status){Refusal=reason});
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} character}
            ||!LocalEntryRules.Owns(account,context.SessionId)
            ||channel is not {Ready:true,Position:{} position}||!Eligible(channel.Kind,character)
            ||position.Town!=Town(channel.Kind)||!ClassicChannel(channel.Kind)&&position.Area>2
            ||(channel.Kind,command.Channel) is not ((LocalChannelKind.Fiendwar,45) or (LocalChannelKind.Prey,50)
                or (LocalChannelKind.Siroco,67 or 68) or (LocalChannelKind.Ozma,76 or 78))
            ||command.Action is not (LocalRaidAction.Pulse or LocalRaidAction.Sanity)&&context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return rejected;
        var raid=context.Snapshot.Get<LocalRaidState>()??LocalRaidState.Empty;
        if(command.OperatorTarget is {} target&&(command.Channel!=78||!target.Matches(context.SessionId,context.Snapshot)
            ||command.Action is not (LocalRaidAction.Create or LocalRaidAction.Start)
            ||command.Action==LocalRaidAction.Start&&(command.Argument==0||command.Argument!=raid.Key)))return rejected;
        bool classic=guide?.ClassicReady(account,channel,raid)==true;
        bool normal=guide?.NormalReady(account,channel,raid)==true;
        bool siroco=guide?.SirocoReady(account,channel,raid)==true;
        bool single=guide?.SingleReady(account,channel,raid)==true;
        if(command.Action==LocalRaidAction.Sanity)
        {
            if(!single&&!normal||command.Channel!=raid.Channel||raid.Timer is not {Running:true} timer
                ||context.Snapshot.Get<LocalDungeonState>() is not {Gate:LocalOzmaGuide.Gate,Phase:LocalDungeonPhase.Ready,
                    Death:null,DungeonCleared:false,Room:{} room,Definition:{} map} battle
                ||!battle.Current(account)||!battle.InitializedRooms.Contains((room.X,room.Y))
                ||!raid.Guide.Open(map.Id,timer.Elapsed(guide!.Time))||command.Argument>=raid.Sanity
                    &&!(normal&&raid.Sanity==0&&command.Argument==50&&battle.OzmaEgoOrigin!=null))return rejected;
            return Result(new("Sanity",character,raid.Key,raid with {Sanity=command.Argument},channel));
        }
        bool free=siroco&&guide!.FreeSiroco(account,raid)||single&&guide!.Ready(account,channel,raid)
            ||(normal||siroco||single||classic)&&LocalPlayPolicy.Current.FreeMaterials;
        bool ready=normal||siroco||single||classic;
        if(command.Action==LocalRaidAction.Pulse)
        {
            CommandEffect Expired()=>Result(new("Expired",character,raid.Key,LocalRaidState.Empty,
                channel with {Position=Spawn(channel.Kind),LastTransition=null}));
            // Only advance the timer belonging to this selection and the current raid.
            if(!ready||command.Argument!=raid.Key||raid.Finished&&context.Snapshot.Get<LocalDungeonState>() is not {DungeonCleared:true}||raid.Timer is not {} clock||
                clock.Advance(guide!.Time,raid.Preparation) is not {} update)return rejected;
            var field=raid.Classic?.Advance(update.Reported);
            if(!raid.Finished&&(update.Reported>=raid.Limit||field?.LostAt>0||field is {Prey:true} flight&&flight.Health(update.Reported)==0))
            {
                if(context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
                    return Result(new("ReturnExpired",character,raid.Key,raid,channel));
                bool refund=classic&&raid.PaidGuideTicket!=null&&raid.PaidClassicWeek==WeeklyReceiptPeriod(guide.Time.GetUtcNow());
                if(single||refund)
                {
                    var failed=raid with {Timer=update};
                    if(raid.PaidGuideTicket is not {} pass)return Result(new("GuideFailed",character,raid.Key,failed,channel));
                    var inventory=(ILocalAssetsStore)store;
                    var bag=await inventory.ReadAssetsAsync(account,token);
                    var mailbox=LocalMailboxRules.ReturnGuideTicket(character,raid.Instance,pass,guide.Time.GetUtcNow(),raid.Classic);
                    var recipient=character with {Revision=checked(character.Revision+1),
                        Gameplay=character.Gameplay with {Mailbox=mailbox}};
                    var planned=LocalAssetMutations.PlanChange(account,bag,[],[],new());
                    var write=await inventory.PrepareGameplayChangeAsync(account,bag,recipient,planned,token);
                    try
                    {
                        LocalCommerceExecutor.ValidatePrepared(account,bag,recipient,
                            LocalBattlePassGameplayProgress.Normalize(write,account,bag,recipient,planned),write.ProposedAccount,write.ProposedAssets);
                        return refund
                            ?new("LocalRaid",Prepared:new PreparedRaidWrite(write,LocalRaidState.Empty,
                                channel with {Position=Spawn(channel.Kind),LastTransition=null},"Expired",raid.Key))
                            :new("LocalRaid",Prepared:new PreparedRaidWrite(write,failed,channel,"GuideFailed"));
                    }
                    catch{write.Dispose();throw;}
                }
                return Expired();
            }
            var next=raid with {Timer=update,Classic=field};
            if(raid.Siroco is {} doorsRun&&context.Snapshot.Get<LocalDungeonState>() is
                {Gate:LocalSirocoRun.Gate,Phase:LocalDungeonPhase.Ready,DungeonCleared:false,Definition:{} gateMap} visit
                &&doorsRun.SoloGate(gateMap.Id)&&visit.Current(account)&&LocalSirocoRun.GateExpired(visit,guide.Time))
                return Result(new("ReturnExpired",character,raid.Key,next,channel));
            // SANITY HEAL BUFF ALWAYS GUIDE: every five seconds in camp. In battle
            // the same clock advances without restoring the player's gauge.
            if(single&&clock.Running&&raid.Sanity<raid.SanityLimit&&context.Snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle})
                next=next with {Sanity=Math.Min(raid.SanityLimit,raid.Sanity+10u*(uint)((update.Reported-clock.Reported)/5))};
            if(!clock.Running&&(single||normal)&&character.Gameplay.OzmaPatterns is {SanityBonus:>0} patterns)
                next=next with {SanityBonus=patterns.SanityBonus,Sanity=100+patterns.SanityBonus};
            // CH78 成品服 1.20 在倒计时结束时才扣引导票。扣票与 Opened 共用一次提交。
            if(!clock.Running&&single&&!free)
            {
                var inventory=(ILocalAssetsStore)store;
                var bag=await inventory.ReadAssetsAsync(account,token);
                var ticket=Tickets(raid,bag,guide!.Time.GetUtcNow()).FirstOrDefault();
                if(ticket is null)return Expired();
                return await Pay(inventory,bag,ticket,next with {PaidGuideTicket=PaidTicket(ticket)});
            }
            return Result(new(clock.Running?"Pulse":"Opened",character,raid.Key,next,channel));
        }
        var current=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        token.ThrowIfCancellationRequested();
        if(current.Phase!=account.Phase||current.Selected?.Id!=character.Id||current.Selected.Revision!=character.Revision)
            throw new LocalEntryLeaseException();
        bool active=raid.Key!=0;
        if(active&&(raid.Classic==null&&position.Area!=2||raid.Channel!=command.Channel||(byte)(raid.Key>>24)!=command.Group))return rejected;
        // 0330：切换频道后 C658 是恢复战况，不是再次支付或重新计时。
        if(command.Action==LocalRaidAction.Start&&command.OperatorTarget is null&&single
            &&raid is {ResumedGuide:true,Finished:false,Timer:{Running:true} resumed}&&resumed.Elapsed(guide!.Time)<raid.Limit)
            return Result(new("Resumed",character,raid.Key,raid,channel));
        LocalAssetsSnapshot? assets=null;
        LocalItemAsset[] tickets=[];
        if(ready&&command.Action is LocalRaidAction.Query or LocalRaidAction.Start)
        {
            if(store is not ILocalAssetsStore inventory)return rejected;
            assets=await inventory.ReadAssetsAsync(account,token);
            var now=guide!.Time.GetUtcNow();
            if(!free)tickets=Tickets(raid,assets,now);
            ready=free?CanClear(raid,assets,now):tickets.Length>0;
        }
        switch(command.Action)
        {
            case LocalRaidAction.Create when command.Options is {} options&&Supported(command.Channel,options):
                if(active)return raid.Timer is null&&raid.Options==options&&(command.OperatorTarget is null||ready)?Result(new("Replayed",character,raid.Key,Channel:channel))
                    :Refused("你已经在攻坚队中，请先退出再创建。");
                if(command.AllocateNumber?.Invoke() is not ushort number||number is 0 or ushort.MaxValue)return rejected;
                uint key=number|((uint)command.Channel<<16)|((uint)command.Group<<24);
                var waiting=Waiting(channel.Kind,options.Raid==2&&options.Option0==1);
                var team=new LocalRaidState(key,options){Instance=Guid.NewGuid(),
                    Guide=new(){Normal=command.Channel==76,Alternate=command.Channel==78&&guide?.HasAlternateEntrance==true},
                    Classic=options.Raid is 2 or 3?new(options.Raid==3,options.Option0==1):null,
                    Siroco=options.Raid==6?new(options.Option0==1,options.Option1==1):null};
                if(team.Classic is {} mode)team=team with {Classic=mode.Allocate(team.Instance)};
                var lobby=channel with {Position=waiting,LastTransition=null};
                bool gmOzma=guide?.Ready(account,lobby,team)==true;
                if(command.OperatorTarget is not null&&!gmOzma)return rejected;
                if(team.Classic!=null&&guide?.ClassicReady(account,lobby,team)!=true)
                    return Refused("攻坚地图或奖励资源未就绪。");
                if(guide is not null&&(team.ValidClassic||guide.SingleReady(account,lobby,team)||guide.NormalReady(account,lobby,team)||guide.SirocoReady(account,lobby,team)))
                {
                    if(store is not ILocalAssetsStore inventory)return rejected;
                    var bag=await inventory.ReadAssetsAsync(account,token);
                    var now=guide.Time.GetUtcNow();
                    // CH78 allows assembling before the materials are ready. C658 checks eligibility.
                    if(team.Classic is {Single:true} initial&&bag.Receipts.ContainsKey(LocalClassicRewards.Weekly(initial,now,1)))
                        team=team with {Classic=initial with {Branch=1}};
                    if(command.Channel==78||LocalPlayPolicy.Current.FreeMaterials||guide.FreeSiroco(account,team)?!CanClear(team,bag,now):Tickets(team,bag,now).Length==0)
                        return Refused(AdmissionRefusal(team,bag,now,command.Channel!=78&&!LocalPlayPolicy.Current.FreeMaterials&&!guide.FreeSiroco(account,team)));
                }
                return Result(new("Created",character,key,team,lobby));
            case LocalRaidAction.Create:return Refused("暂不支持这种攻坚模式或招募设置。");
            case LocalRaidAction.Inspect when active&&command.Argument==raid.Key:
                return Result(new("Inspected",character,raid.Key));
            case LocalRaidAction.Search:
                bool running=single&&raid.Timer is {Running:true}&&!raid.GuideFailed&&!raid.Finished;
                return Result(new LocalRaidOutcome("Searched",character,raid.Key)
                    {Listing=active&&(raid.Timer is null||running)?raid.Options:null,ListingStarted=running});
            case LocalRaidAction.Query when command.Argument<=1:
                return Result(new LocalRaidOutcome("Queried",active?character:null,raid.Key){GuideReady=ready,
                    TicketCount=free?(ready?1u:0u):(uint)Math.Min(32767L,tickets.Sum(t=>(long)t.Count))});
            case LocalRaidAction.Leave when active&&command.Argument==character.Id:
                return Result(new("Left",character,raid.Key,LocalRaidState.Empty,channel with {Position=Spawn(channel.Kind),LastTransition=null}));
            case LocalRaidAction.Start when active:
                if(!ready||raid.Timer!=null)return Refused(raid.Timer is null&&assets is not null
                    ?AdmissionRefusal(raid,assets,guide!.Time.GetUtcNow(),!free):null,"AdmissionUnavailable");
                var starting=raid with {Timer=LocalRaidTimer.Begin(guide!.Time)};
                // 多人开战走 LocalRaidPark，只有一人普通希洛克使用任选门顺位。
                if(raid.Siroco is {Single:false} doors)
                    starting=starting with {Siroco=doors with {SoloGateRanks=[1,2,3,4]}};
                if(single||free)return Result(new("Starting",character,raid.Key,starting,channel));
                if(raid.Classic is {Prey:true,Single:false} prey)
                    starting=starting with {Classic=prey with {Towers=new(character.Id)}};
                // Multi-member admission uses the separate shared transaction. Only a solo paid ticket can be returned here.
                if(classic)starting=starting with {PaidGuideTicket=PaidTicket(tickets[0]),
                    PaidClassicWeek=WeeklyReceiptPeriod(guide!.Time.GetUtcNow())};
                return await Pay((ILocalAssetsStore)store,assets!,tickets[0],starting);
            default:return rejected;
        }

        async ValueTask<CommandEffect> Pay(ILocalAssetsStore inventory,LocalAssetsSnapshot bag,LocalItemAsset ticket,LocalRaidState team)
        {
            var paid=LocalAssetsRules.Consume(account,bag,[new(ticket.InstanceId,1,ticket)]);
            var write=await inventory.PrepareGameplayChangeAsync(account,bag,character,paid,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,bag,character,paid);
                return new("LocalRaid",Prepared:new PreparedRaidWrite(write,team with {PaidEntry=ticket.Template.TemplateId},
                    channel,team.Timer!.Running?"Opened":"Starting"));
            }
            catch{write.Dispose();throw;}
        }
    }

    // chn_raidresetday.etc 的 siroco、ozma 均为 6（周六北京时间 06:00）。
    // 保留已有凭证的周四日期标签，仅将换周边界后移两天，不改变半团本周期。
    internal static long WeeklyReceiptPeriod(DateTimeOffset now)=>LocalOculusEntryRules.Periods(now.AddDays(-2)).Week;

    // 普通与引导共享角色通关次数。首阶段邮件单独去重，不占最终通关名额。
    public static bool CanClear(LocalRaidState raid,LocalAssetsSnapshot assets,DateTimeOffset now)
        =>raid.Classic is {} classic
            ?!assets.Receipts.ContainsKey(LocalClassicRewards.Daily(classic,now))&&!assets.Receipts.ContainsKey(LocalClassicRewards.Weekly(classic,now,2))
            :raid.ValidSiroco
            ?raid.Siroco!.CanClear(assets,now)
            :!assets.Receipts.ContainsKey(LocalOzmaRun.DailyKey(now))&&!assets.Receipts.ContainsKey(LocalOzmaRun.WeeklyKey(now,2));

    // 归队进度序列化和失败退票都要保留原票的完整数据，空详情也是已初始化的数组。
    private static LocalAssetGrant PaidTicket(LocalItemAsset ticket)
        =>new(ticket.Template,1,ticket.Attributes,ticket.Raw119,ticket.Detail);

    public static uint Ticket(LocalRaidState raid)
        =>raid.Classic?.Ticket??raid.Siroco?.Ticket??(raid.Guide.Normal?LocalOzmaGuide.Ticket:LocalOzmaGuide.GuideTicket);
    private static string TicketName(uint ticket)=>ticket switch
    {
        10306760=>"超时空漩涡普通票",10309054=>"超时空漩涡引导票",10308560=>"普雷普通票",10309342=>"普雷引导票",
        LocalSirocoRun.NormalTicket=>"净化之圣物",LocalSirocoRun.HardTicket=>"纯洁之圣物",LocalSirocoRun.GuideTicket=>"小型净化之圣物",
        LocalOzmaGuide.Ticket=>"黑色大地指向仪",_=>"破碎的黑色大地指向仪"
    };
    /// <summary>次数和门票哪一项不满足，就说哪一项。都满足时返回 null。</summary>
    public static string? AdmissionRefusal(LocalRaidState raid,LocalAssetsSnapshot assets,DateTimeOffset now,bool needsTicket)
    {
        string name=raid.Classic is {} mode?LocalClassicRewards.Name(mode):raid.ValidSiroco?"希洛克攻坚战":"奥兹玛攻坚战";
        if(assets.Receipts.ContainsKey(raid.Classic is {} weekly?LocalClassicRewards.Weekly(weekly,now,2):raid.ValidSiroco?LocalSirocoRun.WeeklyKey(now,2):LocalOzmaRun.WeeklyKey(now,2)))
            return $"本周的{name}通关次数已用完。";
        if(raid is {ValidSiroco:true,Siroco.Hard:true}&&assets.Receipts.ContainsKey(LocalSirocoRun.HardWeeklyKey(now)))
            return "本周的希洛克攻坚战困难模式已经通关过，请下周再来。";
        if(!CanClear(raid,assets,now))return $"今天的{name}通关次数已用完，请明天再来。";
        if(!needsTicket||Tickets(raid,assets,now).Length>0)return null;
        uint ticket=Ticket(raid);
        return LocalItemRules.All(assets).Any(row=>row is {Location:0,Count:>0}&&row.Template.TemplateId==ticket)
            ?$"背包里的门票「{TicketName(ticket)}」已锁定或已过期，无法使用。"
            :$"没有门票，需要「{TicketName(ticket)}」1个，请放在背包里再试。";
    }

    public static LocalItemAsset[] Tickets(LocalRaidState raid,LocalAssetsSnapshot assets,DateTimeOffset now)
        =>!CanClear(raid,assets,now)?[]:LocalItemRules.All(assets)
            .Where(row=>row is {Location:0,Count:>0,Attributes.Locked:false}
                &&row.Template.TemplateId==Ticket(raid)
                &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now.ToUnixTimeSeconds()))
            .OrderBy(row=>row.Slot).ToArray();

    private sealed class PreparedRaidWrite(IPreparedLocalAssetsWrite write,LocalRaidState team,LocalChannelState channel,string status,uint? priorKey=null):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalRaid",new LocalRaidOutcome(status,write.ProposedAccount.Selected,priorKey??team.Key,team,channel)
            {Account=write.ProposedAccount,Assets=write.ProposedAssets});
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return new("LocalRaid",new LocalRaidOutcome("AdmissionUnavailable"));}
        }
        public void Dispose()=>write.Dispose();
    }

    internal static LocalTownPoint Waiting(LocalChannelKind kind,bool fiendGuide=false)=>new(Town(kind),fiendGuide?(ushort)33:(ushort)2,560,kind switch
    {
        LocalChannelKind.Siroco=>243,LocalChannelKind.Ozma=>376,_=>(ushort)234
    },0);

    public static CommandEffect Move(LocalAccountSnapshot account,LocalChannelState channel,ushort x,ushort y)
    {
        if(!channel.Ready||account.Phase!=LocalEntryPhase.TownReady||channel.Position is not {} origin
            ||origin.Town!=Town(channel.Kind)||!ClassicChannel(channel.Kind)&&origin.Area>2||x>short.MaxValue||y>short.MaxValue)
            return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.InvalidPhase,account));
        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidMovementObserved,account)
            {Channel=channel with {Position=origin with {X=x,Y=y}}});
    }

    public static CommandEffect ChangeArea(LocalAccountSnapshot account,LocalChannelState channel,LocalTownChangeCommand change,LocalRaidState? raid)
    {
        bool boarding=raid is {ValidClassic:true,Classic.Prey:true,Timer.Running:false}&&change is {PreviousArea:2,Area:3};
        var battle=boarding||raid is {ValidClassic:true,Timer.Running:true,Finished:false}?raid!.Classic:null;
        // 漩涡结算回到基地后，走左门回最后防线，同时退出本人所在的攻坚队。
        bool leaving=channel.Kind==LocalChannelKind.Fiendwar
            &&raid is {Key:>0,ValidClassic:true,Classic:{Prey:false} field,Timer.Running:true,Finished:true}
            &&change is {Area:1,NativeNpc:false}&&change.PreviousArea==(field.Single?33:2);
        // 45/50 的等待区由建团或加入攻坚队进入，不能从营地直接步行进入。
        int lastArea=ClassicChannel(channel.Kind)?1:2;
        if(!channel.Ready||account.Phase!=LocalEntryPhase.TownReady||channel.Position is not {} origin
            ||change.Town!=Town(channel.Kind)||origin.Town!=change.Town||change.PreviousTown!=origin.Town
            ||change.PreviousArea!=origin.Area
            ||!leaving&&(battle!=null?!battle.CanMove(origin.Area,change.Area)
                :raid is {Key:>0}||origin.Area>lastArea||change.Area>lastArea||Math.Abs(origin.Area-change.Area)!=1)
            ||change.TransitionKind!=0||change.TargetNpcId!=0)
            return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.InvalidPhase,account));
        var target=new LocalTownPoint(origin.Town,change.Area,change.X,change.Y,change.Direction);
        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidAreaChanged,account)
            {Channel=channel with {Position=target,LastTransition=null},LeftFiendRaid=leaving?raid:null});
    }
}
