#nullable enable
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>[SERVER_POLICY] Account research power accrues only when a linked ACT885 tier reward commits.</summary>
public static class Cn115Research389Progress
{
    public const int EventId = 389;
    public const string Edition = "server-policy-act389-account-v1";
    private static readonly JsonSerializerOptions Json = new() { AllowDuplicateProperties = false };
    private sealed class State
    {
        [JsonRequired, JsonPropertyName("power")] public long Power { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalFields { get; set; }
    }

    public static ActivityStateGrant? Create(PvfMiracleMissionCatalog.Mission mission,
        PvfMiracleMissionCatalog.Threshold tier, string sourceEdition, string day, string week)
    {
        var extra = tier.AdditionalValue;
        if (extra is null) return null;
        // RawMode is preserved from PVF and remains semantically unknown. Only the pinned tuple is supported.
        if (extra.Event != EventId || extra.RawMode != 0 || extra.Value == 0)
            throw new InvalidOperationException("Unsupported ACT885 additional event value");
        string period = mission.ResetPeriod switch
        {
            MissionResetPeriod.None => "once", MissionResetPeriod.Daily => day, MissionResetPeriod.Weekly => week,
            _ => throw new InvalidOperationException("Unsupported mission period")
        };
        string key = $"src:885:{sourceEdition}:m:{mission.Index}:o:{tier.Order}:p:{period}";
        string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{Edition}|{sourceEdition}|{key}|{extra.Event}|{extra.Value}|{extra.RawMode}"))).ToLowerInvariant();
        return new ActivityStateGrant(EventId, Edition, prior => Add(prior, extra.Value), key, fingerprint)
            { RequireMatchingEdition = true, EmptyMigrationEdition = "generic-v1" };
    }

    private static string? Add(string? prior, uint value)
    {
        try
        {
            State? state = prior is null ? new State() : JsonSerializer.Deserialize<State>(prior, Json);
            if (state is null || state.Power < 0) return null;
            state.Power = checked(state.Power + value);
            return JsonSerializer.Serialize(state, Json);
        }
        catch (Exception ex) when (ex is JsonException or OverflowException) { return null; }
    }
}