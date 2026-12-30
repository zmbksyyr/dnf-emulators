using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// [SERVER_POLICY] Canonical 56.2.17.0 alchemy appendages use the existing C44/S44
/// client PVF-effect dispatch. Inventory, cooldown and title are committed on the server.
/// Client effect values, display and retention remain final manual acceptance items.
/// </summary>
public static class PvfClientAlchemyAppendagePotion
{
    public static bool Validate(PvfContentRecord item)
    {
        (string Path, string Sha, int Group)? pin = item.Id switch
        {
            2600000L => ("stackable/professional/potion/ptn_lowvital.stk", "d537795e5779dc35189380d88d0461ecac23ac8be65f52a787aebd6b91f1c1f6", 1),
            2600001L => ("stackable/professional/potion/nostrum_lowmana.stk", "49e06ced41dd0c877c2aa20daa2db52a53a5c729339a8b4aa8c951d0b8938fb4", 2),
            2600002L => ("stackable/professional/potion/nostrum_lowstrength.stk", "7c7a3c60a885d5d54a1f1e66b1d338e78e0f5ec1c96c0669d6e99e48ce53ef46", 3),
            2600003L => ("stackable/professional/potion/nostrum_lowintelligence.stk", "41667b11043548f836f705614154d3a6778a998bb6fc6a937d79504711ddfe16", 4),
            2600004L => ("stackable/professional/potion/nostrum_intervital.stk", "8d0aa982aad5838a0c76d753bc3d8306f781520703795ba8ac06e0877d31b65f", 1),
            2600005L => ("stackable/professional/potion/nostrum_intermana.stk", "afaa39de481e0aae69f633a39a6042f5a1f3985d43383b43856f9078156a0cb0", 2),
            2600006L => ("stackable/professional/potion/nostrum_interstrength.stk", "7ecfe2f2035eb14f2853c851a9b1986d2930755b5d47c9b5797160129420253d", 3),
            2600007L => ("stackable/professional/potion/nostrum_interintelligence.stk", "11d255bde28585710c9d4875f8e29f12ddee369b24cd157e14f76c22fbb07a7b", 4),
            2600012L => ("stackable/professional/potion/nostrum_uppervital.stk", "e58166845f7d263057ec82914322001fad4cb899dbb9ee90644d808e9d40364a", 1),
            2600013L => ("stackable/professional/potion/nostrum_uppermana.stk", "ea26d705535ed9a152be93a29d047beed57cb09a48c166db9240ed01c2db21b5", 2),
            2600015L => ("stackable/professional/potion/nostrum_upperstrength.stk", "2f56614e864ed3f99b668e4a63a1eada038056f528aa9f8d8c0243a361b90a61", 3),
            2600016L => ("stackable/professional/potion/nostrum_upperintelligence.stk", "a4a4d58d123681f926c5c4d4c215c732ea77e0dc5739179fa4fa1ee6493e7568", 4),
            2600251L => ("stackable/professional/potion/nostrum_greatvital.stk", "860bc60eb44c315beed99f217ac9e672d8be3258b108c725add6f5a07ae51630", 1),
            2600252L => ("stackable/professional/potion/nostrum_greatmana.stk", "f22268d41d18abcbb81f8ea5c57313bc0f283fce864a121052064a557d2676be", 2),
            2600255L => ("stackable/professional/potion/nostrum_greatstrength.stk", "8228620004294b9b86946a0f03354cd5897d953182a78958ba5c18f2ee3d1b1b", 3),
            2600256L => ("stackable/professional/potion/nostrum_greatintelligence.stk", "d453e47e5558e4a624d0aa1db73d594a7c19880f053eb3644944df57d703c11b", 4),
            2600551L => ("stackable/professional/potion/nostrum_bestmvital.stk", "44d4dc0164b625f2a5197864d3a4ba0dd09837f57469d9fbcad5ab78d0034696", 1),
            2600552L => ("stackable/professional/potion/nostrum_bestmana.stk", "6997d156f9d4fa725cb560ef991a7d566ec4fe47e345adcdbd007b79f57a37d3", 2),
            2600557L => ("stackable/professional/potion/nostrum_enrichedtmvital.stk", "73d4df19aca49d57c854de9c5432c47f91e134430deb9a42d50488d36d7c545f", 1),
            2600558L => ("stackable/professional/potion/nostrum_enrichedmana.stk", "67de0d41fbfad877753d7e62e8c905758a34f906b69916531eaaf9609570c99b", 2),
            _ => null
        };
        if (pin is null) return false;
        var source = pin.Value;
        if (item.Path != source.Path || !string.Equals(item.Sha256, source.Sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Alchemy appendage source identity changed");
        if (item.Sections.TryGetProperty("[stat change]", out _))
            throw new InvalidDataException("Alchemy appendage has unexpected stat tuples");
        var expert = Values("[expert type]");
        var group = Values("[appendage group]");
        var duration = Values("[stat change duration]");
        var maintenance = Values("[effect maintenance]");
        var quick = Values("[inventory quick slot auto use]");
        if (expert.Length != 1 || expert[0].ValueKind != JsonValueKind.String || expert[0].GetString() != "[alchemist]"
            || group.Length != 1 || !Number(group[0], source.Group)
            || duration.Length != 2 || !Number(duration[0], 1800000)
            || duration[1].ValueKind != JsonValueKind.String || duration[1].GetString() != "myself"
            || maintenance.Length != 4 || !Number(maintenance[0], 1) || !Number(maintenance[1], 1)
            || !Number(maintenance[2], 1) || !Number(maintenance[3], 0) || quick.Length != 0)
            throw new InvalidDataException("Unsupported alchemy appendage lifecycle");
        return true;

        JsonElement[] Values(string tag)
        {
            if (!item.Sections.TryGetProperty(tag, out var value) || value.ValueKind != JsonValueKind.Array
                || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Ambiguous alchemy appendage " + tag);
            return value[0].EnumerateArray().ToArray();
        }
    }

    private static bool Number(JsonElement value, int expected)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int actual) && actual == expected;
}
