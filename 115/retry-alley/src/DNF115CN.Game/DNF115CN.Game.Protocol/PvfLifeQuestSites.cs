using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// A separate set of hand-in sites. Buildings in a private life town are not
// static [NPC] spawns, and two house residents have the very same fallback [pos].
public sealed record PvfLifeQuestSite(int Npc, int Town, int Area, int MinimumLevel, int X, int Y, string Anchor);

internal static class PvfLifeQuestSites
{
    private const string Prefix = "contents/2022/dungeonandlife/town/";
    public static PvfLifeQuestSite[] Read(PvfContentSource source, int town, int area, int minimumLevel)
    {
        string townPath = Prefix + "dungeonandlifetown.cos";
        string buildingPath = Prefix + "building.cos";
        if (!source.Contains(townPath) || !source.Contains(buildingPath)) return [];
        var layout = source.Read(townPath);
        var buildings = source.Read(buildingPath);
        var grid = PvfSpecialFields.Integers(layout, "grid info");
        var lots = PvfSpecialFields.Field(buildings, "prebuild");
        if (grid.Length != 9 || grid[2] <= 0 || grid[3] <= 0 || grid[4] <= 0 || grid[5] <= 0 || lots.Count % 3 != 0)
            throw new InvalidDataException("Unexpected life town grid");
        var sites = new List<PvfLifeQuestSite>();
        foreach (var npc in PvfSpecialFields.Blocks(layout, "npc"))
        {
            int id = PvfSpecialFields.Integer(npc, "npc index");
            if (id is not (400001303 or 400001304 or 400001369)) continue;
            if (id == 400001369 && PvfSpecialFields.Integer(npc, "is irregular") == 1)
            {
                int[] pos = PvfSpecialFields.Integers(npc, "pos");
                if (pos.Length != 2) throw new InvalidDataException("Missing life visitor position");
                // [SERVER_POLICY] Keep this quest recipient available independently of a dated visit.
                sites.Add(new(id,town,area,minimumLevel,pos[0],pos[1],"visitor"));
                continue;
            }
            if (PvfSpecialFields.OptionalInteger(npc,"have a building") != 1) continue;
            string house = id == 400001303 ? "bb house" : "celyn house";
            int slot = Enumerable.Range(0,lots.Count / 3).Select(i => i * 3).Single(i => lots[i].Text == house);
            int column = lots[slot+1].Bits, row = lots[slot+2].Bits;
            if (!lots[slot+1].IsInteger || !lots[slot+2].IsInteger || (uint)column >= grid[2] || (uint)row >= grid[3])
                throw new InvalidDataException("Invalid life building lot");
            var building = PvfSpecialFields.Blocks(buildings,"building info").Single(b => PvfSpecialFields.Text(b,"type") == house);
            var level = PvfSpecialFields.Blocks(building,"build up").Single(b => PvfSpecialFields.Integer(b,"level") == 1);
            var view = PvfSpecialFields.Field(level,"outlook info");
            int anchor = Enumerable.Range(0,Math.Max(0,view.Count-3)).Single(i => view[i].Text == "npc" && view[i+1].IsInteger && view[i+1].Bits == id);
            if (!view[anchor+2].IsInteger || !view[anchor+3].IsInteger) throw new InvalidDataException("Invalid life NPC offset");
            // [SERVER_POLICY] Default single-player layout, not a claim about moved player buildings.
            int x = checked(grid[0] + column * grid[4] + view[anchor+2].Bits);
            int y = checked(grid[1] + row * grid[5] + view[anchor+3].Bits);
            sites.Add(new(id,town,area,minimumLevel,x,y,house));
        }
        if (!sites.Select(s => s.Npc).Order().SequenceEqual(new[]{400001303,400001304,400001369}) ||
            sites.Select(s => (s.X,s.Y)).Distinct().Count() != sites.Count)
            throw new InvalidDataException("Missing or ambiguous life quest sites");
        return sites.ToArray();
    }
}
