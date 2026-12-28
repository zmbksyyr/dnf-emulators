namespace Serve100.Game;

public readonly record struct LocalHarlemDaily(long Day,int Weekday,int Assault,int Hidden,int Dawn,int Extra)
{
    // etc/dungeonetc/assaultmodedungeoninfo.etc. Sunday is slot zero.
    private static readonly uint[] Missions=[7328,7330,7332,7334,7336];
    private static readonly uint[] Secret=[7326,7320,7321,7323,7324,7325,7326];
    public static bool Mission(uint dungeon)=>Missions.Contains(dungeon)||Secret.Contains(dungeon);
    public static LocalHarlemDaily Read(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        long day=LocalProgressionRules.DayKey(now);
        int Count(uint id)=>assets.Receipts.Keys.Count(k=>k.StartsWith($"rift-entry:v1:{id}:{day}:",StringComparison.Ordinal));
        return new(day,(int)now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DayOfWeek,
            Count(7300),Count(7327),Count(530),LocalDungeonEntryMaterials.DaybreakExtra(assets,now));
    }
    public uint Choose(uint parent,int choice)=>parent switch
    {
        7300 when Assault<3||LocalPlayPolicy.Current.UnlimitedEntries=>Missions[choice%Missions.Length],
        7327 when Assault>=3&&(Hidden==0||LocalPlayPolicy.Current.UnlimitedEntries)=>Secret[Weekday],
        _=>0
    };
    public LocalRewardReceipt? Admission(LocalDungeonDefinition map)
    {
        bool normal=Missions.Contains(map.Id);
        uint parent=normal?7300u:7327u;
        uint target=Choose(parent,0);
        if(target==0||!normal&&target!=map.Id)return null;
        return new($"rift-entry:v1:{parent}:{Day}:{(normal?Assault:Hidden)+1}",map.ResourceHash,"admitted");
    }
}
