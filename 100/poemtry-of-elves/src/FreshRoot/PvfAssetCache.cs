using System;
using System.Collections.Generic;
using System.IO;

namespace FreshRoot;

// 预提取/策略型静态资产（PVF 派生但尚无独立实时解析器的表、手工配置、规则参数）
// 统一经 PvfModuleCache 按 PVF 指纹托管：首次写入 pvf_module_cache，后续启动直接读库，
// 不再每次从程序集嵌入资源反复解压/反序列化；PVF 指纹变化时从嵌入基线重建。
public static class PvfAssetCache
{
    private static readonly Dictionary<string, string> ModuleOfResource = new(StringComparer.Ordinal)
    {
        ["FreshRoot.absolute-avatar-cube.json.gz"] = "absolute-avatar-cube",
        ["FreshRoot.aura-travel.json"] = "aura-travel",
        ["FreshRoot.avatar-option-rules.json"] = "avatar-option-rules",
        ["FreshRoot.awakening-profiles.json"] = "awakening-profiles",
        ["FreshRoot.awakening-skill-caps.json"] = "awakening-skill-caps",
        ["FreshRoot.awakening-sp-discounts.json"] = "awakening-sp-discounts",
        ["FreshRoot.blade-dungeon-layouts.json"] = "blade-dungeon-layouts",
        ["FreshRoot.blade-dungeon-rooms.json"] = "blade-dungeon-rooms",
        ["FreshRoot.blade-quest-catalog.json"] = "blade-quest-catalog",
        ["FreshRoot.blade-shop.json"] = "blade-shop",
        ["FreshRoot.branch-grants.json"] = "branch-grants",
        ["FreshRoot.card-reward-items.json"] = "card-reward-items",
        ["FreshRoot.compound-avatar.json"] = "compound-avatar",
        ["FreshRoot.dungeon-rewards.json"] = "dungeon-rewards",
        ["FreshRoot.epic-quest-layouts.json.gz"] = "epic-quest-layouts",
        ["FreshRoot.epic-quest-rooms.json.gz"] = "epic-quest-rooms",
        ["FreshRoot.epic-quests-meta.json"] = "epic-quests-meta",
        ["FreshRoot.equipment-adjustments.json"] = "equipment-adjustments",
        ["FreshRoot.equipment-craft.json.gz"] = "equipment-craft",
        ["FreshRoot.evildom-boss-runes.json"] = "evildom-boss-runes",
        ["FreshRoot.exile-blackcrow-layouts.json"] = "exile-blackcrow-layouts",
        ["FreshRoot.exile-blackcrow-rooms.json"] = "exile-blackcrow-rooms",
        ["FreshRoot.extended-quest-rooms.json"] = "extended-quest-rooms",
        ["FreshRoot.guild-workshop.json.gz"] = "guild-workshop",
        ["FreshRoot.initial-job-skills.json"] = "initial-job-skills",
        ["FreshRoot.jade-options.json"] = "jade-options",
        ["FreshRoot.medal-daphne.json"] = "medal-daphne",
        ["FreshRoot.miang-catalog.json.gz"] = "miang-catalog",
        ["FreshRoot.miang-dungeons.json.gz"] = "miang-dungeons",
        ["FreshRoot.oculus-rules.json"] = "oculus-rules",
        ["FreshRoot.ozma-raid-layouts.json"] = "ozma-raid-layouts",
        ["FreshRoot.ozma-raid-rooms.json"] = "ozma-raid-rooms",
        ["FreshRoot.prey-fiendwar-layouts.json"] = "prey-fiendwar-layouts",
        ["FreshRoot.prey-fiendwar-rooms.json"] = "prey-fiendwar-rooms",
        ["FreshRoot.professions.json.gz"] = "professions",
        ["FreshRoot.pvp-awakening-grants.json"] = "pvp-awakening-grants",
        ["FreshRoot.quest-collection-drops.json"] = "quest-collection-drops",
        ["FreshRoot.sewing-pool.json.gz"] = "sewing-pool",
        ["FreshRoot.sirocco-challenge-layouts.json"] = "sirocco-challenge-layouts",
        ["FreshRoot.sirocco-challenge-rooms.json"] = "sirocco-challenge-rooms",
        ["FreshRoot.sirocco-raid-layouts.json"] = "sirocco-raid-layouts",
        ["FreshRoot.sirocco-raid-rooms.json"] = "sirocco-raid-rooms",
        ["FreshRoot.siroco-quest-layouts.json"] = "siroco-quest-layouts",
        ["FreshRoot.special-dungeon-layouts.json"] = "special-dungeon-layouts",
        ["FreshRoot.special-dungeon-rooms.json"] = "special-dungeon-rooms",
        ["FreshRoot.story-book-drops.json"] = "story-book-drops",
        ["FreshRoot.story-cast.json"] = "story-cast",
        ["FreshRoot.story-drops.json.gz"] = "story-drops",
        ["FreshRoot.story-extra-drops.json"] = "story-extra-drops",
        ["FreshRoot.story-materials.json"] = "story-materials",
        ["FreshRoot.story-selector.json"] = "story-selector",
        ["FreshRoot.story-sub-layouts.json"] = "story-sub-layouts",
        ["FreshRoot.story-sub-rooms.json"] = "story-sub-rooms",
        ["FreshRoot.tutorial-data.json"] = "tutorial-data",
        ["FreshRoot.unique-avatar.json"] = "unique-avatar",
        ["FreshRoot.unique-avatars.json"] = "unique-avatars",
        ["FreshRoot.vagabond-lightsabers.json"] = "vagabond-lightsabers",
        ["FreshRoot.weapon-job-masks.json.gz"] = "weapon-job-masks",
        ["FreshRoot.wisdom-drops.json"] = "wisdom-drops",
        ["FreshRoot.wisdom-pools.json"] = "wisdom-pools",
    };

    public static IReadOnlyDictionary<string, string> Modules => ModuleOfResource;

    public static Stream Open(string resourceName)
    {
        if (!ModuleOfResource.TryGetValue(resourceName, out string? module))
            return typeof(PvfAssetCache).Assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidDataException("Missing resource " + resourceName);
        return new MemoryStream(Bytes(resourceName, module), writable: false);
    }

    // 嵌入基线变化时提升对应模块 schema，避免旧 PVF 指纹下的库缓存继续命中旧数据。
    private static int AssetSchema(string module) => module switch
    {
        "miang-dungeons" => 2,
        _ => 1
    };

    public static byte[] Bytes(string resourceName, string module)
    {
        byte[]? cached = PvfModuleCache.LoadOrBuild<byte[]>(module, AssetSchema(module), () => ReadEmbedded(resourceName));
        return cached ?? ReadEmbedded(resourceName);
    }

    private static byte[] ReadEmbedded(string resourceName)
    {
        using var stream = typeof(PvfAssetCache).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException("Missing resource " + resourceName);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public static string WarmupAll()
    {
        foreach (var pair in ModuleOfResource) _ = Bytes(pair.Key, pair.Value);
        return $"assetModules={ModuleOfResource.Count}";
    }
}
