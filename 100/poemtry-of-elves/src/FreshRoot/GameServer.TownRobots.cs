using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed partial record TownResume
{
    // Keep complete walks inside one PVF rectangle, away from transition triggers.
    internal static (int Left,int Top,int Right,int Bottom)? RobotStreet(uint town,uint area,int x = -1,int y = -1)
    {
        if (!Regions.TryGetValue((town,area),out var region) && !PrivilegeOnly.TryGetValue((town,area),out region)) return null;
        var road = region.Walkable.Where(b=>b.Width>=150 && b.Height>=46)
            .OrderByDescending(b=>x>=b.X && x<b.X+b.Width && y>=b.Y && y<b.Y+b.Height)
            .ThenByDescending(b=>b.Width*b.Height).FirstOrDefault();
        if (road.Width==0) return null;
        return (road.X+35,road.Y+14,road.X+road.Width-36,road.Y+road.Height-15);
    }
}

public sealed partial class GameServer
{
    private sealed record Profile(int Id,string Name,int Job,int Level,byte Branch,RobotZone Home);
    private sealed class TownRobot(Profile profile,int port)
    {
        internal readonly GameSession Actor = new() {
            Selected=new CharRow(profile.Id,"",0,profile.Name,profile.Level,profile.Job,
                CharStore.NewState(profile.Job,profile.Level,profile.Branch)),
            AdventureGroup="", GamePort=port, Phase="Town", Stream=Stream.Null };
        internal readonly RobotZone Home = profile.Home;
        internal GameSession Leader;
        internal int LeaderId, GoalX, GoalY, Steps;
        internal long NextMove;
    }

    // Profiles are lightweight. Allocate GameSession objects only on occupied streets.
    private volatile RobotConfig _robotConfig;
    internal int OnlinePlayerCount => _online.Count;
    private string _robotPath, _robotRevision, _robotError;
    private readonly SemaphoreSlim _robotWake = new(0,1);
    private HashSet<int> _robotPorts;
    private List<Profile> _robotProfiles = new();
    private readonly Dictionary<int,List<TownRobot>> _robotChannels = new();
    private readonly Dictionary<(int Port,uint Town,uint Area),long> _robotSpeech = new();

    private List<Profile> PrepareRobots(RobotConfig config)
    {
        var profiles=new List<Profile>();
        if(!config.Enabled)return profiles;
        config.Validate();
        if(config.Zones.Any(z=>SeriaExits.ContainsKey((z.Town,z.Area)) || z.Town==8 ||
            TownResume.RobotStreet(z.Town,z.Area)==null))throw new InvalidDataException("配置包含不可行走的城镇区域。");
        var roster=_store.ListAllCharacters();
        var ids=roster.Select(c=>c.Id).ToHashSet();
        var used=roster.Select(c=>c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names=config.Names.Where(used.Add).ToArray();
        int id=60000;
        int[] jobs=[0,11,3,5,4,1,2,6,7,8,12,13,14,15];
        foreach(var zone in config.Zones)
        for(int i=0;i<zone.Count;i++)
        {
            int index=profiles.Count;
            while(id>50000 && ids.Contains(id))id--;
            if(id<=50000 || index>=names.Length)throw new InvalidDataException("排除与玩家重名的名字后，可用名字或编号不足。");
            int job=jobs[index%jobs.Length],level=100-index%5;
            byte branch=(byte)((level==100?48:32)+1+index%3);
            profiles.Add(new(id--,names[index],job,level,branch,zone));
        }
        return profiles;
    }

    private void InstallRobots(RobotConfig config,List<Profile> profiles,string revision)
    {
        _robotProfiles=profiles;
        _robotRevision=revision;
        _robotError=null;
        _robotPorts=_table?.Endpoints.Where(e=>e.Def.Type==22).Select(e=>e.Port).ToHashSet()
            ?? new HashSet<int>{_cfg.GamePort};
        _robotConfig=config.Enabled?config:null;
        if(config.Enabled && _robotWake.CurrentCount==0)_robotWake.Release();
        _log.Write($"town-robots enabled={config.Enabled} profiles={profiles.Count} zones={config.Zones.Length} shout={config.ShoutSeconds}");
    }

    internal void LoadTownRobots(string root)
    {
        _robotPath=Path.Combine(root,"town-robots.json");
        if(!File.Exists(_robotPath))return;
        try
        {
            var (config,revision)=RobotConfig.Read(_robotPath);
            InstallRobots(config,PrepareRobots(config),revision);
        }
        catch(Exception e)
        {
            _robotError=e.Message;
            _log.Write($"town-robots disabled {e.Message}");
        }
    }

    private object RobotSnapshot() => new {
        enabled=_robotConfig!=null, profiles=_robotProfiles.Count, channels=_robotChannels.Count,
        active=_robotChannels.Values.Sum(x=>x.Count),
        following=_robotChannels.Values.Sum(x=>x.Count(b=>b.Leader!=null)),
        revision=_robotRevision, error=_robotError,
        streets=_robotChannels.Values.SelectMany(b=>b).GroupBy(b=>(b.Actor.Town,b.Actor.Area))
            .Select(g=>new {town=g.Key.Town,area=g.Key.Area,count=g.Count()}).ToArray()
    };

    internal async Task<object> TownRobotControl(JsonElement payload,bool update)
    {
        RobotConfig config=null;
        List<Profile> profiles=null;
        string revision=null;
        if(update)
        {
            config=payload.GetProperty("config").Deserialize<RobotConfig>(RobotConfig.Json)
                ?? throw new InvalidDataException("没有收到假人配置。");
            revision=payload.GetProperty("revision").GetString();
            profiles=PrepareRobots(config);
        }
        if(!await _townGate.WaitAsync(2500))throw new IOException("城镇正在同步，请稍后重试。");
        try
        {
            if(!update)return RobotSnapshot();
            var saved=config.Save(_robotPath,revision);
            // Remove the old identities first. A renamed profile may reuse the same ID.
            _robotConfig=null;
            _robotChannels.Clear();
            _robotSpeech.Clear();
            try { await RefreshTownViewsLockedAsync(null,0); }
            finally { InstallRobots(config,profiles,saved); }
            if(config.Enabled)await RefreshTownViewsLockedAsync(null,0);
            return RobotSnapshot();
        }
        finally { _townGate.Release(); }
    }

    // A dungeon transition discards the town view. Keep real party members cached.
    private void RemoveTownView(GameSession s)
    {
        if (!_townViews.Remove(s,out var last)) return;
        foreach(var profile in _robotProfiles)
            if(last.Peers.Contains(profile.Id))s.KnownTownActors.TryRemove(profile.Id,out _);
    }

    private bool RobotViewer(GameSession s) => s!=null && s.Phase=="Town" && s.DungeonId==0 &&
        s.Stream!=null && s.TownPeerPositionDeadline==0 && _robotPorts.Contains(s.GamePort) && CurrentPlayer(s) &&
        !SeriaExits.ContainsKey((s.Town,s.Area)) && s.Town!=8;

    private void PlanTownRobots(GameSession[] viewers)
    {
        if (_robotConfig==null || (viewers.Length==0 && _robotChannels.Count==0)) return;
        var streets=viewers.Where(RobotViewer).Select(s=>(s.GamePort,s.Town,s.Area)).ToHashSet();
        var occupied=streets.Select(k=>k.GamePort).ToHashSet();
        foreach (var port in _robotChannels.Keys.Except(occupied).ToArray()) _robotChannels.Remove(port);
        foreach(var key in _robotSpeech.Keys.Where(k=>!streets.Contains(k)).ToArray()) _robotSpeech.Remove(key);
        foreach(var port in occupied)
        {
            if (!_robotChannels.TryGetValue(port,out var bots))
                bots=new List<TownRobot>();
            foreach(var bot in bots)
                if(bot.Leader is {} leader && (!RobotViewer(leader) || leader.GamePort!=port ||
                   leader.Selected?.Id!=bot.LeaderId || TownResume.RobotStreet(leader.Town,leader.Area)==null))
                    bot.Leader=null;
            bots.RemoveAll(bot=>bot.Leader==null && !streets.Contains((port,bot.Home.Town,bot.Home.Area)));
            foreach(var profile in _robotProfiles)
                if(streets.Contains((port,profile.Home.Town,profile.Home.Area)) &&
                    !bots.Any(b=>b.Actor.Selected.Id==profile.Id))
                    bots.Add(new TownRobot(profile,port));
            if(bots.Count==0){_robotChannels.Remove(port);continue;}
            _robotChannels[port]=bots;
            foreach (var bot in bots)
            {
                var leader=bot.Leader;
                var actor=bot.Actor;
                uint town=leader?.Town??bot.Home.Town,area=leader?.Area??bot.Home.Area;
                if (actor.Town==town && actor.Area==area && bot.NextMove!=0) continue;
                var bounds=TownResume.RobotStreet(town,area,leader?.X??-1,leader?.Y??-1).Value;
                actor.Town=town; actor.Area=area;
                actor.X=leader==null ? Random.Shared.Next(bounds.Left,bounds.Right+1) : Math.Clamp(leader.X-65,bounds.Left,bounds.Right);
                actor.Y=leader==null ? Random.Shared.Next(bounds.Top,bounds.Bottom+1) : Math.Clamp(leader.Y,bounds.Top,bounds.Bottom);
                bot.Steps=0; bot.NextMove=Environment.TickCount64+Random.Shared.Next(400,3800);
            }
        }
    }

    private IEnumerable<TownRobot> VisibleRobots(GameSession viewer)
    {
        if (_robotConfig==null || !RobotViewer(viewer) || !_robotChannels.TryGetValue(viewer.GamePort,out var bots)) yield break;
        foreach(var bot in bots)
            if (SharesTown(viewer,bot.Actor) && !_online.ContainsKey(bot.Actor.Selected.Id)) yield return bot;
    }

    private async Task<GameSession> VisibleRobotAsync(GameSession viewer,ushort id,bool invite=false)
    {
        if (_robotConfig==null || !viewer.KnownTownActors.ContainsKey(id) || _online.ContainsKey(id)) return null;
        await _townGate.WaitAsync();
        try
        {
            var bot=VisibleRobots(viewer).FirstOrDefault(x=>x.Actor.Selected.Id==id);
            if(bot==null) return null;
            if(invite)
            {
                string notice;
                if(!_robotConfig.AllowFollow || BladeSongRestricted(viewer)) notice="当前无法邀请城镇假人跟随。";
                else if(bot.Leader!=null && bot.Leader!=viewer) notice="该假人正在跟随其他冒险家。";
                else if(bot.Leader==viewer) {bot.Leader=null; notice="已结束城镇跟随。";}
                else
                {
                    foreach(var prior in _robotChannels[viewer.GamePort].Where(b=>b.Leader==viewer)) prior.Leader=null;
                    bot.Leader=viewer;bot.LeaderId=viewer.Selected.Id;bot.NextMove=Environment.TickCount64;bot.Steps=0;
                    notice=$"{bot.Actor.Selected.Name}已开始城镇跟随，再次邀请可取消。假人不占队伍名额。";
                }
                await SendToSessionAsync(viewer,0,488,CrystalNotice488(notice),"town-robot-follow");
            }
            return bot.Actor;
        }
        finally { _townGate.Release(); }
    }

    private static byte[] RobotStep(TownRobot bot,long now)
    {
        var actor=bot.Actor;
        var leader=bot.Leader;
        var road=TownResume.RobotStreet(actor.Town,actor.Area,actor.X,actor.Y).Value;
        if(leader!=null)
        {
            bot.GoalX=Math.Clamp(leader.X+(actor.X<leader.X?-65:65),road.Left,road.Right);
            bot.GoalY=Math.Clamp(leader.Y+12,road.Top,road.Bottom);
            if(Math.Abs(actor.X-bot.GoalX)<18 && Math.Abs(actor.Y-bot.GoalY)<15)
            {
                bot.NextMove=now+600;
                return null;
            }
            bot.Steps=Math.Max(1,(Math.Max(Math.Abs(actor.X-bot.GoalX),Math.Abs(actor.Y-bot.GoalY))+129)/130);
        }
        else if(bot.Steps<=0)
        {
            bot.GoalX=Math.Clamp(actor.X+Random.Shared.Next(-420,421),road.Left,road.Right);
            bot.GoalY=Random.Shared.Next(road.Top,road.Bottom+1);
            bot.Steps=Random.Shared.Next(3,7);
        }
        int dx=(bot.GoalX-actor.X)/bot.Steps,dy=(bot.GoalY-actor.Y)/bot.Steps;
        actor.X+=dx;actor.Y+=dy;actor.Dir=dx<0?(byte)1:(byte)5;
        bot.Steps--;
        bot.NextMove=now+(leader!=null?600:bot.Steps>0?1200:Random.Shared.Next(4000,12000));
        var move=new List<byte>(9);
        Wire.PutU16(move,(ushort)actor.Selected.Id);Wire.PutU16(move,(ushort)actor.X);Wire.PutU16(move,(ushort)actor.Y);
        move.Add(actor.Dir);Wire.PutU16(move,(ushort)Random.Shared.Next(180,261));
        return move.ToArray();
    }

    private async Task TickTownRobotsAsync(long now)
    {
        await _townGate.WaitAsync();
        try
        {
            if(_robotConfig==null || _robotChannels.Count==0)return;
            foreach(var group in _online.Values.Where(RobotViewer).GroupBy(s=>(s.GamePort,s.Town,s.Area)))
            {
                var bots=VisibleRobots(group.First()).ToArray();
                if(bots.Length==0) continue;
                foreach(var bot in bots)
                {
                    if(bot.NextMove>now || RobotStep(bot,now) is not {} move) continue;
                    foreach(var viewer in group)
                        if (SharesTown(viewer,bot.Actor) && viewer.KnownTownActors.ContainsKey(bot.Actor.Selected.Id))
                            await SendToSessionAsync(viewer,0,22,move,"town-robot-move");
                }
                if(_robotConfig.ShoutSeconds==0 || _robotConfig.Messages.Length==0) continue;
                long interval=Math.Max(30,_robotConfig.ShoutSeconds)*1000L;
                if(_robotSpeech.TryAdd(group.Key,now+interval) || _robotSpeech[group.Key]>now) continue;
                _robotSpeech[group.Key]=now+interval+Random.Shared.Next(15000);
                var speaker=bots[Random.Shared.Next(bots.Length)].Actor;
                var packet=new List<byte>{3};
                Wire.PutU16(packet,(ushort)speaker.Selected.Id);packet.Add(0);
                PutDStr(packet,_robotConfig.Messages[Random.Shared.Next(_robotConfig.Messages.Length)],128);
                PutDStr(packet,speaker.Selected.Name,31);
                foreach(var viewer in group)
                    if(SharesTown(viewer,speaker) && viewer.KnownTownActors.ContainsKey(speaker.Selected.Id))
                        await SendToSessionAsync(viewer,0,12,packet.ToArray(),"town-robot-chat");
            }
        }
        finally { _townGate.Release(); }
    }

    internal async Task RunTownRobotsAsync(CancellationToken ct)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(400));
        try
        {
            while(await timer.WaitForNextTickAsync(ct))
            {
                while(_robotConfig==null)await _robotWake.WaitAsync(ct);
                if(_online.IsEmpty) continue;
                try { await TickTownRobotsAsync(Environment.TickCount64); }
                catch(Exception e) { _log.Write($"town-robots tick failed {e.Message}"); }
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) {}
    }
}
