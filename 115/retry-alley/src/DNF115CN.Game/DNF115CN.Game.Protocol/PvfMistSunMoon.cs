#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// 56.2.17.0: eight sun moon entries; both mazes start at (0,0), with an empty first room.
// [SERVER_POLICY] Alternate the two PVF layouts in authored order. This freezes a route
// across loading, retries and process restart without deriving a variant from a client flag.
internal static class PvfMistSunMoon
{
    private static readonly int[] Doors={100003665,100003668,100003669,100003670,100003671,100003672,100003673,100003674};
    public static bool Known(int dungeon)=>Array.IndexOf(Doors,dungeon)>=0;
    public static int Maze(int dungeon)=>Known(dungeon)?Array.IndexOf(Doors,dungeon)%2:0;
    public static string? Actor(int dungeon)=>!Known(dungeon)?null:Maze(dungeon)==0?"rosalind":"savelli";
    public static bool Pair(string? type)=>type is "rosalind" or "savelli";
    public static bool OwnsRooms(string? type)=>type=="fors" || Pair(type);
    public static int ActorRoom(string? type)=>Pair(type)?1:0;
    public static bool Authored(PvfModernRaidCatalog.Phase phase)=>phase.RaidId==11 &&
        phase.Dungeons.Where(d=>d.Type=="sun moon").Select(d=>d.Index).SequenceEqual(Doors) &&
        phase.Dungeons.Where(d=>d.Type=="sun moon").All(d=>d.PartyMax==1 && d.InitialState=="hide");
    public static bool Matches(int dungeon,string? type,BakalBattleCn115.Monster actor)=>
        Pair(type) && type==Actor(dungeon) && actor.Code==(type=="rosalind"?109016291u:109016290u) &&
        actor is { X:-1,Y:-1,Rank:3,Level:1,SpawnX:793,SpawnY:337 };
    public static bool ValidRoom(int dungeon,int room,StartMapCn115.Body map,int maze)=>
        Known(dungeon) && maze is 0 or 1 && room is 0 or 1 && map.Prefix.Length>=2 &&
        map.Prefix[0]==room && map.Prefix[1]==0 && map.Records.Length==0 && map.MapId==100010499+2*maze+room;

    public static QuestAdventureProfile Bind(PvfGameContent content,PvfModernRaidCatalog.Entry rule,QuestAdventureProfile profile,int maze)
    {
        int id=checked((int)profile.Id);
        if(!Known(id))return profile;
        if(rule.Id!=11 || !rule.Phases.Concat(rule.HardPhases).All(Authored) || !profile.UsesGraph || profile.Rooms.Length!=2 ||
           !ValidRoom(id,0,profile.Rooms[0].Map,maze) || !ValidRoom(id,1,profile.Rooms[1].Map,maze))
            throw new InvalidDataException("Mist door does not match its admitted PVF room pair");
        var tokens=content.Source.Read(content.Documents.Resolve("dungeon",content.Documents.Index("dungeon")[id])).ToArray();
        var warps=PvfAdventureBuilder.Warps(tokens);
        var preload=PvfSpecialFields.Blocks(tokens,"preload monster").Single().Where(t=>t.IsInteger).Select(t=>t.Bits);
        if(warps.Length!=2 || !warps.ToHashSet().SetEquals(new[]{(0,0,1,0),(1,0,0,0)}) ||
           !preload.SequenceEqual(new[]{109016290,1,109016291,1}))
            throw new InvalidDataException("Mist door requires both authored warp directions and both preload entries");
        // The two warp clauses follow the last maze in the DGN and apply to both layouts.
        return profile with {Rooms=profile.Rooms.Select((room,i)=>room with {
            WarpTargets=warps.Where(p=>p.Item1==i && p.Item2==0).Select(p=>new[]{p.Item3,p.Item4}).ToArray()
        }).ToArray()};
    }
}
