// 典藏 1.7 FreshRoot/RoadRooms.Pvf.cs，dpl-road-2021-v1 的可独立战斗房及轮换。
namespace Serve100.Game;

// 2021 胆魄每档 22 个位置。房号和出场次序按活动 MAP，怪物只用内置活动清单，
// 不能让普通副本同名怪顶替活动怪。表内同时保留单人轮换和匹配各自的位置。
internal static class RoadRooms
{
    internal const uint Ozma=407004245, Astaroth=407004253;
    internal sealed record Room(uint Map,uint[] Monsters,string Name)
    {
        internal byte Kind=>Monsters[0] is Ozma or Astaroth?(byte)3:(byte)0;
    }

    private static readonly Room[] NormalPool=[
        new(400005679,[407004199],"囚途者梵塔"),
        new(400005680,[407004225],"欧涅诗·布莱克"),
        new(400005681,[407004200],"纯血者德斯佩罗"),
        new(400005682,[407004197],"绝望之泰玛特"),
        new(400005683,[407004193],"恐怖之阿斯特罗斯"),
        new(400005684,[407004201],"黑暗笼罩桀特"),
        new(400005685,[407004198],"纯血者狄摩尔"),
        new(400005686,[407004194],"毁灭之贝利亚斯"),
        new(400005687,[407004188],"饮血者清夜"),
        new(400005688,[407004242],"追随混沌的德斯佩罗"),
        new(400005689,[407004227],"疯狂黑暗桀特"),
        new(400005690,[407004228],"迫近的绝望之泰玛特"),
        new(400005691,[407004236],"副官雷奥尼特"),
        new(400005692,[407004238],"被混沌侵蚀的K"),
        new(400005693,[407004234],"毁灭之神卡赞"),
        new(400005694,[407004232],"毁灭征兆之贝利亚斯"),
        new(400005695,[407004233],"混沌死神梵塔"),
        new(400005696,[407004230],"手刃者斯卡坡"),
        new(400005697,[407004240],"追迹者德劳克"),
        new(400005698,[407004253,407004282],"黑色恐怖之阿斯特罗斯"),
        new(400005699,[407004244],"混沌居士清夜"),
        new(400005700,[407004245,407004249,407004247,407004251],"混沌之奥兹玛"),
    ];

    private static readonly Room[] TrialPool=[
        new(400005723,[407004223],"囚途者梵塔"),
        new(400005724,[407004225],"欧涅诗·布莱克"),
        new(400005725,[407004218],"纯血者德斯佩罗"),
        new(400005726,[407004216],"绝望之泰玛特"),
        new(400005727,[407004207],"恐怖之阿斯特罗斯"),
        new(400005728,[407004219],"黑暗笼罩桀特"),
        new(400005729,[407004198],"纯血者狄摩尔"),
        new(400005730,[407004213],"毁灭之贝利亚斯"),
        new(400005731,[407004208],"饮血者清夜"),
        new(400005732,[407004227],"疯狂黑暗桀特"),
        new(400005733,[407004283],"追随混沌的德斯佩罗"),
        new(400005734,[407004228],"迫近的绝望之泰玛特"),
        new(400005735,[407004236],"副官雷奥尼特"),
        new(400005736,[407004238],"被混沌侵蚀的K"),
        new(400005737,[407004234],"毁灭之神卡赞"),
        new(400005738,[407004230],"手刃者斯卡坡"),
        new(400005739,[407004240],"追迹者德劳克"),
        new(400005740,[407004233],"混沌死神梵塔"),
        new(400005741,[407004232],"毁灭征兆之贝利亚斯"),
        new(400005742,[407004244],"混沌居士清夜"),
        new(400005743,[407004253,407004282],"黑色恐怖之阿斯特罗斯"),
        new(400005744,[407004245,407004249,407004247,407004251],"混沌之奥兹玛"),
    ];

    // 每档各有 22 个历史位置；只把能独立完成的一批映射到活动专用地图。
    internal static readonly int[] Draft=[0,1,2,3,4,6,7,9,10,12,13,16,17,18];
    // 旧季 [fair random map index] 中的 734、738、742 均有本版引导单人房和专属地图。
    // 普通匹配没有这三张图；保留原名单编号，仅在试炼末尾补齐。
    private static readonly int[] TrialDraft=[..Draft,11,15,19];
    internal static int[] DraftFor(uint id)=>id==LocalRoad.Duel?TrialDraft:Draft;
    private static readonly int[] Standard=[0,1,2,6,3,10,12,4];
    // 旧 dpl.etc 的十期轮换后五期与前五期相同。保留可独立完成的原位；
    // 下架的 400003xxx、联动祭坛和卷屏战用原活动中同版有据的房间补足。
    private static readonly int[][] Weekly=[
        [7,0,2,6,11,1,18,4],
        [2,6,13,0,11,1,18,17],
        [12,6,16,2,1,9,10,4],
        [0,13,7,19,1,15,18,4],
        [0,1,3,2,7,11,18,4]
    ];
    internal static int Mode(uint id)=>id switch
    {
        LocalRoad.Solo=>4,LocalRoad.Duel=>5,
        >=LocalRoad.Easy and <=LocalRoad.Match=>(int)(id-LocalRoad.Easy),
        _=>throw new System.ArgumentOutOfRangeException(nameof(id))
    };
    internal static Room Pick(uint id,int index)
    {
        int mode=Mode(id);
        var original=mode>=4?TrialPool[index]:NormalPool[index];
        return original with {Map=(uint)(400005613+mode*22+index)};
    }
    internal static Room[] Line(uint id,int week,int[] choices)
    {
        int[] slots=id==LocalRoad.Solo?Weekly[week%Weekly.Length]:Standard;
        if(LocalRoad.Race(id))
        {
            // 这里收到的是八个已经确认的位置，不能再抽一次或替玩家补选。
            var remaining=new System.Collections.Generic.HashSet<int>(DraftFor(id));
            if(choices.Length!=8 || System.Array.Exists(choices,i=>!remaining.Remove(i)))
                throw new System.ArgumentException("匹配需要八个有效且不同的房间",nameof(choices));
            slots=choices;
        }
        var rooms=new Room[9];
        for(int i=0;i<8;i++)rooms[i]=Pick(id,slots[i]);
        rooms[8]=Pick(id,21);
        return rooms;
    }
}
