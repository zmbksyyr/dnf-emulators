using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class PvfFameCatalog
{
    private readonly Dictionary<(uint Item, byte Quality), uint> precision = new();

    private void ReadPrecision(JsonElement tokens)
    {
        for (int i = 0; i < tokens.GetArrayLength(); i++)
        {
            if (tokens[i][0].GetInt32() != 3 || tokens[i][1].GetString() != "[sole equipment quality fame value]") continue;
            while (++i < tokens.GetArrayLength() && tokens[i][0].GetInt32() != 3)
            {
                if (i + 2 >= tokens.GetArrayLength() || tokens[i][0].GetInt32() != 0 ||
                    tokens[i+1][0].GetInt32() != 0 || tokens[i+2][0].GetInt32() != 0 ||
                    !tokens[i][1].TryGetUInt32(out var item) || item == 0 ||
                    !tokens[i+1][1].TryGetByte(out var quality) || !tokens[i+2][1].TryGetUInt32(out var fame) ||
                    !precision.TryAdd((item,quality),fame)) throw new InvalidDataException("Invalid sole precision fame row");
                i += 2;
            }
            i--;
        }
    }

    public bool TryPrecisionValue(uint item, byte quality, out uint fame)
        => precision.TryGetValue((item,quality), out fame);

    public uint PrecisionValue(uint item, byte quality) => precision.GetValueOrDefault((item,quality));

    private static uint EquipmentDefault(PvfContentRecord item)
    {
        if (!item.Sections.TryGetProperty("[equipment type]", out var groups) || groups.ValueKind != JsonValueKind.Array ||
            groups.GetArrayLength() != 1 || groups[0].ValueKind != JsonValueKind.Array || groups[0].GetArrayLength() == 0 ||
            groups[0][0].ValueKind != JsonValueKind.String) return 0;
        string type = groups[0][0].GetString();
        if (type is "[hat avatar]" or "[hair avatar]" or "[face avatar]" or "[breast avatar]" or "[coat avatar]" or
            "[pants avatar]" or "[waist avatar]" or "[shoes avatar]" or "[skin avatar]")
        {
            if (!item.Sections.TryGetProperty("[grade]", out var grades)) return 0;
            uint? grade = null;
            foreach (var row in grades.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 1 ||
                    row[0].ValueKind != JsonValueKind.Number || !row[0].TryGetUInt32(out var current) ||
                    grade.HasValue && grade != current) throw new InvalidDataException("Invalid avatar grade");
                grade = current;
            }
            return grade switch { 0 or 1 or 2 => 69, 3 => 88, 4 => 116, 5 => 154, 6 or 7 => 51, _ => 0 };
        }
        if (type == "[odd]")
        {
            if (!item.Sections.TryGetProperty("[mounting slot]", out var mount) || mount.GetArrayLength() != 1 ||
                mount[0].GetArrayLength() != 1 || mount[0][0].GetString() != "[real]") return 0;
            return PvfNpcShopCatalog.Scalar(item,"[rarity]") switch { 3 => 45, 4 => 93, 6 => 67, <= 8 => 30, _ => 0 };
        }
        return item.Sections.TryGetProperty("[minimum level]",out _) && item.Sections.TryGetProperty("[rarity]",out _)
            ? AdjustedEquipmentDefault(item) : 0;
    }

    public static uint LegacyUpgradeValue(int level, uint rarity, string type, int step, bool amplified)
    {
        if (level is < 0 or >= 115 || rarity > 8 || step <= 0 || type is not ("[weapon]" or "[coat]" or "[pants]" or
            "[shoulder]" or "[shoes]" or "[waist]" or "[amulet]" or "[wrist]" or "[ring]" or "[support]" or
            "[magic stone]" or "[earring]")) return 0;
        ReadOnlySpan<float> rarities = [0.5f,0.55f,0.6f,0.65f,1f,0.65f,0.72f,1.25f,1.25f];
        int effective = level is >= 106 and <= 110 ? level - 5 : level;
        float basis = MathF.Ceiling(MathF.Pow(.65f, 20-effective/5) * 464f);
        basis = MathF.Ceiling(basis * rarities[(int)rarity]);
        float factor = step switch { <= 7 => .2f, <= 9 => .3f, 10 => .38f, 11 => .68f, _ => 1f };
        return checked((uint)MathF.Ceiling(step*basis*factor*(1f/12f)*(amplified?1f:.9f)*(type=="[weapon]"?1.06f:.34f)));
    }

    // CN110 native 115-119 branch, recovered from the R1722 static disassembly.
    // The native routine rounds once before applying the 1.01^(level-105) scale,
    // then rounds the final result again.
    public static uint NativeUpgradeValue115(int level, string type, int step, bool amplified)
    {
        if (level is < 115 or > 119 || step <= 0 || type is not ("[weapon]" or "[coat]" or "[pants]" or
            "[shoulder]" or "[shoes]" or "[waist]" or "[amulet]" or "[wrist]" or "[ring]" or
            "[support]" or "[magic stone]" or "[earring]")) return 0;
        float factor = step switch { <= 7 => .2f, <= 9 => .3f, 10 => .38f, 11 => .68f, _ => 1f };
        float basis = type == "[weapon]" ? 74.41667f : 59.5f;
        float typeFactor = type == "[weapon]" ? 1.06f : .34f;
        float first = MathF.Ceiling(step * basis * factor * (amplified ? 1f : .9f) * typeFactor);
        return checked((uint)MathF.Ceiling(first * MathF.Pow(1.01f, level - 105)));
    }
}
