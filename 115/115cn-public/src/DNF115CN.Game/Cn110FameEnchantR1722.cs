using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class PvfFameCatalog
{
    public uint EnchantmentValue(InventoryItemRecord item, PvfContentStore? stackables)
    {
        if (stackables is null || item.State.Length != 212) return 0;
        EquipmentEnhancementCn115.State enhancement = EquipmentEnhancementCn115.Read(item.State);
        if (enhancement.Card == 0) return 0;
        PvfContentRecord? card = stackables.FindStackable(enhancement.Card);
        if (card is null) return 0;

        if (card.Tokens.ValueKind == JsonValueKind.Array && card.Tokens.GetArrayLength() > 0)
        {
            Dictionary<byte, (string Tag, uint Id)> byLevel = new();
            bool inEnchantTable = false;
            byte? currentLevel = null;
            JsonElement tokens = card.Tokens;
            for (int i = 0; i < tokens.GetArrayLength(); i++)
            {
                if (tokens[i][0].GetInt32() != 3) continue;
                string? text = tokens[i][1].GetString();
                if (text == "[enchant table]")
                {
                    inEnchantTable = true;
                }
                else if (text == "[/enchant table]")
                {
                    inEnchantTable = false;
                    currentLevel = null;
                }
                else if (!inEnchantTable)
                {
                    continue;
                }
                else if (text == "[enchant index]" && i + 1 < tokens.GetArrayLength() && tokens[i + 1][1].ValueKind == JsonValueKind.Number && tokens[i + 1][1].TryGetByte(out byte idx))
                {
                    currentLevel = idx;
                    i++;
                }
                else if (text == "[/enchant index]")
                {
                    currentLevel = null;
                }
                else if (text == "[fame table]" && currentLevel.HasValue && i + 2 < tokens.GetArrayLength() &&
                    tokens[i + 1][1].ValueKind == JsonValueKind.String && tokens[i + 2][1].ValueKind == JsonValueKind.Number && tokens[i + 2][1].TryGetUInt32(out uint tableId))
                {
                    byLevel[currentLevel.Value] = (tokens[i + 1][1].GetString()!, tableId);
                    i += 2;
                }
            }

            if (byLevel.Count > 0)
            {
                if (!byLevel.TryGetValue(enhancement.CardLevel, out var entry))
                {
                    byte key = byLevel.Keys.OrderBy(k => k).LastOrDefault(k => k <= enhancement.CardLevel);
                    if (!byLevel.TryGetValue(key, out entry))
                    {
                        entry = byLevel[byLevel.Keys.Min()];
                    }
                }
                if (_values.TryGetValue((entry.Tag, entry.Id), out uint tableFame))
                    return tableFame;
            }
        }

        if (card.Sections.TryGetProperty("[fame table]", out JsonElement tables) &&
            tables.ValueKind == JsonValueKind.Array && tables.GetArrayLength() > 0 &&
            !tables.EnumerateArray().Any(g => g.ValueKind != JsonValueKind.Array || g.GetArrayLength() != 2 ||
                g[0].ValueKind != JsonValueKind.String || g[1].ValueKind != JsonValueKind.Number || !g[1].TryGetUInt32(out _)))
        {
            int index = tables.GetArrayLength() == 1 ? 0 : Math.Min(enhancement.CardLevel, tables.GetArrayLength() - 1);
            JsonElement row = tables[index];
            if (_values.TryGetValue((row[0].GetString()!, row[1].GetUInt32()), out uint fame))
                return fame;
        }

        if (card.Sections.TryGetProperty("[add fame value]", out JsonElement direct) &&
            direct.ValueKind == JsonValueKind.Array && direct.GetArrayLength() > 0 &&
            direct[0].ValueKind == JsonValueKind.Array && direct[0].GetArrayLength() > 0 &&
            direct[0][0].ValueKind == JsonValueKind.Number && direct[0][0].TryGetUInt32(out uint flatFame))
        {
            return flatFame;
        }

        return 0;
    }
}
