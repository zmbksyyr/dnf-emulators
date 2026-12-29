#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] Explicit opt-in to a solo guide. A terminal board, not a command or
// a dungeon number, earns the settlement. Only C1817 has a verified native request.
public sealed class Cn115ExileGuide
{
    private readonly PvfSemiraidCatalog rules;
    private readonly PvfSemiraidCatalog.Mode mode;
    private readonly PvfLegacyRaidAdventure scenes;
    private readonly SqliteSpecialDungeonStore ledger;
    private readonly SemiraidRunStore runs;
    private readonly Cn115SingleDungeonBindings bindings;
    private readonly Cn115Fatigue fatigue;
    private readonly SqliteCharacterStore characters;
    private readonly SqliteInventoryStore inventory;
    private readonly Func<uint,uint,IReadOnlyList<MailAttachment>?> planner;
    private readonly Func<DateTimeOffset,MainMissionPeriod> period;
    private readonly Func<GameConnectionState,bool> solo;
    private readonly TimeProvider clock;
    // Only accounting periods use the account/character-scoped QA lease.
    // Semiraid run timestamps, timeout and replay time remain on the real provider.
    public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
    private DateTimeOffset CalendarAt(SpecialDungeonOwner owner,DateTimeOffset fallback)
        => IsolatedFixtureUtc?.Invoke(owner.Account,owner.Character) ?? fallback;
    private readonly object gate=new();
    private readonly Dictionary<long,Lease> leases=new();
    private sealed record Lease(long Connection,long Revision,WeakReference<GameConnectionState> Owner);
    private sealed record Draw(string Run,SpecialDungeonOwner Owner,string Day,string Week,int Base,int Bonus);
    internal sealed record Reply(string Text,byte[] Counts,byte[]? Board,bool Accepted);
    private readonly bool evildom;
    private string Content=>runs.Content;
    private string Prefix=>evildom?"!evildom":"!exile";
    public static bool EvildomReserved(string text)=>text=="!evildom" || text.StartsWith("!evildom ",StringComparison.Ordinal);
    private string Header=>evildom?"[魔界大战][SERVER_POLICY] ":"[流放山脉][SERVER_POLICY] ";
    private sealed class Refused(string reason):Exception(reason) { }
    private static void Need(bool ok,string reason){if(!ok)throw new Refused(reason);}
    public static bool Reserved(string text)=>text=="!exile" || text.StartsWith("!exile ",StringComparison.Ordinal);
    public Cn115ExileGuide(PvfGameContent live,PvfLegacyRaidAdventure scenes,SqliteConnectionFactory database,
        SqliteCharacterStore characters,Cn115Fatigue fatigue,Cn115SingleDungeonBindings bindings,
        Func<uint,uint,IReadOnlyList<MailAttachment>?> planner,Func<DateTimeOffset,MainMissionPeriod> period,
        Func<GameConnectionState,bool> solo,TimeProvider? clock=null)
        :this(live,scenes,database,characters,fatigue,bindings,planner,period,solo,false,clock) { }
    public Cn115ExileGuide(PvfGameContent live,PvfLegacyRaidAdventure scenes,SqliteConnectionFactory database,
        SqliteCharacterStore characters,Cn115Fatigue fatigue,Cn115SingleDungeonBindings bindings,
        Func<uint,uint,IReadOnlyList<MailAttachment>?> planner,Func<DateTimeOffset,MainMissionPeriod> period,
        Func<GameConnectionState,bool> solo,bool evildom,TimeProvider? clock=null)
    {
        this.evildom=evildom;
        if(live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline)throw new InvalidDataException("Exile baseline");
        rules=evildom?live.GetEvildomWar():live.GetExile();mode=rules.Modes[2];this.scenes=scenes;this.fatigue=fatigue;this.bindings=bindings;
        this.characters=characters;this.planner=planner;this.period=period;this.solo=solo;this.clock=clock??TimeProvider.System;
        ledger=new(database);inventory=new(database);runs=new(ledger,inventory,rules){Bindings=bindings, IsolatedFixtureUtc=(a,c)=>IsolatedFixtureUtc?.Invoke(a,c)};
        if(evildom){ CheckEvildom(); return; }
        if(rules.Kind!=PvfSemiraidCatalog.Family.Exile || rules.LastBoss!=109010897 || mode.PartyMemberCount!=1 ||
            mode.Level!=100 || mode.Fatigue!=8 || mode.DailyLimit!=1 || mode.WeeklyLimit!=2 || mode.BossRewardLimit!=1 ||
            mode.CounterDungeon!=100000386 || mode.Seconds!=3600 || !mode.Dungeons.Select(d=>d.Id).SequenceEqual(new[]{100000382,100000383,100000384,100000385,100000386}) ||
            !mode.Dungeons.Select(d=>d.Type).SequenceEqual(new[]{0,0,0,1,2}) || mode.RewardGroups.Length!=0)
            throw new InvalidDataException("Exile guide definition");
    }
    private SemiraidRunStore.Period Period(DateTimeOffset instant)
    {
        var value=period(instant);string day=fatigue.Day(instant);
        static string Date(int num)=>DateOnly.ParseExact(num.ToString(CultureInfo.InvariantCulture),"yyyyMMdd",CultureInfo.InvariantCulture).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        if(Date(value.Day)!=day)throw new InvalidDataException("Exile period disagreement");
        return new(day,Date(value.Week));
    }
    private byte[] Counts(SpecialDungeonOwner o,SemiraidRunStore.Period p)
    {
        byte Used(string k,string t)=>checked((byte)ledger.Usage(o.Account,o.Character,Content,t,k,-1));
        return SemiraidCn115.Counts(Used("daily",p.Day),Used("weekly",p.Week),Used("boss",p.Week));
    }
    private static int[] Route(SemiraidRun r)=>r.Family==PvfSemiraidCatalog.Family.EvildomWar
        ? [r.Board.Symbols.Single(x=>x.Value==2).Key,r.Board.Symbols.Single(x=>x.Value==3).Key,5436]
        : [r.Board.Symbols.Single(x=>x.Value==0).Key,100000385,100000386];
    private static int Next(SemiraidRun r)=>Route(r).FirstOrDefault(d=>!r.Board.Cleared.Contains(d));
    private static int Seconds(DateTimeOffset? until,DateTimeOffset now)=>until is {} u?checked((int)Math.Max(0,Math.Ceiling((u-now).TotalSeconds))):0;
    private static int Number(string x)=>int.TryParse(x,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int n)?n:throw new Refused("argument");
    private static uint Code(string x)=>uint.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)?n:throw new Refused("argument");
    private static string Id(SemiraidRun r)=>r.Id.ToString("N");
    private void Own(SemiraidRun r,SpecialDungeonOwner o)
    {
        Need(r.Family==rules.Kind && r.Mode.Id==2 && r.Leader==o.Character && r.Members.Count()==1 &&
            r.Members.Single().Account==o.Account && r.Members.Single().Character==o.Character,"owner");
    }
    private static object? Room(SemiraidRun r)
    {
        if(r.Board.ActiveDungeon==null || r.Encounter is not {} e)return null;
        var cr=e.Current;var a=cr.Map.Records;var rooms=e.Scene.Profile.Rooms;
        var actors=Enumerable.Range(0,a.Length).Where(i=>e.ActorAlive(e.Room,e.Layer,i)).Select(i=>new{
            i,kind=BinaryPrimitives.ReadUInt16LittleEndian(a[i].AsSpan(6)),code=BinaryPrimitives.ReadUInt32LittleEndian(a[i].AsSpan(8))})
            .Where(t=>!cr.NonBlockingEntities.Contains(t.kind)||cr.ClearSignalEntities.Contains(t.kind)).Select(t=>new uint[]{(uint)t.i,t.code}).ToArray();
        var allowed=new List<int[]>();
        if(e.Cleared && actors.Length==0)
        {
            for(int i=0;i<rooms.Length;i++)
            {
                var p=rooms[i].Map.Prefix;bool layer=i==e.Room;
                if(e.CanMove(p[0],p[1],layer))allowed.Add([i,p[0],p[1],layer?1:0]);
            }
        }
        return new{room=e.Room,layer=e.Layer,map=cr.Map.MapId,actors,allowed,cleared=e.Cleared};
    }
    private Reply View(SpecialDungeonOwner o,DateTimeOffset now,string code,bool ok,SemiraidRun? r=null)
    {
        var counts=Counts(o,Period(CalendarAt(o,now)));object? detail=null;byte[]? board=null;
        if(r!=null)
        {
            Own(r,o);string id=Id(r);var saved=ledger.Find(o.Account,o.Character,id)??throw new InvalidDataException("Exile readback");
            int left=Seconds(r.Deadline,now);var nodes=r.Board.Nodes().Select(x=>new SemiraidCn115.Node(x.Dungeon,x.Type,x.Symbol,x.State)).ToArray();
            if(!evildom || (ok && code=="started"))
                board=SemiraidCn115.State(!evildom,(byte)r.State,2,left,nodes);
            detail=new{id,rev=saved.Revision,state=r.State.ToString(),attempt=r.Board.Attempt,left,wait=Seconds(r.ReturnAt,now),
                route=Route(r),next=Next(r),active=r.Board.ActiveDungeon,cleared=r.Board.Cleared.Order().ToArray(),room=Room(r),
                frozen=r.RewardDraw.Length!=0,paid=r.RewardPlan.Length!=0,closed=r.Closed};
        }
        var cycle=Period(CalendarAt(o,now));
        string answer=evildom ? JsonSerializer.Serialize(new{ok,code,mode=2,cost=mode.Fatigue,counts=counts.Select(v=>(int)v).ToArray(),
            dailyExtra=ledger.Usage(o.Account,o.Character,Content,cycle.Day,"daily-ticket",-1),weeklyExtra=ledger.Usage(o.Account,o.Character,Content,cycle.Week,"weekly-ticket",-1),detail})
            : JsonSerializer.Serialize(new{ok,code,mode=2,cost=mode.Fatigue,counts=counts.Select(v=>(int)v).ToArray(),detail});
        return new(Header+answer,counts,board,ok);
    }
    private void Eligible(SpecialDungeonOwner o,GameConnectionState c)
    {
        Need(c.QuestTownId.HasValue && !c.QuestDungeonMenu && c.QuestAdventure==null && (!c.SceneEntrySent || c.TutorialReturnSent),"town");
        Need(solo(c),"solo");Need(characters.Find(o.Account,o.Character) is {} role && role.Level>=mode.Level,"level");
        uint quest=evildom?6352u:12361u;
        Need(characters.CompletedQuests(o.Account,o.Character).Contains(quest),evildom?"quest6352":"quest12361");
    }
    public const uint ExtraEntry=10310974;
    public static bool TicketMatches(PvfContentRecord? script)
    {
        if(script==null || script.Id!=ExtraEntry || script.Path.Replace('\\','/')!="stackable/10310001/10310974.stk")return false;
        bool Exact(string key,params object[] expected)
        {
            if(!script.Sections.TryGetProperty(key,out var rows)||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()!=1 || rows[0].ValueKind!=JsonValueKind.Array||rows[0].GetArrayLength()!=expected.Length)return false;
            for(int i=0;i<expected.Length;i++)
            {
                var value=rows[0][i];
                if(expected[i] is int n ? value.ValueKind!=JsonValueKind.Number || !value.TryGetInt32(out int v) || v!=n :
                   value.ValueKind!=JsonValueKind.String || value.GetString()!=(string)expected[i])return false;
            }
            return true;
        }
        return Exact("[stackable type]","[waste]",0) && Exact("[action type]","[add dungeon incount item limit count]",5428,0,0) &&
            Exact("[action usable place]","[seria room]","[village]") && Exact("[minimum level]",1) && Exact("[usable job]","[all]") &&
            Exact("[attach type]","[trade]") && Exact("[stack limit]",1) && !script.Sections.TryGetProperty("[use action packet]",out _);
    }
    internal InventoryUseResult UseTicket(GameConnectionState connection,CharacterRecord role,SqliteInventoryStore store,Cn115Inventory bags,
        PvfContentRecord script,InventoryItemRecord item,StackableUseCn115.Request request,string key,byte[] identity,Action beforeCommit)
    {
        lock(gate)
        {
            if(!evildom || !TicketMatches(script) || !role.TutorialCompleted || role.Level<mode.Level ||
                !characters.CompletedQuests(role.AccountId,role.Id).Contains(6352u) || request.Item!=ExtraEntry || item.Item!=ExtraEntry ||
                request.Instance!=item.Instance || request.Space!=0 || item.Address.Space!=0 || request.Slot!=item.Address.Slot || request.Slot<3 ||
                item.State.Length!=212 || item.Sockets.Length!=0 || item.Auxiliary.Length!=0 || item.Fusion is {Length:>0} ||
                BinaryPrimitives.ReadInt16LittleEndian(item.State)!=request.Slot || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2))!=ExtraEntry ||
                BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6))!=1)throw new InvalidDataException("Invalid Evildom ticket");
            var owner=new SpecialDungeonOwner(role.AccountId,role.Id);var charged=Period(CalendarAt(owner,clock.GetUtcNow()));
            void Current()
            {
                beforeCommit();var now=CalendarAt(owner,clock.GetUtcNow());
                if(!connection.QuestTownId.HasValue || connection.QuestAdventure!=null || connection.QuestDungeonMenu ||
                   (connection.SceneEntrySent && !connection.TutorialReturnSent) || connection.Session.AccountId!=role.AccountId ||
                   connection.Session.SelectedCharacterId!=role.Id || Period(now)!=charged ||
                   bags.LocalCalendar?.ReadItemDates(script).MayUse(now)!=true || Cn115ItemExpiration.IsExpired(item.State,null,now,false))
                    throw new InvalidDataException("Invalid Evildom place, period or expiry");
            }
            Current();
            return store.UseOnceValidated(Current,role.AccountId,role.Id,key,identity,item,null,Array.Empty<InventoryGrant>(),
                StackableUseCn115.BuildSuccess(request),nowSeconds:clock.GetUtcNow().ToUnixTimeSeconds(),ensureCurrentSelection:Current,
                commitDomain:(db,tx)=>SqliteInventoryStore.CreditEvildomTicket(db,tx,role.AccountId,role.Id,charged.Day,charged.Week))
                ??throw new InvalidDataException("Evildom top-up not available");
        }
    }
    private void Precheck(SpecialDungeonOwner o,SemiraidRun r,DateTimeOffset now)
    {
        var admittedAt=CalendarAt(o,now);var cycle=Period(admittedAt);var usage=Counts(o,cycle);
        Need(usage[0]<runs.Limit(r,o,"daily",cycle.Day),"daily");
        Need(usage[1]<runs.Limit(r,o,"weekly",cycle.Week),"weekly");
        var binding=runs.AdmissionBinding(r,admittedAt);Need(binding!=null,"binding");bindings.Check(o,binding);
        Need(fatigue.Quote(o.Account,o.Character,checked((ushort)mode.Fatigue),admittedAt)!=null,"fatigue");
    }
    private SemiraidRun Persist(SpecialDungeonOwner o,SemiraidRun current,long rev,string cmd,DateTimeOffset now,Action check,
        Func<SemiraidRun,IReadOnlyList<SpecialDungeonEconomy>> apply)
    {
        string id=Id(current);byte[] identity=Encoding.UTF8.GetBytes($"{id}:{rev}:{cmd}");
        string key=FormattableString.Invariant($"guide:{rev}:{cmd.Split(' ')[0]}");check();
        var stamp=ledger.Find(o.Account,o.Character,id);
        Need(stamp!=null && !stamp.Closed && stamp.Revision==rev && stamp.Content==Content,"revision");
        var result=runs.Execute(o,id,key,identity,now,next=>{
            Own(next,o);var plan=apply(next);check();
            var proof=JsonSerializer.SerializeToUtf8Bytes(new{id,rev=rev+1,op=cmd,step=next.State.ToString(),dungeon=next.Board.ActiveDungeon,room=next.Encounter?.Room,attempt=next.Board.Attempt,kills=next.Encounter?.Deaths.Count});
            return new(proof,plan);
        });
        Need(result is {Replayed:false} && result.Revision==rev+1,"revision");
        return runs.Find(o,id,now)??throw new InvalidDataException("Exile savepoint");
    }
    // [SERVER_POLICY] Local guide mode 2: one independent draw per authored slot.
    // Slot 3 has total 9922, not 10000. Negative item -1 is a deliberate empty result.
    private sealed record GuideRoll(int Slot,int Roll,int Total,int Kind,int Item,int Count);
    private sealed record GuideDraw(string Run,SpecialDungeonOwner Owner,string Day,string Week,GuideRoll[] Rolls);
    private void CheckEvildom()
    {
        if(rules.Kind!=PvfSemiraidCatalog.Family.EvildomWar || mode.Id!=2 || mode.Level!=95 ||
            mode.PartyMemberCount!=1 || mode.Seconds!=3000 || mode.Fatigue!=8 || mode.DailyLimit!=1 ||
            mode.WeeklyLimit!=1 || mode.BossRewardLimit!=0 || mode.CounterDungeon!=5428 ||
            mode.Dungeons.Select(d=>(d.Id,d.Type)).SequenceEqual(new[]{(5440,0),(5439,0),(5438,0),(5437,0),(5436,1)})==false ||
            mode.HiddenDungeon!=5441 || mode.HiddenChance!=1000 || mode.RewardGroups is not [2] ||
            !rules.RewardGroups[2].SequenceEqual(new PvfSemiraidCatalog.Reward[]{new(0,1,10310783,2,3000),new(0,1,10310783,3,7000),
                new(1,0,10310786,9,10000),new(2,1,10310786,1,10000),new(3,0,-1,0,9622),new(3,1,10310788,1,300)}))
            throw new InvalidDataException("Evildom guide rules changed");
    }
    private GuideRoll Choose(int slot,int? roll)
    {
        var entries=rules.RewardGroups[2].Where(x=>x.Slot==slot).ToArray();int total=entries.Sum(x=>x.Weight);
        int selected=roll??RandomNumberGenerator.GetInt32(total);
        if(selected<0||selected>=total)throw new InvalidDataException("Evildom roll outside slot");
        int ceiling=0;
        foreach(var item in entries)
        {
            ceiling=checked(ceiling+item.Weight);
            if(selected<ceiling)return new(slot,selected,total,item.Kind,item.Item,item.Count);
        }
        throw new InvalidDataException("Evildom unresolved roll");
    }
    private void Earned(SemiraidRun r,SpecialDungeonOwner o)
    {
        Need(evildom && r.State==SemiraidRun.RunState.Succeeded && r.SucceededAt.HasValue && r.Board.Complete &&
             r.Board.Cleared.SetEquals(Route(r)) && r.Encounter is {Dungeon:5436,Defeated:true} last &&
             last.Capture().Seat==new SemiraidEncounter.IndividualSeat(r.Id,o.Account,o.Character,2,5436) &&
             r.Participants.SetEquals(new[]{o.Character}),"incomplete");
    }
    private byte[] Freeze(SemiraidRun r,SpecialDungeonOwner o)
    {
        if(!evildom)return JsonSerializer.SerializeToUtf8Bytes(Reward(r,o));
        Earned(r,o);var p=Period(CalendarAt(o,r.SucceededAt!.Value));
        var usage=runs.Allowances(r,o,p,false);Need(usage.Length==2 && usage.All(u=>!u.CheckOnly && u.Amount==1),"quota");
        return JsonSerializer.SerializeToUtf8Bytes(new GuideDraw(Id(r),o,p.Day,p.Week,Enumerable.Range(0,4).Select(i=>Choose(i,null)).ToArray()));
    }
    private SpecialDungeonEconomy PayEvildom(SemiraidRun r,SpecialDungeonOwner o,DateTimeOffset now)
    {
        Earned(r,o);Need(r.RewardDraw.Length>0,"draw");
        var frozen=JsonSerializer.Deserialize<GuideDraw>(r.RewardDraw)??throw new InvalidDataException("Missing frozen guide draw");
        Need(frozen.Run==Id(r) && frozen.Owner==o && frozen.Rolls.Length==4 &&
            frozen.Rolls.Select((t,i)=>Choose(i,t.Roll)==t).All(v=>v) &&
            r.RewardDraw.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(frozen)),"draw");
        var charges=runs.Allowances(r,o,new(frozen.Day,frozen.Week),false);
        Need(charges.Length==2 && charges.All(u=>!u.CheckOnly && u.Amount==1),"quota");
        var attachments=new List<MailAttachment>();
        foreach(var group in frozen.Rolls.Where(t=>t.Item>0).GroupBy(t=>t.Item))
        {
            uint id=checked((uint)group.Key),qty=checked((uint)group.Sum(t=>t.Count));
            var parts=planner(id,qty)??throw new InvalidDataException("Evildom mail plan");
            if(!parts.Any()||parts.Any(a=>a.Item!=id||a.Quantity==0)||parts.Sum(a=>(long)a.Quantity)!=qty)
                throw new InvalidDataException("Evildom reward volume");
            attachments.AddRange(parts);
        }
        if(attachments.Count==0)throw new InvalidDataException("Evildom guaranteed rewards missing");
        var key=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"evildom-guide-mail:{frozen.Run}:{o.Character}")).AsSpan(0,16));
        var unix=now.ToUnixTimeSeconds();
        var economy=new SpecialDungeonEconomy(o,checked((uint)inventory.Gold(o.Account,o.Character)),0,0,[],[],[],[],charges)
            {Mail=new SpecialDungeonMail(key,"魔界大战引导奖励",unix,checked(unix+2592000),attachments)};
        r.CommitReward(JsonSerializer.SerializeToUtf8Bytes(new[]{economy}));return economy;
    }
    private Draw Reward(SemiraidRun r,SpecialDungeonOwner o)
    {
        Need(r.State==SemiraidRun.RunState.Succeeded && r.SucceededAt.HasValue && r.Board.Complete && r.Board.Cleared.SetEquals(Route(r))
            && r.Encounter is {Dungeon:100000386,Defeated:true} && r.Participants.SetEquals(new[]{o.Character}),"incomplete");
        var p=Period(CalendarAt(o,r.SucceededAt!.Value));var allowance=runs.Allowances(r,o,p,false);
        // [SERVER_POLICY] The guide gets the 10-unit material tier. Black Stigma is the weekly boss bonus.
        // Preview-only talisman/rune icons, Internet-cafe bonuses and the unrelated double list are not draws.
        return new(Id(r),o,p.Day,p.Week,10,allowance.Single(x=>x.Counter=="boss").Amount==1?10:0);
    }
    private SpecialDungeonEconomy Settle(SemiraidRun r,SpecialDungeonOwner o,DateTimeOffset now)
    {
        var draw=Reward(r,o);Need(r.RewardDraw.Length>0 && r.RewardDraw.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(draw)),"draw");
        var attachments=new List<MailAttachment>();
        void Add(uint id,int qty)
        {
            var z=planner(id,(uint)qty)??throw new InvalidDataException("Exile mail planning");
            if(!z.Any() || z.Any(x=>x.Item!=id || x.Quantity==0) || z.Sum(x=>(long)x.Quantity)!=qty)throw new InvalidDataException("Exile material tier");
            attachments.AddRange(z);
        }
        Add(10317419,draw.Base);if(draw.Bonus!=0)Add(490023251,draw.Bonus);
        var key=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"exile-mail:{draw.Run}:{o.Character}")).AsSpan(0,16));
        long unix=now.ToUnixTimeSeconds();var cost=runs.Allowances(r,o,new(draw.Day,draw.Week),false);
        var payment=new SpecialDungeonEconomy(o,checked((uint)inventory.Gold(o.Account,o.Character)),0,0,[],[],[],[],cost)
            {Mail=new SpecialDungeonMail(key,"流放山脉奖励",unix,checked(unix+2592000),attachments)};
        r.CommitReward(JsonSerializer.SerializeToUtf8Bytes(new[]{payment}));return payment;
    }
    private void Bind(SpecialDungeonOwner o,GameConnectionState c)
    {
        if(leases.Count>=256)
            foreach(var entry in leases.Where(p=>!p.Value.Owner.TryGetTarget(out var s) || s.Disconnected.IsCancellationRequested
                || s.Session.SelectionRevision!=p.Value.Revision).ToArray())leases.Remove(entry.Key);
        leases[o.Character]=new(c.ConnectionId,c.Session.SelectionRevision,new WeakReference<GameConnectionState>(c));
    }
    private bool ActiveLease(SpecialDungeonOwner o,GameConnectionState c)
    {
        if(!leases.TryGetValue(o.Character,out var old) || !old.Owner.TryGetTarget(out var previous))return false;
        bool live=!previous.Disconnected.IsCancellationRequested && previous.Session.SelectionRevision==old.Revision &&
            previous.Session.SelectedCharacterId==o.Character && previous.Session.AccountId==o.Account;
        if(!live){leases.Remove(o.Character);return false;}
        Need(ReferenceEquals(previous,c) && old.Connection==c.ConnectionId,"in-use");return true;
    }
    internal Reply Execute(GameConnectionState c,long account,long character,string text,Action check)
    {
        var o=new SpecialDungeonOwner(account,character);
        lock(gate)
        {
            var now=clock.GetUtcNow();var accounting=CalendarAt(o,now);long conn=c.ConnectionId;
            void Current()
            {
                check();c.Disconnected.ThrowIfCancellationRequested();
                if(c.Session.AccountId!=account || c.Session.SelectedCharacterId!=character || c.Session.State!=DNF115CN.Game.Sessions.SessionState.CharacterSelected)
                    throw new OperationCanceledException("Exile character changed");
                Need(period(CalendarAt(o,clock.GetUtcNow()))==period(accounting),"reset");
            }
            try
            {
                Current();Need(conn>0 && text.Length<=150 && (evildom?EvildomReserved(text):Reserved(text)),"argument");
                var args=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);string cmd=args.Length==1?"view":args[1];
                if(cmd=="help" && args.Length==2 && evildom)return new(Header+"!evildom prepare / start / view / resume；单人引导95级、完成6352，入场8疲劳，基础日1周1，通关后可用1张追加券。两处解锁后挑战终局；总限3000秒。",Counts(o,Period(accounting)),null,true);
                if(cmd=="help" && args.Length==2)return new(Header+"!exile prepare / start / view / resume；单人100级、完成12361，入场8疲劳。备战退选后下次访问释放，运行中离线仍计3600秒总限；结算可恢复。",Counts(o,Period(accounting)),null,true);
                var saved=ledger.Find(account,character);Need(saved==null || saved.Content==Content,"occupied");
                if(saved==null)
                {
                    leases.Remove(character);
                    if(cmd=="view" && args.Length<=2)return View(o,now,"idle",true);
                    Need(args.Length==2 && args[0]==Prefix && cmd=="prepare","no-ready");Eligible(o,c);
                    var ready=new SemiraidRun(rules,mode.Id,character,[new(account,character,conn,0)],Random.Shared);
                    Precheck(o,ready,now);Current();var route=Route(ready);
                    var result=runs.Create(o,ready,"guide:prepare",Encoding.UTF8.GetBytes(Id(ready)),JsonSerializer.SerializeToUtf8Bytes(new {mode=2,route}),now);
                    Need(result is {Revision:0,Replayed:false},"conflict");Bind(o,c);
                    return View(o,now,"ready",true,runs.Find(o,Id(ready),now)??throw new InvalidDataException("Guide preparation"));
                }
                var r=runs.Find(o,saved.RunId,now)??throw new InvalidDataException("Guide state");Own(r,o);
                long rev=saved.Revision;bool leased=ActiveLease(o,c);
                SemiraidRun Step(string operation,Func<SemiraidRun,IReadOnlyList<SpecialDungeonEconomy>> action)
                    =>Persist(o,r,rev,operation,now,Current,action);
                // [SERVER_POLICY] An unpaid solo preparation belongs to the selection that made it.
                // On the next access, release an orphan without charging or granting anything.
                if(!leased && r.State==SemiraidRun.RunState.Ready)
                {
                    r=Step("release-ready",x=>{
                        x.Advance(now);
                        if(!x.Closed)
                        {
                            if(x.Members.Single().DisconnectedAt.HasValue)Need(x.Reconnect(account,character,conn,now),"ready-owner");
                            Need(x.Abandon(character),"ready-release");
                        }
                        Need(x.Closed,"ready-active");return [];
                    });
                    leases.Remove(character);return View(o,now,"ready-released",false,r);
                }
                // [SERVER_POLICY] Solo play uses the original absolute deadline even while offline.
                // The connection handover on resume never extends it. Preserve unclaimed results.
                if(r.State==SemiraidRun.RunState.Running && r.Deadline<=now)
                {
                    r=Step("timeout",x=>{x.Advance(now);Need(x.Closed,"timer");return [];});
                    leases.Remove(character);return View(o,now,"expired",false,r);
                }
                if(cmd=="view" && args.Length<=2)return View(o,now,leased?"view":"resume-required",true,r);
                Eligible(o,c);
                if(args.Length==2 && args[0]==Prefix && cmd=="resume")
                {
                    if(!leased || !r.Owns(account,character,conn))
                    {
                        r=Step("resume",x=>{
                            var m=x.Members.Single();
                            if(!m.DisconnectedAt.HasValue)Need(x.Disconnect(character,m.Connection,now),"disconnect");
                            Need(x.Reconnect(account,character,conn,now),"reconnect");return [];
                        });Bind(o,c);
                    }
                    return View(o,now,"resumed",true,r);
                }
                Need(leased && r.Owns(account,character,conn),"resume-required");
                if(args.Length==2 && args[0]==Prefix && cmd=="start")
                {
                    Need(r.State==SemiraidRun.RunState.Ready,"already-started");Precheck(o,r,now);
                    r=Step("start",x=>{
                        Need(x.Start(character,now),"start");var allowances=runs.Allowances(x,o,Period(accounting),true);
                        var quote=fatigue.Quote(account,character,checked((ushort)mode.Fatigue),accounting)??throw new Refused("fatigue");
                        return [new SpecialDungeonEconomy(o,checked((uint)inventory.Gold(account,character)),0,0,[],[],[],[],allowances)
                            {Fatigue=quote,CharacterBinding=runs.AdmissionBinding(x,accounting)}];
                    });return View(o,now,"started",true,r);
                }
                Need(args.Length>=4 && args[2]==Id(r) && Number(args[3])==rev,"stale");
                string key=string.Join(' ',new[]{cmd}.Concat(args.Skip(4)));
                switch(cmd)
                {
                    case "enter" when args.Length==5:
                    {
                        int dungeon=Number(args[4]);Need(r.State==SemiraidRun.RunState.Running && r.Board.ActiveDungeon==null && dungeon==Next(r) && r.Board.CanEnter(dungeon),"order");
                        Need(Seconds(r.ReturnAt,now)==0,"return-wait");var scene=scenes.Build(rules,r.Board.Resolve(dungeon),0);
                        r=Step(key,x=>{Need(x.Enter(character,dungeon,scene,now),"enter");return [];});break;
                    }
                    case "strike" when args.Length==8:
                    {
                        int room=Number(args[4]),layer=Number(args[5]),slot=Number(args[6]);uint monster=Code(args[7]);
                        Need(r.State==SemiraidRun.RunState.Running && r.Board.ActiveDungeon!=null && r.Encounter is {} e && room==e.Room && layer==e.Layer
                            && slot>=0 && slot<e.Current.Map.Records.Length && e.ActorAlive(room,layer,slot),"target");
                        r=Step(key,x=>{Need(x.Kill(character,conn,x.Board.Attempt,room,layer,slot,monster,[character],now),"target");return [];});break;
                    }
                    case "move" when args.Length==7:
                    {
                        int px=Number(args[4]),py=Number(args[5]),layer=Number(args[6]);Need(layer is 0 or 1 && px is >=0 and <=255 && py is >=0 and <=255,"move");
                        Need(r.State==SemiraidRun.RunState.Running && r.Board.ActiveDungeon!=null && r.Encounter is {Cleared:true},"room");
                        r=Step(key,x=>{Need(x.Move(character,conn,x.Board.Attempt,px,py,layer==1,now),"move");return [];});break;
                    }
                    case "freeze" when args.Length==4:
                        Need(r.RewardDraw.Length==0,"draw");r=Step(key,x=>{x.FreezeDraw(Freeze(x,o));return [];});break;
                    case "settle" when args.Length==4:
                        r=Step(key,x=>[evildom?PayEvildom(x,o,now):Settle(x,o,now)]);break;
                    case "ack" when args.Length==4:
                        r=Step(key,x=>{Need(x.FinishMovie(character,conn)&&x.Acknowledge(character,conn,now)&&x.Closed,"result");return [];});break;
                    case "abandon" when args.Length==4:
                        r=Step(key,x=>{Need(x.Abandon(character)&&x.Closed,"abandon");return [];});break;
                    default:throw new Refused("argument");
                }
                if(r.Closed)leases.Remove(character);return View(o,now,cmd,true,r);
            }
            catch(Refused e){return View(o,now,e.Message,false);}
            catch(InvalidDataException e)when(e.Message=="Guide account character roster is full"){return View(o,now,"roster",false);}
        }
    }
}
