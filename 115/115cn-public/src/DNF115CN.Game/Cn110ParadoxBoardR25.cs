using System;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ParadoxBoardR25
{
    private const string Root = "contents/2026/labyrinthofparadox/etc/";
    public const int Areas = 5, Cells = 7, Center = 3;

    private readonly (string Type, string Detail)[,,,] cells;
    private readonly byte[,,,] visualToLogical;
    private readonly byte[,,,] logicalToVisual;
    public int MainTickets { get; }
    public int SideTickets { get; }
    public int DiscoveryTickets { get; }
    public int RegionCount => cells.GetLength(0);

    public static Cn110ParadoxBoardR25 Load(PvfContentSource source) =>
        new(source.ReadCompiledTable(Root + "labyrinthparadox.ctp"),
            source.ReadCompiledTable(Root + "labyrinthparadoxboards.ctp"));

    public Cn110ParadoxBoardR25(PvfCompiledTable rules, PvfCompiledTable boards)
    {
        MainTickets = Number(rules.Named("[main stage ticket]").Single().Cells.Single());
        SideTickets = Number(rules.Named("[side stage ticket]").Single().Cells.Single());
        DiscoveryTickets = Number(rules.Named("[discovery ticket]").Single().Cells.Single());
        var regions = rules.Named("[region]").ToArray();
        var layouts = Children(boards, boards.Named("[region preset list]").Single(), "[region preset]");
        if (regions.Length == 0 || layouts.Length == 0 || layouts.Length % regions.Length != 0)
            throw new InvalidDataException("Inconsistent paradox board and stage catalogs");
        int presets = layouts.Length / regions.Length;
        cells = new (string,string)[regions.Length,presets,Areas,Cells];
        visualToLogical = new byte[regions.Length,presets,Areas,Cells];
        logicalToVisual = new byte[regions.Length,presets,Areas,Cells];
        var stageTypes = rules.Named("[stage type dungeon info]").Single().Cells.Chunk(2)
            .Select(x => (x[0].Text,x[1].Text)).ToHashSet();
        for (int r=0; r<regions.Length; r++)
        {
            RequireId(regions[r], r);
            var candidates = Children(rules, regions[r], "[preset]");
            if (candidates.Length != presets) throw new InvalidDataException("Incomplete region preset catalog");
            for (int p=0; p<presets; p++)
            {
                RequireId(candidates[p], p);
                var areas = Children(rules,candidates[p],"[area]");
                var positions = Children(boards,layouts[r*presets+p],"[area]");
                if (areas.Length != Areas || positions.Length != Areas) throw new InvalidDataException("Invalid area count");
                for (int a=0; a<Areas; a++)
                {
                    RequireId(areas[a],a);
                    // Authored X coordinates order the three left stages, central stage and three right stages.
                    var left = Coordinates(positions[a],"[left]",3);
                    var middle = Coordinates(positions[a],"[main]",1);
                    var right = Coordinates(positions[a],"[right]",3);
                    var x = left.Concat(middle).Concat(right).ToArray();
                    if (!x.SequenceEqual(x.Distinct().Order())) throw new InvalidDataException("Ambiguous stage adjacency");
                    string center = "MAIN_AREA_" + a;
                    if (!stageTypes.Contains(("MAIN",center))) throw new InvalidDataException("Missing center stage type");
                    cells[r,p,a,Center] = ("MAIN",center);
                    var stages = Children(rules,areas[a],"[sub stage]").Single().Cells;
                    if (stages.Length != 3*(Cells-1)) throw new InvalidDataException("Incomplete side stages");
                    var authored = stages.Chunk(3).ToArray();
                    foreach (var stage in authored)
                    {
                        int i=Number(stage[0]);
                        var type=stage[1].Text;
                        var detail=stage[2].Text;
                        if (i >= Cells || type == null || detail == null || cells[r,p,a,i].Type != null)
                            throw new InvalidDataException("Invalid side stage");
                        cells[r,p,a,i]=(type,detail);
                    }

                    // The side-stage rows are authored in screen order: the three
                    // [left] coordinates, followed by the three [right] coordinates.
                    // Their durable ids are not screen indexes (the CN board starts
                    // 2,1,0,MAIN,4,5,6).  Preserve both domains explicitly so native
                    // packets never mirror a revealed node or enter a different stage.
                    int[] visual = authored.Take(3).Select(row => Number(row[0]))
                        .Append(Center)
                        .Concat(authored.Skip(3).Select(row => Number(row[0]))).ToArray();
                    if (visual.Length != Cells || !visual.Order().SequenceEqual(Enumerable.Range(0,Cells)))
                        throw new InvalidDataException("Invalid paradox visual-to-logical mapping");
                    for (int v=0; v<Cells; v++)
                    {
                        int logical=visual[v];
                        visualToLogical[r,p,a,v]=checked((byte)logical);
                        logicalToVisual[r,p,a,logical]=checked((byte)v);
                    }
                }
            }
        }
        void RequireId(PvfCompiledRecord row,int expected)
        {
            if (Number(Children(rules,row,"[id]").Single().Cells.Single()) != expected)
                throw new InvalidDataException("Paradox stage index disagrees with its layout");
        }
        int[] Coordinates(PvfCompiledRecord area,string group,int n)
        {
            var coords = Children(boards,area,group).Single().Cells;
            if (coords.Length != 2*n) throw new InvalidDataException("Invalid stage positions");
            return coords.Chunk(2).Select(pair => Number(pair[0])).ToArray();
        }
    }

    private static PvfCompiledRecord[] Children(PvfCompiledTable table,PvfCompiledRecord parent,string tag) =>
        parent.References.Single(r => r.Name == tag).Records.Select(i => table.Records[checked((int)i)])
            .Where(r => r.Parent == parent.Index && r.Name == tag).ToArray();

    private static int Number(PvfCompiledCell value) =>
        value.Number is double d && d >= 0 && d <= int.MaxValue && d == Math.Truncate(d)
            ? (int)d : throw new InvalidDataException("Invalid paradox table integer");

    public int PresetCount(int region) => region >= 0 && region < RegionCount ? cells.GetLength(1) : 0;

    public (string Type,string Detail) Cell(int region,int preset,int area,int cell) => cells[region,preset,area,cell];

    public int LogicalCell(int region,int preset,int area,int visualCell)
    {
        ValidateCoordinate(region,preset,area,visualCell);
        return visualToLogical[region,preset,area,visualCell];
    }

    public int VisualCell(int region,int preset,int area,int logicalCell)
    {
        ValidateCoordinate(region,preset,area,logicalCell);
        return logicalToVisual[region,preset,area,logicalCell];
    }

    private void ValidateCoordinate(int region,int preset,int area,int cell)
    {
        if (region < 0 || region >= RegionCount || preset < 0 || preset >= PresetCount(region) ||
            area < 0 || area >= Areas || cell < 0 || cell >= Cells)
            throw new InvalidDataException("Invalid paradox board coordinate");
    }

    /// <summary>
    /// The five authored MAIN stages form one ordered spine.  Their map icons
    /// are all projected so the client can draw the route, but only the first
    /// uncleared centre is an admissible battle target.
    /// </summary>
    public static bool CanEnterCenter(int area,long cleared)
    {
        if (area is < 0 or >= Areas || (cleared & ~0x7ffffffffL) != 0)
            return false;
        for (int prior=0; prior<area; prior++)
            if ((cleared & (1L << (prior*Cells+Center))) == 0)
                return false;
        return (cleared & (1L << (area*Cells+Center))) == 0;
    }

    public bool CanDiscover(int region,int preset,int area,int cell,int visibleMask)
    {
        if (preset < 0 || preset >= PresetCount(region) || area < 0 || area >= Areas ||
            cell < 0 || cell >= Cells || cell == Center || (visibleMask & ~127) != 0) return false;
        int bit = 1 << cell;
        return (visibleMask & bit) == 0 && (visibleMask & ((bit << 1) | (bit >> 1))) != 0;
    }
}
