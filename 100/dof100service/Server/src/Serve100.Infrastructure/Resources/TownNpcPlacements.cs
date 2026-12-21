using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Only explicit, unconditional five-token MapScript NPC placements.</summary>
internal static class TownNpcPlacements
{
    internal const string Quest3162NpcPath = "npc/rothon.npc";
    internal const string HiddenNpcPath = "etc/hiddenNpc.etc";
    // This narrow quest support does not claim to interpret arbitrary NPC
    // upgrade/visibility policies. Changed NPC scripts require new evidence.
    internal const string Quest3162NpcHash = "029A698EA133C1A2328B894A9D7053383EAF72966FAD42730DE73970B4E2E933";
    internal sealed record Placement(uint Id, ushort X, ushort Y);
    internal const string SeriaRoomMap="map/cataclysm/town/elvengard/new_seria_room.map";
    private const string SeriaImport="map/common/gate_seria.map";
    private const string SeriaResourceImport="map/common/(r)gate_seria.map";
    internal const string SeriaResourceHash="75B9C318A530F039632B7549A867FB37B7ACAAC110EF1C6D03ABA594FD8B0C0F";
    internal sealed record CommercePlacement(ImmutableArray<Placement> Npcs,string ResourceHash,ImmutableArray<uint> SignedYActors);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    internal static ImmutableArray<Placement> Read(string text)
    {
        if (text.Length > 1024 * 1024) throw new InvalidDataException("Town NPC text exceeds its parser budget");
        var tokens = Regex.Matches(text, @"`[^`]*`|\[[^\]\r\n]+\]|[^\s]+", RegexOptions.CultureInvariant, Timeout)
            .Select(row => row.Value).ToArray();
        bool Tag(string token) => token.StartsWith('[') && token.EndsWith(']');
        var closing = tokens.Where(token => token.StartsWith("[/", StringComparison.Ordinal) && Tag(token))
            .Select(token => token[2..^1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var enclosing = new List<string>();
        var result = ImmutableArray.CreateBuilder<Placement>();
        bool invalidScope = false;
        for (int at = 0; at < tokens.Length; at++)
        {
            string token = tokens[at];
            if (token.Equals("[NPC]", StringComparison.OrdinalIgnoreCase))
            {
                int end = Array.FindIndex(tokens, at + 1, value => value.Equals("[/NPC]", StringComparison.OrdinalIgnoreCase));
                if (end < 0) return [];
                if (enclosing.Count == 0 && !invalidScope)
                {
                    // Conditions or unknown extensions invalidate this block;
                    // they are never stripped to turn a conditional NPC into an unconditional one.
                    var rows = ImmutableArray.CreateBuilder<Placement>();
                    bool valid = (end - at - 1) % 5 == 0;
                    for (int row = at + 1; valid && row < end; row += 5)
                    {
                        short x = 0, y = 0;
                        valid = uint.TryParse(tokens[row], NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id != 0
                            && tokens[row + 1] is "`[left]`" or "`[right]`"
                            && short.TryParse(tokens[row + 2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out x)
                            && short.TryParse(tokens[row + 3], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out y)
                            && int.TryParse(tokens[row + 4], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
                        // Off-screen actors must neither erase valid neighbours
                        // nor acquire eligibility at an unrepresentable position.
                        if (valid && x >= 0 && y >= 0) rows.Add(new(id, (ushort)x, (ushort)y));
                    }
                    if (valid) result.AddRange(rows);
                }
                at = end;
                continue;
            }
            if (!Tag(token)) continue;
            string name = token[1..^1];
            if (name.StartsWith('/'))
            {
                if (name.Equals("/NPC", StringComparison.OrdinalIgnoreCase)) return [];
                if (enclosing.Count == 0 || !enclosing[^1].Equals(name[1..], StringComparison.OrdinalIgnoreCase)) invalidScope = true;
                else enclosing.RemoveAt(enclosing.Count - 1);
            }
            else if (closing.Contains(name)) enclosing.Add(name);
        }
        return result.ToImmutable();
    }

    // Regional inn maps import the same merchant roster. Only the commerce
    // directory follows this reference, without changing roads or NPC ranges.
    internal static bool IsSeriaTownImport(string path,string text)
        =>path.StartsWith("map/",StringComparison.OrdinalIgnoreCase)
            &&path.Contains("/town/",StringComparison.OrdinalIgnoreCase)
            &&path.EndsWith(".map",StringComparison.OrdinalIgnoreCase)
            &&!path.Contains("..",StringComparison.Ordinal)
            &&Regex.IsMatch(text,@"(?im)^\[import script\]\s*`Common/Gate_Seria\.map`\s*$",RegexOptions.CultureInvariant,Timeout);
    internal static CommercePlacement ReadSeriaCommerce(string path,string text,string hash,
        Func<string,(string Text,string Hash)?> readImport)
    {
        if(text.Length>1024*1024||!IsSeriaTownImport(path,text))
            throw new InvalidDataException("Seria commerce import source is outside its confirmed scope");
        var script=new GiftResourceScript(text);RequireUnconditional(script);
        var imports=script.Fields.Where(f=>f.Name.Equals("import script",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(imports.Length!=1||!imports[0].Value.Equals("`Common/Gate_Seria.map`",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Seria commerce requires its single confirmed import");
        // Native resolver evidence: literal first, then its (r) resource member.
        // A missing or changed resource never falls through to the different (f) scene.
        string dependency=SeriaImport;var imported=readImport(dependency);
        if(imported is null){dependency=SeriaResourceImport;imported=readImport(dependency);}
        if(imported is not {} resource)throw new FileNotFoundException("Seria commerce import is unavailable",dependency);
        if(hash.Length!=64||!hash.All(Uri.IsHexDigit)||!ResourcePins.Matches(resource.Hash,SeriaResourceHash,dependency)
            ||Encoding.UTF8.GetByteCount(text)+Encoding.UTF8.GetByteCount(resource.Text)>1024*1024)
            throw new InvalidDataException("Seria commerce dependency hash or combined byte budget is invalid");
        var importedScript=new GiftResourceScript(resource.Text);RequireUnconditional(importedScript);
        if(importedScript.Fields.Any(f=>f.Name.Equals("import script",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Seria commerce import is cyclic or exceeds its one-dependency depth");
        var blocks=importedScript.Fields.Where(f=>f.Name.Equals("NPC",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(blocks.Length!=1)throw new InvalidDataException("Seria resource requires one frozen NPC block");
        var tokens=Regex.Matches(blocks[0].Value,@"`[^`]*`|[^\s]+",RegexOptions.CultureInvariant,Timeout).Select(m=>m.Value).ToArray();
        if(tokens.Length%5!=0)throw new InvalidDataException("Seria imported NPC rows have an unsupported shape");
        var seria=new List<Placement>();
        var signedY=new List<uint>();
        for(int at=0;at<tokens.Length;at+=5)
        {
            if(!uint.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id==0
                ||tokens[at+1] is not ("`[left]`" or "`[right]`")
                ||!short.TryParse(tokens[at+2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out short x)
                ||!short.TryParse(tokens[at+3],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out short y)
                ||!int.TryParse(tokens[at+4],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
                throw new InvalidDataException("Seria imported NPC row has an unsupported condition or coordinate");
            if(id==2&&(x!=455||y!=125))
                throw new InvalidDataException("Seria resource NPC2 differs from its frozen placement");
            // The room uses negative Y for interactive event NPCs (Randy is at 180,-38).
            // Keep these IDs for the shop-role lookup without inventing unsigned coordinates.
            if(x>=0&&y>=0)
            {
                seria.Add(new(id,(ushort)x,(ushort)y));
            }
            else if(x>=0)signedY.Add(id);
        }
        if(seria.Count+signedY.Count==0)throw new InvalidDataException("Seria imported NPC placements are absent");
        ImmutableArray<Placement> npcs=seria.ToImmutableArray();
        // Imports are visited first. A later main-map NPC block replaces the
        // imported set, including an explicit empty block; never union them.
        foreach(var local in script.Fields.Where(f=>f.Name.Equals("NPC",StringComparison.OrdinalIgnoreCase)))
        {
            npcs=Read("[NPC]\n"+local.Value+"\n[/NPC]\n");
            signedY.Clear();
        }
        string combined=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            path.ToLowerInvariant()+"\n"+hash+"\n"+dependency+"\n"+resource.Hash)));
        return new(npcs,combined,[..signedY]);
    }

    private static void RequireUnconditional(GiftResourceScript script)
    {
        var paired=script.Fields.Where(f=>f.Name.StartsWith('/')).Select(f=>f.Name[1..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scope=new Stack<string>();
        foreach(var field in script.Fields)
        {
            string name=field.Name;
            if(name.StartsWith('/'))
            {
                if(scope.Count==0||!scope.Pop().Equals(name[1..],StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Seria map has an unmatched block scope");
                continue;
            }
            if(scope.Any(s=>s.Equals("NPC",StringComparison.OrdinalIgnoreCase))
                ||(name.Equals("NPC",StringComparison.OrdinalIgnoreCase)||name.Equals("import script",StringComparison.OrdinalIgnoreCase))&&scope.Count!=0
                ||name.Equals("condition",StringComparison.OrdinalIgnoreCase)&&!paired.Contains(name))
                throw new InvalidDataException("Seria map contains conditional NPCs, nested imports or unknown scope");
            if(paired.Contains(name))scope.Push(name);
        }
        if(scope.Count!=0)throw new InvalidDataException("Seria map has an incomplete block scope");
    }

    internal static void ValidateQuest3162Visibility(string hiddenText, string npcText, string npcHash)
        => ValidateVisibility(hiddenText, npcText, npcHash, 13, Quest3162NpcHash);

    internal static void ValidateVisibility(string hiddenText, string npcText, string npcHash, uint npcId, string expectedHash)
    {
        if (hiddenText.Length > 1024 * 1024 || npcText.Length > 1024 * 1024)
            throw new InvalidDataException("NPC range visibility text exceeds its parser budget");
        var hidden = Regex.Match(hiddenText,
            @"\A\s*\[hidden npc\]\s*(?<ids>.*?)\s*\[/hidden npc\]\s*\[npc visibility quest sequence\]\s*(?<sequence>.*?)\s*\[/npc visibility quest sequence\]\s*\z",
            RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        if (!hidden.Success) throw new InvalidDataException("NPC range hidden-NPC declarations have unsupported boundaries or fields");
        var ids = LocalGameplayResourceText.Integers(hidden.Groups["ids"].Value);
        var sequence = LocalGameplayResourceText.Integers(hidden.Groups["sequence"].Value);
        if (ids.Any(id => id <= 0) || sequence.Length % 3 != 0
            || sequence.Chunk(3).Any(row => row[0] is <= 0 or >= 30000 || row[1] is <= 0 or >= 30000 || row[2] is <= 0 or > 255))
            throw new InvalidDataException("NPC range hidden-NPC list or visibility sequence is malformed");
        if (ids.Contains(checked((int)npcId))) throw new InvalidDataException($"NPC range target {npcId} is hidden by the resource default");
        if (sequence.Contains(checked((int)npcId))) throw new InvalidDataException($"NPC range target {npcId} participates in an unsupported visibility sequence");
        // Route the whole-file pin through Resources:StrictContentPins. A direct
        // comparison ignored the relaxed deployment and broke mainline quests
        // 3162/3224/3281/3672; the structural visibility checks always apply.
        if (!Serve100.Game.ResourcePins.Matches(npcHash, expectedHash, $"npc{npcId}") || string.IsNullOrWhiteSpace(npcText)
            || Regex.IsMatch(npcText, @"^[ \t]*\[/?upgrade\]", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout))
            throw new InvalidDataException($"NPC range target {npcId} upgrade/visibility script differs from the confirmed resource");
    }

    internal static LocalQuestNpcRangeTarget FreezeQuest3162Target(string townText, string townHash,
        Func<string, (string Text, string Hash)> readMap)
        => FreezeTarget(townText, townHash, readMap, 13, 40, 3);

    internal static LocalQuestNpcRangeTarget FreezeTarget(string townText, string townHash,
        Func<string, (string Text, string Hash)> readMap, uint npcId, ushort town, ushort area)
    {
        if (townText.Length > 1024 * 1024) throw new InvalidDataException("NPC range town text exceeds its parser budget");
        var areas = Regex.Matches(townText, @"^[ \t]*\[area\]\s*(.*?)^[ \t]*\[/area\]",
            RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        var selected = areas.Select(match => match.Groups[1].Value).Where(body =>
            Regex.IsMatch(body, @"\A\s*" + area.ToString(CultureInfo.InvariantCulture) + @"\s", RegexOptions.CultureInvariant, Timeout)).ToArray();
        if (selected.Length != 1 || Regex.IsMatch(selected[0], @"^[ \t]*\[/?area\]", RegexOptions.Multiline | RegexOptions.IgnoreCase, Timeout))
            throw new InvalidDataException($"NPC range requires one complete town{town} area{area} declaration");
        var header = Regex.Match(selected[0], @"\A\s*" + area.ToString(CultureInfo.InvariantCulture) + @"\s+`([^`]+\.map)`(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        if (!header.Success) throw new InvalidDataException($"NPC range town{town} area{area} has no valid base-map reference");
        string path = LocalGameplayResourceText.Path(header.Groups[1].Value, "map");
        var map = readMap(path);
        var placements = Read(map.Text).Where(npc => npc.Id == npcId).ToArray();
        if (placements.Length != 1) throw new InvalidDataException($"NPC range town{town} area{area} requires one unconditional NPC{npcId} placement");
        var target = placements[0];
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{town}/{area}\n{townHash}\n{path.ToLowerInvariant()}\n{map.Hash}")));
        return new(npcId, town, area, target.X, target.Y, hash);
    }
}
