#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110PackageEligibility
{
    public static bool Handles(string tag) => tag is "[maximum level]" or "[open confirm window on use]" or
        "[mulit open limit]" or "[disable open at once]" or "[avatar booster preview]" or
        "[possible job and grow type]" or "[impossible job and grow type]" or "[impossible jobs]";

    // RVAs13d2370/13d3dc0: one nonempty sequence of exact job/growth pairs; inspect every pair.
    public static void ValidateProfession(PvfContentRecord script, string? job, int growth)
    {
        if (script.Sections.TryGetProperty("[possible job and grow type]", out _) &&
            !Matches(script, "[possible job and grow type]", job, growth))
            throw new InvalidDataException("Package is not for this profession branch");
        if (script.Sections.TryGetProperty("[impossible job and grow type]", out _) &&
            Matches(script, "[impossible job and grow type]", job, growth))
            throw new InvalidDataException("Package excludes this profession branch");
        if (!script.Sections.TryGetProperty("[impossible jobs]", out var excluded)) return;
        if (excluded.ValueKind != JsonValueKind.Array || excluded.GetArrayLength() == 0 || job == null)
            throw new InvalidDataException("Missing package profession identity");
        string identity = NormalizeJob(job);
        bool matched = false;
        foreach (var group in excluded.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Malformed package profession exclusion");
            foreach (var token in group.EnumerateArray())
            {
                if (token.ValueKind != JsonValueKind.String) throw new InvalidDataException("Non-text package profession exclusion");
                matched |= NormalizeJob(token.GetString()!) == identity;
            }
        }
        if (matched) throw new InvalidDataException("Package excludes this profession");
    }

    static bool Matches(PvfContentRecord script, string tag, string? job, int growth)
    {
        var values = Cn110ConsumableCompatibility.Values(script, tag)!;
        if (job == null || values.Length == 0 || values.Length % 2 != 0)
            throw new InvalidDataException("Malformed package profession restriction");
        bool matches = false;
        for (int i = 0; i < values.Length; i += 2)
        {
            if (values[i].ValueKind != JsonValueKind.String || !Cn110ConsumableCompatibility.Integer(values[i + 1], out int branch) || branch is < 0 or > 5)
                throw new InvalidDataException("Malformed package profession restriction");
            matches |= values[i].GetString() == job && branch == growth;
        }
        return matches;
    }

    // RVAs13d42a0/13d4400: optional brackets, lowercase ASCII letters/spaces only; no case folding.
    static string NormalizeJob(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Empty package profession exclusion");
        if (value.StartsWith('[') && value.EndsWith(']')) value = value[1..^1];
        if (value.Length == 0 || value.Any(c => c != ' ' && (c < 'a' || c > 'z')))
            throw new InvalidDataException("Malformed package profession exclusion");
        return value;
    }

    // RVA13d2830: these are client presentation and opening-count constraints, not additional rewards.
    public static void ValidateOpening(PvfContentRecord script, uint count)
    {
        if (count == 0) throw new InvalidDataException("Empty package opening");
        var confirm = Cn110ConsumableCompatibility.Values(script, "[open confirm window on use]");
        if (confirm != null && (confirm.Length != 1 || confirm[0].ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(confirm[0].GetString())))
            throw new InvalidDataException("Invalid package use confirmation text");
        bool single = false;
        if (script.Sections.TryGetProperty("[disable open at once]", out var disabled))
        {
            if (disabled.ValueKind != JsonValueKind.Array || disabled.GetArrayLength() == 0 ||
                disabled.EnumerateArray().Any(g => g.ValueKind != JsonValueKind.Array || g.GetArrayLength() != 0))
                throw new InvalidDataException("Invalid disable-open-at-once flag");
            single = true;
        }
        // The misspelling is the PVF tag; each occurrence must contain exactly integer1.
        if (script.Sections.TryGetProperty("[mulit open limit]", out var multi))
        {
            if (multi.ValueKind != JsonValueKind.Array || multi.GetArrayLength() == 0 ||
                multi.EnumerateArray().Any(g => g.ValueKind != JsonValueKind.Array || g.GetArrayLength() != 1 ||
                    !Cn110ConsumableCompatibility.Integer(g[0], out int value) || value != 1))
                throw new InvalidDataException("Invalid multi-open limit flag");
            single = true;
        }
        if (single && count != 1) throw new InvalidDataException("Package permits only one opening at a time");
    }
}
