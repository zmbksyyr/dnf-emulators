using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using DNF115CN.Persistence;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class PvfPackageMetadata
{
	private static readonly HashSet<string> Sections = new HashSet<string>(StringComparer.Ordinal)
	{
		"[check inven slot]", "[icon marks]", "[booster info]", "[etc]", "[stackable]", "[equipment]", "[creature]", "[emblem]", "[enchant card]", "[hide booster info]",
		"[impossible contents]", "[action usable place]", "[booster category num]", "[booster selection num]", "[booster select category]", "[booster category name]", "[avatar]", "[special avatar]", "[default select auto job and growType]", "[cera]",
		"[grow type]", "[charactor]", "[booster]", "[fatiguetime monthly delete]", "[trade limit]", "[trade only auction]", "[need material]", "[purchase limit]", "[daily purchase limit]", "[trade limit max]",
		"[buy confirm message index]", "[buy confirm input message index]", "[npc gift disallowance]", "[item category]", "[suitable job]", "[avatar package preview info]", "[item info to show together]", "[detail explain for stackable]", "[default select auto growType]", "[booster auto select second category by growtype]",
		"[usable expired item]", "[booster category name renewal]", "[default select]", "[recommend]", "[emblem list]", "[booster material]", "[booster equipment grade]"
	};

	public static string[] Unhandled(PvfConsumableRules.Rule rule)
	{
		return rule.UnhandledSections.Where((string section) => !Sections.Contains(section)).ToArray();
	}
    // [SERVER_POLICY] CN115SoulBoxMetadataV1 accepts these two pinned soul boxes.
    // Confirmation text and the pinned drop animation remain client presentation.
    private static string[] SoulBoxPresentation(PvfConsumableRules.Rule rule, PvfContentRecord source, string[] remaining)
    {
        bool known = source.Id switch
        {
            10362399 => source.Path == "stackable/10362001/10362399.stk",
            10415192 => source.Path == "stackable/10415001/10415192.stk",
            _ => false
        };
        if (!known || rule.Item != source.Id || rule.Type != "[booster]") return remaining;
        const string promptTag = "[open confirm window on use]";
        const string animationTag = "[item drop effect]";
        if (source.Sections.TryGetProperty(promptTag, out var prompt))
        {
            if (prompt.ValueKind != JsonValueKind.Array || prompt.GetArrayLength() != 1
                || prompt[0].ValueKind != JsonValueKind.Array || prompt[0].GetArrayLength() != 1
                || prompt[0][0].ValueKind != JsonValueKind.String
                || prompt[0][0].GetString() != $"<13::confirm_{source.Id}>")
                throw new InvalidDataException("Changed pinned soul-box confirmation metadata");
            remaining = remaining.Where(section => section != promptTag).ToArray();
        }
        if (source.Id == 10415192 && source.Sections.TryGetProperty(animationTag, out var animation))
        {
            const string path = "Common/CommonEffect/Animation/ItemdropEffect/2025_NewDrop_ver_2/03_legendary/2025DropBeamLegendary_03.ani";
            if (animation.ValueKind != JsonValueKind.Array || animation.GetArrayLength() != 1
                || animation[0].ValueKind != JsonValueKind.Array || animation[0].GetArrayLength() != 2
                || animation[0][0].ValueKind != JsonValueKind.Number || !animation[0][0].TryGetInt32(out int mode) || mode != 1
                || animation[0][1].ValueKind != JsonValueKind.String || animation[0][1].GetString() != path)
                throw new InvalidDataException("Changed pinned soul-box drop animation metadata");
            remaining = remaining.Where(section => section != animationTag).ToArray();
        }
        return remaining;
    }
    private static bool MatchesDropAnimation(JsonElement values, int offset, string phase, string path)
        => values[offset].ValueKind == JsonValueKind.String && values[offset].GetString() == phase
            && values[offset + 1].ValueKind == JsonValueKind.Number && values[offset + 1].TryGetInt32(out int count) && count == 1
            && values[offset + 2].ValueKind == JsonValueKind.String && values[offset + 2].GetString() == path;

    // Category captions and hidden combobox rows are client presentation metadata,
    // not result-instance effects. Accept their children only inside the PVF block.
    public static string[] Unhandled(PvfConsumableRules.Rule rule, PvfContentRecord source)
    {
        string[] remaining = SoulBoxPresentation(rule, source, Unhandled(rule));
        if (source.Id == Cn115PrimevalOathBox.Id)
        {
            if (rule.Item!=source.Id || rule.Type!="[booster]") throw new InvalidDataException("Primeval oath source changed");
            Cn115PrimevalOathBox.Validate(source);
            remaining=remaining.Where(tag=>!Cn115PrimevalOathBox.Handles(tag)).ToArray();
        }
        // ACT-885 row 3: this one fixed package carries three client drop animations.
        // Never admit the section globally or change the original reward, limits or dates.
        const string effect = "[custom item drop effect]";
        if (source.Id == 490041709 && rule.Item == source.Id && rule.Type == "[booster]" &&
            source.Path == "stackable/490041001/chn_490041709.stk" && source.Sections.TryGetProperty(effect, out var animation))
        {
            if (animation.ValueKind != JsonValueKind.Array || animation.GetArrayLength() != 1 ||
                animation[0].ValueKind != JsonValueKind.Array || animation[0].GetArrayLength() != 9 ||
                !MatchesDropAnimation(animation[0], 0, "appear", @"Live\Event\Kor\2026\0122_Arcana\effect\ArcanaeventDropBigGold_00.ani") ||
                !MatchesDropAnimation(animation[0], 3, "landing normal", @"Live\Event\Kor\2026\0122_Arcana\effect\ArcanaeventLandingBigGold_09.ani") ||
                !MatchesDropAnimation(animation[0], 6, "loop", @"Live\Event\Kor\2026\0122_Arcana\effect\ArcanaeventLoopBigGold_00.ani"))
                throw new InvalidDataException("Changed ACT-885 drop animation metadata");
            remaining = remaining.Where(tag => tag != effect).ToArray();
        }

        if (!source.Sections.TryGetProperty("[booster category name renewal]", out _)
            && !source.Sections.TryGetProperty("[booster hide second category]", out _))
            return remaining;
        if (rule.Type != "[booster selection]")
            return remaining;

        var groups = new List<(string Tag, List<JsonElement> Values)>();
        foreach (JsonElement token in source.Tokens.EnumerateArray())
        {
            if (token[0].GetInt32() == 3)
                groups.Add((token[1].GetString()!, new List<JsonElement>()));
            else if (groups.Count != 0)
                groups[^1].Values.Add(token[1]);
        }
        bool renewal = false, stringCategory = false, hiddenCategory = false;
        var handled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (tag, values) in groups)
        {
            if (tag == "[booster category name renewal]")
            {
                Require(!renewal && !hiddenCategory && values.Count == 0);
                renewal = true;
                continue;
            }
            if (tag == "[/booster category name renewal]")
            {
                Require(renewal && !stringCategory && values.Count == 0);
                renewal = false;
                continue;
            }
            if (renewal)
            {
                switch (tag)
                {
                    case "[add str]":
                        Require(!stringCategory && values.Count == 1 && IsText(values[0]));
                        break;
                    case "[add category by str]":
                        Require(!stringCategory && values.Count >= 2 && IsByte(values[0])
                            && values.Skip(1).All(IsText));
                        stringCategory = true;
                        break;
                    case "[/add category by str]":
                        Require(stringCategory && values.Count == 0);
                        stringCategory = false;
                        continue;
                    case "[add category by index]":
                        Require(!stringCategory && values.Count == 1 && IsByte(values[0]));
                        break;
                    case "[add category by index multiple]":
                        Require(!stringCategory && values.Count == 2 && values.All(IsByte));
                        break;
                    default:
                        throw new InvalidDataException("Unsupported package category caption metadata: " + tag);
                }
                handled.Add(tag);
                continue;
            }
            if (tag == "[booster hide second category]")
            {
                Require(!hiddenCategory && values.Count > 0 && values.All(IsByte));
                hiddenCategory = true;
                handled.Add(tag);
                continue;
            }
            if (tag == "[/booster hide second category]")
            {
                Require(hiddenCategory && values.Count == 0);
                hiddenCategory = false;
                continue;
            }
            Require(!hiddenCategory);
            if (tag is "[add str]" or "[add category by str]" or "[/add category by str]"
                or "[add category by index]" or "[add category by index multiple]")
                throw new InvalidDataException("Package category caption child outside its block");
        }
        Require(!renewal && !hiddenCategory);
        return remaining.Where(section => !handled.Contains(section)).ToArray();

        static bool IsText(JsonElement value) => value.ValueKind == JsonValueKind.String;
        static bool IsByte(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetByte(out _);
        static void Require(bool valid)
        {
            if (!valid) throw new InvalidDataException("Invalid package category caption metadata");
        }
    }

}

// [SERVER_POLICY] Scope presentation flags to this exact 56.2.17.0 item. The Chinese
// description excludes owned oaths and awards a memory only after the set is complete.
internal static class Cn115PrimevalOathBox
{
    internal const uint Id = 490043238;
    private const uint Memory = 10419543;
    private static readonly uint[] Table = [100610043,100610077,100610079,100610081,100610047,100610051,
        100610055,100610059,100610063,100610067,100610071,100610075];

    internal static void Validate(PvfContentRecord script)
    {
        if (script.Id != Id || script.Path != "stackable/490043001/chn_490043238.stk" ||
            !string.Equals(script.Sha256,"c0a58fb08ad2da742b4ebee2098f2fff1a321fd9cc24372d26669747f725151e",StringComparison.OrdinalIgnoreCase) ||
            !PvfUpgradeTicket.Values(script,"[oath item booster]").Select(t=>t.GetUInt32()).SequenceEqual(new uint[]{1}) ||
            !PvfUpgradeTicket.Values(script,"[alternative booster info]").Select(t=>t.GetUInt32()).SequenceEqual(new uint[]{Memory,1000,1}) ||
            !PvfUpgradeTicket.Values(script,"[booster message show item]").Select(t=>t.GetUInt32()).SequenceEqual(Table))
            throw new InvalidDataException("Unexpected primeval oath definition");
    }

    internal static bool Handles(string tag) => tag is "[additional effect ani]" or "[alternative booster info]" or
        "[oath item booster]" or "[lottery ani type]" or "[lottery ani info]" or "[booster message show item]";

    internal static (uint Item,uint Count)[] Draw(PvfBoosterTable.Group[] groups, uint count, IReadOnlyList<InventoryItemRecord> stored,
        IReadOnlyList<ArmoryItemRecord> armory, Cn115ShopInventory delivery, Func<int,int> draw, out HashSet<uint> expected)
    {
        if (count is 0 or >1024 || groups.Length!=1 || groups[0].Draws!=1 ||
            !groups[0].Candidates.Select(c=>c.Item).SequenceEqual(Table) || groups[0].Candidates.Any(c=>c.Weight!=1000 || c.Quantity!=1))
            throw new InvalidDataException("Invalid primeval oath draw table");
        var owned=stored.Where(i=>i.Address.Space == 0 || i.Address == new ItemAddress(Cn115EquipmentSlots.EquippedSpace, 49)).Select(i=>i.Item)
            .Concat(armory.Where(i=>i.Quantity>0).Select(i=>i.Item)).Where(i=>Table.Contains(i)).ToHashSet();
        var missing=Table.Where(i=>!owned.Contains(i)).ToList();
        // Reserve for every eligible outcome before drawing. Each missing equipment
        // occupies one slot; only the known excess can become stackable memory.
        int picks = Math.Min(missing.Count, checked((int)count));
        uint extra = count - (uint)picks;
        var bounds = new List<PvfBoosterTable.Group>(2);
        if (picks > 0)
            bounds.Add(new(picks, groups[0].Candidates.Where(c => !owned.Contains(c.Item)).ToArray()));
        if (extra > 0)
            bounds.Add(new(1, [new(Memory, 1000, extra)]));
        if (!Cn115SealedItemCapacity.Fits(delivery, stored, bounds, allowQuestItems: true))
            throw new InvalidDataException("Not enough space for eligible oath outcomes");
        var gifts=new (uint Item,uint Count)[count];
        expected=owned;
        for(int index=0;index<gifts.Length;index++)
        {
            if(missing.Count==0){gifts[index]=(Memory,1);continue;}
            int position=draw(missing.Count);
            var next=missing[position];missing.RemoveAt(position);expected.Add(next);gifts[index]=(next,1);
        }
        return gifts;
    }

    // Executed by UseOnceValidated after delivery, before commit. If the owned set or fresh uniqueness changed
    // during planning, roll back this receipt and the entire inventory mutation.
    internal static bool Matches(Microsoft.Data.Sqlite.SqliteConnection db,Microsoft.Data.Sqlite.SqliteTransaction tx,
        long character,HashSet<uint> expected,IReadOnlySet<uint> fresh)
    {
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="SELECT item_id,1 FROM character_item WHERE character_id=$c AND (space=0 OR (space=3 AND slot=49)) AND item_id BETWEEN 100610043 AND 100610081 "+
            "UNION ALL SELECT item_id,quantity FROM character_armory_item WHERE character_id=$c AND quantity>0 AND item_id BETWEEN 100610043 AND 100610081";
        cmd.Parameters.AddWithValue("$c",character);
        var actual=new HashSet<uint>();
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
        {
            uint id=checked((uint)reader.GetInt64(0));if(!Table.Contains(id))continue;
            bool unique=actual.Add(id);
            if(fresh.Contains(id) && (!unique || reader.GetInt64(1)!=1))return false;
        }
        return expected.SetEquals(actual);
    }
}
