using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public sealed record LocalAeternaEncounter(byte Area,int Point,int Group,uint Dungeon,int Experience,int Seconds)
{
    public const ushort Town=47;
    public const ushort Quest=8751;
    public const string ClearPrefix="aeterna:clear:";
    public static bool Open(LocalCharacter c)=>c is {Town:Town,Level:>=100,Gameplay.Initialized:true}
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
        return assets with {Receipts=assets.Receipts.Add(key,new(key,deathKey,Experience.ToString(CultureInfo.InvariantCulture)))};
    }
    public static (byte Level,int Experience) Progress(LocalAssetsSnapshot assets,ImmutableArray<int> required)
    {
        long exp=assets.Receipts.Values.Where(x=>x.Key.StartsWith(ClearPrefix,StringComparison.Ordinal))
            .Sum(x=>long.Parse(x.Result,CultureInfo.InvariantCulture));
        byte level=1;
        while(level<required.Length-1&&exp>=required[level+1])exp-=required[++level];
        return (level,level==required.Length-1?0:checked((int)exp));
    }
}

public sealed record LocalAeternaPoint(int Id,int X,int Y,int Motion,int Group,int RequiredLevel,uint Dungeon,int Experience,
    uint Ticket,uint Cost,ImmutableArray<uint> Monsters,int HardWindowOffset=-1);
public sealed record LocalAeternaField(byte Area,ImmutableArray<LocalAeternaPoint> Points,int Started)
{
    // N2013 含空点（状态0）才能清除客户端此前显示的怪物。
    public byte[] Snapshot(int consumed=-1)
    {
        var data=new byte[8+41*Points.Length];
        void Put(int at,int value)=>BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at),value);
        Put(0,Area);Put(4,Points.Length);
        int offset=8;
        foreach(var point in Points)
        {
            bool alive=point.Group>=0&&point.Id!=consumed;
            Put(offset,point.Id);Put(offset+4,-1);Put(offset+8,alive?1:0);Put(offset+12,alive?point.Group:-1);
            if(alive&&point.Motion>=0)Put(offset+17,Started);
            Put(offset+29,alive?point.Motion:-1);
            offset+=41;
        }
        return data;
    }
    // 典藏版取消困难首领空窗。N2014 的绝对时间仅控制客户端倒计时，不影响票价和战斗时限。
    public byte[]? HardNotice(int consumed=-1)
    {
        if(Points.FirstOrDefault(p=>p.HardWindowOffset>=0) is not {} hard)return null;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int until=checked((int)(((now-hard.HardWindowOffset)/1200+1)*1200+hard.HardWindowOffset));
        var data=new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(data,Area);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4),hard.Id==consumed?-1:hard.Id);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8),hard.Id==consumed?-1:hard.Group);
        if(hard.Id!=consumed)BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12),until);
        return data;
    }
    public LocalAeternaPoint? Pick(int id,LocalCharacter c,byte level)
    {
        if(!LocalAeternaEncounter.Open(c)||c.Area!=Area)return null;
        var p=Points.SingleOrDefault(p=>p.Id==id);
        if(p is null||p.Group<0||level<p.RequiredLevel)return null;
        if(p.Motion<0)
        {
            long dx=c.X-p.X,dy=(long)((c.Y-p.Y)/0.29);
            if(dx*dx+dy*dy>=40000)return null;
        }
        return p;
    }
}
