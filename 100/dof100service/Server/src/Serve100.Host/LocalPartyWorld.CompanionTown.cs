using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    // FreshRoot GameServer.CompanionTown. This is a private display list, never
    // a Peer, a Known entry, an attack group member or a routable player.
    private sealed record TownCompanion(int Id,ushort Actor,string Name);
    private sealed class CompanionWalk(uint town,byte area,byte level,TownCompanion[] members,ushort x,ushort y)
    {
        public readonly uint Town=town;
        public readonly byte Area=area,Level=level;
        public readonly TownCompanion[] Members=members;
        private readonly List<(int X,int Y)> _trail=[(x,y)];

        public void Step(ushort nextX,ushort nextY)
        {
            var last=_trail[0];
            if(last==(nextX,nextY))return;
            if(Math.Abs(nextX-last.X)+Math.Abs(nextY-last.Y)>420)_trail.Clear();
            _trail.Insert(0,(nextX,nextY));
            if(_trail.Count>144)_trail.RemoveAt(144);
        }

        public (ushort X,ushort Y) Position(int slot)
        {
            double remaining=(slot+1)*42;
            var point=_trail[0];
            for(int i=1;i<_trail.Count;i++)
            {
                var previous=_trail[i];
                double dx=previous.X-point.X,dy=previous.Y-point.Y;
                double length=Math.Sqrt(dx*dx+dy*dy);
                if(length>=remaining)return ((ushort)Math.Round(point.X+dx*remaining/length),
                    (ushort)Math.Round(point.Y+dy*remaining/length));
                remaining-=length;
                point=previous;
            }
            int offset=(int)Math.Round(remaining);
            return ((ushort)Math.Clamp(point.X+(point.X>=150?-offset:offset),0,ushort.MaxValue),
                (ushort)Math.Clamp(point.Y+(slot==1?1:-1)*Math.Min(10,offset/3),0,ushort.MaxValue));
        }
    }

    private static async ValueTask ClearCompanionTownAsync(Peer owner,CancellationToken token)
    {
        await ClearFollowersAsync(owner,token);
        await ClearStreetAsync(owner,token);
    }

    private static async ValueTask ClearFollowersAsync(Peer owner,CancellationToken token)
    {
        await HideCompanionRosterAsync(owner,token);
        if(owner.CompanionTown is not {} group)return;
        owner.CompanionTown=null;
        if(!owner.Closed)
            await SendFramesAsync(owner,0,group.Members.Select(m=>((byte)0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(m.Actor))).ToArray(),token);
    }

    // Called under _gate, using only the already published snapshots. The owner
    // of the dungeon lineup is the party leader. Real seats take priority.
    private async ValueTask RefreshCompanionTownAsync(Peer owner,CancellationToken token)
    {
        if(owner.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
        {
            await ClearCompanionTownAsync(owner,token);
            return;
        }
        await RefreshFollowersAsync(owner,token);
        await RefreshCompanionRosterAsync(owner,token);
        await RefreshStreetAsync(owner,token);
    }

    private async ValueTask RefreshFollowersAsync(Peer owner,CancellationToken token)
    {
        var account=owner.Session.Snapshot.Get<LocalAccountSnapshot>();
        var c=account?.Selected;
        var party=PartyOfCore(owner);
        if(c is null||c.Id!=owner.Actor||c.Gameplay.Companions is not {Enabled:true} settings||
            !CompanionUsable(owner)||party!=null&&party.Leader!=owner.Id)
        {
            await ClearFollowersAsync(owner,token);
            return;
        }
        var players=new List<LocalCompanionPlayer>{CompanionPlayer(c)};
        if(party!=null)
            foreach(var mate in party.Members.Where(m=>m!=owner))
                if(mate.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} other)
                    players.Add(CompanionPlayer(other));
        var picks=LocalCompanionTeam.Choose([..players]);
        byte level=(byte)LocalCompanionRoster.LevelFor(c.Level);
        var rows=new TownCompanion[picks.Length];
        for(int i=0;i<picks.Length;i++)
        {
            // A delayed click on a departed follower cannot transfer to another slot.
            int next=ushort.MaxValue-picks[i];
            while(next>=0xf000&&CompanionNumberTaken(owner,account!,(ushort)next))next-=LocalCompanionRoster.Count;
            if(next<0xf000){await ClearFollowersAsync(owner,token);return;}
            rows[i]=new(picks[i],(ushort)next,settings.DisplayName(picks[i]));
        }
        if(owner.CompanionTown is {} shown&&shown.Town==owner.Town&&shown.Area==owner.Area&&
            shown.Level==level&&shown.Members.SequenceEqual(rows))return;
        await ClearFollowersAsync(owner,token);
        if(rows.Length==0)return;
        var walk=new CompanionWalk(owner.Town,owner.Area,level,rows,owner.X,owner.Y);
        var frames=new List<(byte Class,ushort Opcode,byte[] Body)>(rows.Length*4);
        for(int i=0;i<rows.Length;i++)
        {
            var (x,y)=walk.Position(i);
            AddCompanionFrames(frames,owner,rows[i],level,x,y);
        }
        if(await SendFramesAsync(owner,0,frames,token))owner.CompanionTown=walk;
    }

    private bool CompanionNumberTaken(Peer owner,LocalAccountSnapshot account,ushort actor)=>
        _byActor.ContainsKey(actor)||account.Characters.Any(r=>r.Id==actor)||owner.Known.Values.Any(k=>k.Actor==actor);

    private static void AddCompanionFrames(List<(byte Class,ushort Opcode,byte[] Body)> frames,Peer owner,
        TownCompanion member,byte level,ushort x,ushort y)
    {
        var profile=LocalCompanionRoster.Profile(member.Id);
        // A one-character alias is valid for the menu, but N2 requires at least two.
        string name=member.Name.Length==1?"★"+member.Name:member.Name;
        var actor=new LocalCharacterView(member.Actor,name,profile.Job,level,LocalCompanionRoster.Career(member.Id,level),
            0,CompanionDisplayStats,true,checked((byte)owner.Town),owner.Area,x,y,owner.Direction,owner.State)
            {ServerGroup=owner.Group,Channel=owner.Channel,Worn=CompanionTownEquipment(member.Id,level)};
        frames.Add((0,2,LocalEntryPackets.Mode0(actor,true)));
        frames.Add((0,2,LocalEntryPackets.Mode1(actor,true)));
        frames.Add((0,LocalPartyWorldPackets.UserStateOpcode,LocalPartyWorldPackets.UserState(member.Actor,LocalPartyWorldPackets.TownState)));
        frames.Add((0,LocalPartyWorldPackets.AreaNoticeOpcode,LocalEntryPackets.Area(actor)));
    }

    private static async ValueTask MoveCompanionTownAsync(Peer owner,byte[] movement,CancellationToken token)
    {
        if(owner.CompanionTown is not {} walk)return;
        walk.Step(owner.X,owner.Y);
        var frames=new (byte Class,ushort Opcode,byte[] Body)[walk.Members.Length];
        for(int i=0;i<frames.Length;i++)
        {
            var (x,y)=walk.Position(i);
            var step=new PacketWriter(9).U16(walk.Members[i].Actor).U16(x).U16(y).U8(movement[4])
                .U16(BinaryPrimitives.ReadUInt16LittleEndian(movement.AsSpan(5))).Bytes();
            frames[i]=(0,LocalPartyWorldPackets.PositionNoticeOpcode,step);
        }
        await SendFramesAsync(owner,0,frames,token);
    }

    // No player inventory, attributes or account buffs are copied into the synthetic actor.
    private static readonly byte[] CompanionDisplayStats=LocalEntryPackets.Stats(new(1,1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0));
    private static LocalEquipmentView[] CompanionTownEquipment(int id,int level)
    {
        // 城镇按玩家外观投影。原版已有各职业的普通装备，只有专属时装来自队友资源包。
        ReadOnlySpan<byte> slots=LocalCompanionTeam.Available?[0,1,2,6,3,7,4,5,8,10]:[];
        var gear=LocalCompanionRoster.Gear(id,level);
        var rows=new LocalEquipmentView[slots.Length+gear.Length];
        for(int i=0;i<slots.Length;i++)rows[i]=new(slots[i],CompanionLooks[id-1][i],1,0,new byte[119]);
        for(int i=0;i<gear.Length;i++)rows[slots.Length+i]=new(gear[i].Slot,gear[i].Template,1,0,new byte[119]);
        return rows;
    }

    // FreshRoot f1a95c5e CompanionFashion, indexed by the same stable profile id as cn100team.
    private static readonly uint[][] CompanionLooks=
    [
        [401550379, 401560290, 401570256, 401520282, 401500354, 401530265, 401510306, 401540307, 401580153, 401600079], // 1
        [402550333, 402560241, 402570197, 402520249, 402500301, 402530222, 402510261, 402540265, 402580126, 402600065], // 2
        [404550340, 404560247, 404570219, 404520247, 404500307, 404530228, 404510270, 404540271, 404580131, 404600069], // 3
        [406550347, 406560251, 406570206, 406520257, 406500311, 406530229, 406510269, 406540274, 406580121, 406600073], // 4
        [412550350, 412560256, 412570212, 412520265, 412500311, 412530238, 412510273, 412540278, 412580125, 412600274], // 5
        [415550385, 415560312, 415570283, 415520316, 415500353, 415530307, 415510322, 415540327, 415580146, 415600090], // 6
        [401550355, 401560266, 401570232, 401520258, 401500330, 401530241, 401510282, 401540283, 401580129, 401600080], // 7
        [401550373, 401560284, 401570250, 401520276, 401500348, 401530259, 401510300, 401540301, 401580147, 401600078], // 8
        [401550361, 401560272, 401570238, 401520264, 401500336, 401530247, 401510288, 401540289, 401580135, 401600077], // 9
        [401550385, 401560296, 401570262, 401520288, 401500360, 401530271, 401510312, 401540313, 401580159, 401600076], // 10
        [402550339, 402560247, 402570203, 402520261, 402500307, 402530228, 402510267, 402540271, 402580132, 402600068], // 11
        [402550345, 402560253, 402570209, 402520255, 402500313, 402530234, 402510273, 402540277, 402580138, 402600067], // 12
        [402550327, 402560235, 402570191, 402520243, 402500295, 402530216, 402510255, 402540259, 402580120, 402600066], // 13
        [404550328, 404560235, 404570207, 404520235, 404500295, 404530216, 404510258, 404540259, 404580119, 404600066], // 14
        [404550352, 404560259, 404570231, 404520259, 404500319, 404530240, 404510282, 404540283, 404580143, 404600067], // 15
        [404550334, 404560241, 404570213, 404520241, 404500301, 404530222, 404510264, 404540265, 404580125, 404600068], // 16
        [404550346, 404560253, 404570225, 404520253, 404500313, 404530234, 404510276, 404540277, 404580137, 404600070], // 17
        [406550353, 406560257, 406570212, 406520263, 406500317, 406530235, 406510275, 406540280, 406580127, 406600072], // 18
        [406550359, 406560263, 406570218, 406520269, 406500323, 406530241, 406510281, 406540286, 406580133, 406600071], // 19
        [406550365, 406560269, 406570224, 406520275, 406500329, 406530247, 406510287, 406540292, 406580139, 406600074], // 20
        [406550341, 406560245, 406570200, 406520251, 406500305, 406530223, 406510263, 406540268, 406580115, 406600070], // 21
        [408550322, 408560233, 408570210, 408520233, 408500298, 408530214, 408510256, 408540257, 408580133, 408600066], // 22
        [408550328, 408560239, 408570216, 408520239, 408500304, 408530220, 408510262, 408540263, 408580139, 408600067], // 23
        [408550334, 408560245, 408570222, 408520245, 408500310, 408530226, 408510268, 408540269, 408580145, 408600069], // 24
        [408550316, 408560227, 408570204, 408520227, 408500292, 408530208, 408510250, 408540251, 408580127, 408600068], // 25
        [405550336, 405560243, 405570203, 405520250, 405500302, 405530223, 405510263, 405540266, 405580134, 405600065], // 26
        [405550342, 405560249, 405570209, 405520256, 405500308, 405530229, 405510269, 405540272, 405580140, 405600067], // 27
        [405550324, 405560231, 405570191, 405520238, 405500290, 405530211, 405510251, 405540254, 405580122, 405600066], // 28
        [405550330, 405560237, 405570197, 405520244, 405500296, 405530217, 405510257, 405540260, 405580128, 405600068], // 29
        [409550330, 409560239, 409570196, 409520246, 409500300, 409530218, 409510258, 409540225, 409580125, 409600101], // 30
        [409550342, 409560251, 409570208, 409520258, 409500312, 409530230, 409510270, 409540237, 409580137, 409600102], // 31
        [409550336, 409560245, 409570202, 409520252, 409500306, 409530224, 409510264, 409540231, 409580131, 409600103], // 32
        [409550324, 409560233, 409570190, 409520240, 409500294, 409530212, 409510252, 409540219, 409580119, 409600100], // 33
        [403550338, 403560251, 403570223, 403520250, 403500310, 403530231, 403510274, 403540274, 403580144, 403600064], // 34
        [403550332, 403560245, 403570217, 403520244, 403500304, 403530225, 403510268, 403540268, 403580132, 403600067], // 35
        [403550320, 403560233, 403570205, 403520232, 403500292, 403530213, 403510256, 403540256, 403580126, 403600066], // 36
        [403550326, 403560239, 403570211, 403520238, 403500298, 403530219, 403510262, 403540262, 403580138, 403600065], // 37
        [407550358, 407560270, 407570241, 407520269, 407500330, 407530251, 407510293, 407540293, 407580150, 407600069], // 38
        [407550340, 407560252, 407570223, 407520251, 407500312, 407530233, 407510275, 407540275, 407580132, 407600068], // 39
        [407550352, 407560264, 407570235, 407520263, 407500324, 407530245, 407510287, 407540287, 407580144, 407600066], // 40
        [407550334, 407560246, 407570217, 407520245, 407500306, 407530227, 407510269, 407540269, 407580126, 407600067], // 41
        [407550346, 407560258, 407570229, 407520257, 407500318, 407530239, 407510281, 407540281, 407580138, 407600070], // 42
        [401550367, 401560278, 401570244, 401520270, 401500342, 401530253, 401510294, 401540295, 401580141, 401600081], // 43
        [406550371, 406560275, 406570230, 406520281, 406500335, 406530253, 406510293, 406540298, 406580145, 406600075], // 44
        [412550356, 412560262, 412570218, 412520271, 412500317, 412530244, 412510279, 412540284, 412580131, 412600275], // 45
        [412550362, 412560268, 412570224, 412520277, 412500323, 412530250, 412510285, 412540290, 412580137, 412600276], // 46
        [412550374, 412560280, 412570236, 412520289, 412500335, 412530262, 412510297, 412540302, 412580149, 412600277], // 47
        [412550368, 412560274, 412570230, 412520283, 412500329, 412530256, 412510291, 412540296, 412580143, 412600278], // 48
        [413550464, 413560380, 413570346, 413520382, 413500433, 413530364, 413510396, 413540400, 413580194, 413600097], // 49
        [413550458, 413560374, 413570340, 413520376, 413500427, 413530358, 413510390, 413540394, 413580188, 413600094], // 50
        [413550470, 413560386, 413570352, 413520388, 413500439, 413530370, 413510402, 413540406, 413580200, 413600096], // 51
        [413550476, 413560392, 413570358, 413520394, 413500445, 413530376, 413510408, 413540412, 413580206, 413600095], // 52
        [414550410, 414560341, 414570324, 414520334, 414500385, 414530330, 414510358, 414540359, 414580183, 414600089], // 53
        [414550422, 414560353, 414570336, 414520346, 414500397, 414530342, 414510370, 414540371, 414580195, 414600088], // 54
        [414550416, 414560347, 414570330, 414520340, 414500391, 414530336, 414510364, 414540365, 414580189, 414600091], // 55
        [414550404, 414560335, 414570318, 414520328, 414500379, 414530324, 414510352, 414540353, 414580177, 414600090], // 56
        [415550397, 415560324, 415570295, 415520328, 415500365, 415530319, 415510334, 415540339, 415580158, 415600093], // 57
        [415550403, 415560330, 415570301, 415520334, 415500371, 415530325, 415510340, 415540345, 415580164, 415600091], // 58
        [415550391, 415560318, 415570289, 415520322, 415500359, 415530313, 415510328, 415540333, 415580152, 415600092], // 59
        [416550358, 416560291, 416570279, 416520289, 416500326, 416530287, 416510306, 416540308, 416580163, 416600077], // 60
        [416550352, 416560285, 416570273, 416520283, 416500320, 416530281, 416510300, 416540302, 416580157, 416600078], // 61
        [416550364, 416560297, 416570285, 416520295, 416500332, 416530293, 416510312, 416540314, 416580169, 416600079], // 62
        [416550346, 416560279, 416570267, 416520277, 416500314, 416530275, 416510294, 416540296, 416580151, 416600080], // 63
    ];
}
