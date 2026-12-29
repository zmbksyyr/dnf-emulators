using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only 56.2.17.0 PVF catalog for event 2717. Conditions and operators are
/// preserved in authored order; this class does not determine mission progress,
/// interpret status bytes, grant rewards, or register a network handler.
/// </summary>
public sealed class PvfPurifyMaleficEnergyCatalog
{
    public const string Path = "live/event/chn/2024/0613_purifymaleficenergyevent/purifymaleficenergyevent.cos";
    public const string CurrentFingerprint = "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";
    public sealed record Condition(string Operator, int Value);
    public sealed record Mission(int Group, int Id, string Type, int Goal, uint RewardItem, uint RewardCount,
        string Explain, string ResetType, IReadOnlyList<IReadOnlyList<Condition>> Conditions);

    public string Fingerprint { get; }
    public string PeriodStart { get; }
    public string PeriodEnd { get; }
    public string MailTitle { get; }
    public string MailMessage { get; }
    public IReadOnlyList<Mission> Missions { get; }

    public PvfPurifyMaleficEnergyCatalog(PvfContentSource source)
        : this(ValidateSource(source), source.Read(Path)) { }

    private static string ValidateSource(PvfContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!string.Equals(source.Fingerprint, CurrentFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Purify event PVF fingerprint mismatch");
        return source.Fingerprint;
    }

    public PvfPurifyMaleficEnergyCatalog(string fingerprint, IReadOnlyList<PvfToken> tokens)
    {
        if (!string.Equals(fingerprint, CurrentFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Purify event PVF fingerprint mismatch");
        ArgumentNullException.ThrowIfNull(tokens);
        Fingerprint = fingerprint.ToLowerInvariant();
        string start = null, end = null, title = null, message = null;
        var missions = new List<Mission>();
        var groups = new HashSet<int>();
        int at = 0;
        while (at < tokens.Count)
        {
            string label = RequireLabel(tokens, at++);
            switch (label)
            {
                case "event period":
                    if (start != null) throw Bad("duplicate event period");
                    start = ReadText(tokens, ref at); end = ReadText(tokens, ref at);
                    _ = DateTime.ParseExact(start, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    _ = DateTime.ParseExact(end, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    Require(tokens, ref at, "/event period"); break;
                case "mail title": if (title != null) throw Bad("duplicate mail title"); title = ReadText(tokens, ref at); break;
                case "mail message": if (message != null) throw Bad("duplicate mail message"); message = ReadText(tokens, ref at); break;
                case "daily mission": ReadGroup(tokens, ref at, 1, "/daily mission", groups, missions); break;
                case "weekly mission": ReadGroup(tokens, ref at, 2, "/weekly mission", groups, missions); break;
                case "accum mission": ReadGroup(tokens, ref at, 3, "/accum mission", groups, missions); break;
                default: throw Bad("unknown top-level label [" + label + "]");
            }
        }
        if (start == null || end == null || title == null || message == null || groups.Count != 3)
            throw Bad("missing required top-level field or mission group");
        if (missions.Select(m => (m.Group, m.Id)).Distinct().Count() != missions.Count)
            throw Bad("duplicate mission id within group");
        // This pinned client consumes fixed daily/weekly/accumulated slots. Reject
        // a syntactically valid but incomplete catalog before any state is built.
        if (missions.Count != PurifyMaleficEnergyCn115.SlotCount)
            throw Bad("missing mission slot");
        PeriodStart = start; PeriodEnd = end; MailTitle = title; MailMessage = message;
        Missions = missions.AsReadOnly();
    }

    private static void ReadGroup(IReadOnlyList<PvfToken> tokens, ref int at, int group, string closing,
        HashSet<int> groups, List<Mission> missions)
    {
        if (!groups.Add(group)) throw Bad("duplicate mission group " + group);
        while (true)
        {
            string label = RequireLabel(tokens, at++);
            if (label == closing) return;
            if (label != "mission info") throw Bad("unexpected group label [" + label + "]");
            missions.Add(ReadMission(tokens, ref at, group));
        }
    }

    private static Mission ReadMission(IReadOnlyList<PvfToken> tokens, ref int at, int group)
    {
        int? id = null, goal = null; uint? item = null, count = null;
        string type = null, explain = null, reset = null;
        var conditions = new List<IReadOnlyList<Condition>>();
        while (true)
        {
            string label = RequireLabel(tokens, at++);
            switch (label)
            {
                case "/mission info":
                    if (id == null || goal == null || item == null || count == null || type == null || explain == null)
                        throw Bad("missing mission field");
                    int capacity = group switch { 1 => PurifyMaleficEnergyCn115.DailySlots, 2 => PurifyMaleficEnergyCn115.WeeklySlots, 3 => PurifyMaleficEnergyCn115.AccumulatedSlots, _ => 0 };
                    if (id < 0 || id >= capacity || goal <= 0 || item == 0 || count == 0) throw Bad("mission id, goal or reward out of range");
                    return new Mission(group, id.Value, type, goal.Value, item.Value, count.Value, explain, reset ?? "", conditions.AsReadOnly());
                case "id": if (id != null) throw Bad("duplicate id"); id = ReadInt(tokens, ref at); break;
                case "type": if (type != null) throw Bad("duplicate type"); type = ReadText(tokens, ref at); break;
                case "goal": if (goal != null) throw Bad("duplicate goal"); goal = ReadInt(tokens, ref at); break;
                case "reward":
                    if (item != null) throw Bad("duplicate reward");
                    int rawItem = ReadInt(tokens, ref at), rawCount = ReadInt(tokens, ref at);
                    if (rawItem <= 0 || rawCount <= 0) throw Bad("invalid reward");
                    item = (uint)rawItem; count = (uint)rawCount; break;
                case "mission explain": if (explain != null) throw Bad("duplicate explanation"); explain = ReadText(tokens, ref at); break;
                case "mission reset type": if (reset != null) throw Bad("duplicate reset type"); reset = ReadText(tokens, ref at); break;
                case "condition":
                    var clauses = new List<Condition>();
                    while (at < tokens.Count && tokens[at].Label != "/condition")
                    {
                        string op = ReadText(tokens, ref at);
                        if (op != "==" && op != ">=") throw Bad("unsupported condition operator " + op);
                        clauses.Add(new Condition(op, ReadInt(tokens, ref at)));
                    }
                    if (clauses.Count == 0) throw Bad("empty condition");
                    Require(tokens, ref at, "/condition"); conditions.Add(clauses.AsReadOnly()); break;
                default: throw Bad("unknown mission label [" + label + "]");
            }
        }
    }
    private static InvalidDataException Bad(string detail) => new InvalidDataException("Purify event: " + detail);
    private static string RequireLabel(IReadOnlyList<PvfToken> tokens, int at)
        => at < tokens.Count ? tokens[at].Label ?? throw Bad("expected label") : throw Bad("unexpected end");
    private static void Require(IReadOnlyList<PvfToken> tokens, ref int at, string label)
    { if (RequireLabel(tokens, at++) != label) throw Bad("expected [" + label + "]"); }
    private static string ReadText(IReadOnlyList<PvfToken> tokens, ref int at)
    {
        if (at >= tokens.Count || tokens[at].Label != null || tokens[at].IsInteger || string.IsNullOrEmpty(tokens[at].Text)) throw Bad("expected text");
        return tokens[at++].Text;
    }
    private static int ReadInt(IReadOnlyList<PvfToken> tokens, ref int at)
    {
        if (at >= tokens.Count || !tokens[at].IsInteger) throw Bad("expected integer");
        return tokens[at++].Bits;
    }
}