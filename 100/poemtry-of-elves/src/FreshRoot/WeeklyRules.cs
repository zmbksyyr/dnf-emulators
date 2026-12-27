// 仅原始字段。周任务按 0914 版，优享礼遇按 chn_privilegeservice.etc 当前季。
namespace FreshRoot;

internal static class WeeklyRules
{
    internal sealed record Award(int Threshold,int Item,int Count);
    internal sealed record WeeklyMission(int Id,string Kind,int Goal,int Points,uint[] Ids);
    internal static readonly WeeklyMission[] WeeklyMissions =
    [
        new(1,"special dungeon reward",12,20,[100000002,100000176,100000177,100000178,100000179,100000180,100000181,100000522,100000523,100000524,100000525]),
        new(2,"dungeon clear",2,20,[8523,5416,5436,5422,100002670,400000389,100000007,100000213,100002669,100000386,100000381,100002668,100000521,100000526,100000527,100002663]),
        new(3,"raid clear",2,30,[2,3,6,7]),
        new(4,"proper dungeon clear",22,20,[]),
        new(5,"dungeon clear",10,30,[100000214,100000212,100000215,100000199,100000209,100000210,100000211]),
        new(6,"dungeon type clear",20,30,[]),
        new(7,"curse of bloody fruit clear",1,35,[9739,9740,9741,9742,9743,9744,9745,9746,9747,9748,9749,100000630,100000631,100000632,100000633,100000634,100000635,100000636,100000637,100000638,100000639]),
        new(8,"daily login",3,20,[]),
    ];
    internal static readonly Award[] WeeklyPoints = [new(20,490023457,1), new(40,490023456,1), new(60,490023458,1), new(80,490023455,1), new(100,490023459,1)];
    // chn_weeklymissionrenewal and its 210914 weeklymission ui, frames 11-13.
    internal const int WeeklyCharacterCap = 3;
    internal const int WeeklyPointCap = 100;
}
