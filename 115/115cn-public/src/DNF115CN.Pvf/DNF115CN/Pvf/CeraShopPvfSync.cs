using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DNF115CN.Pvf;

/// <summary>
/// Safe existing-path synchronizer that writes categorized products from shop-extra.json
/// into etc/(r)cerashop.etc (plus optional etc/cerashopoption.cos menu layout and
/// etc/cerashopfilter.dat keyword search index) inside a Paged115 Script.pvf archive
/// without changing page count, touching sk.dat, or altering the opaque hash index.
/// </summary>
public static class CeraShopPvfSync
{
    public const string CeraShopPath = "etc/(r)cerashop.etc";
    public const string CeraShopOptionPath = "etc/cerashopoption.cos";
    public const string CeraShopFilterPath = "etc/cerashopfilter.dat";
    public const string EquipmentListPath = "list/equipment.lst";
    public const string StackableListPath = "list/stackable.lst";

    public const string DefaultTargetSection = "item event third category";
    public const uint DefaultManagedCommodityMin = 9_000_000u;
    public const int NewStickerBadge = 4;

    private static readonly HashSet<string> SupportedStandardSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "item",
        "item etc",
        "item second",
        "item event",
        "item event second category",
        "item event third category",
        "material",
        "recoveryitem",
        "creature",
        "community item",
        "package related"
    };

    private static readonly HashSet<string> SupportedPackageSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "package",
        "community package",
        "season package",
        "package pass",
        "regular package"
    };

    /// <summary>
    /// Default mapping from curated shop-extra.json logical categories to CN115 client etc/(r)cerashop.etc sections:
    /// - 礼包 (CeraShopTabPackage, submenus 8..12): 时装 / 武器装扮 / 称号 / 光环 / 宠物
    /// - 道具 (CeraShopTabItem, submenu 15 = item expansion): 伤害字体
    /// - 活动 (CeraShopTabItemEvent, submenu 42 = item event daily): 活动礼包
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultOrganizedSectionMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["礼包-时装"] = "package",
            ["礼包-武器装扮"] = "community package",
            ["礼包-称号"] = "season package",
            ["礼包-光环"] = "package related",
            ["礼包-宠物"] = "package pass",
            ["道具-伤害字体"] = "item etc",
            ["活动礼包"] = "item event third category",
            // Direct PVF section aliases
            ["package"] = "package",
            ["community package"] = "community package",
            ["season package"] = "season package",
            ["package related"] = "package related",
            ["package pass"] = "package pass",
            ["item etc"] = "item etc",
            ["item event third category"] = "item event third category"
        };

    private static readonly IReadOnlyDictionary<string, string> OrganizedPackageLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["package item"] = "时装",
            ["package community"] = "武器装扮",
            ["package season"] = "称号",
            ["package related"] = "光环",
            ["package pass"] = "宠物"
        };

    private static readonly string[] OrganizedPackageOrder =
    [
        "package item",
        "package community",
        "package season",
        "package related",
        "package pass"
    ];

    private static readonly HashSet<string> AllManagedCleanupSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "package",
        "community package",
        "season package",
        "package related",
        "package pass",
        "item etc",
        "item event",
        "item event second category",
        "item event third category"
    };

    public sealed record ExtraItem(
        uint Commodity,
        uint Item,
        uint Count,
        int Cash,
        long Gold,
        string Section,
        string Note,
        string? PvfSection = null,
        int Badge = 0);

    public sealed record SyncOptions(
        string TargetSection = DefaultTargetSection,
        IReadOnlySet<string>? IncludeSections = null,
        int? Limit = null,
        bool SkipMileageTransition = true,
        bool DryRun = true,
        string? OutputPath = null,
        bool CreateBackup = true,
        bool OrganizedPackageLayout = false,
        bool PatchOptionMenu = true,
        bool PatchSearchFilter = true,
        bool FilterByPvfItems = true,
        uint ReplaceManagedCommodityMin = DefaultManagedCommodityMin,
        string? SourcePvfPath = null,
        bool PlaceManagedBeforeNative = false,
        IReadOnlySet<string>? StripNativeSections = null,
        bool FixMissingPreviews = false,
        bool StripNeedMaterial = false);

    public sealed record TokenPatchResult(
        byte[] EncodedScript,
        int ExistingCommoditiesCount,
        int InsertedCount,
        int SkippedDuplicateCount,
        int SkippedUnsupportedCount,
        string TargetSection,
        IReadOnlyDictionary<string, int>? InsertedBySection = null,
        int RemovedManagedCount = 0);

    public sealed record FilterPatchResult(
        byte[] EncodedFilter,
        int InsertedCount,
        int RemovedManagedCount);

    public sealed record ArchiveSyncResult(
        bool DryRun,
        string SourcePvfPath,
        string? OutputPvfPath,
        string? BackupPvfPath,
        string TargetSection,
        int CandidateCount,
        int InsertedCount,
        int SkippedDuplicateCount,
        int OriginalScriptBytes,
        int PatchedScriptBytes,
        Pvf115PageBudget.Result PageBudget,
        bool OpaqueHashPreserved,
        IReadOnlyDictionary<string, int>? InsertedBySection = null,
        int RemovedManagedCount = 0,
        int SkippedMissingPvfItemCount = 0,
        bool OptionMenuPatched = false,
        int SearchFilterInsertedCount = 0,
        int AddedUnicodeBytes = 0,
        int ConvertedPreviewCount = 0,
        int StrippedNeedMaterialOnlyCount = 0,
        int SkippedUnconvertiblePreviewCount = 0);

    /// <summary>
    /// Append-only UTF-16LE Unicode string pool builder compatible with Pvf115ExistingPathBatchWriter.
    /// Existing encoded references (from witness payloads) are reused verbatim; new strings are
    /// appended after originalUnicodeLength and referenced as (originalUnicodeLength + relOffset + 1).
    /// </summary>
    public sealed class UnicodeAppendPool
    {
        private readonly int _originalUnicodeLength;
        private readonly Dictionary<string, int> _offsets = new(StringComparer.Ordinal);
        private readonly MemoryStream _append = new();

        public int AppendedBytes => checked((int)_append.Length);

        public UnicodeAppendPool(PvfStringPool existing, params ReadOnlyMemory<byte>[] witnessTokenScripts)
        {
            ArgumentNullException.ThrowIfNull(existing);
            _originalUnicodeLength = existing.UnicodeLength;
            if ((_originalUnicodeLength & 1) != 0)
            {
                throw new PvfFormatException("Odd-sized PVF Unicode string pool.");
            }
            foreach (ReadOnlyMemory<byte> witness in witnessTokenScripts)
            {
                IndexWitness(existing, witness.Span);
            }
        }

        public void IndexWitness(PvfStringPool existing, ReadOnlySpan<byte> witnessRaw)
        {
            if (witnessRaw.Length % PvfScriptDecoder.TokenSize != 0)
            {
                return;
            }
            for (int i = 0; i < witnessRaw.Length; i += PvfScriptDecoder.TokenSize)
            {
                byte kind = witnessRaw[i];
                if (kind is not (3 or 6 or 8 or 10))
                {
                    continue;
                }
                int encodedOffset = BinaryPrimitives.ReadInt32LittleEndian(witnessRaw.Slice(i + 1, 4));
                if (encodedOffset < 0)
                {
                    continue;
                }
                string text = existing.Resolve(encodedOffset);
                _offsets.TryAdd(text, encodedOffset);
            }
        }

        public int ResolveOrAppend(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (_offsets.TryGetValue(text, out int existingOffset))
            {
                return existingOffset;
            }
            if (text.Contains('\0'))
            {
                throw new PvfFormatException("PVF string cannot contain embedded NUL.");
            }
            byte[] utf16 = Encoding.Unicode.GetBytes(text + "\0");
            int encodedOffset = checked(_originalUnicodeLength + (int)_append.Length + 1);
            _append.Write(utf16, 0, utf16.Length);
            _offsets[text] = encodedOffset;
            return encodedOffset;
        }

        public byte[] ToAppendedBytes() => _append.ToArray();

        public PvfStringPool BuildAugmentedPool(PvfStringPool existing)
        {
            if (_append.Length == 0)
            {
                return existing;
            }
            byte[] originalUnicode = existing.CopyUnicodeBytes();
            byte[] combined = new byte[checked(originalUnicode.Length + (int)_append.Length)];
            originalUnicode.CopyTo(combined, 0);
            _append.GetBuffer().AsSpan(0, (int)_append.Length).CopyTo(combined.AsSpan(originalUnicode.Length));
            return new PvfStringPool(existing.CopyAnsiBytes(), combined);
        }
    }

    public static IReadOnlyList<ExtraItem> LoadExtraItems(string jsonPath, SyncOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(jsonPath) || !File.Exists(jsonPath))
        {
            throw new FileNotFoundException("shop-extra.json not found.", jsonPath);
        }
        return ParseExtraItems(File.ReadAllText(jsonPath), options);
    }

    public static IReadOnlyList<ExtraItem> ParseExtraItems(string jsonText, SyncOptions? options = null)
    {
        options ??= new SyncOptions();
        using JsonDocument doc = JsonDocument.Parse(jsonText);
        if (!doc.RootElement.TryGetProperty("products", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<ExtraItem>();
        }
        var results = new List<ExtraItem>();
        var seen = new HashSet<uint>();
        foreach (JsonElement el in array.EnumerateArray())
        {
            if (!el.TryGetProperty("commodity", out JsonElement cEl) || !cEl.TryGetUInt32(out uint commodity) || commodity == 0)
            {
                continue;
            }
            if (!el.TryGetProperty("item", out JsonElement iEl) || !iEl.TryGetUInt32(out uint itemId) || itemId == 0)
            {
                continue;
            }
            uint count = el.TryGetProperty("count", out JsonElement cntEl) && cntEl.TryGetUInt32(out uint parsedCount) && parsedCount > 0 ? parsedCount : 1u;
            int cash = el.TryGetProperty("cash", out JsonElement cashEl) && cashEl.TryGetInt32(out int parsedCash) && parsedCash >= 0 ? parsedCash : 0;
            long gold = el.TryGetProperty("gold", out JsonElement goldEl) && goldEl.TryGetInt64(out long parsedGold) && parsedGold >= 0 ? parsedGold : 0L;
            if ((cash == 0 && gold == 0L) || (cash > 0 && gold > 0L) || gold > int.MaxValue)
            {
                continue;
            }
            string section = el.TryGetProperty("section", out JsonElement secEl) ? (secEl.GetString() ?? string.Empty) : string.Empty;
            string note = el.TryGetProperty("note", out JsonElement noteEl) ? (noteEl.GetString() ?? string.Empty) : string.Empty;
            string? pvfSection = el.TryGetProperty("pvfSection", out JsonElement pvfSecEl) && pvfSecEl.ValueKind == JsonValueKind.String
                ? pvfSecEl.GetString()
                : null;
            int badge = el.TryGetProperty("badge", out JsonElement badgeEl) && badgeEl.TryGetInt32(out int parsedBadge) && parsedBadge >= 0
                ? parsedBadge
                : 0;

            // Mileage transition commodities live in etc/mileageshop_chn.etc on the client, not (r)cerashop.etc.
            if (options.SkipMileageTransition && section == "积分商城")
            {
                continue;
            }
            if (options.IncludeSections != null && options.IncludeSections.Count > 0 && !options.IncludeSections.Contains(section))
            {
                continue;
            }
            if (!seen.Add(commodity))
            {
                continue;
            }
            results.Add(new ExtraItem(commodity, itemId, count, cash, gold, section, note, pvfSection, badge));
            if (options.Limit.HasValue && options.Limit.Value > 0 && results.Count >= options.Limit.Value)
            {
                break;
            }
        }
        return results;
    }

    public static bool IsSupportedTargetSection(string section)
    {
        if (string.IsNullOrWhiteSpace(section))
        {
            return false;
        }
        string normalized = section.Trim().ToLowerInvariant();
        return SupportedStandardSections.Contains(normalized) || SupportedPackageSections.Contains(normalized);
    }

    public static bool IsPackageSection(string section) =>
        !string.IsNullOrWhiteSpace(section) && SupportedPackageSections.Contains(section.Trim().ToLowerInvariant());

    public static string? ResolveOrganizedPvfSection(ExtraItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.PvfSection))
        {
            string explicitSec = item.PvfSection.Trim().ToLowerInvariant();
            return IsSupportedTargetSection(explicitSec) ? explicitSec : null;
        }
        if (!string.IsNullOrWhiteSpace(item.Section)
            && DefaultOrganizedSectionMap.TryGetValue(item.Section.Trim(), out string? mapped))
        {
            return mapped;
        }
        return null;
    }

    public static TokenPatchResult PatchCeraShopTokens(
        ReadOnlySpan<byte> originalEncoded,
        PvfStringPool strings,
        IReadOnlyList<ExtraItem> candidates,
        string targetSection = DefaultTargetSection)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(candidates);
        if (originalEncoded.Length % PvfScriptDecoder.TokenSize != 0)
        {
            throw new PvfFormatException("etc/(r)cerashop.etc payload is not 5-byte token aligned.");
        }
        string normalizedTarget = targetSection.Trim().ToLowerInvariant();
        if (!IsSupportedTargetSection(normalizedTarget))
        {
            throw new NotSupportedException($"Unsupported target cerashop section '{targetSection}'.");
        }

        // Fast legacy single-section path (preserves original template-row inheritance behavior for standard 9-token sections).
        if (!SupportedPackageSections.Contains(normalizedTarget))
        {
            return PatchSingleStandardSectionLegacy(originalEncoded, strings, candidates, normalizedTarget);
        }

        var appendPool = new UnicodeAppendPool(strings, originalEncoded.ToArray());
        var routed = new Dictionary<string, List<ExtraItem>>(StringComparer.OrdinalIgnoreCase)
        {
            [normalizedTarget] = new List<ExtraItem>(candidates)
        };
        var result = PatchCeraShopMultiSection(originalEncoded, strings, appendPool, routed, replaceManagedCommodityMin: null);
        if (appendPool.AppendedBytes > 0)
        {
            throw new InvalidOperationException("Single-section PatchCeraShopTokens unexpectedly required appending Unicode strings. Use PatchCeraShopMultiSection.");
        }
        return result with { TargetSection = normalizedTarget };
    }

    private static TokenPatchResult PatchSingleStandardSectionLegacy(
        ReadOnlySpan<byte> originalEncoded,
        PvfStringPool strings,
        IReadOnlyList<ExtraItem> candidates,
        string normalizedTarget)
    {
        PvfToken[] tokens = PvfTokens.Decode(originalEncoded, strings);
        var existingCommodities = new HashSet<uint>();
        string? activeSection = null;
        int sectionTokenIndex = 0;
        int targetEndTokenIndex = -1;
        int targetFirstRowStart = -1;
        int targetSectionBodyCount = 0;

        for (int i = 0; i < tokens.Length; i++)
        {
            PvfToken t = tokens[i];
            if (t.Kind == 3 && t.Text != null)
            {
                string raw = t.Text.Trim();
                if (raw.StartsWith("[/", StringComparison.Ordinal) && raw.EndsWith(']'))
                {
                    string closing = raw.Substring(2, raw.Length - 3).Trim().ToLowerInvariant();
                    if (closing == normalizedTarget && targetEndTokenIndex < 0)
                    {
                        targetEndTokenIndex = i;
                    }
                    activeSection = null;
                    sectionTokenIndex = 0;
                }
                else if (raw.StartsWith('[') && raw.EndsWith(']'))
                {
                    activeSection = raw.Substring(1, raw.Length - 2).Trim().ToLowerInvariant();
                    sectionTokenIndex = 0;
                    if (activeSection == normalizedTarget && targetFirstRowStart < 0)
                    {
                        targetFirstRowStart = i + 1;
                    }
                }
                continue;
            }

            if (activeSection == null)
            {
                continue;
            }

            int width = SectionRowWidth(activeSection);
            if (width > 0)
            {
                if (sectionTokenIndex % width == 0 && t.IsInteger && t.Bits > 0)
                {
                    existingCommodities.Add(unchecked((uint)t.Bits));
                }
                if (activeSection == normalizedTarget)
                {
                    targetSectionBodyCount++;
                }
                sectionTokenIndex++;
            }
        }

        if (targetEndTokenIndex < 0)
        {
            throw new InvalidDataException($"Target section '[{normalizedTarget}]' closing tag '[/{normalizedTarget}]' was not found in {CeraShopPath}.");
        }
        if (targetSectionBodyCount % 9 != 0)
        {
            throw new InvalidDataException($"Target section '[{normalizedTarget}]' has unexpected token count {targetSectionBodyCount} (expected multiple of 9).");
        }

        byte[] templateRow = new byte[9 * PvfScriptDecoder.TokenSize];
        if (targetSectionBodyCount >= 9 && targetFirstRowStart >= 0 && (targetFirstRowStart + 9) * 5 <= originalEncoded.Length)
        {
            originalEncoded.Slice(targetFirstRowStart * 5, 9 * 5).CopyTo(templateRow);
        }
        else
        {
            Array.Clear(templateRow, 0, templateRow.Length);
        }

        int inserted = 0;
        int skippedDup = 0;
        int skippedUnsupported = 0;
        using var appended = new MemoryStream();
        byte[] row = new byte[9 * PvfScriptDecoder.TokenSize];

        foreach (ExtraItem item in candidates)
        {
            if (!IsValidCandidate(item))
            {
                skippedUnsupported++;
                continue;
            }
            if (!existingCommodities.Add(item.Commodity))
            {
                skippedDup++;
                continue;
            }
            Buffer.BlockCopy(templateRow, 0, row, 0, row.Length);
            WriteIntToken(row, 0, unchecked((int)item.Commodity));
            WriteIntToken(row, 1, unchecked((int)item.Item));
            WriteIntToken(row, 2, unchecked((int)item.Count));
            WriteIntToken(row, 3, unchecked((int)item.Gold));
            WriteIntToken(row, 5, item.Cash);
            appended.Write(row, 0, row.Length);
            inserted++;
        }

        int splitOffset = targetEndTokenIndex * PvfScriptDecoder.TokenSize;
        byte[] appendedBytes = appended.ToArray();
        byte[] patched = new byte[checked(originalEncoded.Length + appendedBytes.Length)];
        originalEncoded.Slice(0, splitOffset).CopyTo(patched.AsSpan(0, splitOffset));
        appendedBytes.CopyTo(patched.AsSpan(splitOffset, appendedBytes.Length));
        originalEncoded.Slice(splitOffset).CopyTo(patched.AsSpan(splitOffset + appendedBytes.Length));

        _ = PvfTokens.Decode(patched, strings);

        return new TokenPatchResult(
            patched,
            existingCommodities.Count - inserted,
            inserted,
            skippedDup,
            skippedUnsupported,
            normalizedTarget,
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [normalizedTarget] = inserted });
    }

    /// <summary>
    /// Multi-section patcher supporting both 11-token package sections (package / community package /
    /// season package / package pass / regular package) and 9-token standard sections (package related /
    /// item etc / item event third category / ...). Automatically creates missing sections (such as
    /// [package related]) via UnicodeAppendPool and optionally strips prior managed rows (>= replaceManagedCommodityMin).
    /// </summary>
    public static TokenPatchResult PatchCeraShopMultiSection(
        ReadOnlySpan<byte> originalEncoded,
        PvfStringPool strings,
        UnicodeAppendPool appendPool,
        IReadOnlyDictionary<string, List<ExtraItem>> itemsBySection,
        uint? replaceManagedCommodityMin = DefaultManagedCommodityMin,
        IReadOnlySet<string>? cleanupSections = null,
        bool placeManagedBeforeNative = false,
        IReadOnlySet<string>? stripNativeSections = null)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(appendPool);
        ArgumentNullException.ThrowIfNull(itemsBySection);
        if (originalEncoded.Length % PvfScriptDecoder.TokenSize != 0)
        {
            throw new PvfFormatException("etc/(r)cerashop.etc payload is not 5-byte token aligned.");
        }

        foreach (string sec in itemsBySection.Keys)
        {
            if (!IsSupportedTargetSection(sec))
            {
                throw new NotSupportedException($"Unsupported target cerashop section '{sec}'.");
            }
        }

        IReadOnlySet<string> cleanSet = cleanupSections ?? AllManagedCleanupSections;
        PvfToken[] tokens = PvfTokens.Decode(originalEncoded, strings);

        // Pass 1: rebuild baseline token stream with managed rows (>= replaceManagedCommodityMin) stripped
        // from cleanupSections (and native rows stripped from stripNativeSections if requested),
        // while collecting all remaining existing commodities and section open/close boundaries.
        var existingCommodities = new HashSet<uint>();
        int removedManaged = 0;
        int emptyStringOffset = -1;

        using var cleanedStream = new MemoryStream(originalEncoded.Length);
        var sectionOpenAfterByteOffsets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sectionCloseByteOffsets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        int i = 0;
        while (i < tokens.Length)
        {
            PvfToken t = tokens[i];
            if (t.Kind == 6 && t.Text != null && t.Text.Length == 0 && emptyStringOffset < 0)
            {
                emptyStringOffset = t.Bits;
            }
            if (t.Kind == 3 && t.Text != null)
            {
                string raw = t.Text.Trim();
                if (raw.StartsWith('[') && !raw.StartsWith("[/", StringComparison.Ordinal) && raw.EndsWith(']'))
                {
                    string secName = raw.Substring(1, raw.Length - 2).Trim().ToLowerInvariant();
                    int width = SectionRowWidth(secName);
                    if (width > 0)
                    {
                        // Find matching closing tag
                        int closeIdx = -1;
                        for (int j = i + 1; j < tokens.Length; j++)
                        {
                            if (tokens[j].Kind == 3 && tokens[j].Text != null)
                            {
                                string cRaw = tokens[j].Text!.Trim();
                                if (cRaw.StartsWith("[/", StringComparison.Ordinal) && cRaw.EndsWith(']')
                                    && cRaw.Substring(2, cRaw.Length - 3).Trim().Equals(secName, StringComparison.OrdinalIgnoreCase))
                                {
                                    closeIdx = j;
                                    break;
                                }
                            }
                        }

                        if (closeIdx > i)
                        {
                            int bodyCount = closeIdx - (i + 1);
                            if (bodyCount % width != 0)
                            {
                                throw new InvalidDataException($"Section '[{secName}]' has unexpected token count {bodyCount} (expected multiple of {width}).");
                            }

                            // Write opening tag and record byte offset right after opening tag
                            WriteRawTokens(cleanedStream, originalEncoded, i, 1);
                            sectionOpenAfterByteOffsets.TryAdd(secName, checked((int)cleanedStream.Length));

                            bool stripManaged = replaceManagedCommodityMin.HasValue && cleanSet.Contains(secName);
                            bool stripNative = stripNativeSections != null && stripNativeSections.Contains(secName);
                            for (int rowStart = i + 1; rowStart < closeIdx; rowStart += width)
                            {
                                PvfToken firstTok = tokens[rowStart];
                                uint commodity = firstTok.IsInteger && firstTok.Bits > 0 ? unchecked((uint)firstTok.Bits) : 0u;

                                // Look for an empty string token in existing rows (e.g., [package] col 5)
                                if (emptyStringOffset < 0)
                                {
                                    for (int k = 0; k < width; k++)
                                    {
                                        PvfToken ct = tokens[rowStart + k];
                                        if (ct.Kind == 6 && ct.Text != null && ct.Text.Length == 0)
                                        {
                                            emptyStringOffset = ct.Bits;
                                            break;
                                        }
                                    }
                                }

                                if (stripManaged && commodity >= replaceManagedCommodityMin!.Value)
                                {
                                    removedManaged++;
                                    continue;
                                }
                                if (stripNative)
                                {
                                    removedManaged++;
                                    continue;
                                }
                                if (commodity > 0)
                                {
                                    existingCommodities.Add(commodity);
                                }
                                WriteRawTokens(cleanedStream, originalEncoded, rowStart, width);
                            }

                            // Record closing tag offset before writing closing tag
                            sectionCloseByteOffsets.TryAdd(secName, checked((int)cleanedStream.Length));
                            WriteRawTokens(cleanedStream, originalEncoded, closeIdx, 1);
                            i = closeIdx + 1;
                            continue;
                        }
                    }
                }
            }

            WriteRawTokens(cleanedStream, originalEncoded, i, 1);
            i++;
        }

        if (emptyStringOffset < 0)
        {
            emptyStringOffset = appendPool.ResolveOrAppend(string.Empty);
        }

        int baselineCommodities = existingCommodities.Count;
        byte[] cleanedBytes = cleanedStream.ToArray();

        // Pass 2: encode appended rows per target section
        var insertedBySection = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var encodedAppendsBySection = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        int totalInserted = 0;
        int skippedDup = 0;
        int skippedUnsupported = 0;

        foreach (var (rawSection, list) in itemsBySection)
        {
            string sec = rawSection.Trim().ToLowerInvariant();
            if (list.Count == 0)
            {
                insertedBySection[sec] = 0;
                continue;
            }
            bool isPackage = SupportedPackageSections.Contains(sec);
            int width = isPackage ? 11 : 9;
            using var secBuf = new MemoryStream(list.Count * width * PvfScriptDecoder.TokenSize);
            byte[] row = new byte[width * PvfScriptDecoder.TokenSize];
            int secInserted = 0;

            foreach (ExtraItem item in list)
            {
                if (!IsValidCandidate(item))
                {
                    skippedUnsupported++;
                    continue;
                }
                if (!existingCommodities.Add(item.Commodity))
                {
                    skippedDup++;
                    continue;
                }

                Array.Clear(row, 0, row.Length);
                if (isPackage)
                {
                    // Exact 11-token package layout verified from DNF.exe sub_148195210 (case 8, 0x16, 0x21, 0x22):
                    // [0] commodity, [1] itemId, [2] gold, [3] mileage(0), [4] cash,
                    // [5] (6:"") display name override (empty => native PVF item name),
                    // [6] badge (0=none, 4=NEW), [7] restriction(0), [8] -1, [9] -1, [10] 255 (all jobs)
                    WriteIntToken(row, 0, unchecked((int)item.Commodity));
                    WriteIntToken(row, 1, unchecked((int)item.Item));
                    WriteIntToken(row, 2, unchecked((int)item.Gold));
                    WriteIntToken(row, 3, 0);
                    WriteIntToken(row, 4, item.Cash);
                    WriteStringToken(row, 5, emptyStringOffset);
                    WriteIntToken(row, 6, item.Badge);
                    WriteIntToken(row, 7, 0);
                    WriteIntToken(row, 8, -1);
                    WriteIntToken(row, 9, -1);
                    WriteIntToken(row, 10, 255);
                }
                else
                {
                    // Exact 9-token standard layout verified from DNF.exe sub_148195210 (case 0x1f, 0x19, 0x1d, ...):
                    // [0] commodity, [1] itemId, [2] count, [3] gold, [4] mileage(0), [5] cash,
                    // [6] (6:"") custom label, [7] badge (0=none, 4=NEW), [8] restriction(0)
                    WriteIntToken(row, 0, unchecked((int)item.Commodity));
                    WriteIntToken(row, 1, unchecked((int)item.Item));
                    WriteIntToken(row, 2, unchecked((int)item.Count));
                    WriteIntToken(row, 3, unchecked((int)item.Gold));
                    WriteIntToken(row, 4, 0);
                    WriteIntToken(row, 5, item.Cash);
                    WriteStringToken(row, 6, emptyStringOffset);
                    WriteIntToken(row, 7, item.Badge);
                    WriteIntToken(row, 8, 0);
                }

                secBuf.Write(row, 0, row.Length);
                secInserted++;
                totalInserted++;
            }

            insertedBySection[sec] = secInserted;
            if (secInserted > 0)
            {
                encodedAppendsBySection[sec] = secBuf.ToArray();
            }
        }

        // Pass 3: splice appends into existing sections + insert missing sections (e.g. [package related]) after [/package pass]
        var insertions = new List<(int ByteOffset, byte[] Payload)>();
        var missingSections = new List<(string Section, byte[] Rows)>();

        foreach (var (sec, payload) in encodedAppendsBySection)
        {
            if (placeManagedBeforeNative && sectionOpenAfterByteOffsets.TryGetValue(sec, out int openOffset))
            {
                insertions.Add((openOffset, payload));
            }
            else if (sectionCloseByteOffsets.TryGetValue(sec, out int closeOffset))
            {
                insertions.Add((closeOffset, payload));
            }
            else
            {
                missingSections.Add((sec, payload));
            }
        }

        if (missingSections.Count > 0)
        {
            int anchorOffset = cleanedBytes.Length;
            if (sectionCloseByteOffsets.TryGetValue("package pass", out int passClose))
            {
                anchorOffset = passClose + PvfScriptDecoder.TokenSize;
            }
            else if (sectionCloseByteOffsets.TryGetValue("package", out int pkgClose))
            {
                anchorOffset = pkgClose + PvfScriptDecoder.TokenSize;
            }

            using var blockBuf = new MemoryStream();
            byte[] tagTok = new byte[PvfScriptDecoder.TokenSize];
            foreach (var (sec, rows) in missingSections)
            {
                int openOff = appendPool.ResolveOrAppend($"[{sec}]");
                int closeOff = appendPool.ResolveOrAppend($"[/{sec}]");
                WriteTagToken(tagTok, 0, openOff);
                blockBuf.Write(tagTok, 0, tagTok.Length);
                blockBuf.Write(rows, 0, rows.Length);
                WriteTagToken(tagTok, 0, closeOff);
                blockBuf.Write(tagTok, 0, tagTok.Length);
            }
            insertions.Add((anchorOffset, blockBuf.ToArray()));
        }

        insertions.Sort((a, b) => a.ByteOffset.CompareTo(b.ByteOffset));
        int totalAdded = insertions.Sum(x => x.Payload.Length);
        byte[] patched = new byte[checked(cleanedBytes.Length + totalAdded)];
        int srcPos = 0;
        int dstPos = 0;
        foreach (var (byteOffset, payload) in insertions)
        {
            int chunkLen = byteOffset - srcPos;
            if (chunkLen > 0)
            {
                Buffer.BlockCopy(cleanedBytes, srcPos, patched, dstPos, chunkLen);
                srcPos += chunkLen;
                dstPos += chunkLen;
            }
            Buffer.BlockCopy(payload, 0, patched, dstPos, payload.Length);
            dstPos += payload.Length;
        }
        if (srcPos < cleanedBytes.Length)
        {
            Buffer.BlockCopy(cleanedBytes, srcPos, patched, dstPos, cleanedBytes.Length - srcPos);
        }

        // Verify the patched token stream decodes cleanly against the augmented string pool.
        PvfStringPool verifyPool = appendPool.BuildAugmentedPool(strings);
        _ = PvfTokens.Decode(patched, verifyPool);

        string summaryTarget = string.Join(",", insertedBySection.Where(kv => kv.Value > 0).Select(kv => kv.Key));
        if (string.IsNullOrEmpty(summaryTarget))
        {
            summaryTarget = "organized";
        }

        return new TokenPatchResult(
            patched,
            baselineCommodities,
            totalInserted,
            skippedDup,
            skippedUnsupported,
            summaryTarget,
            insertedBySection,
            removedManaged);
    }

    /// <summary>
    /// Patches etc/cerashopoption.cos so the Package tab displays the 5 curated sub-tabs
    /// (时装 / 武器装扮 / 称号 / 光环 / 宠物) and the Item tab includes the dedicated 伤害字体 sub-tab.
    /// Preserves UTF-16LE BOM, line endings, trailing NUL, and all non-menu sections untouched.
    /// </summary>
    public static byte[] PatchCeraShopOptionCos(byte[] originalBytes, bool includeDamageFontSubMenu = true)
    {
        ArgumentNullException.ThrowIfNull(originalBytes);
        bool hasBom = originalBytes.Length >= 2 && originalBytes[0] == 0xFF && originalBytes[1] == 0xFE;
        int start = hasBom ? 2 : 0;
        int end = originalBytes.Length;
        int trailingNulBytes = 0;
        while (end - start >= 2 && originalBytes[end - 2] == 0 && originalBytes[end - 1] == 0)
        {
            end -= 2;
            trailingNulBytes += 2;
        }

        string text = Encoding.Unicode.GetString(originalBytes, start, end - start);
        string eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string patchedText = PatchCeraShopOptionCosText(text, eol, includeDamageFontSubMenu);

        byte[] body = Encoding.Unicode.GetBytes(patchedText);
        byte[] result = new byte[checked((hasBom ? 2 : 0) + body.Length + trailingNulBytes)];
        int pos = 0;
        if (hasBom)
        {
            result[0] = 0xFF;
            result[1] = 0xFE;
            pos = 2;
        }
        Buffer.BlockCopy(body, 0, result, pos, body.Length);
        return result;
    }

    public static string PatchCeraShopOptionCosText(string text, string eol = "\r\n", bool includeDamageFontSubMenu = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] rawLines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var outLines = new List<string>(rawLines.Length + 8);

        bool inMenuTable = false;
        bool inMenuOrder = false;
        string? currentMainType = null;
        bool inSubBlock = false;
        bool hasItemExpansionMenuEntry = false;
        bool hasItemExpansionOrderEntry = false;
        var currentSubLines = new List<string>();

        // Pre-scan for existing item expansion definitions
        foreach (string line in rawLines)
        {
            if (Regex.IsMatch(line, @"\[menu\]\s+`item`\s+`item expansion`", RegexOptions.IgnoreCase))
            {
                hasItemExpansionMenuEntry = true;
            }
            if (Regex.IsMatch(line, @"^\s*`item expansion`\s*$", RegexOptions.IgnoreCase))
            {
                hasItemExpansionOrderEntry = true;
            }
        }

        var packageMenuRowRegex = new Regex(
            @"^(\s*\[menu\]\s+`package`\s+`([^`]+)`\s+)`[^`]*`(\s+`[^`]*`\s*)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        var itemExpansionRowRegex = new Regex(
            @"^(\s*\[menu\]\s+`item`\s+`item expansion`\s+)`[^`]*`(\s+`[^`]*`\s*)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        for (int idx = 0; idx < rawLines.Length; idx++)
        {
            string line = rawLines[idx];
            string trimmed = line.Trim();

            if (trimmed.Equals("[menu table]", StringComparison.OrdinalIgnoreCase))
            {
                inMenuTable = true;
                outLines.Add(line);
                continue;
            }
            if (trimmed.Equals("[/menu table]", StringComparison.OrdinalIgnoreCase))
            {
                if (includeDamageFontSubMenu && !hasItemExpansionMenuEntry)
                {
                    outLines.Add(" [menu] `item` `item expansion` `伤害字体` `gold`");
                    hasItemExpansionMenuEntry = true;
                }
                inMenuTable = false;
                outLines.Add(line);
                continue;
            }

            if (inMenuTable)
            {
                Match pkgMatch = packageMenuRowRegex.Match(line);
                if (pkgMatch.Success && OrganizedPackageLabels.TryGetValue(pkgMatch.Groups[2].Value.Trim(), out string? label))
                {
                    outLines.Add($"{pkgMatch.Groups[1].Value}`{label}`{pkgMatch.Groups[3].Value}");
                    continue;
                }
                if (includeDamageFontSubMenu)
                {
                    Match expMatch = itemExpansionRowRegex.Match(line);
                    if (expMatch.Success)
                    {
                        outLines.Add($"{expMatch.Groups[1].Value}`伤害字体`{expMatch.Groups[2].Value}");
                        continue;
                    }
                    if (!hasItemExpansionMenuEntry && Regex.IsMatch(line, @"\[menu\]\s+`item`\s+`item visual`", RegexOptions.IgnoreCase))
                    {
                        outLines.Add(line);
                        outLines.Add(" [menu] `item` `item expansion` `伤害字体` `gold`");
                        hasItemExpansionMenuEntry = true;
                        continue;
                    }
                }
                outLines.Add(line);
                continue;
            }

            if (trimmed.Equals("[menu order]", StringComparison.OrdinalIgnoreCase))
            {
                inMenuOrder = true;
                outLines.Add(line);
                continue;
            }
            if (trimmed.Equals("[/menu order]", StringComparison.OrdinalIgnoreCase))
            {
                inMenuOrder = false;
                currentMainType = null;
                inSubBlock = false;
                outLines.Add(line);
                continue;
            }

            if (inMenuOrder)
            {
                if (trimmed.Equals("[main]", StringComparison.OrdinalIgnoreCase))
                {
                    currentMainType = null;
                    inSubBlock = false;
                    outLines.Add(line);
                    continue;
                }
                if (trimmed.Equals("[/main]", StringComparison.OrdinalIgnoreCase))
                {
                    currentMainType = null;
                    inSubBlock = false;
                    outLines.Add(line);
                    continue;
                }
                Match typeMatch = Regex.Match(trimmed, @"^\[type\]\s+`([^`]+)`$", RegexOptions.IgnoreCase);
                if (typeMatch.Success)
                {
                    currentMainType = typeMatch.Groups[1].Value.Trim().ToLowerInvariant();
                    outLines.Add(line);
                    continue;
                }
                if (trimmed.Equals("[sub]", StringComparison.OrdinalIgnoreCase))
                {
                    inSubBlock = true;
                    currentSubLines.Clear();
                    outLines.Add(line);
                    continue;
                }
                if (trimmed.Equals("[/sub]", StringComparison.OrdinalIgnoreCase) && inSubBlock)
                {
                    if (currentMainType == "package")
                    {
                        foreach (string subName in OrganizedPackageOrder)
                        {
                            outLines.Add($"   `{subName}`");
                        }
                    }
                    else if (currentMainType == "item" && includeDamageFontSubMenu && !hasItemExpansionOrderEntry)
                    {
                        bool inserted = false;
                        foreach (string subLine in currentSubLines)
                        {
                            outLines.Add(subLine);
                            if (!inserted && subLine.Trim().Equals("`item visual`", StringComparison.OrdinalIgnoreCase))
                            {
                                outLines.Add("   `item expansion`");
                                inserted = true;
                            }
                        }
                        if (!inserted)
                        {
                            outLines.Add("   `item expansion`");
                        }
                        hasItemExpansionOrderEntry = true;
                    }
                    else
                    {
                        outLines.AddRange(currentSubLines);
                    }
                    inSubBlock = false;
                    currentSubLines.Clear();
                    outLines.Add(line);
                    continue;
                }
                if (inSubBlock)
                {
                    currentSubLines.Add(line);
                    continue;
                }
            }

            outLines.Add(line);
        }

        return string.Join(eol, outLines);
    }

    /// <summary>
    /// Patches etc/cerashopfilter.dat ([cera shop item info]) so the in-game keyword search bar
    /// finds all synced packages by Chinese name or initials.
    /// </summary>
    public static FilterPatchResult PatchCeraShopFilterDat(
        ReadOnlySpan<byte> originalEncoded,
        PvfStringPool strings,
        UnicodeAppendPool appendPool,
        IReadOnlyList<(uint Commodity, uint Item, string DisplayName)> entries,
        uint? replaceManagedCommodityMin = DefaultManagedCommodityMin)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(appendPool);
        ArgumentNullException.ThrowIfNull(entries);
        if (originalEncoded.Length % PvfScriptDecoder.TokenSize != 0)
        {
            throw new PvfFormatException("etc/cerashopfilter.dat payload is not 5-byte token aligned.");
        }

        PvfToken[] tokens = PvfTokens.Decode(originalEncoded, strings);
        if (tokens.Length < 2
            || tokens[0].Kind != 3
            || !string.Equals(tokens[0].Text?.Trim(), "[cera shop item info]", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Unexpected etc/cerashopfilter.dat header.");
        }

        int closeIdx = -1;
        for (int j = tokens.Length - 1; j >= 1; j--)
        {
            if (tokens[j].Kind == 3
                && string.Equals(tokens[j].Text?.Trim(), "[/cera shop item info]", StringComparison.OrdinalIgnoreCase))
            {
                closeIdx = j;
                break;
            }
        }
        if (closeIdx < 0)
        {
            throw new InvalidDataException("Missing [/cera shop item info] closing tag in etc/cerashopfilter.dat.");
        }
        int bodyCount = closeIdx - 1;
        if (bodyCount % 4 != 0)
        {
            throw new InvalidDataException($"Unexpected etc/cerashopfilter.dat body token count {bodyCount} (expected multiple of 4).");
        }

        var existingKeys = new HashSet<(uint Commodity, uint Item)>();
        int removed = 0;
        using var output = new MemoryStream(originalEncoded.Length + entries.Count * 20);
        WriteRawTokens(output, originalEncoded, 0, 1);

        for (int rowStart = 1; rowStart < closeIdx; rowStart += 4)
        {
            int rawComm = tokens[rowStart].Bits;
            int rawItem = tokens[rowStart + 1].Bits;
            uint comm = rawComm > 0 ? unchecked((uint)rawComm) : 0u;
            uint itemId = rawItem > 0 ? unchecked((uint)rawItem) : 0u;
            if (replaceManagedCommodityMin.HasValue && comm >= replaceManagedCommodityMin.Value)
            {
                removed++;
                continue;
            }
            if (comm > 0 && itemId > 0)
            {
                existingKeys.Add((comm, itemId));
            }
            WriteRawTokens(output, originalEncoded, rowStart, 4);
        }

        byte[] row = new byte[4 * PvfScriptDecoder.TokenSize];
        int inserted = 0;
        foreach (var (commodity, itemId, rawName) in entries)
        {
            string name = CleanDisplayName(rawName);
            if (commodity == 0 || itemId == 0 || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }
            if (!existingKeys.Add((commodity, itemId)))
            {
                continue;
            }
            string initials = BuildSearchInitials(name);
            int nameOff = appendPool.ResolveOrAppend(name);
            int initOff = appendPool.ResolveOrAppend(initials);
            WriteIntToken(row, 0, unchecked((int)commodity));
            WriteIntToken(row, 1, unchecked((int)itemId));
            WriteStringToken(row, 2, nameOff);
            WriteStringToken(row, 3, initOff);
            output.Write(row, 0, row.Length);
            inserted++;
        }

        WriteRawTokens(output, originalEncoded, closeIdx, tokens.Length - closeIdx);
        byte[] encoded = output.ToArray();
        _ = PvfTokens.Decode(encoded, appendPool.BuildAugmentedPool(strings));
        return new FilterPatchResult(encoded, inserted, removed);
    }

    public static HashSet<uint> LoadValidPvfItemIds(PvfArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var ids = new HashSet<uint>();
        foreach (string listPath in new[] { EquipmentListPath, StackableListPath })
        {
            int idx = archive.FindIndex(listPath);
            if (idx < 0)
            {
                continue;
            }
            byte[] raw = archive.ReadRaw(idx);
            if (raw.Length % PvfScriptDecoder.TokenSize != 0)
            {
                continue;
            }
            for (int off = 0; off < raw.Length; off += PvfScriptDecoder.TokenSize)
            {
                byte kind = raw[off];
                if (kind is 0 or 2)
                {
                    int val = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(off + 1, 4));
                    if (val > 0)
                    {
                        ids.Add(unchecked((uint)val));
                    }
                }
            }
        }
        return ids;
    }

    public static ArchiveSyncResult SyncPaged115Archive(
        string clientDirectory,
        string extraJsonPath,
        SyncOptions? options = null)
    {
        options ??= new SyncOptions();
        if (string.IsNullOrWhiteSpace(clientDirectory) || !Directory.Exists(clientDirectory))
        {
            throw new DirectoryNotFoundException("Client directory not found: " + clientDirectory);
        }
        string targetPvfPath = ResolveCaseInsensitive(clientDirectory, "Script.pvf");
        string sourcePvfPath = !string.IsNullOrWhiteSpace(options.SourcePvfPath)
            ? Path.GetFullPath(options.SourcePvfPath)
            : targetPvfPath;
        if (!File.Exists(sourcePvfPath))
        {
            throw new FileNotFoundException("Source Script.pvf not found.", sourcePvfPath);
        }
        string exePath = ResolveCaseInsensitive(clientDirectory, "DNF.exe");
        string skPath = ResolveCaseInsensitive(clientDirectory, "sk.dat");

        IReadOnlyList<ExtraItem> rawCandidates = LoadExtraItems(extraJsonPath, options);
        byte[] archiveBytes = File.ReadAllBytes(sourcePvfPath);
        long originalArchiveLength = archiveBytes.LongLength;
        byte[] exeBytes = File.ReadAllBytes(exePath);
        byte[] skBytes = File.ReadAllBytes(skPath);

        PvfArchive archive = PvfArchive.OpenClient115Bytes(archiveBytes, exeBytes, skBytes, out Pvf115KeyMaterial keyMaterial);
        byte[] originalScript = archive.ReadRaw(CeraShopPath);

        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        byte[] extraUnicodeBytes = Array.Empty<byte>();
        TokenPatchResult patchedScript;
        int skippedMissingPvf = 0;
        bool optionMenuPatched = false;
        int filterInserted = 0;
        int convertedPreviews = 0;
        int strippedNeedMatOnly = 0;
        int unconvertiblePreviews = 0;

        if (!options.OrganizedPackageLayout)
        {
            patchedScript = PatchCeraShopTokens(originalScript, archive.Strings, rawCandidates, options.TargetSection);
            if (patchedScript.InsertedCount == 0)
            {
                var zeroBudget = Pvf115PageBudget.Assess(originalArchiveLength, 0);
                return new ArchiveSyncResult(
                    options.DryRun,
                    sourcePvfPath,
                    options.DryRun ? null : (options.OutputPath ?? targetPvfPath),
                    null,
                    patchedScript.TargetSection,
                    rawCandidates.Count,
                    0,
                    patchedScript.SkippedDuplicateCount,
                    originalScript.Length,
                    patchedScript.EncodedScript.Length,
                    zeroBudget,
                    OpaqueHashPreserved: true,
                    patchedScript.InsertedBySection);
            }
            replacements[CeraShopPath] = patchedScript.EncodedScript;
        }
        else
        {
            HashSet<uint>? validPvfItems = options.FilterByPvfItems ? LoadValidPvfItemIds(archive) : null;
            var routed = new Dictionary<string, List<ExtraItem>>(StringComparer.OrdinalIgnoreCase);
            var filterEntries = new List<(uint Commodity, uint Item, string DisplayName)>();

            foreach (ExtraItem item in rawCandidates)
            {
                string? pvfSec = ResolveOrganizedPvfSection(item);
                if (pvfSec == null)
                {
                    continue;
                }
                if (validPvfItems != null && !validPvfItems.Contains(item.Item))
                {
                    skippedMissingPvf++;
                    continue;
                }
                if (!routed.TryGetValue(pvfSec, out var bucket))
                {
                    routed[pvfSec] = bucket = new List<ExtraItem>();
                }
                bucket.Add(item);
                string cleanName = CleanDisplayName(item.Note);
                if (!string.IsNullOrEmpty(cleanName))
                {
                    filterEntries.Add((item.Commodity, item.Item, cleanName));
                }
            }

            byte[]? originalFilter = options.PatchSearchFilter && archive.FindIndex(CeraShopFilterPath) >= 0
                ? archive.ReadRaw(CeraShopFilterPath)
                : null;
            var appendPool = originalFilter != null
                ? new UnicodeAppendPool(archive.Strings, originalScript, originalFilter)
                : new UnicodeAppendPool(archive.Strings, originalScript);

            patchedScript = PatchCeraShopMultiSection(
                originalScript,
                archive.Strings,
                appendPool,
                routed,
                replaceManagedCommodityMin: options.ReplaceManagedCommodityMin,
                placeManagedBeforeNative: options.PlaceManagedBeforeNative,
                stripNativeSections: options.StripNativeSections);
            replacements[CeraShopPath] = patchedScript.EncodedScript;

            if (options.PatchOptionMenu && archive.FindIndex(CeraShopOptionPath) >= 0)
            {
                bool hasFonts = patchedScript.InsertedBySection != null
                    && patchedScript.InsertedBySection.TryGetValue("item etc", out int fontCount)
                    && fontCount > 0;
                byte[] originalCos = archive.ReadRaw(CeraShopOptionPath);
                byte[] patchedCos = PatchCeraShopOptionCos(originalCos, includeDamageFontSubMenu: hasFonts);
                replacements[CeraShopOptionPath] = patchedCos;
                optionMenuPatched = true;
            }

            if (originalFilter != null && filterEntries.Count > 0)
            {
                FilterPatchResult filterResult = PatchCeraShopFilterDat(
                    originalFilter,
                    archive.Strings,
                    appendPool,
                    filterEntries,
                    replaceManagedCommodityMin: options.ReplaceManagedCommodityMin);
                replacements[CeraShopFilterPath] = filterResult.EncodedFilter;
                filterInserted = filterResult.InsertedCount;
            }

            if (options.FixMissingPreviews || options.StripNeedMaterial)
            {
                var syncedItemIds = routed.Values.SelectMany(list => list).Select(x => x.Item);
                var previewRes = CeraShopPreviewPatcher.BuildPatches(
                    archive,
                    appendPool,
                    syncedItemIds,
                    stripNeedMaterial: options.StripNeedMaterial);
                foreach (var (stkPath, stkBytes) in previewRes.Replacements)
                {
                    replacements[stkPath] = stkBytes;
                }
                convertedPreviews = previewRes.ConvertedPreviewCount;
                strippedNeedMatOnly = previewRes.StrippedNeedMaterialOnlyCount;
                unconvertiblePreviews = previewRes.SkippedUnconvertibleCount;
            }

            extraUnicodeBytes = appendPool.ToAppendedBytes();
        }

        var repacked = Pvf115ExistingPathBatchWriter.RepackUnwrapped(
            archiveBytes,
            replacements,
            extraUnicodeBytes);

        long deltaBytes = Math.Max(0L, (long)repacked.OutputBytes - originalArchiveLength);
        var budget = Pvf115PageBudget.Assess(originalArchiveLength, deltaBytes);
        if (!budget.ExistingPageCountSufficient || !budget.FinalGuardRegionComplete)
        {
            throw new InvalidOperationException(
                $"Patched Script.pvf exceeds existing Paged115 page budget: original={originalArchiveLength:N0}B ({budget.OriginalPages} pages), " +
                $"proposed={repacked.OutputBytes:N0}B ({budget.ProposedPages} pages), remaining={budget.RemainingInOriginalPages:N0}B. " +
                "Reduce --limit or narrow --sections so page count stays unchanged.");
        }

        string? outputPath = null;
        string? backupPath = null;
        if (!options.DryRun)
        {
            byte[] finalProtected = (byte[])repacked.UnwrappedArchive.Clone();
            Pvf115PageGuardCodec.EncryptGuards(finalProtected, keyMaterial.PageKeys);

            // Round-trip verify with real DNF.exe + sk.dat before touching disk.
            byte[] verifyCopy = (byte[])finalProtected.Clone();
            PvfArchive verifyArchive = PvfArchive.OpenClient115Bytes(verifyCopy, exeBytes, skBytes, out _);
            foreach (var (verifyPath, expectedBytes) in replacements)
            {
                byte[] actualBytes = verifyArchive.ReadRaw(verifyPath);
                if (!actualBytes.AsSpan().SequenceEqual(expectedBytes))
                {
                    throw new InvalidDataException($"Round-trip verification of patched {verifyPath} failed.");
                }
            }
            _ = PvfTokens.Decode(verifyArchive.ReadRaw(CeraShopPath), verifyArchive.Strings);
            if (replacements.ContainsKey(CeraShopFilterPath))
            {
                _ = PvfTokens.Decode(verifyArchive.ReadRaw(CeraShopFilterPath), verifyArchive.Strings);
            }

            outputPath = string.IsNullOrWhiteSpace(options.OutputPath) ? targetPvfPath : Path.GetFullPath(options.OutputPath);
            string? outDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
            }
            if (options.CreateBackup && File.Exists(outputPath))
            {
                backupPath = outputPath + ".bak." + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                File.Copy(outputPath, backupPath, overwrite: false);
            }
            string tempOut = outputPath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(tempOut, finalProtected);
                File.Move(tempOut, outputPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempOut))
                {
                    try { File.Delete(tempOut); } catch { }
                }
            }
        }

        return new ArchiveSyncResult(
            options.DryRun,
            sourcePvfPath,
            outputPath,
            backupPath,
            patchedScript.TargetSection,
            rawCandidates.Count,
            patchedScript.InsertedCount,
            patchedScript.SkippedDuplicateCount,
            originalScript.Length,
            patchedScript.EncodedScript.Length,
            budget,
            repacked.OpaqueHashPreserved,
            patchedScript.InsertedBySection,
            patchedScript.RemovedManagedCount,
            skippedMissingPvf,
            optionMenuPatched,
            filterInserted,
            extraUnicodeBytes.Length,
            convertedPreviews,
            strippedNeedMatOnly,
            unconvertiblePreviews);
    }

    private static bool IsValidCandidate(ExtraItem item)
    {
        if (item.Commodity == 0 || item.Item == 0 || item.Count == 0 || item.Gold < 0 || item.Gold > int.MaxValue || item.Cash < 0)
        {
            return false;
        }
        return (item.Cash > 0) ^ (item.Gold > 0);
    }

    private static string CleanDisplayName(string? rawNote)
    {
        if (string.IsNullOrWhiteSpace(rawNote))
        {
            return string.Empty;
        }
        string s = rawNote.Trim();
        s = Regex.Replace(s, @"^PVF道具\s+\d+\s*", string.Empty, RegexOptions.IgnoreCase).Trim();
        return s;
    }

    private static string BuildSearchInitials(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return string.Empty;
        }
        var sb = new StringBuilder(8);
        foreach (string part in displayName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length > 0)
            {
                sb.Append(part[0]);
            }
        }
        return sb.Length > 0 ? sb.ToString() : displayName.Substring(0, 1);
    }

    private static int SectionRowWidth(string section)
    {
        return section switch
        {
            "community package" or "regular package" or "package" or "season package" or "package pass" => 11,
            "visual" => 8,
            "avatar" or "coin" or "item" or "item etc" or "item second" or "extend" or "avatar cube"
                or "item event second category" or "item event" or "item event third category"
                or "item mod or ext" or "avatar dye" or "material" or "recoveryitem" or "premium"
                or "selectable character premium" or "privilege service" or "creature"
                or "community item" or "charac premium package" or "package related" => 9,
            _ => 0
        };
    }

    private static void WriteRawTokens(MemoryStream target, ReadOnlySpan<byte> source, int startTokenIndex, int tokenCount)
    {
        if (tokenCount <= 0)
        {
            return;
        }
        int byteOffset = checked(startTokenIndex * PvfScriptDecoder.TokenSize);
        int byteLength = checked(tokenCount * PvfScriptDecoder.TokenSize);
        target.Write(source.Slice(byteOffset, byteLength));
    }

    private static void WriteIntToken(byte[] buffer, int tokenIndex, int value)
    {
        int offset = tokenIndex * PvfScriptDecoder.TokenSize;
        buffer[offset] = (byte)PvfTokenType.Integer;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset + 1, 4), value);
    }

    private static void WriteStringToken(byte[] buffer, int tokenIndex, int encodedStringOffset)
    {
        int offset = tokenIndex * PvfScriptDecoder.TokenSize;
        buffer[offset] = 6;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset + 1, 4), encodedStringOffset);
    }

    private static void WriteTagToken(byte[] buffer, int tokenIndex, int encodedStringOffset)
    {
        int offset = tokenIndex * PvfScriptDecoder.TokenSize;
        buffer[offset] = 3;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset + 1, 4), encodedStringOffset);
    }

    private static string ResolveCaseInsensitive(string directory, string fileName)
    {
        string direct = Path.Combine(directory, fileName);
        if (File.Exists(direct))
        {
            return direct;
        }
        string? match = Directory.EnumerateFiles(directory)
            .FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase));
        if (match == null)
        {
            throw new FileNotFoundException($"Required client file '{fileName}' not found in '{directory}'.", direct);
        }
        return match;
    }
}
