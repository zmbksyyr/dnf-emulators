using System;
using System.Buffers.Binary;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Game.SpecialDungeons;
namespace DNF115CN.Game.Protocol;

public static class Cn115CastleQuestEvents
{
    public static SpecialDungeonQuestProgress[] Plan(Cn115QuestRuntime runtime, CharacterRecord character, CastleRun run, PvfCastleCatalog.Cell cell, byte[] record, string key, byte serverGroup)
    {
        if(run.Position != cell || record.Length < 14 || record[13] is >= 5 and <= 9) return Array.Empty<SpecialDungeonQuestProgress>();
        var room=run.Profile.Profile.Rooms.Single(r=>CastleBattle.Cell(r)==cell);
        if(room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6)))) return Array.Empty<SpecialDungeonQuestProgress>();
        var context=new PvfQuestObjectives.Run(checked((int)run.Profile.Profile.Id),run.Difficulty,checked((int)room.Map.MapId));
        return runtime.SpecialEventPlan(character,context,BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)),key,run.RoomClear(cell),run.State==CastleRun.RunState.Succeeded,serverGroup);
    }
}
