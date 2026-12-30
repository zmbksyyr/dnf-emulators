#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only, current-CN catalog for event 2724's client-owned EVT.
/// Current IDB sub_1404A9390 passes this exact path to sub_1478A5030; the latter
/// reads the decoded section labels and at most five six-token goal rows.
/// Raw row fields remain named by position, not inferred server semantics.
/// This catalog performs no claim, progress/reset mutation, or packet send.
/// </summary>
public sealed class PvfAnotherWorldMissionCatalog
{
    public const string RequiredFingerprint = "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";
    public const string ScriptPath = "live/event/chn/2024/0912_anotherworldmissionevent/anotherworldmissionevent.evt";
    public const string RequiredRawSha256 = "fbeb3651bd40a6a663b1500749a56c68ce4a519e7a356fbdce0ea2cecd0c4712";

    public sealed record GoalRow(int Raw0, int Raw1, int Raw2, PvfToken Raw3, PvfToken Raw4, int Raw5);
    public sealed record UnknownSection(string Label, IReadOnlyList<PvfToken> Values);
    public sealed record Mission(
        int Index, int? UiPosition, PvfToken? Subject, string Category, string Type,
        string ResetType, string? AddStateType, IReadOnlyList<int> Conditions,
        IReadOnlyList<int> SubConditions, IReadOnlyList<GoalRow> Goals,
        IReadOnlyList<UnknownSection> UnknownSections);
    public sealed record Document(int ShowEffectMissionIndex, int ShowEffectMoveTime, IReadOnlyList<Mission> Missions);

    public string Fingerprint { get; }
    public string RawSha256 { get; }
    public int RawBytes { get; }
    public int TokenCount { get; }
    public string TokenSha256 { get; }
    public Document Data { get; }

    public PvfAnotherWorldMissionCatalog(PvfContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Fingerprint = source.Fingerprint;
        ValidateFingerprint(Fingerprint);
        byte[] raw = source.ReadRaw(ScriptPath);
        RawBytes = raw.Length;
        RawSha256 = ValidateRaw(raw);
        PvfToken[] tokens = source.Read(ScriptPath).ToArray();
        TokenCount = tokens.Length;
        byte[] canonical = JsonSerializer.SerializeToUtf8Bytes(tokens.Select(t => new { t.Kind, t.Bits, t.Text }));
        TokenSha256 = Convert.ToHexString(SHA256.HashData(canonical)).ToLowerInvariant();
        Data = ParseTokens(tokens);
    }

    /// <summary>Reject any source other than the pinned current-CN baseline.</summary>
    public static void ValidateFingerprint(string? fingerprint)
    {
        if (!string.Equals(fingerprint, RequiredFingerprint, StringComparison.OrdinalIgnoreCase))
            throw Bad("fingerprint mismatch");
    }

    /// <summary>Validate the exact authored script bytes before parsing.</summary>
    public static string ValidateRaw(ReadOnlySpan<byte> raw)
    {
        string digest = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        if (!string.Equals(digest, RequiredRawSha256, StringComparison.Ordinal))
            throw Bad("raw script hash mismatch");
        return digest;
    }

    /// <summary>Parse client-observed labels and token positions without assigning gameplay rules.</summary>
    public static Document ParseTokens(IReadOnlyList<PvfToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        int at = 0;
        Expect(tokens, ref at, "show effect mission index");
        int effectIndex = ReadInt(tokens, ref at);
        Expect(tokens, ref at, "show effect move time");
        int effectTime = ReadInt(tokens, ref at);
        var missions = new List<Mission>();
        var ids = new HashSet<int>();
        while (at < tokens.Count)
        {
            Expect(tokens, ref at, "mission info");
            Mission mission = ReadMission(tokens, ref at);
            if (!ids.Add(mission.Index)) throw Bad("duplicate mission index");
            missions.Add(mission);
        }
        if (missions.Count == 0) throw Bad("no mission sections");
        return new Document(effectIndex, effectTime, missions.AsReadOnly());
    }

    private static Mission ReadMission(IReadOnlyList<PvfToken> tokens, ref int at)
    {
        int? index = null, ui = null;
        PvfToken? subject = null;
        string? category = null, type = null, reset = null, addState = null;
        IReadOnlyList<int> conditions = Array.Empty<int>(), subConditions = Array.Empty<int>();
        IReadOnlyList<GoalRow>? goals = null;
        var unknown = new List<UnknownSection>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (at < tokens.Count && tokens[at].Label != "/mission info")
        {
            string label = tokens[at].Label ?? throw Bad("expected mission label");
            if (label.StartsWith('/')) throw Bad("unexpected closing label " + label);
            if (!seen.Add(label)) throw Bad("duplicate mission field " + label);
            at++;
            switch (label)
            {
                case "index": index = ReadInt(tokens, ref at); break;
                case "ui position": ui = ReadInt(tokens, ref at); break;
                case "subject": subject = ReadToken(tokens, ref at, 8); break;
                case "category": category = ReadString(tokens, ref at); break;
                case "type": type = ReadString(tokens, ref at); break;
                case "reset type": reset = ReadString(tokens, ref at); break;
                case "add state type": addState = ReadString(tokens, ref at); break;
                case "condition list": conditions = ReadIntList(tokens, ref at, "/condition list"); break;
                case "sub condition list": subConditions = ReadIntList(tokens, ref at, "/sub condition list"); break;
                case "goal list": goals = ReadGoals(tokens, ref at); break;
                default:
                    var values = new List<PvfToken>();
                    while (at < tokens.Count && tokens[at].Label is null) values.Add(tokens[at++]);
                    unknown.Add(new UnknownSection(label, values.AsReadOnly()));
                    break;
            }
        }
        Expect(tokens, ref at, "/mission info");
        if (!index.HasValue || category is null || type is null || reset is null || goals is null)
            throw Bad("missing required mission field");
        return new Mission(index.Value, ui, subject, category, type, reset, addState, conditions,
            subConditions, goals, unknown.AsReadOnly());
    }

    private static IReadOnlyList<GoalRow> ReadGoals(IReadOnlyList<PvfToken> tokens, ref int at)
    {
        var goals = new List<GoalRow>();
        while (at < tokens.Count && tokens[at].Label != "/goal list")
        {
            if (goals.Count >= 5) throw Bad("more than five goal rows");
            int raw0 = ReadInt(tokens, ref at), raw1 = ReadInt(tokens, ref at), raw2 = ReadInt(tokens, ref at);
            PvfToken raw3 = ReadToken(tokens, ref at, 8), raw4 = ReadToken(tokens, ref at, 8);
            int raw5 = ReadInt(tokens, ref at);
            goals.Add(new GoalRow(raw0, raw1, raw2, raw3, raw4, raw5));
        }
        Expect(tokens, ref at, "/goal list");
        return goals.AsReadOnly();
    }

    private static IReadOnlyList<int> ReadIntList(IReadOnlyList<PvfToken> tokens, ref int at, string close)
    {
        var values = new List<int>();
        while (at < tokens.Count && tokens[at].Label != close) values.Add(ReadInt(tokens, ref at));
        Expect(tokens, ref at, close);
        return values.AsReadOnly();
    }

    private static int ReadInt(IReadOnlyList<PvfToken> tokens, ref int at) => ReadToken(tokens, ref at, 0).Bits;
    private static string ReadString(IReadOnlyList<PvfToken> tokens, ref int at) =>
        ReadToken(tokens, ref at, 6).Text ?? throw Bad("missing quoted string");
    private static PvfToken ReadToken(IReadOnlyList<PvfToken> tokens, ref int at, byte kind)
    {
        if (at >= tokens.Count || tokens[at].Kind != kind) throw Bad("unexpected or missing token kind " + kind);
        return tokens[at++];
    }
    private static void Expect(IReadOnlyList<PvfToken> tokens, ref int at, string label)
    {
        if (at >= tokens.Count || tokens[at].Label != label) throw Bad("expected [" + label + "]");
        at++;
    }
    private static InvalidDataException Bad(string message) => new("AnotherWorldMission PVF: " + message);
}