namespace Citris60.Server;

/// <summary>
/// 礼包内的一件「可选属性装扮」（.equ 的 [avatar select ability] 列表）。
/// </summary>
public sealed class AvatarOptionPart
{
    public uint Item { get; set; }
    public string PartName { get; set; } = string.Empty;
    /// <summary>可选项友好文案，索引即装扮属性序号（Durability）。</summary>
    public List<string> Options { get; set; } = [];
}

/// <summary>
/// 商城礼包「购买前定选装扮属性」门槛规则。
/// 60ACT8 客户端的点券结算窗口只为 [avatar] 直售装扮构建「请选择属性/请选择使用期限」下拉框；
/// [item]/[package] 分类下内含 [cera booster]/[cera package] 的礼包不会弹属性选择（实测空白直接亮购买）。
/// 因此服务端在扣款前拦截：未用 //avopt 定选属性（或未明确 random 放行）时拒绝本次购买并提示先选。
/// </summary>
public static class AvatarOptionGateRules
{
    private static readonly Dictionary<string, string> StatNames = new(StringComparer.Ordinal)
    {
        ["MAGICAL_ATTACK"] = "魔攻",
        ["MAGICAL_DEFENSE"] = "魔防",
        ["CAST_SPEED"] = "施放",
        ["HP_REGENRATE"] = "HP恢复",
        ["MP_REGENRATE"] = "MP恢复",
        ["ATTACK_SPEED"] = "攻速",
        ["EQUIPMENT_MAGICAL_DEFENSE"] = "魔防装",
        ["ACTIVESTATUS_TOLERANCE_ALL"] = "全异常抗",
        ["HIT_RECOVERY"] = "硬直恢复",
        ["HP MAX"] = "HP上限",
        ["MP MAX"] = "MP上限",
        ["EQUIPMENT_PHYSICAL_DEFENSE"] = "物防装",
        ["PHYSICAL_ATTACK"] = "物攻",
        ["PHYSICAL_DEFENSE"] = "物防",
        ["MOVE_SPEED"] = "移速",
        ["JUMP_POWER"] = "跳跃",
        ["ELEMENT_TOLERANCE_FIRE"] = "火抗",
        ["ELEMENT_TOLERANCE_WATER"] = "水抗",
        ["ELEMENT_TOLERANCE_DARK"] = "暗抗",
        ["ELEMENT_TOLERANCE_LIGHT"] = "光抗",
        ["ACTIVESTATUS_TOLERANCE_STUCK"] = "硬直抗",
        ["INVENTORY_MAX_WEIGHT"] = "负重",
        ["PHYSICAL ABSOLUTE DEFENSE"] = "物绝防",
        ["MAGICAL ABSOLUTE DEFENSE"] = "魔绝防",
        ["STUCK ON ATTACK"] = "攻僵直",
    };

    private static readonly Dictionary<string, string> PartNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cap"] = "帽子",
        ["hair"] = "头发",
        ["face"] = "脸部",
        ["neck"] = "颈部",
        ["coat"] = "上衣",
        ["pants"] = "下装",
        ["shoes"] = "鞋",
        ["skin"] = "皮肤",
        ["waist"] = "腰带",
        ["belt"] = "腰带",
        ["eye"] = "眼部",
    };

    /// <summary>该商城商品（礼包）发放的内容里是否含「有可选属性」的装扮。</summary>
    public static bool RequiresChoice(GameServices services, uint item)
        => CollectParts(services, item).Count > 0;

    /// <summary>收集礼包最终会发放的「可选属性装扮」部件及其可选属性文案。</summary>
    public static List<AvatarOptionPart> CollectParts(GameServices services, uint item)
        => CollectParts(services, item, 0, []);

    private static List<AvatarOptionPart> CollectParts(GameServices services, uint item, int depth, HashSet<uint> seen)
    {
        var parts = new List<AvatarOptionPart>();
        if (depth > 4 || item == 0 || services.Pvf is null || !seen.Add(item))
            return parts;

        if (services.StackableList.TryGetValue(item, out string? stackPath))
        {
            string script = services.Pvf.ReadText("stackable/" + stackPath);
            var fields = ItemScriptSectionHelpers.ReadQuestFields(script);
            var types = ItemScriptSectionHelpers.QuestValues(fields, "[stackable type]");
            string type = types.Count > 0 ? types[0] : string.Empty;

            if (type is "`[cera booster]`" or "`[booster]`" &&
                PackageRewardRules.ReadBoosterGroups(script, out List<BoosterGroup> groups))
            {
                for (int g = 0; g < groups.Count; g++)
                {
                    BoosterGroup group = groups[g];
                    if (!group.Avatar)
                        continue;
                    for (int c = 0; c < group.Choices.Count; c++)
                        AddEquipPart(services, group.Choices[c].Reward.Item, parts, seen);
                }
            }
            else if (type == "`[cera package]`" &&
                     PackageRewardRules.ReadPackageRewards(script, out List<PackageReward> rewards))
            {
                for (int r = 0; r < rewards.Count; r++)
                    parts.AddRange(CollectParts(services, rewards[r].Item, depth + 1, seen));
            }
            return parts;
        }

        AddEquipPart(services, item, parts, seen);
        return parts;
    }

    private static void AddEquipPart(GameServices services, uint item, List<AvatarOptionPart> parts, HashSet<uint> seen)
    {
        if (item == 0 || services.Pvf is null || !seen.Add(item))
            return;
        if (!services.EquipmentList.TryGetValue(item, out string? equipPath))
            return;

        List<string> options = ReadAbilityLabels(services.Pvf.ReadText("equipment/" + equipPath));
        if (options.Count == 0)
            return;

        parts.Add(new AvatarOptionPart
        {
            Item = item,
            PartName = PartFolderName(equipPath),
            Options = options,
        });
    }

    /// <summary>解析 .equ 的 [avatar select ability]，返回按序号排列的文案（例：魔攻+30 / 技能39）。</summary>
    public static List<string> ReadAbilityLabels(string text)
    {
        var labels = new List<string>();
        List<string> tokens = PvfScriptHelpers.ItemScriptTokens(text);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] != "[avatar select ability]")
                continue;

            for (++i; i < tokens.Count && tokens[i] != "[/avatar select ability]";)
            {
                if (tokens[i] == "`[SKILL_LEVEL]`")
                {
                    if (tokens.Count - i < 4)
                        break;
                    labels.Add("技能" + tokens[i + 2].Trim('`'));
                    i += 4;
                }
                else
                {
                    if (tokens.Count - i < 3)
                        break;
                    string name = tokens[i].Trim('`', '[', ']');
                    string op = tokens[i + 1].Trim('`');
                    string val = tokens[i + 2].Trim('`');
                    labels.Add((StatNames.TryGetValue(name, out string? cn) ? cn : name) + op + val);
                    i += 3;
                }
            }
        }
        return labels;
    }

    private static string PartFolderName(string equipPath)
    {
        string[] segs = equipPath.Replace('\\', '/').Split('/');
        for (int i = segs.Length - 2; i >= 0; i--)
        {
            if (PartNames.TryGetValue(segs[i], out string? cn))
                return cn;
        }
        return segs.Length >= 2 ? segs[^2] : string.Empty;
    }
}