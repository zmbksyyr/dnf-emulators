using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

// 云珂的 8720 只在电影切换后的第二张地图击杀或销毁首领。第一张空场景不能作为清图依据。
public static class LocalWeiyangStory
{
    public const uint Dungeon=400000186;
    public const ushort Quest=8720;
    public const string QuestHash="320B674A3A3215E82F5824DDF72BB564A36CFD0C1E1CCD0E11AA0A48976B5D40";
    public static bool Layer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:Dungeon,MazeIndex:0,Difficulty:1,BossX:6,BossY:1}
            &&definition.QuestConnections.SetEquals([Quest])
            &&room is {MapId:400000709,X:6,Y:1,Monsters.Length:0,Companions.Length:0,MapAliases.Count:0}
            &&room.CinematicLayer is {MapId:400000708,X:6,Y:1,Monsters.Length:1,Companions.Length:0,CinematicDestroys.Length:1} layer
            &&layer.Monsters[0] is {Code:407000676,Level:95,Type:3,Dummy:false,BlocksRoom:true,AiScriptIndex:null}
            &&layer.CinematicDestroys[0] is {Index:0,Movie:400000065,TriggerIndex:null};

    // 233256:957 的 C39 是单人实战击杀，后一帧为真实 C117。不能用零行的普通
    // owner 报告代替伤害行，也不能把旧电影 DESTROY 当成有经验和掉落的击杀。
    public static bool PlayerKill(LocalDungeonDeathCommand report,ushort player)
    {
        if(report.GmAuthorized||player is 0 or ushort.MaxValue||report.ReportedOwnerKey!=player
            ||!LocalDungeonCombatRules.BodyMatches(report)||report.CompleteBody[30]!=1)return false;
        var row=report.CompleteBody.AsSpan()[31..];
        return BinaryPrimitives.ReadUInt16LittleEndian(row)==0x0111
            &&BinaryPrimitives.ReadUInt16LittleEndian(row[2..])==player
            &&BinaryPrimitives.ReadUInt64LittleEndian(row[4..])>0
            &&BinaryPrimitives.ReadUInt16LittleEndian(row[12..])>0&&report.CompleteBody[82]==0;
    }

    /// <summary>首领死亡入库后服务端自己提交的 39 字节确认；客户端不一定会发 C117。</summary>
    public static ImmutableArray<byte> Confirmation(ushort player,ushort actor)
    {
        var body=new byte[39];
        BinaryPrimitives.WriteUInt16LittleEndian(body,player);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),actor);
        return body.ToImmutableArray();
    }

    public static bool Active(LocalCharacter character,ILocalQuestCatalog quests)
        =>quests.Get(Quest) is {Hash:QuestHash,Kind:LocalQuestKind.ClearMap} quest
            &&quest.DestinationDungeons.Contains((int)Dungeon)
            &&character.Gameplay.Quests.Cleared.GetValueOrDefault(Quest)==0
            &&LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,quests)
            &&character.Gameplay.Quests.Active[Quest].Remaining is [1];
}
