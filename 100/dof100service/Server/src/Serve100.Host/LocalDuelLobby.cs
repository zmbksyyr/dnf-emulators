using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Local scene actors only. Neither player IDs nor equipment instances are allocated in storage.</summary>
public sealed class LocalDuelLobby(string root,PvfResourceProvider resources,LocalCharacterTemplates characters)
{
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","atgunner","thief",
        "atfighter","atmage","","","atswordman","knight","demonic_lancer","atpriest"];
    private static readonly string[] Slots=["hat","hair","face","coat","pants","shoes","neck","belt"];
    private readonly ConcurrentDictionary<uint,LocalCharacterView> _templates=new();
    private readonly ConditionalWeakTable<GameSession,Scene> _scenes=new();
    private sealed record Scene(ushort Character,LocalCharacterView[] Actors,bool Walk)
    {
        public long LastMove=Environment.TickCount64;
        public int Step;
    }

    public LocalCharacterView Template(LocalDuelFighter fighter,int tier)=>_templates.GetOrAdd(fighter.Template(tier),id=>
    {
        const int budget=1024*1024;
        var aic=resources.ReadIndex("aicharacter",budget).Entries[id];
        string text=resources.ReadText(aic,budget);
        var header=Regex.Match(text,@"(?im)^\[minimum info\]\s*\x60[^\x60]+\x60\s+(\d+)\s+(\d+)\s+\d+\s+\d+\s+(\d+)");
        if(!header.Success||header.Groups[1].Value!=fighter.Job.ToString()||header.Groups[2].Value!=fighter.Branch.ToString())
            throw new InvalidDataException("Duel APC branch differs from the selected roster");
        byte level=byte.Parse(header.Groups[3].Value);
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        string list=Regex.Match(text,@"(?is)\[equipment\](.*?)\[/equipment\]").Groups[1].Value;
        uint weapon=list.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Chunk(3).Select(line=>uint.Parse(line[0]))
            .FirstOrDefault(item=>equipment.TryGetValue(item,out var path)&&path.Contains("/weapon/",StringComparison.OrdinalIgnoreCase));
        if(weapon==0)throw new InvalidDataException("Duel APC weapon absent");

        // Use the 2019 awakened appearance set for this exact branch. The AIC
        // often contains only the weapon, or common clothing for every branch.
        string market=resources.ReadText($"etc/chn_avatarmarket/chn_avatar_{Jobs[fighter.Job]}.etc",budget);
        string title=$"2019金秋礼包装扮套装（{fighter.Name}）";
        int index=market.IndexOf(title,StringComparison.Ordinal);
        int end=index<0?-1:market.IndexOf("[/set]",index,StringComparison.OrdinalIgnoreCase);
        if(end<0)throw new InvalidDataException("Duel awakening outfit absent");
        var variants=Regex.Matches(market[index..end],@"(?is)\[type\](.*?)\[/type\]");
        if(variants.Count==0)throw new InvalidDataException("Duel awakening variant absent");
        string variant=variants[tier%variants.Count].Groups[1].Value;
        var worn=new List<LocalEquipmentView>();
        for(byte slot=0;slot<Slots.Length;slot++)
        {
            var part=Regex.Match(variant,@"(?i)\["+Slots[slot]+@"\]\s+\d+\s+\d+\s+(\d+)");
            if(!uint.TryParse(part.Groups[1].Value,out var item)||!equipment.TryGetValue(item,out var path)
                ||!(path.Contains("/avatar/",StringComparison.OrdinalIgnoreCase)||path.Contains("/at_avatar/",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Duel avatar part absent");
            worn.Add(new(slot,item,1,0,new byte[119]));
        }
        var job=characters.Get(fighter.Job)??throw new InvalidDataException("Duel class template absent");
        return new LocalCharacterView(1,LocalDuelRoster.Tier(tier)+"·"+fighter.Name,fighter.Job,level,
            (byte)(fighter.Branch|0x20),0,LocalEntryModule.Stats(job.Stats),true,10,0,AreaState:0,
            Weapon:new(weapon,1,100)){Worn=worn};
    });

    public static bool InLobby(GameSession session)=>session.Snapshot.Get<LocalChannelState>() is
        {Kind:LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel,Ready:true,Position:{Town:10,Area:0}}
        &&session.Snapshot.Get<LocalArcadeState>() is null or {Closed:true}
        &&session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.Selected,Selected:{}};

    public async ValueTask RefreshAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var session=context.Session;
        if(_scenes.TryGetValue(session,out var previous))
        {
            _scenes.Remove(session);
            foreach(var actor in previous.Actors)
                await Notice(LocalPartyWorldPackets.ActorRemoveOpcode,new PacketWriter(2).U16(actor.Id).Bytes());
        }
        if(!InLobby(session))return;
        var owner=session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        LocalDuelRoster roster;
        try { roster=LocalDuelRoster.Load(LocalDuelRoster.PathIn(root)); }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            await context.RecordResultAsync("DuelRosterUnavailable",e.GetType().Name);
            return;
        }
        if(!roster.Visible)return;
        var actors=new List<LocalCharacterView>();
        ushort id=ushort.MaxValue-1;
        for(int tier=0;tier<3;tier++)
        for(int seat=0;seat<3;seat++)
        {
            var fighter=LocalDuelRoster.Fighters.Single(f=>f.Template(tier)==roster.Teams[tier][seat]);
            if(id==owner.Id)id--;
            LocalCharacterView view;
            try
            {
                view=Template(fighter,tier) with {Id=id--,X=(ushort)(216+tier*224+seat*48),Y=(ushort)(198+seat*62),
                    Direction=tier==2?(byte)1:(byte)5};
            }
            catch(Exception e) when(e is IOException or InvalidDataException or KeyNotFoundException or FormatException or OverflowException)
            {
                await context.RecordResultAsync("DuelFighterUnavailable",$"apc={fighter.Template(tier)}; {e.GetType().Name}");
                continue;
            }
            actors.Add(view);
            await Notice(2,LocalActorProjection.Mode0(context,view));
            await Notice(2,LocalActorProjection.Mode1(context,view));
            await Notice(LocalPartyWorldPackets.UserStateOpcode,LocalPartyWorldPackets.UserState(view.Id,LocalPartyWorldPackets.TownState));
            await Notice(LocalPartyWorldPackets.AreaNoticeOpcode,LocalEntryPackets.Area(view));
        }
        if(actors.Count>0)_scenes.Add(session,new(owner.Id,actors.ToArray(),roster.Walk));
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }

    // Tick on existing heartbeat/movement frames so no detached timer can
    // write to a closed socket, a battle, or a different selected character.
    public async ValueTask MoveAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var session=context.Session;
        if(!_scenes.TryGetValue(session,out var scene)||!scene.Walk||!InLobby(session)
            ||session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id!=scene.Character)return;
        long now=Environment.TickCount64;
        if(now-scene.LastMove<2200)return;
        scene.LastMove=now;
        var actor=scene.Actors[scene.Step%scene.Actors.Length];
        bool forward=scene.Step/scene.Actors.Length==0;
        scene.Step=(scene.Step+1)%(2*scene.Actors.Length);
        var next=actor with {X=forward?(ushort)(actor.X+36):actor.X,Direction=forward?(byte)5:(byte)1};
        var player=session.Snapshot.Get<LocalChannelState>()!.Position!;
        if(Math.Abs(player.X-next.X)<42&&Math.Abs(player.Y-next.Y)<28)return;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalPartyWorldPackets.PositionNoticeOpcode,
            sequence,LocalEntryPackets.Position(next)),token);
    }
}
