namespace Serve100.Game;

// FreshRoot QuestObjectives.MatchesTarget uses one row for dungeon, minimum
// difficulty, enemy kind and monster filter. Decode PVF row widths in one place.
internal readonly record struct LocalQuestHuntTarget(int Dungeon,int Minimum,int Code,int Kind,uint Count)
{
    public static int Rows(LocalQuestDefinition quest)=>quest.Kind switch
    {
        LocalQuestKind.HuntMonster=>quest.Data.Length/4,
        LocalQuestKind.HuntEnemy=>quest.Data.Length/5,
        _=>0
    };

    public static LocalQuestHuntTarget Read(LocalQuestDefinition quest,int index)
    {
        int width=quest.Kind==LocalQuestKind.HuntEnemy?5:4;
        var row=quest.Data.AsSpan(index*width,width);
        return new(row[0],row[1],row[2],width==5?row[3]:1,checked((uint)row[^1]));
    }

    public bool AppliesTo(uint dungeon,int difficulty)
        =>(Dungeon==-1||Dungeon==dungeon)&&LocalQuestDrops.MeetsDifficulty(Minimum,difficulty);

    public bool MatchesReceipt(uint dungeon,byte? difficulty)
        =>difficulty.HasValue?AppliesTo(dungeon,difficulty.Value)
            :Minimum==-1&&(Dungeon==-1||Dungeon==dungeon);

    public static IEnumerable<LocalQuestHuntTarget> All(LocalQuestDefinition quest)
    {
        for(int i=0;i<Rows(quest);i++)yield return Read(quest,i);
    }

    public bool Matches(LocalQuestDungeonEvent e)
        =>Kind==e.MonsterKind&&AppliesTo((uint)e.Dungeon,e.Difficulty)&&e.MonsterCode>0&&Code switch
        {
            -1 or -5=>true,
            -2=>e.Named,
            -3=>e.Boss,
            _=>Code==e.MonsterCode
        };
}
