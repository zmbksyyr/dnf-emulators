#nullable enable
using System;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WeiyangRuntime
{
    internal static bool IsDedicatedAdventureSnapshotR1776(byte[] payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("Kind", out JsonElement kind) ||
                kind.ValueKind != JsonValueKind.String)
                return false;

            string? value = kind.GetString();
            return value is not null && value.StartsWith("cn110-", StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool IsSettledStalePaidParadoxSnapshot(byte[] payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;
            if (!root.TryGetProperty("Kind", out JsonElement kind) ||
                kind.ValueKind != JsonValueKind.String ||
                !string.Equals(kind.GetString(), "cn110-paid-r159", StringComparison.Ordinal))
                return false;
            if (!root.TryGetProperty("Paradox", out JsonElement paradox) ||
                paradox.ValueKind != JsonValueKind.Object)
                return false;
            return root.TryGetProperty("Clear", out JsonElement clear) &&
                clear.ValueKind == JsonValueKind.True &&
                root.TryGetProperty("Settled", out JsonElement settled) &&
                settled.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
