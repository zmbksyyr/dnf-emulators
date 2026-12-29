using System.Text;

namespace Citris60.Server;

/// <summary>
/// s221 等级调整联动（GM 等级指令 //levelto、//level up|down、//up|//down 与 OP·105度游戏管家 巅峰模式 模块1 共用）：
///   升级：只把 SP 补足到该等级应得总量，已学技能与加点保留（不洗点），职业/副职业不变；
///   降级：等同遗忘河水滴洗点——清空已学技能、SP 重置为该等级应得总量（+永久 SP 加成）、重新发放回退后职业的初始技能；
///         职业/觉醒按目标等级上限回退（1–17 只能基础职业，18–47 保留转职并退回未觉醒，≥48 保留），
///         目标等级不足 60 级时清空副职业为待转职（副职业需 60 级才能持有）。
/// </summary>
public sealed partial class ServerSession
{
    // s233：降级另卸下穿戴栏里不再满足等级要求的装备 / 称号 / 装扮 / 宠物（含宠物装备），放回对应背包/装扮栏/宠物栏
    internal bool gmApplyLevel(CharacterRecord before, byte targetLevel, out bool respec, out bool careerChanged, out bool expertCleared, out List<UnequipGearMove> unequipped, out int unequipSkipped)
    {
        respec = false;
        careerChanged = false;
        expertCleared = false;
        unequipped = [];
        unequipSkipped = 0;
        if (before is null || before.CharacterId <= 0 || targetLevel == before.Level)
            return false;

        bool downgrade = targetLevel < before.Level;
        byte nextGrow = before.GrowType;
        byte nextAwakening = before.AwakeningType;
        List<CharacterSkill>? downgradeSkills = null;
        bool clearExpert = false;
        IReadOnlyList<ushort>? clearExpertQuests = null;

        if (downgrade)
        {
            QolPeakRules.DowngradeCareerForLevel(targetLevel, before.GrowType, before.AwakeningType, out nextGrow, out nextAwakening);
            if (!services.CareerSkillSet(before.Job, nextGrow, nextAwakening, out List<CharacterSkill> careerSkills))
            {
                DnfLog.Warn("gm", $"gm level downgrade career skill set missing char={before.CharacterId} job={before.Job} grow={nextGrow} awaken={nextAwakening}");
                return false;
            }

            downgradeSkills = careerSkills;
            careerChanged = nextGrow != before.GrowType || nextAwakening != before.AwakeningType;
            clearExpert = before.ExpertJob != 0 && targetLevel < QolPeakRules.ExpertJobMinLevel;
            if (clearExpert &&
                services.ExpertProduction.TryGetValue(before.ExpertJob, out ExpertProductionRules? expertRules) &&
                expertRules is not null && expertRules.ClearQuests.Count > 0)
            {
                clearExpertQuests = expertRules.ClearQuests;
            }
        }

        // s222：升级时传 byte.MaxValue（SetGmLevel 的升级分支拒收任何 downgrade 参数，传 0 会被当成「借升级改职业」拒绝）
        if (!services.Characters.SetGmLevel(
                accountId,
                before.CharacterId,
                targetLevel,
                services.ExperienceThresholds,
                downgradeSkills,
                downgrade ? nextGrow : byte.MaxValue,
                downgrade ? nextAwakening : byte.MaxValue,
                clearExpert,
                clearExpertQuests))
        {
            return false;
        }

        respec = downgrade;
        expertCleared = clearExpert;
        if (downgrade)
            gmUnequipIneligibleGear(before, targetLevel, out unequipped, out unequipSkipped);
        return true;
    }

    /// <summary>
    /// s233 降级联动：把穿戴栏（space 3）里不再满足穿戴等级要求的物品自动卸回对应容器。
    ///   · 装扮（slot 0..8）→ 装扮栏 space 1（0..104 空槽），并清 character_avatar_looks 对应槽
    ///   · 装备 / 称号（slot 9..18）→ 物品栏 space 0（3..40 空槽）
    ///   · 宠物（slot 19）→ 宠物栏 space 7（0..139 空槽）；宠物被卸下时其宠物装备（slot 20..22）一并卸到 140..188
    /// 判定与 MOVE_ITEMSPACE 穿戴校验同口径：目标等级 + 越级穿戴额度（霸王契约等）= 目标等级 + allowance，小于 [minimum level] 即卸下。
    /// 目标容器已满时该件保留穿戴（skipped++）。本方法失败不影响已经生效的等级变更。
    /// </summary>
    private void gmUnequipIneligibleGear(CharacterRecord before, byte targetLevel, out List<UnequipGearMove> moved, out int skipped)
    {
        moved = [];
        skipped = 0;
        if (before is null || before.CharacterId <= 0 || targetLevel >= before.Level || services.Pvf is null)
            return;

        long charId = before.CharacterId;
        var equipped = new List<CharacterItem>();
        foreach (CharacterItem item in services.Characters.ListItems(charId))
        {
            if (item.Space == 3 && item.ItemKey != 0 && item.SlotIndex <= 22)
                equipped.Add(item);
        }
        if (equipped.Count == 0)
            return;

        var premiums = new List<PremiumState>();
        if (!services.Characters.LoadPremiums(accountId, premiums))
            premiums = [];
        IReadOnlyDictionary<ushort, PremiumDefinition> definitions = services.PremiumDefinitions();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var tooHigh = new List<UnequipGearRequest>();
        var artifacts = new List<UnequipGearRequest>();
        UnequipGearRequest? petRequest = null;
        bool petRemoved = false;

        foreach (CharacterItem item in equipped)
        {
            ushort slot = (ushort)item.SlotIndex;
            if (slot is >= 20 and <= 22)
            {
                artifacts.Add(new UnequipGearRequest { EquipSlot = slot, ItemKey = item.ItemKey, TargetSpace = 7, SlotBegin = 140, SlotEnd = 188 });
                continue;
            }

            if (!services.EquipmentList.TryGetValue(item.ItemKey, out string? path))
                continue;
            EquipmentRule rule = EquipmentRules.ReadEquipmentRule(services.Pvf.ReadText("equipment/" + path));
            if (!rule.Valid || rule.Slot != slot)
                continue;
            int allowance = PremiumRules.EquipmentAllowanceFor(premiums, definitions, rule.Type, now);
            if ((int)targetLevel + allowance >= rule.MinimumLevel)
                continue;

            if (slot == 19)
            {
                petRemoved = true;
                petRequest = new UnequipGearRequest { EquipSlot = 19, ItemKey = item.ItemKey, TargetSpace = 7, SlotBegin = 0, SlotEnd = 139 };
            }
            else if (slot <= 8)
            {
                tooHigh.Add(new UnequipGearRequest { EquipSlot = slot, ItemKey = item.ItemKey, TargetSpace = 1, SlotBegin = 0, SlotEnd = 104 });
            }
            else
            {
                tooHigh.Add(new UnequipGearRequest { EquipSlot = slot, ItemKey = item.ItemKey, TargetSpace = 0, SlotBegin = 3, SlotEnd = 40 });
            }
        }

        var requests = new List<UnequipGearRequest>();
        if (petRemoved)
        {
            // 宠物装备先卸、宠物后卸：宠物装备只进 140..188，宠物只进 0..139，分配互不影响
            requests.AddRange(artifacts);
            if (petRequest is { } pet)
                requests.Add(pet);
        }
        requests.AddRange(tooHigh);
        if (requests.Count == 0)
            return;

        if (!services.Characters.UnequipGearToBag(accountId, charId, requests, moved, out skipped))
        {
            DnfLog.Warn("gm", $"gm level downgrade unequip failed char={charId} target={targetLevel} requests={requests.Count}");
            moved = [];
            skipped = requests.Count;
        }
    }

    /// <summary>
    /// s233：降级自动卸装后的客户端同步 —— 先对穿戴栏旧槽位发墓碑行（同槽位换 key 客户端不会原地替换），
    /// 再按目标容器（0 物品栏 / 1 装扮栏 / 7 宠物栏）把 ListItems 里的新行发给客户端。
    /// 外观 / 属性刷新由调用方随后的 sendUpdatedStats()（USERINFO identity + details）完成。
    /// </summary>
    internal bool gmSyncUnequippedGear(IReadOnlyList<UnequipGearMove> moved, WireCodec codec)
    {
        if (moved is null || moved.Count == 0)
            return true;

        var equipRows = new List<CharacterItem>(moved.Count);
        foreach (UnequipGearMove m in moved)
        {
            equipRows.Add(new CharacterItem
            {
                Space = 3,
                SlotIndex = m.FromSlot,
                ItemKey = uint.MaxValue,
                ItemCount = 0,
            });
        }
        var equipFrame = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
            Body = InventoryPackets.BuildInventorySync(3, equipRows, cargoCapacity: 0, includeCargoCapacity: false),
        };
        if (!TcpServer.SendAll(client, codec.EncodeServer(equipFrame)))
            return false;

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        ReadOnlySpan<byte> spaces = [0, 1, 7];
        foreach (byte space in spaces)
        {
            var rows = new List<CharacterItem>();
            foreach (UnequipGearMove m in moved)
            {
                if (m.ToSpace != space)
                    continue;
                foreach (CharacterItem item in items)
                {
                    if (item.Space == space && item.SlotIndex == m.ToSlot && item.ItemKey == m.ItemKey)
                    {
                        rows.Add(item);
                        break;
                    }
                }
            }
            if (rows.Count == 0)
                continue;
            var frame = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(space, rows, cargoCapacity: 0, includeCargoCapacity: false),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(frame)))
                return false;
        }
        return true;
    }

    /// <summary>等级调整结果摘要（GM 指令聊天回显与管家模块1 日志共用）。</summary>
    internal string gmLevelChangeDetail(CharacterRecord before, CharacterRecord after, bool respec, bool careerChanged, bool expertCleared, IReadOnlyList<UnequipGearMove>? unequipped = null, int unequipSkipped = 0)
    {
        int afterSp = after.SkillPoints.Length > 0 ? after.SkillPoints[0] : 0;
        var sb = new StringBuilder();
        sb.Append(respec
            ? $"降级已洗点，SP 重置为 {afterSp}"
            : $"升级已补足 SP，当前可用 {afterSp}（技能加点保留）");
        if (careerChanged)
        {
            string beforeLine = QolPeakRules.CareerLine(services.Pvf, services.Config, before.Job, before.GrowType, before.AwakeningType);
            string afterLine = QolPeakRules.CareerLine(services.Pvf, services.Config, after.Job, after.GrowType, after.AwakeningType);
            // 注：不得用 GBK/CP936 无法表示的符号（如 ⇒），否则客户端聊天栏会因回退 UTF-8 而乱码（s221b）
            sb.Append($"；职业回退：{beforeLine}，变更为 {afterLine}");
        }

        if (expertCleared)
            sb.Append("；副职业已清空为待转职（需 60 级才能转副职）");
        if (unequipped is { Count: > 0 })
            sb.Append($"；已自动卸下 {unequipped.Count} 件等级不足的穿戴物并放回对应背包");
        if (unequipSkipped > 0)
            sb.Append($"；背包/装扮栏/宠物栏已满，{unequipSkipped} 件等级不足的穿戴物未能卸下");
        return sb.ToString();
    }

    /// <summary>
    /// s235 宠物等级降级联动：宠物装备（穿戴栏 space3 slot 20..22，红/蓝/绿源助力槽）的穿戴门槛是
    /// [creature minimum level]（宠物最低等级）。宠物等级降到 targetLevel 后，把门槛 &gt; targetLevel 的宠物装备
    /// 自动卸回宠物栏 space7（140..188 空槽）；门槛满足的保留。宠物栏满时该件留在槽位（skipped++）。
    /// 判定与穿宠物装备时的校验同口径（InventoryHandlers 穿宠物装备 requiredCreatureLevel = rule.CreatureMinimumLevel）。
    /// </summary>
    private void gmUnequipIneligiblePetArtifacts(byte targetLevel, out List<UnequipGearMove> moved, out int skipped)
    {
        moved = [];
        skipped = 0;
        if (character.selectedCharacter is null || services.Pvf is null)
            return;
        long charId = character.selectedCharacter.CharacterId;
        var requests = new List<UnequipGearRequest>();
        foreach (CharacterItem item in services.Characters.ListItems(charId))
        {
            if (item.Space != 3 || item.ItemKey == 0 || item.SlotIndex < 20 || item.SlotIndex > 22)
                continue;
            if (!services.EquipmentList.TryGetValue(item.ItemKey, out string? path))
                continue;
            EquipmentRule rule = EquipmentRules.ReadEquipmentRule(services.Pvf.ReadText("equipment/" + path));
            if (!rule.Valid || rule.CreatureMinimumLevel <= targetLevel)
                continue;
            requests.Add(new UnequipGearRequest
            {
                EquipSlot = (ushort)item.SlotIndex,
                ItemKey = item.ItemKey,
                TargetSpace = 7,
                SlotBegin = 140,
                SlotEnd = 188,
            });
        }
        if (requests.Count == 0)
            return;

        if (!services.Characters.UnequipGearToBag(accountId, charId, requests, moved, out skipped))
        {
            DnfLog.Warn("gm", $"gm pet level unequip failed char={charId} target={targetLevel} requests={requests.Count}");
            moved = [];
            skipped = requests.Count;
        }
    }
}