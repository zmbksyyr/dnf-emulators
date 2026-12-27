using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Pvf;

/// <summary>
/// In-place existing-path stackable (.stk) normalizer for CN115 Cash Shop preview completion
/// and opening compatibility. Converts nested stackable boxes, pure [booster] aura/pet/title/
/// weapon/avatar boxes, and [usable cera package]/[cera package] pet eggs into canonical
/// [booster selection] scripts referencing direct .equ items so both DNF.exe CeraShopPreview
/// and server Cn115PackageOpenHandler / PvfSelectionTable work seamlessly.
/// Also strips obsolete event [need material] costs from synced Cash Shop items.
/// </summary>
public static class CeraShopPreviewPatcher
{
    public sealed record Result(
        IReadOnlyDictionary<string, byte[]> Replacements,
        int ConvertedPreviewCount,
        int StrippedNeedMaterialOnlyCount,
        int AlreadyPreviewableCount,
        int SkippedUnconvertibleCount,
        IReadOnlyList<uint> UnconvertibleItemIds);

    private static readonly HashSet<string> BodyAvatarSlots = new(StringComparer.Ordinal)
    {
        "[hat avatar]", "[hair avatar]", "[face avatar]", "[breast avatar]",
        "[coat avatar]", "[pants avatar]", "[waist avatar]", "[shoes avatar]", "[skin avatar]"
    };

    private static readonly HashSet<string> PreviewUnder0xB = new(StringComparer.Ordinal)
    {
        "[hat avatar]", "[hair avatar]", "[face avatar]", "[breast avatar]",
        "[coat avatar]", "[pants avatar]", "[waist avatar]", "[shoes avatar]", "[skin avatar]",
        "[title name]", "[weapon avatar]", "[aurora avatar]"
    };

    // Exact 18-job canonical order & string-table keys verified from clean PVF 490720279.stk
    private static readonly (string JobToken, string CategoryKey, string FallbackLabel)[] CanonicalJobs =
    [
        ("[swordman]",         "<13::booster_category_1>",   "鬼剑士(男)"),
        ("[at swordman]",      "<13::booster_category_2>",   "鬼剑士(女)"),
        ("[at fighter]",       "<13::booster_category_4>",   "格斗家(男)"),
        ("[fighter]",          "<13::booster_category_5>",   "格斗家(女)"),
        ("[gunner]",           "<13::booster_category_7>",   "神枪手(男)"),
        ("[at gunner]",        "<13::booster_category_8>",   "神枪手(女)"),
        ("[at mage]",          "<13::booster_category_10>",  "魔法师(男)"),
        ("[mage]",             "<13::booster_category_11>",  "魔法师(女)"),
        ("[priest]",           "<13::booster_category_13>",  "光职者(男)"),
        ("[at priest]",        "<13::booster_category_14>",  "光职者(女)"),
        ("[thief]",            "<13::booster_category_15>",  "暗夜使者"),
        ("[knight]",           "<13::booster_category_72>",  "守护者"),
        ("[demonic lancer]",   "<13::booster_category_73>",  "魔枪士"),
        ("[gun blader]",       "<13::booster_category_92>",  "枪剑士"),
        ("[archer]",           "<13::booster_category_114>", "弓箭手"),
        ("[imperial knight]",  "<13::booster_category_117>", "帝国骑士"),
        ("[demonic swordman]", "<13::booster_category_19>",  "黑暗武士"),
        ("[creator mage]",     "<13::booster_category_20>",  "缔造者")
    ];

    private static readonly Dictionary<string, int> JobTokenToCanonicalIndex =
        CanonicalJobs.Select((j, i) => (j.JobToken, i)).ToDictionary(x => x.JobToken, x => x.i, StringComparer.Ordinal);

    private static readonly string[] StyleTypeKeys =
    [
        "<13::booster_category_type1>",
        "<13::booster_category_type2>",
        "<13::booster_category_type3>",
        "<13::booster_category_type4>"
    ];

    // Witness clean .stk IDs that contain every canonical tag and <13::booster_category_*> Kind=8 ref
    private static readonly uint[] WitnessStackableIds = [490720279u, 490720281u, 490720282u, 490720283u, 490720322u, 490720341u];

    private static readonly HashSet<string> StripOnConversionSections = new(StringComparer.Ordinal)
    {
        "[stackable type]",
        "[booster info]",
        "[package data]",
        "[package data selection]",
        "[package data include usable period]",
        "[booster category num]",
        "[booster selection num]",
        "[booster select category]",
        "[booster category name]",
        "[booster category name renewal]",
        "[default select auto job and growType]",
        "[default select auto growType]",
        "[booster auto select second category by growtype]",
        "[hide booster info]",
        "[need material]",
        "[lottery ani type]",
        "[lottery ani info]",
        "[booster equipment grade]",
        "[booster equipment upgrade]",
        "[booster equipment separate]",
        "[action type]",
        "[alternative booster info]",
        "[oath item booster]",
        "[avatar package preview info]",
        "[booster material]",
        "[booster message show item]",
        "[recommand mark booster]",
        "[use broadcast]",
        "[booster result period restrict item]",
        "[booster recommend type]",
        "[string data]",
        "[int data]"
    };

    private static readonly HashSet<string> StripOnConversionNestedInnerTags = new(StringComparer.Ordinal)
    {
        "[avatar]", "[special avatar]", "[equipment]", "[stackable]", "[etc]", "[creature]",
        "[emblem]", "[enchant card]", "[cera]", "[booster]", "[charactor]", "[grow type]",
        "[default select]", "[recommend]", "[emblem list]"
    };

    public static Result BuildPatches(
        PvfArchive archive,
        CeraShopPvfSync.UnicodeAppendPool appendPool,
        IEnumerable<uint> targetItemIds,
        bool stripNeedMaterial = true)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(appendPool);
        ArgumentNullException.ThrowIfNull(targetItemIds);

        var stkMap = LoadList(archive, CeraShopPvfSync.StackableListPath, "stackable/");
        var equMap = LoadList(archive, CeraShopPvfSync.EquipmentListPath, "equipment/");

        // Track exact Kind=8 string-table reference offsets & tag offsets from witness scripts
        var kind8Offsets = new Dictionary<string, int>(StringComparer.Ordinal);
        void IndexScriptRefs(byte[] raw)
        {
            appendPool.IndexWitness(archive.Strings, raw);
            if (raw.Length % PvfScriptDecoder.TokenSize != 0) return;
            for (int off = 0; off < raw.Length; off += PvfScriptDecoder.TokenSize)
            {
                if (raw[off] == 8)
                {
                    int encOff = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(off + 1, 4));
                    if (encOff >= 0)
                    {
                        string text = archive.Strings.Resolve(encOff);
                        kind8Offsets.TryAdd(text, encOff);
                    }
                }
            }
        }

        foreach (uint wid in WitnessStackableIds)
        {
            if (stkMap.TryGetValue(wid, out string? wp) && archive.FindIndex(wp) >= 0)
            {
                IndexScriptRefs(archive.ReadRaw(wp));
            }
        }

        var equCache = new Dictionary<uint, EquMeta?>();
        EquMeta? GetEqu(uint id)
        {
            if (equCache.TryGetValue(id, out var cached)) return cached;
            if (!equMap.TryGetValue(id, out string? path) || archive.FindIndex(path) < 0) return equCache[id] = null;
            PvfToken[] toks = PvfTokens.Decode(archive.ReadRaw(path), archive.Strings);
            string eqType = "";
            var jobs = new List<string>();
            string? tag = null;
            foreach (var t in toks)
            {
                if (t.Kind == 3 && t.Text != null) { tag = t.Text; continue; }
                if (tag == "[equipment type]" && eqType.Length == 0 && t.Text != null) eqType = t.Text;
                else if (tag == "[usable job]" && t.Text != null) jobs.Add(t.Text);
            }
            return equCache[id] = new EquMeta(id, eqType, jobs.ToArray());
        }

        var stkCache = new Dictionary<uint, ParsedStk?>();
        ParsedStk? GetStk(uint id)
        {
            if (stkCache.TryGetValue(id, out var cached)) return cached;
            if (!stkMap.TryGetValue(id, out string? path) || archive.FindIndex(path) < 0) return stkCache[id] = null;
            byte[] raw = archive.ReadRaw(path);
            IndexScriptRefs(raw);
            PvfToken[] toks = PvfTokens.Decode(raw, archive.Strings);
            return stkCache[id] = ParseStk(id, path, raw, toks);
        }

        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var unconvertible = new List<uint>();
        int convertedPreview = 0;
        int strippedMatOnly = 0;
        int alreadyOk = 0;

        foreach (uint itemId in targetItemIds.Distinct())
        {
            ParsedStk? stk = GetStk(itemId);
            if (stk == null) continue;

            // Skip damage font / non-box consumables that have no package/booster/selection data
            bool isBox = stk.Categories.Count > 0 || stk.BoosterGroups.Count > 0 || stk.PackageItems.Count > 0;
            if (!isBox)
            {
                if (stripNeedMaterial && stk.HasNeedMaterial)
                {
                    byte[] stripped = StripOnlyNeedMaterial(stk.RawBytes, stk.Tokens);
                    if (!stripped.AsSpan().SequenceEqual(stk.RawBytes))
                    {
                        replacements[stk.Path] = stripped;
                        strippedMatOnly++;
                    }
                }
                continue;
            }

            bool previewOk = IsAlreadyClientPreviewable(stk, GetEqu, GetStk);
            if (previewOk)
            {
                alreadyOk++;
                if (stripNeedMaterial && stk.HasNeedMaterial)
                {
                    byte[] stripped = StripOnlyNeedMaterial(stk.RawBytes, stk.Tokens);
                    if (!stripped.AsSpan().SequenceEqual(stk.RawBytes))
                    {
                        replacements[stk.Path] = stripped;
                        strippedMatOnly++;
                    }
                }
                continue;
            }

            // Needs conversion to direct [booster selection]!
            var converted = TryConvertToPreviewableSelection(stk, GetEqu, GetStk, appendPool, kind8Offsets);
            if (converted != null)
            {
                replacements[stk.Path] = converted;
                convertedPreview++;
            }
            else
            {
                unconvertible.Add(itemId);
                if (stripNeedMaterial && stk.HasNeedMaterial)
                {
                    byte[] stripped = StripOnlyNeedMaterial(stk.RawBytes, stk.Tokens);
                    if (!stripped.AsSpan().SequenceEqual(stk.RawBytes))
                    {
                        replacements[stk.Path] = stripped;
                        strippedMatOnly++;
                    }
                }
            }
        }

        return new Result(replacements, convertedPreview, strippedMatOnly, alreadyOk, unconvertible.Count, unconvertible);
    }

    private static bool IsAlreadyClientPreviewable(
        ParsedStk stk,
        Func<uint, EquMeta?> getEqu,
        Func<uint, ParsedStk?> getStk)
    {
        if (stk.PackageItems.Count > 0 && stk.Stype is "[usable cera package]" or "[cera package]")
        {
            // Only [package data] (NOT [package data selection] or [package data include usable period])
            // is previewed by CeraShopPreview and supported by server Cn115PackageOpenHandler.
            if (!stk.HasStandardPackageData || stk.HasNonStandardPackageData)
            {
                return false;
            }
            foreach (var it in stk.PackageItems)
            {
                var eq = getEqu(it.ItemId);
                if (eq != null && PreviewUnder0xB.Contains(eq.EqType))
                {
                    return true;
                }
                if (eq == null && getStk(it.ItemId) is { } child && child.Stype == "[booster selection]" && child.Categories.Count > 0)
                {
                    uint firstId = child.Categories[0].Items.FirstOrDefault().ItemId;
                    var ceq = getEqu(firstId);
                    if (ceq != null && (BodyAvatarSlots.Contains(ceq.EqType) || ceq.EqType == "[aurora avatar]"))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        if (stk.Stype == "[booster selection]" && stk.Categories.Count > 0)
        {
            if (stk.HasMalformedSelection)
            {
                return false;
            }
            uint firstId = stk.Categories[0].Items.FirstOrDefault().ItemId;
            return getEqu(firstId) != null;
        }

        return false;
    }

    private static byte[]? TryConvertToPreviewableSelection(
        ParsedStk root,
        Func<uint, EquMeta?> getEqu,
        Func<uint, ParsedStk?> getStk,
        CeraShopPvfSync.UnicodeAppendPool appendPool,
        Dictionary<string, int> kind8Offsets)
    {
        // Step 1: Recursively expand box into flat delivery variants
        var visiting = new HashSet<uint>();
        var expansion = ExpandToVariants(root, getEqu, getStk, visiting, depth: 0);
        if (expansion.Variants.Count == 0)
        {
            return null;
        }

        // Classify what primary cosmetic kind we have
        var allDirectEqus = expansion.Variants
            .SelectMany(v => v.Items)
            .Select(x => (Entry: x, Equ: getEqu(x.ItemId)))
            .Where(x => x.Equ != null)
            .ToList();
        if (allDirectEqus.Count == 0)
        {
            return null;
        }

        bool hasBodyAvatars = allDirectEqus.Any(x => BodyAvatarSlots.Contains(x.Equ!.EqType));
        bool hasWeapons = allDirectEqus.Any(x => x.Equ!.EqType == "[weapon avatar]");
        bool hasAuras = allDirectEqus.Any(x => x.Equ!.EqType == "[aurora avatar]");
        bool hasCreatures = allDirectEqus.Any(x => x.Equ!.EqType == "[creature]");
        bool hasTitles = allDirectEqus.Any(x => x.Equ!.EqType == "[title name]");
        bool hasArtifacts = allDirectEqus.Any(x => x.Equ!.EqType.StartsWith("[artifact ", StringComparison.Ordinal));

        List<BuiltCategory> builtCategories;
        int[] catNumArgs;
        int selNum;
        bool autoJob;
        List<NameToken> catNames;
        bool forceAllJobs = false;

        if (hasBodyAvatars)
        {
            // Keep variants that actually deliver body avatars
            var bodyVariants = expansion.Variants
                .Select(v =>
                {
                    var avatars = v.Items
                        .Where(x => getEqu(x.ItemId) is { } eq && (BodyAvatarSlots.Contains(eq.EqType) || eq.EqType == "[weapon avatar]"))
                        .DistinctBy(x => x.ItemId)
                        .ToList();
                    return new AvatarVariant(avatars, v.LabelKey, v.JobC1Hint);
                })
                .Where(v => v.Avatars.Any(a => getEqu(a.ItemId) is { } eq && BodyAvatarSlots.Contains(eq.EqType)))
                .ToList();

            if (bodyVariants.Count == 0) return null;

            // Group variants by canonical job c1 (0..17). If an avatar's usable jobs list multiple canonical jobs
            // (e.g. [swordman] + [demonic swordman]), place the variant under EACH matching canonical job.
            var byJob = new SortedDictionary<int, List<AvatarVariant>>();
            foreach (var v in bodyVariants)
            {
                var jobIndices = ResolveVariantJobIndices(v, getEqu);
                foreach (int c1 in jobIndices)
                {
                    if (!byJob.TryGetValue(c1, out var list)) byJob[c1] = list = new List<AvatarVariant>();
                    // Deduplicate identical avatar sets within same job
                    string sig = string.Join(",", v.Avatars.Select(a => a.ItemId).OrderBy(x => x));
                    if (!list.Any(existing => string.Join(",", existing.Avatars.Select(a => a.ItemId).OrderBy(x => x)) == sig))
                    {
                        list.Add(v);
                    }
                }
            }

            if (byJob.Count == 0) return null;

            // Cap styles per job at 32 for mega-compilation boxes to stay well within PVF budget & byte limits
            const int MaxStylesPerJob = 32;
            foreach (int c1 in byJob.Keys.ToList())
            {
                if (byJob[c1].Count > MaxStylesPerJob)
                {
                    byJob[c1] = byJob[c1].Take(MaxStylesPerJob).ToList();
                }
            }

            selNum = 0; // Deliver full set in chosen category!
            builtCategories = new List<BuiltCategory>();
            catNames = new List<NameToken>();

            if (byJob.Count == 1)
            {
                var onlyList = byJob.Values.First();
                autoJob = false;
                if (onlyList.Count == 1)
                {
                    catNumArgs = [0];
                    builtCategories.Add(new BuiltCategory(0, 0, BuildAvatarPayload(onlyList[0].Avatars, getEqu)));
                    catNames.Add(ResolveNameToken("<13::booster_category_defaulttext_7>", "选择装扮", kind8Offsets, appendPool));
                }
                else
                {
                    catNumArgs = [1, onlyList.Count];
                    catNames.Add(ResolveNameToken("<13::booster_category_defaulttext_7>", "选择装扮", kind8Offsets, appendPool));
                    for (int idx = 0; idx < onlyList.Count; idx++)
                    {
                        builtCategories.Add(new BuiltCategory((byte)idx, 0, BuildAvatarPayload(onlyList[idx].Avatars, getEqu)));
                        catNames.Add(ResolveStyleNameToken(onlyList[idx].LabelKey, idx, kind8Offsets, appendPool));
                    }
                }
            }
            else
            {
                forceAllJobs = true;
                autoJob = true;
                int numJobs = byJob.Count;
                int maxStyles = byJob.Values.Max(l => l.Count);
                if (maxStyles == 1)
                {
                    catNumArgs = [1, numJobs];
                    catNames.Add(ResolveNameToken("<13::booster_category_defaulttext_0>", "选择职业", kind8Offsets, appendPool));
                    int jIdx = 0;
                    foreach (var (c1, list) in byJob)
                    {
                        builtCategories.Add(new BuiltCategory((byte)jIdx, 0, BuildAvatarPayload(list[0].Avatars, getEqu)));
                        catNames.Add(ResolveJobNameToken(c1, kind8Offsets, appendPool));
                        jIdx++;
                    }
                }
                else
                {
                    catNumArgs = [2, numJobs, maxStyles];
                    catNames.Add(ResolveNameToken("<13::booster_category_defaulttext_0>", "选择职业", kind8Offsets, appendPool));
                    foreach (int c1 in byJob.Keys)
                    {
                        catNames.Add(ResolveJobNameToken(c1, kind8Offsets, appendPool));
                    }
                    catNames.Add(ResolveNameToken("<13::booster_category_defaulttext_7>", "选择装扮", kind8Offsets, appendPool));

                    int jIdx = 0;
                    foreach (var (c1, list) in byJob)
                    {
                        for (int sIdx = 0; sIdx < maxStyles; sIdx++)
                        {
                            // For jagged multi-year compilations where newer jobs have fewer years, pad cleanly with last style
                            AvatarVariant chosen = sIdx < list.Count ? list[sIdx] : list[^1];
                            builtCategories.Add(new BuiltCategory((byte)jIdx, (byte)sIdx, BuildAvatarPayload(chosen.Avatars, getEqu)));
                            catNames.Add(ResolveStyleNameToken(chosen.LabelKey, sIdx, kind8Offsets, appendPool));
                        }
                        jIdx++;
                    }
                }
            }
        }
        else if (hasWeapons && !hasAuras && !hasCreatures && !hasTitles)
        {
            // Group weapon avatars by canonical job c1
            var byJob = new SortedDictionary<int, List<RewardItem>>();
            foreach (var x in allDirectEqus.Where(e => e.Equ!.EqType == "[weapon avatar]"))
            {
                var jobIndices = ResolveEquJobIndices(x.Equ!);
                foreach (int c1 in jobIndices)
                {
                    if (!byJob.TryGetValue(c1, out var list)) byJob[c1] = list = new List<RewardItem>();
                    if (!list.Any(existing => existing.ItemId == x.Entry.ItemId))
                    {
                        list.Add(x.Entry);
                    }
                }
            }
            if (byJob.Count == 0) return null;

            builtCategories = new List<BuiltCategory>();
            catNames = new List<NameToken>();
            int maxPerJob = byJob.Values.Max(l => l.Count);
            selNum = maxPerJob > 1 ? 1 : 0;

            if (byJob.Count == 1)
            {
                autoJob = false;
                catNumArgs = [0];
                var items = byJob.Values.First().Take(250).ToList();
                builtCategories.Add(new BuiltCategory(0, 0, BuildAvatarPayload(items, getEqu)));
                catNames.Add(ResolveNameToken("<13::booster_category_defaulttext_7>", "选择装扮", kind8Offsets, appendPool));
            }
            else
            {
                forceAllJobs = true;
                autoJob = true;
                catNumArgs = [1, byJob.Count];
                catNames.Add(ResolveNameToken("<13::booster_category_defaulttext_0>", "选择职业", kind8Offsets, appendPool));
                int jIdx = 0;
                foreach (var (c1, list) in byJob)
                {
                    var items = list.Take(250).ToList();
                    builtCategories.Add(new BuiltCategory((byte)jIdx, 0, BuildAvatarPayload(items, getEqu)));
                    catNames.Add(ResolveJobNameToken(c1, kind8Offsets, appendPool));
                    jIdx++;
                }
            }
        }
        else if (hasAuras && !hasCreatures && !hasTitles)
        {
            var auras = allDirectEqus
                .Where(e => e.Equ!.EqType == "[aurora avatar]")
                .Select(e => e.Entry)
                .DistinctBy(e => e.ItemId)
                .Take(250)
                .ToList();
            if (auras.Count == 0) return null;

            autoJob = false;
            catNumArgs = [0];
            selNum = 1; // Matches official 490720281.stk (works for 1 or N auras!)
            builtCategories = [new BuiltCategory(0, 0, BuildAvatarPayload(auras, getEqu))];
            catNames = [ResolveNameToken("<13::booster_category_defaulttext_7>", "选择光环", kind8Offsets, appendPool)];
        }
        else if (hasCreatures || hasTitles || hasArtifacts)
        {
            // Priority filter so companion random junk (e.g. strawberry or random food) doesn't dilute preview choices,
            // while keeping full fixed multi-piece pet equipment sets (red+blue+green) together when selNum=0!
            string primaryKind = hasCreatures ? "creature" : (hasTitles ? "title" : "artifact");
            bool MatchesPrimary(EquMeta eq) => primaryKind switch
            {
                "creature" => eq.EqType == "[creature]",
                "title" => eq.EqType == "[title name]",
                _ => eq.EqType.StartsWith("[artifact ", StringComparison.Ordinal)
            };

            var primaryItems = allDirectEqus
                .Where(e => MatchesPrimary(e.Equ!))
                .Select(e => e.Entry)
                .DistinctBy(e => e.ItemId)
                .Take(250)
                .ToList();
            if (primaryItems.Count == 0) return null;

            // Fixed multi-piece set (e.g., 3-piece pet equipment set box where expansion produced 1 variant with >=2 items):
            // deliver ALL pieces with selNum = 0! Otherwise let player choose 1 with selNum = 1 (matches 490720322 / 490720341 / 490720282)!
            bool isFixedMultiSet = primaryKind == "artifact"
                && expansion.Variants.Count == 1
                && primaryItems.Count >= 2
                && expansion.IsFixedBundle;

            autoJob = false;
            catNumArgs = [0];
            selNum = isFixedMultiSet ? 0 : 1;
            var payload = new List<CategoryItem>(primaryItems.Count);
            foreach (var it in primaryItems)
            {
                payload.Add(new CategoryItem(it.ItemId, it.Count, IsAvatar: false, AvatarType: 0, AvatarOption: 0));
            }
            builtCategories = [new BuiltCategory(0, 0, payload)];
            string headerKey = (primaryKind is "creature" or "artifact")
                ? "<13::booster_category_defaulttext_22>"
                : "<13::booster_category_defaulttext_7>";
            catNames = [ResolveNameToken(headerKey, primaryKind == "title" ? "选择称号" : "选择宠物", kind8Offsets, appendPool)];
        }
        else
        {
            return null;
        }

        return EncodePatchedSelectionStk(
            root,
            catNumArgs,
            selNum,
            autoJob,
            forceAllJobs,
            builtCategories,
            catNames,
            appendPool);
    }

    private static List<CategoryItem> BuildAvatarPayload(List<RewardItem> items, Func<uint, EquMeta?> getEqu)
    {
        var result = new List<CategoryItem>(items.Count);
        foreach (var it in items)
        {
            var eq = getEqu(it.ItemId);
            byte avType = it.AvatarType > 0
                ? it.AvatarType
                : (eq?.EqType == "[weapon avatar]" ? (byte)4 : (byte)3);
            result.Add(new CategoryItem(it.ItemId, Math.Max(1u, it.Count), IsAvatar: true, AvatarType: avType, AvatarOption: it.AvatarOption));
        }
        return result;
    }

    private static List<int> ResolveVariantJobIndices(AvatarVariant v, Func<uint, EquMeta?> getEqu)
    {
        if (v.JobC1Hint.HasValue)
        {
            return [v.JobC1Hint.Value];
        }
        var set = new SortedSet<int>();
        foreach (var av in v.Avatars)
        {
            var eq = getEqu(av.ItemId);
            if (eq != null && BodyAvatarSlots.Contains(eq.EqType))
            {
                foreach (int idx in ResolveEquJobIndices(eq)) set.Add(idx);
                if (set.Count > 0) break;
            }
        }
        if (set.Count == 0) set.Add(0);
        return set.ToList();
    }

    private static List<int> ResolveEquJobIndices(EquMeta eq)
    {
        var result = new List<int>();
        foreach (string j in eq.Jobs)
        {
            if (JobTokenToCanonicalIndex.TryGetValue(j, out int idx) && !result.Contains(idx))
            {
                result.Add(idx);
            }
        }
        if (result.Count == 0) result.Add(0);
        return result;
    }

    private static ExpansionResult ExpandToVariants(
        ParsedStk stk,
        Func<uint, EquMeta?> getEqu,
        Func<uint, ParsedStk?> getStk,
        HashSet<uint> visiting,
        int depth)
    {
        if (depth > 4 || !visiting.Add(stk.Id))
        {
            return new ExpansionResult([], false);
        }
        try
        {
            var variants = new List<DeliveryVariant>();
            bool isFixedBundle = false;

            if (stk.Stype == "[booster selection]" && stk.Categories.Count > 0)
            {
                int selNum = stk.SelNum < 0 ? 0 : stk.SelNum;
                if (selNum == 0)
                {
                    isFixedBundle = stk.Categories.Count == 1;
                    foreach (var cat in stk.Categories)
                    {
                        if (cat.Items.Count == 0) continue;
                        // Check if this category contains child boxes vs direct items
                        var directEqus = new List<RewardItem>();
                        var childBoxes = new List<ParsedStk>();
                        foreach (var it in cat.Items)
                        {
                            if (getEqu(it.ItemId) != null)
                            {
                                directEqus.Add(it);
                            }
                            else if (getStk(it.ItemId) is { } child)
                            {
                                childBoxes.Add(child);
                            }
                        }

                        if (childBoxes.Count == 0)
                        {
                            if (directEqus.Count > 0)
                            {
                                variants.Add(new DeliveryVariant(directEqus, stk.NameKey, null));
                            }
                        }
                        else if (childBoxes.Count == 1)
                        {
                            var sub = ExpandToVariants(childBoxes[0], getEqu, getStk, visiting, depth + 1);
                            foreach (var sv in sub.Variants)
                            {
                                var combined = directEqus.Count > 0 ? directEqus.Concat(sv.Items).ToList() : sv.Items;
                                variants.Add(new DeliveryVariant(combined, sv.LabelKey ?? childBoxes[0].NameKey, sv.JobC1Hint));
                            }
                        }
                        else
                        {
                            // Multiple child boxes delivered together (e.g., 490720229 = avatarSetBox + weaponBox,
                            // or petSetBox = redBox + blueBox + greenBox!)
                            var subResults = childBoxes.Select(c => (Box: c, Exp: ExpandToVariants(c, getEqu, getStk, visiting, depth + 1))).ToList();
                            var bodyChild = subResults.FirstOrDefault(s => s.Exp.Variants.Any(v => v.Items.Any(i => getEqu(i.ItemId) is { } e && BodyAvatarSlots.Contains(e.EqType))));
                            if (bodyChild.Box != null)
                            {
                                // Bundle matching weapon per job onto each body-avatar variant (e.g. 漫沙神祇全套装)
                                var otherWeaponsByJob = new Dictionary<int, RewardItem>();
                                foreach (var other in subResults.Where(s => s.Box.Id != bodyChild.Box.Id))
                                {
                                    foreach (var ov in other.Exp.Variants)
                                    {
                                        foreach (var oi in ov.Items)
                                        {
                                            if (getEqu(oi.ItemId) is { } eq && eq.EqType == "[weapon avatar]")
                                            {
                                                foreach (int c1 in ResolveEquJobIndices(eq))
                                                    otherWeaponsByJob.TryAdd(c1, oi);
                                            }
                                        }
                                    }
                                }
                                foreach (var bv in bodyChild.Exp.Variants)
                                {
                                    var items = new List<RewardItem>(bv.Items);
                                    var firstBody = items.Select(i => getEqu(i.ItemId)).FirstOrDefault(e => e != null && BodyAvatarSlots.Contains(e.EqType));
                                    if (firstBody != null)
                                    {
                                        foreach (int c1 in ResolveEquJobIndices(firstBody))
                                        {
                                            if (otherWeaponsByJob.TryGetValue(c1, out var wep) && !items.Any(x => x.ItemId == wep.ItemId))
                                            {
                                                items.Add(wep);
                                                break;
                                            }
                                        }
                                    }
                                    variants.Add(new DeliveryVariant(items, bv.LabelKey ?? bodyChild.Box.NameKey, bv.JobC1Hint));
                                }
                            }
                            else
                            {
                                // Non-body bundle (e.g. 3 pet equipment boxes given together): merge all equ items
                                var merged = new List<RewardItem>(directEqus);
                                foreach (var sr in subResults)
                                {
                                    foreach (var sv in sr.Exp.Variants)
                                    {
                                        merged.AddRange(sv.Items);
                                    }
                                }
                                if (merged.Count > 0)
                                {
                                    variants.Add(new DeliveryVariant(merged, stk.NameKey, null));
                                }
                            }
                        }
                    }
                }
                else
                {
                    // selNum >= 1: player chooses ONE item from category
                    foreach (var cat in stk.Categories)
                    {
                        foreach (var it in cat.Items)
                        {
                            if (getEqu(it.ItemId) != null)
                            {
                                variants.Add(new DeliveryVariant([it], stk.NameKey, null));
                            }
                            else if (getStk(it.ItemId) is { } child)
                            {
                                var sub = ExpandToVariants(child, getEqu, getStk, visiting, depth + 1);
                                foreach (var sv in sub.Variants)
                                {
                                    variants.Add(new DeliveryVariant(sv.Items, sv.LabelKey ?? child.NameKey, sv.JobC1Hint));
                                }
                            }
                        }
                    }
                }
            }
            else if (stk.BoosterGroups.Count > 0)
            {
                // If [charactor] / [grow type] job-keyed booster groups exist (e.g. 2683827 新手装扮礼盒),
                // combine groups per job token into one clean variant per job!
                if (stk.BoosterGroups.Any(g => !string.IsNullOrEmpty(g.JobToken)))
                {
                    var byJobTok = new Dictionary<string, List<ParsedBoosterGroup>>(StringComparer.Ordinal);
                    foreach (var g in stk.BoosterGroups)
                    {
                        string jk = g.JobToken ?? "";
                        if (!byJobTok.TryGetValue(jk, out var list)) byJobTok[jk] = list = new List<ParsedBoosterGroup>();
                        list.Add(g);
                    }
                    foreach (var (jk, grpList) in byJobTok)
                    {
                        int? c1Hint = JobTokenToCanonicalIndex.TryGetValue(jk, out int idx) ? idx : null;
                        var jobEqus = new List<RewardItem>();
                        foreach (var g in grpList)
                        {
                            foreach (var c in g.Candidates)
                            {
                                if (getEqu(c.ItemId) != null) jobEqus.Add(c);
                                else if (getStk(c.ItemId) is { } child)
                                {
                                    var sub = ExpandToVariants(child, getEqu, getStk, visiting, depth + 1);
                                    foreach (var sv in sub.Variants) jobEqus.AddRange(sv.Items);
                                }
                            }
                        }
                        if (jobEqus.Count > 0)
                        {
                            variants.Add(new DeliveryVariant(jobEqus, stk.NameKey, c1Hint));
                        }
                    }
                    return new ExpansionResult(variants, false);
                }

                // If EVERY group has exactly 1 candidate -> guaranteed fixed bundle (e.g. 4-part 新手礼包, 3-part pet equipment set!)
                bool allDeterministic = stk.BoosterGroups.All(g => g.Candidates.Count == 1);
                if (allDeterministic)
                {
                    isFixedBundle = true;
                    var directEqus = new List<RewardItem>();
                    var childExpansions = new List<(ParsedStk Box, ExpansionResult Exp)>();
                    foreach (var g in stk.BoosterGroups)
                    {
                        var c = g.Candidates[0];
                        if (getEqu(c.ItemId) != null)
                        {
                            directEqus.Add(c);
                        }
                        else if (getStk(c.ItemId) is { } child)
                        {
                            childExpansions.Add((child, ExpandToVariants(child, getEqu, getStk, visiting, depth + 1)));
                        }
                    }

                    if (childExpansions.Count == 0)
                    {
                        if (directEqus.Count > 0)
                        {
                            variants.Add(new DeliveryVariant(directEqus, stk.NameKey, null));
                        }
                    }
                    else
                    {
                        // Pick primary cosmetic child if multiple (e.g., aura box + expansion ticket, or avatar box + consumables)
                        var nonEmpty = childExpansions.Where(ce => ce.Exp.Variants.Count > 0).ToList();
                        if (nonEmpty.Count == 1)
                        {
                            foreach (var sv in nonEmpty[0].Exp.Variants)
                            {
                                var combined = directEqus.Count > 0 ? directEqus.Concat(sv.Items).ToList() : sv.Items;
                                variants.Add(new DeliveryVariant(combined, sv.LabelKey ?? nonEmpty[0].Box.NameKey, sv.JobC1Hint));
                            }
                        }
                        else if (nonEmpty.Count > 1)
                        {
                            // Merge deterministic child bundles (e.g., 3 separate pet-artifact sub-boxes) unless one is multi-variant avatar
                            var bodySub = nonEmpty.FirstOrDefault(ce => ce.Exp.Variants.Any(v => v.Items.Any(i => getEqu(i.ItemId) is { } e && BodyAvatarSlots.Contains(e.EqType))));
                            if (bodySub.Box != null)
                            {
                                foreach (var sv in bodySub.Exp.Variants)
                                {
                                    variants.Add(new DeliveryVariant(sv.Items, sv.LabelKey ?? bodySub.Box.NameKey, sv.JobC1Hint));
                                }
                            }
                            else
                            {
                                var merged = new List<RewardItem>(directEqus);
                                foreach (var ce in nonEmpty)
                                    foreach (var sv in ce.Exp.Variants)
                                        merged.AddRange(sv.Items);
                                if (merged.Count > 0) variants.Add(new DeliveryVariant(merged, stk.NameKey, null));
                            }
                        }
                        else if (directEqus.Count > 0)
                        {
                            variants.Add(new DeliveryVariant(directEqus, stk.NameKey, null));
                        }
                    }
                }
                else
                {
                    // Random booster pool: expose every distinct candidate as selectable variant!
                    foreach (var g in stk.BoosterGroups)
                    {
                        foreach (var c in g.Candidates)
                        {
                            if (getEqu(c.ItemId) != null)
                            {
                                variants.Add(new DeliveryVariant([c], stk.NameKey, null));
                            }
                            else if (getStk(c.ItemId) is { } child)
                            {
                                var sub = ExpandToVariants(child, getEqu, getStk, visiting, depth + 1);
                                foreach (var sv in sub.Variants)
                                {
                                    variants.Add(new DeliveryVariant(sv.Items, sv.LabelKey ?? child.NameKey, sv.JobC1Hint));
                                }
                            }
                        }
                    }
                }
            }
            else if (stk.PackageItems.Count > 0)
            {
                // [usable cera package] / [cera package]
                if (stk.PackageSelectionItems.Count > 0)
                {
                    // [package data selection] (e.g. 2683294 叮叮/铛铛) -> selectable choices
                    foreach (var it in stk.PackageSelectionItems)
                    {
                        if (getEqu(it.ItemId) != null) variants.Add(new DeliveryVariant([it], stk.NameKey, null));
                        else if (getStk(it.ItemId) is { } child)
                        {
                            var sub = ExpandToVariants(child, getEqu, getStk, visiting, depth + 1);
                            variants.AddRange(sub.Variants);
                        }
                    }
                }
                else
                {
                    isFixedBundle = true;
                    var directEqus = new List<RewardItem>();
                    var childVariants = new List<DeliveryVariant>();
                    foreach (var it in stk.PackageItems)
                    {
                        if (getEqu(it.ItemId) != null) directEqus.Add(it);
                        else if (getStk(it.ItemId) is { } child)
                        {
                            var sub = ExpandToVariants(child, getEqu, getStk, visiting, depth + 1);
                            childVariants.AddRange(sub.Variants);
                        }
                    }
                    if (directEqus.Count > 0)
                    {
                        variants.Add(new DeliveryVariant(directEqus, stk.NameKey, null));
                    }
                    else if (childVariants.Count > 0)
                    {
                        variants.AddRange(childVariants);
                    }
                }
            }

            return new ExpansionResult(variants, isFixedBundle);
        }
        finally
        {
            visiting.Remove(stk.Id);
        }
    }

    private static NameToken ResolveJobNameToken(int canonicalIndex, Dictionary<string, int> kind8Offsets, CeraShopPvfSync.UnicodeAppendPool appendPool)
    {
        var (_, key, fallback) = CanonicalJobs[canonicalIndex];
        return ResolveNameToken(key, fallback, kind8Offsets, appendPool);
    }

    private static NameToken ResolveStyleNameToken(string? childNameKey, int styleIndex, Dictionary<string, int> kind8Offsets, CeraShopPvfSync.UnicodeAppendPool appendPool)
    {
        if (!string.IsNullOrEmpty(childNameKey) && kind8Offsets.TryGetValue(childNameKey, out int childOff))
        {
            return new NameToken(8, childOff);
        }
        if (styleIndex < StyleTypeKeys.Length && kind8Offsets.TryGetValue(StyleTypeKeys[styleIndex], out int typeOff))
        {
            return new NameToken(8, typeOff);
        }
        return new NameToken(6, appendPool.ResolveOrAppend($"款式 {styleIndex + 1}"));
    }

    private static NameToken ResolveNameToken(string key, string fallbackText, Dictionary<string, int> kind8Offsets, CeraShopPvfSync.UnicodeAppendPool appendPool)
    {
        if (kind8Offsets.TryGetValue(key, out int off))
        {
            return new NameToken(8, off);
        }
        return new NameToken(6, appendPool.ResolveOrAppend(fallbackText));
    }

    private static byte[] StripOnlyNeedMaterial(byte[] originalRaw, PvfToken[] tokens)
    {
        using var ms = new MemoryStream(originalRaw.Length);
        string? skippingCloseTag = null;
        for (int i = 0; i < tokens.Length; i++)
        {
            PvfToken t = tokens[i];
            if (t.Kind == 3 && t.Text != null)
            {
                if (t.Text is "[need material]" or "[booster material]")
                {
                    skippingCloseTag = "[/" + t.Text.Substring(1);
                    continue;
                }
                if (skippingCloseTag != null)
                {
                    if (t.Text == skippingCloseTag)
                    {
                        skippingCloseTag = null;
                        continue;
                    }
                    skippingCloseTag = null;
                }
            }
            if (skippingCloseTag == null)
            {
                ms.Write(originalRaw, i * PvfScriptDecoder.TokenSize, PvfScriptDecoder.TokenSize);
            }
        }
        return ms.ToArray();
    }

    private static byte[] EncodePatchedSelectionStk(
        ParsedStk root,
        int[] catNumArgs,
        int selNum,
        bool autoJob,
        bool forceAllJobs,
        List<BuiltCategory> categories,
        List<NameToken> catNames,
        CeraShopPvfSync.UnicodeAppendPool appendPool)
    {
        using var ms = new MemoryStream(root.RawBytes.Length + categories.Count * 128);
        PvfToken[] tokens = root.Tokens;

        // 1. Copy preserved header/metadata tokens verbatim, stripping obsolete package/booster/material blocks
        //    and optionally replacing [usable job] with [all] when multi-job.
        string? skippingBlockCloseTag = null;
        bool skippingSingleSectionValues = false;
        bool wroteUsableJob = false;

        // Pre-check whether [action usable place] contains [village] (if not, strip it so item is usable in town!)
        bool stripActionUsablePlace = false;
        {
            bool inAup = false;
            bool hasAup = false;
            bool hasVillage = false;
            foreach (var t in tokens)
            {
                if (t.Kind == 3 && t.Text != null)
                {
                    if (t.Text == "[action usable place]") { inAup = true; hasAup = true; }
                    else if (inAup) { inAup = false; }
                }
                else if (inAup && t.Text == "[village]")
                {
                    hasVillage = true;
                }
            }
            if (hasAup && !hasVillage) stripActionUsablePlace = true;
        }

        for (int i = 0; i < tokens.Length; i++)
        {
            PvfToken t = tokens[i];
            if (skippingBlockCloseTag != null)
            {
                if (t.Kind == 3 && t.Text == skippingBlockCloseTag)
                {
                    skippingBlockCloseTag = null;
                }
                continue;
            }

            if (t.Kind == 3 && t.Text != null)
            {
                string tag = t.Text;
                skippingSingleSectionValues = false;

                if (tag == "[usable job]" && forceAllJobs)
                {
                    skippingBlockCloseTag = "[/usable job]";
                    continue;
                }
                if (tag == "[usable job]")
                {
                    wroteUsableJob = true;
                }
                if (tag == "[action usable place]" && stripActionUsablePlace)
                {
                    skippingBlockCloseTag = "[/action usable place]";
                    continue;
                }

                // Check if this stripped tag has an explicit closing tag ahead
                if (StripOnConversionSections.Contains(tag) || StripOnConversionNestedInnerTags.Contains(tag))
                {
                    string expectedClose = "[/" + tag.Substring(1);
                    bool hasCloseAhead = false;
                    for (int j = i + 1; j < tokens.Length; j++)
                    {
                        if (tokens[j].Kind == 3 && tokens[j].Text == expectedClose)
                        {
                            hasCloseAhead = true;
                            break;
                        }
                        if (tokens[j].Kind == 3 && tokens[j].Text == tag)
                        {
                            break;
                        }
                    }
                    if (hasCloseAhead)
                    {
                        skippingBlockCloseTag = expectedClose;
                    }
                    else
                    {
                        skippingSingleSectionValues = true;
                    }
                    continue;
                }

                // Orphan closing tags of stripped sections (defensive)
                if (tag.StartsWith("[/", StringComparison.Ordinal))
                {
                    string openEquivalent = "[" + tag.Substring(2);
                    if (StripOnConversionSections.Contains(openEquivalent) || StripOnConversionNestedInnerTags.Contains(openEquivalent))
                    {
                        continue;
                    }
                }
            }
            else if (skippingSingleSectionValues)
            {
                continue;
            }

            ms.Write(root.RawBytes, i * PvfScriptDecoder.TokenSize, PvfScriptDecoder.TokenSize);
        }

        // 2. Emit [usable job] '[all]' [/usable job] if stripped or absent
        if (forceAllJobs || !wroteUsableJob)
        {
            WriteTag(ms, "[usable job]", appendPool);
            WriteString(ms, "[all]", appendPool);
            WriteTag(ms, "[/usable job]", appendPool);
        }

        // 3. Emit canonical [stackable type] '[booster selection]' 0
        WriteTag(ms, "[stackable type]", appendPool);
        WriteString(ms, "[booster selection]", appendPool);
        WriteInt(ms, 0);

        if (autoJob)
        {
            WriteTag(ms, "[default select auto job and growType]", appendPool);
            WriteInt(ms, 1);
        }

        WriteTag(ms, "[booster category num]", appendPool);
        foreach (int arg in catNumArgs)
        {
            WriteInt(ms, arg);
        }

        WriteTag(ms, "[booster selection num]", appendPool);
        WriteInt(ms, selNum);

        foreach (var cat in categories)
        {
            WriteTag(ms, "[booster select category]", appendPool);
            WriteInt(ms, cat.C1);
            WriteInt(ms, cat.C2);

            var avatars = cat.Items.Where(x => x.IsAvatar).ToList();
            var equips = cat.Items.Where(x => !x.IsAvatar).ToList();

            if (avatars.Count > 0)
            {
                WriteTag(ms, "[avatar]", appendPool);
                foreach (var av in avatars)
                {
                    WriteInt(ms, unchecked((int)av.ItemId));
                    WriteInt(ms, unchecked((int)av.Count));
                    WriteInt(ms, av.AvatarType);
                    WriteInt(ms, av.AvatarOption);
                }
                WriteTag(ms, "[/avatar]", appendPool);
            }
            if (equips.Count > 0)
            {
                WriteTag(ms, "[equipment]", appendPool);
                foreach (var eq in equips)
                {
                    WriteInt(ms, unchecked((int)eq.ItemId));
                    WriteInt(ms, unchecked((int)eq.Count));
                }
                WriteTag(ms, "[/equipment]", appendPool);
            }

            WriteTag(ms, "[/booster select category]", appendPool);
        }

        if (catNames.Count > 0)
        {
            WriteTag(ms, "[booster category name]", appendPool);
            foreach (var nt in catNames)
            {
                WriteRawToken(ms, nt.Kind, nt.EncodedOffset);
            }
            WriteTag(ms, "[/booster category name]", appendPool);
        }

        return ms.ToArray();
    }

    private static void WriteTag(MemoryStream ms, string tag, CeraShopPvfSync.UnicodeAppendPool pool) =>
        WriteRawToken(ms, 3, pool.ResolveOrAppend(tag));

    private static void WriteString(MemoryStream ms, string text, CeraShopPvfSync.UnicodeAppendPool pool) =>
        WriteRawToken(ms, 6, pool.ResolveOrAppend(text));

    private static void WriteInt(MemoryStream ms, int value) =>
        WriteRawToken(ms, (byte)PvfTokenType.Integer, value);

    private static void WriteRawToken(MemoryStream ms, byte kind, int bits)
    {
        Span<byte> buf = stackalloc byte[5];
        buf[0] = kind;
        BinaryPrimitives.WriteInt32LittleEndian(buf.Slice(1, 4), bits);
        ms.Write(buf);
    }

    private static Dictionary<uint, string> LoadList(PvfArchive archive, string listPath, string prefix)
    {
        var map = new Dictionary<uint, string>();
        int idx = archive.FindIndex(listPath);
        if (idx < 0) return map;
        PvfToken[] toks = PvfTokens.Decode(archive.ReadRaw(idx), archive.Strings);
        for (int i = 0; i + 1 < toks.Length; i++)
        {
            if (toks[i].IsInteger && toks[i].Bits > 0 && toks[i + 1].Kind == 6 && !string.IsNullOrEmpty(toks[i + 1].Text))
            {
                string p = toks[i + 1].Text!.Replace('\\', '/').TrimStart('/');
                if (!p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) p = prefix + p;
                map[unchecked((uint)toks[i].Bits)] = p;
                i++;
            }
        }
        return map;
    }

    private static ParsedStk ParseStk(uint id, string path, byte[] rawBytes, PvfToken[] toks)
    {
        string stype = "";
        string? nameKey = null;
        int selNum = -1;
        int selNumOccurrences = 0;
        bool hasNeedMaterial = false;
        bool hasMalformedSelection = false;
        bool hasStdPkgData = false;
        bool hasNonStdPkgData = false;
        var seenCatKeys = new HashSet<(int, int)>();
        var categories = new List<ParsedCategory>();
        var boosterGroups = new List<ParsedBoosterGroup>();
        var pkgItems = new List<RewardItem>();
        var pkgSelItems = new List<RewardItem>();

        string? curTag = null;
        var vals = new List<PvfToken>();
        ParsedCategory? activeCat = null;
        bool inBoosterInfo = false;

        void Flush()
        {
            if (curTag == null) return;
            if (curTag == "[name]" && vals.Count > 0 && vals[0].Kind == 8 && vals[0].Text != null) nameKey = vals[0].Text;
            else if (curTag == "[stackable type]" && vals.Count > 0 && vals[0].Text != null) stype = vals[0].Text!;
            else if (curTag is "[need material]" or "[booster material]") hasNeedMaterial = true;
            else if (curTag == "[booster selection num]")
            {
                selNumOccurrences++;
                if (selNumOccurrences > 1 || vals.Count != 1 || !vals[0].IsInteger || vals[0].Bits < 0 || vals[0].Bits > 255)
                    hasMalformedSelection = true;
                else
                    selNum = vals[0].Bits;
            }
            else if (curTag == "[package data]")
            {
                hasStdPkgData = true;
                for (int k = 0; k + 1 < vals.Count; k += 2)
                    if (vals[k].IsInteger && vals[k].Bits > 0 && vals[k + 1].IsInteger && vals[k + 1].Bits > 0)
                        pkgItems.Add(new RewardItem((uint)vals[k].Bits, (uint)vals[k + 1].Bits, 0, 0));
            }
            else if (curTag == "[package data selection]")
            {
                hasNonStdPkgData = true;
                for (int k = 0; k + 1 < vals.Count; k += 2)
                    if (vals[k].IsInteger && vals[k].Bits > 0 && vals[k + 1].IsInteger && vals[k + 1].Bits > 0)
                    {
                        var r = new RewardItem((uint)vals[k].Bits, (uint)vals[k + 1].Bits, 0, 0);
                        pkgItems.Add(r);
                        pkgSelItems.Add(r);
                    }
            }
            else if (curTag == "[package data include usable period]")
            {
                hasNonStdPkgData = true;
                for (int k = 0; k + 2 < vals.Count; k += 3)
                    if (vals[k].IsInteger && vals[k].Bits > 0 && vals[k + 1].IsInteger && vals[k + 1].Bits > 0)
                        pkgItems.Add(new RewardItem((uint)vals[k].Bits, (uint)vals[k + 1].Bits, 0, 0));
            }
            else if (curTag == "[booster select category]")
            {
                int c1 = vals.Count > 0 && vals[0].IsInteger ? vals[0].Bits : 0;
                int c2 = vals.Count > 1 && vals[1].IsInteger ? vals[1].Bits : 0;
                if (vals.Count != 2 || c1 < 0 || c1 > 255 || c2 < 0 || c2 > 255 || !seenCatKeys.Add((c1, c2)))
                    hasMalformedSelection = true;
                activeCat = new ParsedCategory(c1, c2, new List<RewardItem>());
                categories.Add(activeCat);
            }
            else if (curTag == "[/booster select category]")
            {
                if (activeCat == null || activeCat.Items.Count == 0) hasMalformedSelection = true;
                activeCat = null;
            }
            else if (activeCat != null && !curTag.StartsWith("[/", StringComparison.Ordinal))
            {
                if (curTag is "[avatar]" or "[special avatar]")
                {
                    if (vals.Count % 4 != 0) hasMalformedSelection = true;
                    for (int k = 0; k + 3 < vals.Count; k += 4)
                    {
                        if (!vals[k].IsInteger || vals[k].Bits <= 0 || !vals[k + 1].IsInteger || vals[k + 1].Bits <= 0
                            || !vals[k + 2].IsInteger || vals[k + 2].Bits <= 0 || vals[k + 2].Bits > 255
                            || !vals[k + 3].IsInteger || vals[k + 3].Bits < 0 || vals[k + 3].Bits > 255)
                        {
                            hasMalformedSelection = true;
                        }
                        if (vals[k].IsInteger && vals[k].Bits > 0)
                            activeCat.Items.Add(new RewardItem(
                                (uint)vals[k].Bits,
                                (uint)Math.Max(1, vals[k + 1].Bits),
                                (byte)Math.Clamp(vals[k + 2].Bits <= 0 ? 3 : vals[k + 2].Bits, 1, 255),
                                (byte)Math.Clamp(vals[k + 3].Bits, 0, 255)));
                    }
                }
                else if (curTag is "[etc]" or "[stackable]" or "[equipment]" or "[creature]" or "[emblem]" or "[enchant card]" or "[cera]")
                {
                    if (vals.Count % 2 != 0) hasMalformedSelection = true;
                    for (int k = 0; k + 1 < vals.Count; k += 2)
                    {
                        if (!vals[k].IsInteger || vals[k].Bits <= 0 || !vals[k + 1].IsInteger || vals[k + 1].Bits <= 0)
                            hasMalformedSelection = true;
                        if (vals[k].IsInteger && vals[k].Bits > 0)
                            activeCat.Items.Add(new RewardItem((uint)vals[k].Bits, (uint)Math.Max(1, vals[k + 1].Bits), 0, 0));
                    }
                }
            }
            else if (curTag == "[booster info]") { inBoosterInfo = true; }
            else if (curTag == "[/booster info]") { inBoosterInfo = false; }
            else if (inBoosterInfo)
            {
                if (curTag is "[charactor]" or "[grow type]")
                {
                    string? jobTok = vals.Count > 0 ? vals[0].Text : null;
                    int skip = curTag == "[grow type]" ? 4 : 3;
                    var ints = new List<int>();
                    for (int k = skip; k < vals.Count; k++) if (vals[k].IsInteger) ints.Add(vals[k].Bits);
                    AddTripleBoosterGroup(boosterGroups, ints, jobTok);
                }
                else if (curTag is "[avatar]" or "[special avatar]")
                {
                    var ints = new List<int>();
                    foreach (var v in vals) if (v.IsInteger) ints.Add(v.Bits);
                    AddAvatarBoosterGroup(boosterGroups, ints);
                }
                else if (curTag is "[equipment]" or "[stackable]" or "[etc]" or "[creature]" or "[emblem]" or "[enchant card]" or "[cera]" or "[booster]")
                {
                    var ints = new List<int>();
                    foreach (var v in vals) if (v.IsInteger) ints.Add(v.Bits);
                    AddTripleBoosterGroup(boosterGroups, ints);
                }
            }
        }

        foreach (var t in toks)
        {
            if (t.Kind == 3 && t.Text != null)
            {
                Flush();
                curTag = t.Text;
                vals.Clear();
            }
            else vals.Add(t);
        }
        Flush();

        if (stype == "[booster selection]" && categories.Any(c => c.Items.Count == 0))
            hasMalformedSelection = true;

        return new ParsedStk(id, path, rawBytes, toks, stype, nameKey, selNum, hasNeedMaterial, hasMalformedSelection, hasStdPkgData, hasNonStdPkgData, categories, boosterGroups, pkgItems, pkgSelItems);
    }

    private static void AddAvatarBoosterGroup(List<ParsedBoosterGroup> groups, List<int> ints)
    {
        if (ints.Count < 5) { AddTripleBoosterGroup(groups, ints); return; }
        int start = (ints.Count % 5 == 1) ? 1 : 0;
        if ((ints.Count - start) % 5 != 0) { AddTripleBoosterGroup(groups, ints); return; }
        var cands = new List<RewardItem>();
        for (int i = start; i + 4 < ints.Count; i += 5)
        {
            if (ints[i] > 0 && ints[i + 1] > 0 && ints[i + 2] > 0)
            {
                cands.Add(new RewardItem(
                    (uint)ints[i],
                    (uint)ints[i + 2],
                    (byte)Math.Clamp(ints[i + 3], 1, 255),
                    (byte)Math.Clamp(ints[i + 4], 0, 255)));
            }
        }
        if (cands.Count > 0) groups.Add(new ParsedBoosterGroup(cands));
    }

    private static void AddTripleBoosterGroup(List<ParsedBoosterGroup> groups, List<int> ints, string? jobToken = null)
    {
        if (ints.Count < 3) return;
        int start = (ints.Count % 3 == 1) ? 1 : 0;
        if ((ints.Count - start) % 3 != 0) return;
        var cands = new List<RewardItem>();
        for (int i = start; i + 2 < ints.Count; i += 3)
        {
            if (ints[i] > 0 && ints[i + 1] > 0 && ints[i + 2] > 0)
            {
                cands.Add(new RewardItem((uint)ints[i], (uint)ints[i + 2], 0, 0));
            }
        }
        if (cands.Count > 0) groups.Add(new ParsedBoosterGroup(cands, jobToken));
    }

    private sealed record EquMeta(uint Id, string EqType, string[] Jobs);
    private sealed record RewardItem(uint ItemId, uint Count, byte AvatarType, byte AvatarOption);
    private sealed record ParsedCategory(int C1, int C2, List<RewardItem> Items);
    private sealed record ParsedBoosterGroup(List<RewardItem> Candidates, string? JobToken = null);
    private sealed record ParsedStk(
        uint Id,
        string Path,
        byte[] RawBytes,
        PvfToken[] Tokens,
        string Stype,
        string? NameKey,
        int SelNum,
        bool HasNeedMaterial,
        bool HasMalformedSelection,
        bool HasStandardPackageData,
        bool HasNonStandardPackageData,
        List<ParsedCategory> Categories,
        List<ParsedBoosterGroup> BoosterGroups,
        List<RewardItem> PackageItems,
        List<RewardItem> PackageSelectionItems);

    private sealed record DeliveryVariant(List<RewardItem> Items, string? LabelKey, int? JobC1Hint);
    private sealed record ExpansionResult(List<DeliveryVariant> Variants, bool IsFixedBundle);
    private sealed record AvatarVariant(List<RewardItem> Avatars, string? LabelKey, int? JobC1Hint);
    private sealed record CategoryItem(uint ItemId, uint Count, bool IsAvatar, byte AvatarType, byte AvatarOption);
    private sealed record BuiltCategory(byte C1, byte C2, List<CategoryItem> Items);
    private sealed record NameToken(byte Kind, int EncodedOffset);
}
