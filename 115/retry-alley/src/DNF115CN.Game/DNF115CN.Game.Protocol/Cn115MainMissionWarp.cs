#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY V5-MM-7] A local private action for bound characters. Only ordinary, persistent
// PVF warp destinations are supported. No client-supplied coordinates or progress values.
public sealed class Cn115MainMissionWarp(PvfWorldMinimapWarpPointCatalog catalog,PvfTownCatalog towns,
    SqliteCharacterStore characters,Cn115BootstrapOptions options,Func<long,long,bool> raidMember)
{
    public sealed record Point(int Index,uint Town,uint Area,ushort X,ushort Y,ushort? Required);
    private readonly IReadOnlyDictionary<int,Point> points=ReadPoints(catalog);

    public static IReadOnlyDictionary<int,Point> ReadPoints(PvfWorldMinimapWarpPointCatalog catalog)
    {
        var children=catalog.Table.Records.ToLookup(r=>r.Parent);
        var group=catalog.Roots.Single(r=>r.Name=="[button list]" &&
            children[r.Index].Any(c=>c.Name=="[type]" && c.Cells.Single().Text=="warp"));
        var result=new Dictionary<int,Point>();
        static int N(PvfCompiledCell cell)=>cell.Number is double n && n>=0 && n<=int.MaxValue && n==Math.Truncate(n)
            ?(int)n:throw new InvalidDataException("Invalid pinned warp point number");
        foreach(var button in children[group.Index].Where(r=>r.Name=="[button]"))
        {
            var fields=children[button.Index].ToDictionary(r=>r.Name,r=>r.Cells);
            if(!fields.TryGetValue("[warp type]",out var type) || N(type.Single())!=1)continue;
            if(fields.TryGetValue("[seria gate]",out var gate) && N(gate.Single())!=0)continue;
            ushort? required=null;
            if(fields.TryGetValue("[open condition]",out var condition))
            {
                if(condition.Length!=2 || condition[0].Text!="quest clear")continue;
                required=checked((ushort)N(condition[1]));
            }
            var id=N(fields["[index]"].Single());var t=fields["[town]"];var pos=fields["[pos]"];
            if(t.Length!=2 || pos.Length!=2)throw new InvalidDataException("Pinned warp dimensions");
            result.Add(id,new(id,(uint)N(t[0]),(uint)N(t[1]),checked((ushort)N(pos[0])),checked((ushort)N(pos[1])),required));
        }
        if(result.Count!=52)throw new InvalidDataException("Pinned warp type list changed");
        return result;
    }
    // [SERVER_POLICY] This is a local private party action, not a claim about the native button.
    // Every rider must confirm and depart on their own connection. Never wait for another
    // command in the dispatcher. The last ready character commits and projects to each rider.
    public Cn115PartyDirectory? TravelParties { get; init; }
    public Cn115AuraTravel? TravelGuide { get; init; }
    private const string Prefix="[畅玩组传] ";
    private sealed record Rider(Cn115PartyDirectory.Member Member,long Revision)
    {
        public Cn115TitleSync.SelectionToken Epoch { get; }=Cn115TitleSync.CaptureSelection(Member.Connection!);
        public long Account=>Member.Account;
        public long Role=>Member.Character;
        public GameConnectionState Link=>Member.Connection!;
    }
    private sealed class Proposal(int key,ushort team,Point destination,AuraTrip trip,Rider[] riders)
    {
        public int Key { get; } = key;
        public ushort Team { get; } = team;
        public Point Destination { get; } = destination;
        public AuraTrip Ticket { get; } = trip;
        public Rider[] Riders { get; } = riders;
        public HashSet<long> Yes { get; } = new() { trip.Character };
        public HashSet<long> AtGate { get; } = new();
        public long Deadline { get; set; }
        public Dictionary<long,byte> Directions { get; } = new();
    }
    private readonly object travelGate=new();
    private readonly Dictionary<ushort,Proposal> trips=new();
    private int nextTrip;
    public static bool IsPartyWarp(string text)=>text.Split(' ',StringSplitOptions.RemoveEmptyEntries) is ["!畅玩" or "!mm","组传",..];
    private bool Eligible(Rider m)
    {
        var c=m.Link;
        return Cn115TitleSync.IsCurrentSelection(c,m.Account,m.Role,m.Epoch) && c.Session.State==DNF115CN.Game.Sessions.SessionState.CharacterSelected &&
            c.Session.SelectionRevision==m.Revision && c.Session.AccountId==m.Account && c.Session.SelectedCharacterId==m.Role &&
            c.QuestTownId.HasValue && !c.QuestDungeonMenu && c.QuestAdventure==null && (!c.SceneEntrySent || c.TutorialReturnSent) &&
            c.PendingTownTeleport==null && !c.ReturnRosterPending && c.PendingReturnTownCharacterId==null && !raidMember(m.Account,m.Role);
    }
    private bool Matches(Proposal run,Cn115PartyDirectory.Snapshot p,long now)=>
        p.Id==run.Team && p.Leader==run.Ticket.Character && p.RunId==null && !p.Closing && run.Ticket.Active(now) &&
        p.Members.Length==run.Riders.Length && run.Riders.All(m=>Eligible(m)&&p.Members.Any(x=>ReferenceEquals(x,m.Member)));
    private SqliteCharacterStore.PartyArrival? Destination(Rider m,Point p)
    {
        var player=characters.Find(m.Account,m.Role);
        if(player==null || player.IsOdyssey || !player.TutorialCompleted || player.TownId!=m.Link.QuestTownId ||
            player.AreaId!=m.Link.QuestTownArea || towns.DisablesSavePoint(player.TownId) || towns.DisablesSavePoint(p.Town))return null;
        var done=characters.CompletedQuests(m.Account,m.Role).Where(q=>q<=ushort.MaxValue).Select(q=>(ushort)q).ToHashSet();
        if((p.Required.HasValue && !done.Contains(p.Required.Value)) || !towns.CanEnter(p.Town,p.Area,player,done))return null;
        var origin=new CharacterLocation(player.TownId,player.AreaId,player.X,player.Y,player.TownState);
        var destination=new CharacterLocation(p.Town,p.Area,p.X,p.Y,player.TownState);
        return origin==destination ? null : new(m.Account,m.Role,origin,destination);
    }
    private string Close(Proposal run,string reason)
    {
        if(trips.TryGetValue(run.Team,out var live) && ReferenceEquals(run,live))trips.Remove(run.Team);
        return Prefix+reason;
    }
    private string CommitParty(Proposal run,Cn115PartyDirectory directory,Cn115AuraTravel guide,Func<bool> selected)
    {
        var leader=run.Riders.Single(m=>m.Role==run.Ticket.Character);
        var rows=new List<SqliteCharacterStore.PartyArrival>();
        foreach(var m in run.Riders)
        {
            if(!Eligible(m) || Destination(m,run.Destination) is not {} row)return Close(run,"目的地不可达");
            run.Directions.Add(m.Role,row.Destination.State);
            rows.Add(row with { Now=guide.PartyNow(m.Account,m.Role) });
        }
        if(guide.PartyGear(leader.Account,leader.Role) is not {} gear || gear.Item!=run.Ticket.Item || gear.Instance!=run.Ticket.Instance)
        return Close(run,"光环已变化");
        bool landed=directory.WithTravelParty(leader.Link,party=>
        {
            bool Valid()=>Environment.TickCount64<run.Deadline && Matches(run,party,guide.PartyNow(leader.Account,leader.Role)) && selected();
            return Valid() && characters.LandAuraParty(leader.Account,run.Ticket,rows.ToArray(),guide.PartyNow(leader.Account,leader.Role),Valid);
        });
        return Close(run,landed?"已抵达":"队伍或状态变化，未传送");
    }
    internal async Task<string> PartyAsync(GameConnectionState c,long owner,long role,string text,Action check,Func<bool> selected,CancellationToken ct)
    {
        if(TravelParties is not {} directory || TravelGuide is not {} guide)return Prefix+"当前配置未启用";
        string[] arg=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(arg.Length is not (3 or 4))return Prefix+"用法：发起 点号 / 查看 / 同意 编号 / 拒绝 编号 / 出发 编号";
        int n=0;if(arg.Length==4 && !int.TryParse(arg[3],NumberStyles.None,CultureInfo.InvariantCulture,out n))return Prefix+"参数无效";
        check();Proposal waiting;
        lock(travelGate)
        {
            check();var p=directory.Find(c);
            foreach(var x in trips.Values.Where(x=>x.Riders.Any(y=>y.Link.Disconnected.IsCancellationRequested) ||
                !x.Ticket.Active(guide.PartyNow(x.Riders.Single(y=>y.Role==x.Ticket.Character).Account,x.Ticket.Character))).ToArray())Close(x,"预约过期");
            if(p==null || p.RunId!=null || p.Closing || p.Members.Length is <2 or >4 || p.Members.Any(m=>m.Connection==null))return Prefix+"需组成普通在线队伍";
            var lead=p.Members.Single(m=>m.Character==p.Leader);long now=guide.PartyNow(lead.Account,lead.Character);
            trips.TryGetValue(p.Id,out var old);
            if(old!=null && !Matches(old,p,now)){Close(old,"队伍已变化");old=null;}
            if(old!=null && old.Deadline!=0 && Environment.TickCount64>=old.Deadline)
            {
                Close(old,"等待超时");old=null;
                if(arg[2]!="发起")return Prefix+"等待超时";
            }
            if(arg is [_,_,"发起",_])
            {
                if(role!=p.Leader || owner!=lead.Account)return Prefix+"仅队长可发起";
                if(old!=null)return Prefix+"已有预约 "+old.Key;
                if(!points.TryGetValue(n,out var point))return Prefix+"无效传送点";
                if(guide.PartyGear(owner,role) is not {} slot)return Prefix+"请装备组队传送光环";
                var riders=p.Members.Select(x=>new Rider(x,x.Connection!.Session.SelectionRevision)).ToArray();
                foreach(var m in riders)
                {
                    if(!Eligible(m))return Prefix+"队员不在普通城镇";
                    var prior=characters.ReadAuraTrip(m.Account,m.Role);
                    long clock=guide.PartyNow(m.Account,m.Role);
                    if(prior!=null && (prior.Active(clock)||prior.ReadyAt>clock))return Prefix+"冷却中或已有预约";
                    if(Destination(m,point)==null)return Prefix+"目的地不可达";
                }
                var ticket=new AuraTrip(role,slot.Instance,slot.Item,point.Town,point.Area,600,now,checked(now+120),0,0);
                var fresh=new Proposal(checked(++nextTrip),p.Id,point,ticket,riders);trips.Add(p.Id,fresh);
                return Prefix+$"已发起 {fresh.Key} 点号 {n} 120秒内全员确认";
            }
            if(old==null)return Prefix+"没有有效预约";
            if(arg is [_,_,"查看"])return Prefix+$"预约 {old.Key} 点号 {old.Destination.Index} 已同意 {old.Yes.Count}/{old.Riders.Length}";
            if(arg.Length!=4 || old.Key!=n)return Prefix+"预约不匹配";
            if(arg[2]=="拒绝")return Close(old,"已取消");
            if(arg[2]=="同意")return Prefix+(old.Yes.Add(role)?"已同意":"已经确认");
            if(arg[2]!="出发")return Prefix+"操作无效";
            if(old.Yes.Count!=old.Riders.Length)return Prefix+"仍需全员同意";
            if(old.AtGate.Count==0)old.Deadline=Environment.TickCount64+12000;
            if(!old.AtGate.Add(role))return Prefix+"正在等待";
            if(old.AtGate.Count!=old.Riders.Length)return Prefix+"已就绪，等待队友";
            waiting=old;
            string outcome;
            try{outcome=CommitParty(old,directory,guide,selected);}catch{Close(old,"组队传送未完成");throw;}
            if(outcome!=Prefix+"已抵达")return outcome;
            foreach(var rider in waiting.Riders)
            {
                var link=rider.Link;
                if(!Cn115TitleSync.IsCurrentSelection(link,rider.Account,rider.Role,rider.Epoch) || link.Session.SelectionRevision!=rider.Revision)continue;
                link.QuestTownId=old.Destination.Town;link.QuestTownArea=old.Destination.Area;
                link.QuestTownX=old.Destination.X;link.QuestTownY=old.Destination.Y;
                link.PendingTownTeleport=null;link.QuestObservedCinematics.Clear();link.PendingNpcRangeCallbacks.Clear();
            }
        }
        var target=waiting.Destination;
        foreach(var rider in waiting.Riders)
        {
            var link=rider.Link;
            bool StillHere()=>Cn115TitleSync.IsCurrentSelection(link,rider.Account,rider.Role,rider.Epoch) && link.Session.SelectionRevision==rider.Revision &&
                link.QuestTownId==target.Town && link.QuestTownArea==target.Area && link.QuestTownX==target.X && link.QuestTownY==target.Y;
            if(!StillHere())continue;
            try{await Cn115TownQuestRefresh.SendAsync(link,rider.Role,waiting.Directions[rider.Role],options,rider.Epoch.Cancellation,StillHere).ConfigureAwait(false);}
            catch(OperationCanceledException) when(!StillHere()) { /* The next selection reads the durable location. */ }
            catch(IOException) when(!StillHere()) { /* A closing connection must not suppress the next rider's refresh. */ }
        }
        check();
        return Prefix+$"已抵达 {target.Index} 城镇 {target.Town}/{target.Area} 位置 {target.X},{target.Y}";
    }
    public static bool IsWarp(string text)=>text.Split(' ',StringSplitOptions.RemoveEmptyEntries) is ["!畅玩" or "!mm","传送",..];
    public async Task<string> ExecuteAsync(Cn115MainMissionService missions,GameConnectionState c,long owner,long character,
        string text,string key,Action check,Func<bool> selected,CancellationToken ct)
    {
        var tokens=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length!=3 || !int.TryParse(tokens[2],NumberStyles.None,CultureInfo.InvariantCulture,out var id) || !points.TryGetValue(id,out var p))
            return "[畅玩传送] 无效传送点";
        bool Town()=>c.QuestTownId.HasValue && !c.QuestDungeonMenu && c.QuestAdventure==null && (!c.SceneEntrySent || c.TutorialReturnSent)
            && c.PendingTownTeleport==null && !c.ReturnRosterPending && c.PendingReturnTownCharacterId==null && !raidMember(owner,character);
        if(!Town())return "[畅玩传送] 仅限普通城镇";
        check();var player=characters.Find(owner,character);
        if(player==null || !player.TutorialCompleted || player.TownId!=c.QuestTownId || player.AreaId!=c.QuestTownArea ||
            towns.DisablesSavePoint(player.TownId) || towns.DisablesSavePoint(p.Town))return "[畅玩传送] 当前区域不可传送";
        var done=characters.CompletedQuests(owner,character).Where(q=>q<=ushort.MaxValue).Select(q=>(ushort)q).ToHashSet();
        if((p.Required.HasValue && !done.Contains(p.Required.Value)) || !towns.CanEnter(p.Town,p.Area,player,done))
            return "[畅玩传送] 未满足开放条件";
        var origin=new CharacterLocation(player.TownId,player.AreaId,player.X,player.Y,player.TownState);
        var destination=new CharacterLocation(p.Town,p.Area,p.X,p.Y,player.TownState);
        if(origin==destination || (c.QuestTownId==p.Town && c.QuestTownArea==p.Area && c.QuestTownX==p.X && c.QuestTownY==p.Y))
            return $"[畅玩传送] 已在传送点 {id}";
        void Current()
        {
            check();c.Disconnected.ThrowIfCancellationRequested();
            if(!Town() || c.QuestTownId!=origin.TownId || c.QuestTownArea!=origin.AreaId)throw new InvalidDataException("Warp source changed");
        }
        var result=missions.RecordWarp(owner,character,"world-warp:"+key,new(id,origin,destination),Current);
        if(!result.Applied)return "[畅玩传送] 请确认当日绑定，已处理的请求无需重复";
        check();c.QuestTownId=p.Town;c.QuestTownArea=p.Area;c.QuestTownX=p.X;c.QuestTownY=p.Y;
        c.PendingTownTeleport=null;c.QuestObservedCinematics.Clear();c.PendingNpcRangeCallbacks.Clear();
        await Cn115TownQuestRefresh.SendAsync(c,character,player.TownState,options,ct,selected).ConfigureAwait(false);
        return $"[畅玩传送] 已到达 {id} 城镇 {p.Town}/{p.Area} 位置 {p.X},{p.Y}";
    }
}
