using System;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;

public sealed partial class CharStore
{
    // V34: command 439 and notification 376 use the same length-prefixed
    // character options. Keep both skill trees and all unrelated options intact.
    private const string OptionsKey = "character_options_439";
    public static bool ValidCharacterOptions(ReadOnlySpan<byte> data) =>
        data.Length == 516 && BinaryPrimitives.ReadUInt32LittleEndian(data) == 512;

    public static byte[] CharacterOptions376(CharRow? row)
    {
        if (row != null)
        {
            try
            {
                using var state = JsonDocument.Parse(row.StateJson);
                if (state.RootElement.ValueKind == JsonValueKind.Object &&
                    state.RootElement.TryGetProperty(OptionsKey, out var value) &&
                    value.ValueKind == JsonValueKind.String && value.TryGetBytesFromBase64(out var data) &&
                    ValidCharacterOptions(data)) return data;
            }
            catch (JsonException) { }
        }
        return (byte[])S100LogBytes.Select376.Clone();
    }

    public CharRow? SaveCharacterOptions439(CharRow row, byte[] body)
    {
        if (!ValidCharacterOptions(body)) return null;
        var saved = Convert.ToBase64String(body);
        return MutateState(row.AccountId,row.Id,state => {
            var json = JsonNode.Parse(state)!.AsObject();
            json[OptionsKey] = saved;
            return json.ToJsonString();
        });
    }
}
