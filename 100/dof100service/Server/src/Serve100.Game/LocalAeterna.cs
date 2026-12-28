using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public sealed record LocalAeternaEncounter(byte Area,int Point,int Group,uint Dungeon,int Experience,int Seconds)
{
    public const ushort Town=47;
    public const ushort Quest=8751;
    public const string ClearPrefix="aeterna:clear:";
    public static bool Open(LocalCharacter c)=>c.Town==Town&&Unlocked(c);
    public static bool Unlocked(LocalCharacter c)=>c is {Level:>=100,Gameplay.Initialized:true}
        &&c.Gameplay.Quests.Cleared.GetValueOrDefault(Quest)>0;
    public bool CanEnter(LocalCharacter character,LocalDungeonDefinition arena,LocalDungeonEnterCommand enter)
        =>Open(character)&&Area==character.Area&&Area is >=2 and <=54&&enter.PartySize==1
            &&arena.Id==Dungeon&&enter.Dungeon==Dungeon&&arena.Difficulty==enter.Difficulty&&enter.NormalOptions;

    // 探险经验随终局死亡收据一起提交；重发、退图和换房不增加次数。
    public LocalAssetsSnapshot Complete(LocalAssetsSnapshot assets,LocalDungeonState run,string deathKey)
    {
        if(!run.DungeonCleared||run.Definition?.Aeterna!=this||run.ClearElapsedMilliseconds>Seconds*1000L)
            throw new InvalidDataException("Expedition victory is missing or late");
        var key=ClearPrefix+run.RunId.ToString("N");
        return LocalReceiptAdditions.Append(assets,new(key,deathKey,
            string.Create(CultureInfo.InvariantCulture,$"{Experience}|{Group}")));
    }
    public static (int Experience,int Group) Victory(string result)
    {
        var parts=result.Split('|');
        return (int.Parse(parts[0],CultureInfo.InvariantCulture),parts.Length>1?int.Parse(parts[1],CultureInfo.InvariantCulture):-1);
    }
}

public sealed record LocalAeternaTarget(int Group,int RequiredLevel,uint Dungeon,int Experience,uint Ticket,uint Cost,ImmutableArray<uint> Monsters);
/// <summary>一组刷新规则。Window 大于等于 0 时是困难首领，数值为 20 分钟倒计时的起点偏移（秒）。</summary>
public sealed record LocalAeternaSpawn(string Type,int Limit,int Minimum,int Maximum,int Window,ImmutableArray<LocalAeternaTarget> Pool);
public sealed record LocalAeternaPoint(int Id,int X,int Y,string Type,int Motion,int Npc=0)
{
    public LocalAeternaTarget? Target {get;init;}
    public int Spawn {get;init;}=-1;
    public int Started {get;init;}
}
public readonly record struct LocalAeternaRespawn(int Spawn,long Due);
public sealed record LocalAeternaField(byte Area,ImmutableArray<LocalAeternaPoint> Points,ImmutableArray<LocalAeternaSpawn> Spawns)
{
    public ImmutableArray<LocalAeternaRespawn> Pending {get;init;}=[];
    public LocalAeternaField Place(int spawn,long now)
    {
        var rule=Spawns[spawn];
        var free=Points.Where(p=>p.Type==rule.Type&&p.Target is null).ToArray();
        if(free.Length==0)return this;
        var point=free[Random.Shared.Next(free.Length)];
        return this with {Points=Points.Replace(point,point with
            {Target=rule.Pool[Random.Shared.Next(rule.Pool.Length)],Spawn=spawn,Started=(int)now})};
    }
    /// <summary>被挑战的怪物立即消失，过 [period] 随机秒数后由同一组规则补一只。</summary>
    public LocalAeternaField Consume(int id,long now)
    {
        if(Points.FirstOrDefault(p=>p.Id==id) is not {Target:not null} point)return this;
        var rule=Spawns[point.Spawn];
        return this with {Points=Points.Replace(point,point with {Target=null,Spawn=-1,Started=0}),
            Pending=Pending.Add(new(point.Spawn,now+Random.Shared.Next(rule.Minimum,rule.Maximum+1)))};
    }
    public LocalAeternaField Refresh(long now)
    {
        var due=Pending.Where(x=>x.Due<=now).ToArray();
        if(due.Length==0)return this;
        var next=this with {Pending=Pending.RemoveRange(due)};
        foreach(var row in due)next=next.Place(row.Spawn,now);
        return next;
    }
    // N2013 含空点（状态0）才能清除客户端此前显示的怪物。
    public byte[] Snapshot()
    {
        var data=new byte[8+41*Points.Length];
        void Put(int at,int value)=>BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at),value);
        Put(0,Area);Put(4,Points.Length);
        int offset=8;
        foreach(var point in Points)
        {
            // 状态 2 是对话 NPC，+12 改填 NPC 编号；它不能被挑战。
            bool npc=point.Target is null&&point.Npc>0;
            Put(offset,point.Id);Put(offset+4,-1);Put(offset+8,point.Target is not null?1:npc?2:0);
            Put(offset+12,point.Target?.Group??(npc?point.Npc:-1));
            if(point.Target is not null&&point.Motion>=0)Put(offset+17,point.Started);
            Put(offset+29,point.Target is not null||npc?point.Motion:-1);
            offset+=41;
        }
        return data;
    }
    // 典藏版取消困难首领空窗。N2014 的绝对时间仅控制客户端倒计时，不影响票价和战斗时限。
    public byte[]? HardNotice(long now)
    {
        int spawn=-1;
        for(int i=0;i<Spawns.Length;i++)if(Spawns[i].Window>=0)spawn=i;
        if(spawn<0)return null;
        var hard=Points.FirstOrDefault(p=>p.Spawn==spawn);
        int offset=Spawns[spawn].Window;
        var data=new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(data,Area);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4),hard?.Id??-1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8),hard?.Target!.Group??-1);
        if(hard is not null)BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12),checked((int)(((now-offset)/1200+1)*1200+offset)));
        return data;
    }
    public LocalAeternaPoint? Pick(int id,LocalCharacter c,byte level,out string denial)
    {
        denial="目标已变化，请重新选择怪物。";
        if(!LocalAeternaEncounter.Open(c)||c.Area!=Area)return null;
        var p=Points.SingleOrDefault(p=>p.Id==id);
        if(p?.Target is not {} target)return null;
        if(level<target.RequiredLevel)
        {
            denial=$"需要探险等级 {target.RequiredLevel} 级，当前 {level} 级。";
            return null;
        }
        if(p.Motion<0)
        {
            long dx=c.X-p.X,dy=(long)((c.Y-p.Y)/0.29);
            if(dx*dx+dy*dy>=40000)
            {
                denial="请靠近首领后再选择入场。";
                return null;
            }
        }
        return p;
    }
}
