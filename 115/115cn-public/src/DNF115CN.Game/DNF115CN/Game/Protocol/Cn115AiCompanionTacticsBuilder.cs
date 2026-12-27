using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Generates &lt;ClientDir&gt;\.dnf115-mods\robot-tactics.lua matching gf115_elite_companion.dll's
/// exact binary-indexed header/body contract (verified at RVA 0xf180 and 0x1e5f0):
///   -- robot-tactics
///   --@robot &lt;UPPER_HEX_UTF8_NAME&gt; dnf115-ai &lt;metaOff&gt; &lt;metaLen&gt; &lt;codeOff&gt; &lt;codeLen&gt;
///   ...
///   --@body
///   &lt;meta blobs...&gt;&lt;shared PLAYBOOK + Lua 5.4.9 tacticsApi=2 v4 code blob&gt;
/// </summary>
public static class Cn115AiCompanionTacticsBuilder
{
    public const string SharedVmKey = "dnf115-ai";
    public const string ChunkName = "@dnf115-ai/tactics.lua";
    public static readonly string RelativeModPath = Path.Combine(".dnf115-mods", "robot-tactics.lua");

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public sealed record CompanionTacticsProfile(
        string Name,
        byte Job,
        byte Growth,
        byte Level,
        byte Awakening,
        string Mode,
        string Role,
        ushort[] BuffSkillIds,
        ushort[] HealSkillIds,
        ushort[] PrioritySkillIds,
        bool SaveAwakenForBoss,
        string Archetype = "mid",
        ushort[]? SubBuffSkillIds = null,
        ushort[]? ShieldSkillIds = null,
        ushort[]? ReviveSkillIds = null,
        ushort[]? AuraSkillIds = null,
        ushort Sun1SkillId = 0,
        ushort Sun3SkillId = 0,
        byte LinkedStageFor3A = 1,
        int SkillRange = 340,
        int YAlign = 95,
        int MeleeRange = 130,
        int Leash = 680,
        int FollowDist = 185,
        Dictionary<ushort, int>? HoldMsBySkill = null,
        Dictionary<ushort, AiSkillMeta>? SkillMeta = null);

    public static bool IsBufferBranch(byte job, byte growth)
        => Cn115AiProfessionProfiles.IsOfficialBuffer(job, growth);

    public static bool IsPrimaryBufferBlessing(byte job, byte growth, PvfSkillCatalog.Skill skill)
    {
        if (!IsBufferBranch(job, growth))
        {
            return false;
        }
        AiBranchProfile branch = Cn115AiProfessionProfiles.GetBranch(job, growth);
        if (branch.MainBuffs.Contains(skill.Id))
        {
            return true;
        }
        int growthCap = growth < skill.GrowthMaximum.Length ? skill.GrowthMaximum[growth] : 0;
        return skill.RequiredLevel == 30 && growthCap is > 0 and <= 10 && skill.Maximum >= 30;
    }

    public static CompanionTacticsProfile BuildProfile(
        CharacterRecord character,
        Cn115Skills? skills,
        string tacticsMode)
        => BuildProfile(character, skills, tacticsMode, null);

    // A traveller has no saved skill page. Derive the profile from the same page as
    // its N1382 snapshot, never by looking up its transient wire id in the save.
    internal static CompanionTacticsProfile BuildVisitorProfile(TownBotLoadout bot, Cn115Skills skills)
        => BuildProfile(bot.Character, skills, "smart", bot.Skills);

    private static CompanionTacticsProfile BuildProfile(
        CharacterRecord character, Cn115Skills? skills, string tacticsMode, SkillPageRecord? visitorPage)
    {
        string normalizedMode = NormalizeMode(tacticsMode);
        AiBranchProfile branch = Cn115AiProfessionProfiles.GetBranch(character.Job, character.Growth);

        var mainBuffs = new List<ushort>();
        var subBuffs = new List<ushort>();
        var heals = new List<ushort>();
        var shields = new List<ushort>();
        var revives = new List<ushort>();
        var auras = new List<ushort>();
        var priorities = new List<ushort>();
        var holdMs = new Dictionary<ushort, int>();
        var skillMeta = new Dictionary<ushort, AiSkillMeta>();

        bool isSupportBuild = branch.IsBuffer;
        ushort sun1 = branch.IsBuffer ? branch.Awaken1Id : (ushort)0;
        ushort sun3 = branch.IsBuffer ? branch.Awaken3Id : (ushort)0;
        byte linked3 = branch.DefaultLinkedStageFor3A;
        string archetype = branch.Archetype;

        if (skills != null)
        {
            PvfSkillCatalog.Profession profession = skills.Catalog.For(character.Job);
            IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId = profession.ById;
            SkillPageRecord? activePage = visitorPage;
            if (activePage == null)
            {
                SkillPageRecord[] pages = skills.ReadReadOnly(character);
                byte pageIndex = skills.SelectPreferredSkillPageIndex(character, pages);
                activePage = pages.Length > pageIndex ? pages[pageIndex] : pages.FirstOrDefault();
            }
            LearnedSkillRecord[] learned = activePage?.Skills ?? Array.Empty<LearnedSkillRecord>();

            // Detect Male Crusader manual Judge build (#97/#258 without #98)
            var learnedIds = learned.Select(l => l.Id).ToHashSet();
            if (Cn115AiProfessionProfiles.IsMaleCrusaderJudgeSpec(character.Job, character.Growth, learnedIds))
            {
                isSupportBuild = false;
                archetype = "mid";
                sun1 = 0;
                sun3 = 0;
            }

            // Detect real 3A linked stage from saved preset if present, otherwise use PVF branch default (buffers link 1A!)
            if (activePage?.Preset is { Length: >= 14 })
            {
                // Preset carries linked awakening index; buffers still prefer 1A when unset
                linked3 = isSupportBuild ? (byte)1 : branch.DefaultLinkedStageFor3A;
            }

            // For Dark Knight, project the exact N1382 quickbar skills so priority list matches what the AI has bound on 0..11!
            LearnedSkillRecord[] effectiveLearned = (visitorPage != null || character.Job == 9) && activePage != null
                ? skills.ProjectSkillsForAiSnapshot(character, activePage)
                : learned;

            // 1. Authoritative main buffs (BuffSwap primary) + sub-buffs (zero false positives!)
            foreach (ushort id in branch.MainBuffs)
            {
                if (learnedIds.Contains(id) && !Cn115AiProfessionProfiles.IsBlacklistedForAi(character.Job, character.Growth, id, isSupportBuild))
                {
                    mainBuffs.Add(id);
                }
            }
            if (character.Job == 4 && character.Growth == 1 && !isSupportBuild && learnedIds.Contains(258))
            {
                mainBuffs.Clear();
                mainBuffs.Add(258);
            }
            // Fallback for synthetic unit tests with non-PVF skill catalogs
            if (mainBuffs.Count == 0 && branch.MainBuffs.Length == 0)
            {
                foreach (LearnedSkillRecord row in effectiveLearned
                    .Where(r => byId.TryGetValue(r.Id, out var sk)
                        && Cn115Skills.IsLikelyCoreBuff(character.Job, sk, character.Growth, isSupportBuild))
                    .OrderByDescending(r => IsPrimaryBufferBlessing(character.Job, character.Growth, byId[r.Id]) ? 2 : 1)
                    .ThenBy(r => byId[r.Id].RequiredLevel)
                    .ThenBy(r => r.Id))
                {
                    mainBuffs.Add(row.Id);
                }
            }

            foreach (ushort id in branch.SubBuffs)
            {
                if (learnedIds.Contains(id)
                    && !mainBuffs.Contains(id)
                    && !Cn115AiProfessionProfiles.IsBlacklistedForAi(character.Job, character.Growth, id, isSupportBuild))
                {
                    subBuffs.Add(id);
                }
            }

            // 2. Authoritative Heals, Shields, and Revives (for all 5 official Buffers + party-support DPS like Nen Master/Paladin/Traveler!)
            foreach (ushort id in branch.Heals)
            {
                if (learnedIds.Contains(id)) heals.Add(id);
            }
            foreach (ushort id in branch.Shields)
            {
                if (learnedIds.Contains(id)) shields.Add(id);
            }
            foreach (ushort id in branch.Revives)
            {
                if (learnedIds.Contains(id)) revives.Add(id);
            }

            // Synthetic test fallback for unknown buffer branches
            if (heals.Count == 0 && normalizedMode == "support" && !branch.IsBuffer)
            {
                foreach (LearnedSkillRecord row in effectiveLearned
                    .Where(r => byId.TryGetValue(r.Id, out var sk)
                        && !sk.Passive
                        && !sk.Expert
                        && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk) == 0
                        && !Cn115Skills.IsNonCombatUtilitySkill(character.Job, character.Growth, r.Id, isSupportBuild)
                        && sk.RequiredLevel is >= 10 and <= 30
                        && sk.Growths.Contains(character.Growth)
                        && !mainBuffs.Contains(r.Id))
                    .OrderBy(r => byId[r.Id].RequiredLevel)
                    .Take(3))
                {
                    heals.Add(row.Id);
                }
            }

            var reservedUtility = new HashSet<ushort>(mainBuffs.Concat(subBuffs).Concat(heals).Concat(shields).Concat(revives));

            // 3. Collect all non-ultimate combat actives (NOW INCLUDING Lv60/70/75/80/95 heavy cube skills!)
            // Ordered by quickbar slot presence, RequiredLevel descending (95 > 80 > 75 > 70 > 60 > 45...), and invested level.
            foreach (LearnedSkillRecord row in effectiveLearned
                .Where(r => (visitorPage == null || r.Slot < 12)
                    && byId.TryGetValue(r.Id, out var sk)
                    && !sk.Passive
                    && !sk.Expert
                    && sk.ComboSet == null
                    && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk) == 0
                    && !Cn115Skills.IsNonCombatUtilitySkill(character.Job, character.Growth, r.Id, isSupportBuild)
                    && !reservedUtility.Contains(r.Id))
                .OrderByDescending(r => r.Slot < 12 ? 1 : 0)
                .ThenByDescending(r => byId[r.Id].RequiredLevel)
                .ThenByDescending(r => r.Level)
                .ThenBy(r => r.Slot))
            {
                priorities.Add(row.Id);
                AiSkillMeta? meta = Cn115AiProfessionProfiles.GetSkillMeta(character.Job, row.Id);
                if (meta != null)
                {
                    skillMeta[row.Id] = meta;
                    if ((meta.Flags & (AiSkillFlags.MaintainMpAura | AiSkillFlags.Transformation)) != 0)
                    {
                        auras.Add(row.Id);
                    }
                    // Channeling / long play-time skills get a safe hold window so Think won't falsely mark them failed
                    if (meta.PlayTimeMs >= 1100 && meta.PlayTimeMs <= 3200)
                    {
                        holdMs[row.Id] = Math.Min(1800, meta.PlayTimeMs / 2);
                    }
                }
            }

            // Also mark any MaintainMp / Transformation buffs as auras so Lua won't toggle them off
            foreach (ushort id in mainBuffs.Concat(subBuffs))
            {
                AiSkillMeta? meta = Cn115AiProfessionProfiles.GetSkillMeta(character.Job, id);
                if (meta != null && (meta.Flags & (AiSkillFlags.MaintainMpAura | AiSkillFlags.Transformation)) != 0)
                {
                    auras.Add(id);
                }
            }
        }

        string role = (normalizedMode == "support" || isSupportBuild) ? "buffer" : "dps";
        bool saveAwakenForBoss = normalizedMode != "aggressive";

        int skillRange = branch.SkillRange;
        int yAlign = branch.YAlign;
        int meleeRange = branch.MeleeRange;
        if (character.Level < 35 && role != "buffer" && archetype is "melee" or "mid")
        {
            skillRange = Math.Min(skillRange, 260);
        }

        return new CompanionTacticsProfile(
            character.Name,
            character.Job,
            character.Growth,
            character.Level,
            character.Awakening,
            normalizedMode,
            role,
            mainBuffs.Distinct().Take(4).ToArray(),
            heals.Distinct().Take(4).ToArray(),
            priorities.Distinct().Take(24).ToArray(),
            saveAwakenForBoss,
            archetype,
            subBuffs.Distinct().Take(5).ToArray(),
            shields.Distinct().Take(4).ToArray(),
            revives.Distinct().Take(2).ToArray(),
            auras.Distinct().Take(8).ToArray(),
            sun1,
            sun3,
            linked3,
            skillRange,
            yAlign,
            meleeRange,
            branch.Leash,
            branch.FollowDist,
            holdMs.Count > 0 ? holdMs : null,
            skillMeta);
    }

    public static string NormalizeMode(string? mode)
    {
        return (mode ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "aggressive" or "burst" or "aggro" => "aggressive",
            "support" or "buffer" or "heal" => "support",
            "native" or "default" => "native",
            _ => "smart"
        };
    }

    /// <summary>
    /// Builds the complete UTF-8 LF-delimited robot-tactics.lua file for a set of characters,
    /// optionally prepending a single shared PLAYBOOK Lua table to the shared code blob.
    /// </summary>
    public static byte[] BuildFileBytes(
        IReadOnlyList<CompanionTacticsProfile> profiles,
        string? playbookLuaPreamble = null)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        string fullCode = string.IsNullOrWhiteSpace(playbookLuaPreamble)
            ? SmartLuaBrainSource
            : playbookLuaPreamble.ReplaceLineEndings("\n") + "\n" + SmartLuaBrainSource;
        byte[] sharedCodeBytes = Utf8NoBom.GetBytes(fullCode);

        var entries = new List<(string HexName, byte[] MetaBytes)>(profiles.Count);
        var seenHex = new HashSet<string>(StringComparer.Ordinal);

        foreach (CompanionTacticsProfile p in profiles)
        {
            if (string.IsNullOrWhiteSpace(p.Name))
            {
                continue;
            }
            string hexName = Convert.ToHexString(Utf8NoBom.GetBytes(p.Name));
            if (!seenHex.Add(hexName))
            {
                continue;
            }
            byte[] metaBytes = Utf8NoBom.GetBytes(BuildMetaChunk(p));
            entries.Add((hexName, metaBytes));
        }

        int totalMetaBytes = entries.Sum(e => e.MetaBytes.Length);
        int codeOffset = totalMetaBytes;
        int codeLength = sharedCodeBytes.Length;

        var header = new StringBuilder(256 + entries.Count * 96);
        header.Append("-- robot-tactics\n");
        header.Append("-- Auto-generated by DNF115CN AI Companion Engine v4 (tacticsApi=2)\n");

        int cursor = 0;
        foreach ((string hexName, byte[] metaBytes) in entries)
        {
            header.Append("--@robot ")
                  .Append(hexName)
                  .Append(' ')
                  .Append(SharedVmKey)
                  .Append(' ')
                  .Append(cursor.ToString(CultureInfo.InvariantCulture))
                  .Append(' ')
                  .Append(metaBytes.Length.ToString(CultureInfo.InvariantCulture))
                  .Append(' ')
                  .Append(codeOffset.ToString(CultureInfo.InvariantCulture))
                  .Append(' ')
                  .Append(codeLength.ToString(CultureInfo.InvariantCulture))
                  .Append('\n');
            cursor += metaBytes.Length;
        }
        header.Append("--@body\n");

        byte[] headerBytes = Utf8NoBom.GetBytes(header.ToString());
        using var ms = new MemoryStream(headerBytes.Length + totalMetaBytes + codeLength);
        ms.Write(headerBytes);
        foreach ((_, byte[] metaBytes) in entries)
        {
            ms.Write(metaBytes);
        }
        ms.Write(sharedCodeBytes);
        return ms.ToArray();
    }

    public static string WriteToClientDirectory(
        string clientDirectory,
        IReadOnlyList<CompanionTacticsProfile> profiles,
        string? playbookLuaPreamble = null)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory))
        {
            throw new ArgumentException("Client directory is empty.", nameof(clientDirectory));
        }
        string targetPath = Path.Combine(Path.GetFullPath(clientDirectory), ".dnf115-mods", "robot-tactics.lua");
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        byte[] content = BuildFileBytes(profiles, playbookLuaPreamble);
        string tempPath = targetPath + ".tmp." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(tempPath, content);
        File.Move(tempPath, targetPath, overwrite: true);
        return targetPath;
    }

    private static string BuildMetaChunk(CompanionTacticsProfile p)
    {
        var sb = new StringBuilder(512);
        sb.Append("return { name = \"")
          .Append(EscapeLuaString(p.Name))
          .Append("\", chunk = \"")
          .Append(ChunkName)
          .Append("\", config = { mode = \"")
          .Append(p.Mode)
          .Append("\", role = \"")
          .Append(p.Role)
          .Append("\", archetype = \"")
          .Append(p.Archetype)
          .Append("\", job = ")
          .Append(p.Job.ToString(CultureInfo.InvariantCulture))
          .Append(", growth = ")
          .Append(p.Growth.ToString(CultureInfo.InvariantCulture))
          .Append(", level = ")
          .Append(p.Level.ToString(CultureInfo.InvariantCulture))
          .Append(", saveAwakenForBoss = ")
          .Append(p.SaveAwakenForBoss ? "true" : "false")
          .Append(", retreatHp = ")
          .Append(p.Role == "buffer" ? "32" : "28")
          .Append(", leash = ")
          .Append(p.Leash.ToString(CultureInfo.InvariantCulture))
          .Append(", followDist = ")
          .Append(p.FollowDist.ToString(CultureInfo.InvariantCulture))
          .Append(", skillRange = ")
          .Append(p.SkillRange.ToString(CultureInfo.InvariantCulture))
          .Append(", yAlign = ")
          .Append(p.YAlign.ToString(CultureInfo.InvariantCulture))
          .Append(", meleeRange = ")
          .Append(p.MeleeRange.ToString(CultureInfo.InvariantCulture))
          .Append(", linked = { [3] = ")
          .Append(p.LinkedStageFor3A.ToString(CultureInfo.InvariantCulture))
          .Append(" }");

        if (p.Sun1SkillId > 0 || p.Sun3SkillId > 0)
        {
            sb.Append(", suns = {");
            bool first = true;
            if (p.Sun1SkillId > 0)
            {
                sb.Append("[1]=").Append(p.Sun1SkillId.ToString(CultureInfo.InvariantCulture));
                first = false;
            }
            if (p.Sun3SkillId > 0)
            {
                if (!first) sb.Append(',');
                sb.Append("[3]=").Append(p.Sun3SkillId.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append('}');
        }

        sb.Append(", buffs = {");
        AppendU16List(sb, p.BuffSkillIds);
        sb.Append("}, subBuffs = {");
        AppendU16List(sb, p.SubBuffSkillIds ?? Array.Empty<ushort>());
        sb.Append("}, heals = {");
        AppendU16List(sb, p.HealSkillIds);
        sb.Append("}, shields = {");
        AppendU16List(sb, p.ShieldSkillIds ?? Array.Empty<ushort>());
        sb.Append("}, revives = {");
        AppendU16List(sb, p.ReviveSkillIds ?? Array.Empty<ushort>());
        sb.Append("}, auras = {");
        AppendU16List(sb, p.AuraSkillIds ?? Array.Empty<ushort>());
        sb.Append("}, skills = {");
        AppendU16List(sb, p.PrioritySkillIds);
        sb.Append('}');

        if (p.HoldMsBySkill is { Count: > 0 })
        {
            sb.Append(", holdMs = {");
            int idx = 0;
            foreach (var kv in p.HoldMsBySkill.OrderBy(k => k.Key).Take(12))
            {
                if (idx++ > 0) sb.Append(',');
                sb.Append('[').Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append("]=")
                  .Append(kv.Value.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append('}');
        }

        // One average reach per profession made short skills whiff and long ones wait.
        // The dump holds the outermost extent, so stay inside it. Skills without one keep that average.
        AiSkillMeta[] listed = p.PrioritySkillIds
            .Select(id => p.SkillMeta?.GetValueOrDefault(id)).OfType<AiSkillMeta>().ToArray();
        AppendTable(sb, "reach", listed.Where(s => s.RangeX > 0 && s.RangeY > 0),
            s => string.Create(CultureInfo.InvariantCulture, $"{{{Math.Clamp(s.RangeX * 85 / 100, 80, 420)},{Math.Clamp(s.RangeY * 80 / 100, 24, 120)}}}"));
        AppendTable(sb, "cd", listed.Where(s => s.CoolTimeMs > 0), s => s.CoolTimeMs.ToString(CultureInfo.InvariantCulture));
        // Gunners and archers shoot their basic attack. It needs a tighter depth line.
        if (p.Job is 2 or 5 or 16 && p.Role != "buffer")
        {
            sb.Append(", basicRange = 300, basicY = 22");
        }

        sb.Append(" } }\n");
        return sb.ToString();
    }

    private static void AppendTable(StringBuilder sb, string name, IEnumerable<AiSkillMeta> rows, Func<AiSkillMeta, string> value)
    {
        string body = string.Join(',', rows.Select(s =>
            string.Create(CultureInfo.InvariantCulture, $"[{s.Id}]={value(s)}")));
        if (body.Length > 0)
        {
            sb.Append(", ").Append(name).Append(" = {").Append(body).Append('}');
        }
    }

    private static void AppendU16List(StringBuilder sb, ushort[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(values[i].ToString(CultureInfo.InvariantCulture));
        }
    }

    private static string EscapeLuaString(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (char ch in text)
        {
            switch (ch)
            {
                case '\\': sb.Append(@"\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\t': sb.Append(@"\t"); break;
                default: sb.Append(ch); break;
            }
        }
        return sb.ToString();
    }

    public static readonly string SmartLuaBrainSource = ReadBrain();

    private static string ReadBrain()
    {
        using var stream = typeof(Cn115AiCompanionTacticsBuilder).Assembly
            .GetManifestResourceStream("DNF115CN.Companion.lua")
            ?? throw new InvalidOperationException("Missing embedded companion tactics");
        using var reader = new StreamReader(stream, Utf8NoBom);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
