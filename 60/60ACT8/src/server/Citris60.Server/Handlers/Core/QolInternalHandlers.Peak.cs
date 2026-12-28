namespace Citris60.Server;

/// <summary>
/// 2026-12-22 s161 「巅峰模式」（内辅第 7 页签，位于上帝模式旁）会话线程实现：
/// 入口：控制口 27002 op=qol sub=peak_apply → 排队隐藏指令 "/gm qol peak lv=..;jb=..;aw=..;qs=..;en=..;cm=.."
/// 2026-12-23 s185 模块改版（5 模块）：
///   模块1 快速练级：lv=目标等级（1..60，整级跳、经验清零，走 SetGmLevel；未改等级不传 lv）
///         s235 同模块内「宠物等级」：plv=目标等级（1..[max level] 物种上限，整级跳、经验对齐该等级阈值；降级自动卸下等级不足的宠物装备）
///   模块2 瞬间专职 · 极速觉醒：jb=目标转职 1..4 + aw=1（一次觉醒；需等级≥48 且转职与觉醒同行对应）/ jb=1..4 仅转职（需等级≥18）
///   模块3 完成任务：qs=all|main,sub,daily,repeat,achieve（走 Handle_GmQuestClear 同一实现）
///   模块4 强化必成：en=1 开启 / en=0 关闭「强化必定成功」（长期生效，runtime\qol_peak.json Chars 持久化）
///   模块5 合成必中：cm=1 开启 / cm=0 关闭「任何装扮合成器 100% 出同部位稀有装扮」（长期生效，runtime\qol_peak.json ComposeChars 持久化）
/// 2026-12-24 s212 模块4/5 改刻度尺百分比：ep=0..100（强化成功率%，0=关闭，100=必成）/ cp=0..100（合成出稀有率%，0=关闭，100=必中）；en/cm 保留兼容
/// 2026-12-24 s226：ep/cp 改为字面百分比 —— -1=关闭（不干预，走原概率）；0..100=0%..100%（0=必定失败 / 永不出稀有，100=必成 / 必中）；en/cm 保留兼容（en=0 → -1 关闭）
/// 2026-12-24 s221 模块1 等级调整联动（gmApplyLevel，与 GM 等级指令同一实现）：升级只补 SP；降级 = 遗忘河水滴式洗点 + 职业/觉醒按等级上限回退 + 低于 60 级清空副职业
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_QolPeakDispatch(string arg)
    {
        bool ioOk = true;
        string msg;
        try
        {
            msg = Handle_QolPeak(arg, out ioOk);
        }
        catch (Exception ex)
        {
            msg = "[巅峰] 执行异常: " + ex.GetBaseException().Message;
            DnfLog.Err("qol", $"qol peak '{arg}' failed: {ex}");
        }
        DnfLog.Info("qol", $"/gm qol peak {arg} => {msg}");
        if (!ioOk) return DispatchResult.Disconnect;
        return sendChat(0, msg) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    private string Handle_QolPeak(string arg, out bool ioOk)
    {
        ioOk = true;
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[巅峰] 角色未就绪";
        if (character.dungeon.dungeonLoadingPending)
            return "[巅峰] 过图中，请稍后再试";

        long charId = character.selectedCharacter.CharacterId;
        var modes = new List<string>();
        int targetLevel = 0;
        int reqGrow = -1;
        int reqAwak = 0;
        int enhance = -1;
        int compose = -1;
        int enhancePct = -2;   // s226：-2=未传；-1=关闭；0..100=强制成功率（0=必败，100=必成）
        int composePct = -2;   // s226：-2=未传；-1=关闭；0..100=强制出稀有率（0=不出稀有，100=必中）
        int reqExpertJob = 0;
        int reqExpertLv = 0;
        int petTargetLevel = 0;   // s235 模块1 宠物等级（plv=目标等级）
        int enhanceFree = -2;     // s238 模块4 免金币免材料：-2=未传；0=关；1=开（ef=1/0）
        int composeFree = -2;     // s238 模块5 免金币免材料：-2=未传；0=关；1=开（cf=1/0）

        foreach (string token in (arg ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = token.IndexOf('=');
            if (eq <= 0) continue;
            string key = token[..eq].Trim().ToLowerInvariant();
            string val = token[(eq + 1)..].Trim();
            switch (key)
            {
                case "lv":
                    if (int.TryParse(val, out int lv)) targetLevel = lv;
                    break;
                case "jb":
                    if (int.TryParse(val, out int jb)) reqGrow = jb;
                    break;
                case "aw":
                    if (int.TryParse(val, out int aw)) reqAwak = aw;
                    break;
                case "qs":
                    foreach (string m in val.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        string mm = m.Trim().ToLowerInvariant();
                        if (QolPeakRules.IsQuestMode(mm) && !modes.Contains(mm)) modes.Add(mm);
                    }
                    break;
                case "en":
                    enhance = val == "1" ? 1 : 0;
                    break;
                case "cm":
                    compose = val == "1" ? 1 : 0;
                    break;
                case "ep":
                    if (int.TryParse(val, out int ep)) enhancePct = ep;
                    break;
                case "cp":
                    if (int.TryParse(val, out int cp)) composePct = cp;
                    break;
                case "ej":
                    if (int.TryParse(val, out int ej)) reqExpertJob = ej;
                    break;
                case "el":
                    if (int.TryParse(val, out int el)) reqExpertLv = el;
                    break;
                case "plv":
                    if (int.TryParse(val, out int plv)) petTargetLevel = plv;
                    break;
                case "ef":
                    enhanceFree = val == "1" ? 1 : 0;
                    break;
                case "cf":
                    composeFree = val == "1" ? 1 : 0;
                    break;
            }
        }
        if (targetLevel == 0 && petTargetLevel == 0 && reqGrow < 0 && modes.Count == 0 && enhance < 0 && compose < 0 && enhancePct == -2 && composePct == -2 && reqExpertJob == 0 && enhanceFree == -2 && composeFree == -2)
            return "[巅峰] 未选择任何模块";

        var logs = new List<string>();
        var codec = new WireCodec(services.Config.Mode);

        // ---------- 模块1 快速练级 ----------
        if (targetLevel != 0)
        {
            if (targetLevel < QolPeakRules.MinLevel || targetLevel > QolPeakRules.MaxLevel)
                return $"[巅峰] 无效：目标等级 {targetLevel} 超出范围（角色最低 1 级，最高 60 级）";
            int before = character.selectedCharacter.Level;
            if (targetLevel != before)
            {
                // s221：GM 与管家共用 gmApplyLevel —— 升级只补 SP；降级按遗忘河水滴洗点并联动职业/觉醒/副职业回退
                // s233：降级还会把不再满足等级要求的装备/称号/装扮/宠物（含宠物装备）自动卸回对应背包
                CharacterRecord beforeRecord = character.selectedCharacter;
                if (!gmApplyLevel(beforeRecord, (byte)targetLevel, out bool levelRespec, out bool levelCareerChanged, out bool levelExpertCleared, out List<UnequipGearMove> levelUnequipped, out int levelUnequipSkipped))
                    return $"[巅峰] 快速练级失败：无法把等级改为 {targetLevel} 级";
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshedLv))
                {
                    ioOk = false;
                    return "[巅峰] 快速练级后读取角色失败";
                }
                character.selectedCharacter = refreshedLv;
                // s233：先同步自动卸装的背包变化（穿戴栏旧槽位墓碑 + 目标容器新行），后续 USERINFO identity/details 再刷新外观与属性
                if (levelUnequipped.Count > 0 && !gmSyncUnequippedGear(levelUnequipped, codec)) ioOk = false;
                // s224：降级回退职业/觉醒（如 狱血魔神→狂战士）必须重发角色身份包，否则客户端仍按旧觉醒显示（还会弹「完全觉醒」）
                if (levelCareerChanged)
                {
                    var identity = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.USERINFO,
                        Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                            character.selectedCharacter,
                            character.selectedActorId,
                            services.Characters.ListItems(character.selectedCharacter.CharacterId),
                            services.ChannelServerGroup),
                    };
                    services.Town.Refresh(character.actorConnection, identity.Body);
                    if (!TcpServer.SendAll(client, codec.EncodeServer(identity))) ioOk = false;
                }
                var progress = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_37,
                    Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter),
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(progress))) ioOk = false;
                if (levelRespec)
                {
                    var skills = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_19,
                        Body = WorldAndPvpPackets.BuildSkillInfo(character.selectedCharacter),
                    };
                    if (!TcpServer.SendAll(client, codec.EncodeServer(skills))) ioOk = false;
                }
                if (levelExpertCleared && !syncExpertJob()) ioOk = false;
                if (targetLevel > before && !recoverStaminaOnLevelUp()) ioOk = false;
                if (!sendUpdatedStats()) ioOk = false;
                string levelDetail = gmLevelChangeDetail(beforeRecord, refreshedLv, levelRespec, levelCareerChanged, levelExpertCleared, levelUnequipped, levelUnequipSkipped);
                logs.Add($"模块1 快速练级：{before} 级 → {targetLevel} 级（经验清零）；{levelDetail}");
                DnfLog.Info("qol", $"peak level character={charId} {before} -> {targetLevel} respec={(levelRespec ? 1 : 0)} careerChanged={(levelCareerChanged ? 1 : 0)} expertCleared={(levelExpertCleared ? 1 : 0)} unequip={levelUnequipped.Count} unequipSkipped={levelUnequipSkipped} grow={refreshedLv.GrowType} awaken={refreshedLv.AwakeningType} sp={refreshedLv.SkillPoints[0]}");
            }
            else logs.Add($"模块1 快速练级：已是 {targetLevel} 级，未变化");
        }

        // ---------- 模块1 宠物等级（s235） ----------
        // 宠物等级范围 1..[max level]（物种脚本；47 个物种里 45 个为 50，amy/bobo 为 20）；
        // 整级跳：experience 对齐目标等级的经验阈值；降级时把 [creature minimum level] 超标的宠物装备自动卸回宠物栏（140..188）。
        if (petTargetLevel != 0)
        {
            CharacterItem? petItem = null;
            foreach (CharacterItem it in services.Characters.ListItems(charId))
            {
                if (it.Space == 3 && it.SlotIndex == 19 && it.CreatureUid != 0)
                {
                    petItem = it;
                    break;
                }
            }
            if (petItem is null || !services.EquipmentList.TryGetValue(petItem.ItemKey, out string? petEqPath))
                return "[巅峰] 宠物等级调整失败：当前未穿戴宠物";
            string petEqText = services.Pvf.ReadText("equipment/" + petEqPath);
            CreatureEquipmentRule petEqRule = CreatureRules.ReadCreatureEquipment(petEqText);
            Dictionary<uint, string> speciesMap = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("creature/creature.lst"));
            if (!speciesMap.TryGetValue(petEqRule.Species, out string? spPath))
                return "[巅峰] 宠物等级调整失败：PVF 缺少宠物物种脚本";
            CreatureDefinition petDef = CreatureRules.ReadCreatureDefinition(petEqText, services.Pvf.ReadText("creature/" + spPath));
            if (!petDef.Valid)
                return "[巅峰] 宠物等级调整失败：宠物物种定义无效";
            byte petMaxLevel = (byte)petDef.MaximumLevel;
            if (petTargetLevel < 1 || petTargetLevel > petMaxLevel)
                return $"[巅峰] 无效：宠物目标等级 {petTargetLevel} 超出范围（1–{petMaxLevel} 级，上限取物种脚本 [max level]）";
            byte petBefore = 0;
            uint petExpBefore = 0;
            var petList = new List<CreatureRecord>();
            if (services.Characters.ListCreatures(accountId, charId, petList))
            {
                foreach (CreatureRecord cr in petList)
                {
                    if (cr.Uid == petItem.CreatureUid) { petBefore = cr.Level; petExpBefore = cr.Experience; break; }
                }
            }
            if (petBefore == 0)
                return "[巅峰] 宠物等级调整失败：未找到出战宠物实例记录";
            if (petTargetLevel != petBefore)
            {
                List<uint> petExpTable = CreatureRules.ReadCreatureExperience(services.Pvf.ReadText("creature/exptable.tbl"));
                if (!services.Characters.SetGmEquippedCreatureLevel(accountId, charId, petItem.CreatureUid, (byte)petTargetLevel, petMaxLevel, petExpTable, out CreatureRecord petResult))
                    return "[巅峰] 宠物等级调整失败：数据库更新未通过（需 GM 账号 gm_enabled=1）";
                // 发 CREATURE_EXPERIENCE（同 GM 宠物指令 14/16）：客户端按新等级刷新宠物 HUD、技能解锁（[learn overskill level]/[evolution level]）
                var petExpBody = new ByteBuffer(5);
                petExpBody.U8(petResult.Level);
                petExpBody.U32(petResult.Experience);
                var petExpNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CREATURE_EXPERIENCE,
                    Body = petExpBody.Raw(),
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(petExpNotice))) ioOk = false;
                List<UnequipGearMove> petUnequipped = [];
                int petUnequipSkipped = 0;
                if (petTargetLevel < petBefore)
                    gmUnequipIneligiblePetArtifacts((byte)petTargetLevel, out petUnequipped, out petUnequipSkipped);
                if (petUnequipped.Count > 0 && !gmSyncUnequippedGear(petUnequipped, codec)) ioOk = false;
                if (!syncCreatureInventory()) ioOk = false;
                string petDetail = $"模块1 宠物等级：{petBefore} 级 → {petTargetLevel} 级（整级跳，经验对齐 Lv{petTargetLevel} 阈值）";
                if (petUnequipped.Count > 0) petDetail += $"；已自动卸下 {petUnequipped.Count} 件宠物等级不足的宠物装备并放回宠物栏";
                if (petUnequipSkipped > 0) petDetail += $"；宠物栏已满，{petUnequipSkipped} 件等级不足的宠物装备未能卸下";
                logs.Add(petDetail);
                DnfLog.Info("qol", $"peak pet-level character={charId} uid={petItem.CreatureUid} {petBefore} -> {petTargetLevel} max={petMaxLevel} exp={petExpBefore}->{petResult.Experience} unequip={petUnequipped.Count} unequipSkipped={petUnequipSkipped}");
            }
            else logs.Add($"模块1 宠物等级：已是 {petTargetLevel} 级，未变化");
        }

        // ---------- 模块2 瞬间专职 · 极速觉醒（s185：原模块2+模块3 合并为一行一组「转职 → 一次觉醒」） ----------
        if (reqGrow >= 0)
        {
            int job = character.selectedCharacter.Job;
            int beforeLevel = character.selectedCharacter.Level;
            if (reqGrow > 4) return "[巅峰] 瞬间专职失败：转职分支无效";
            if (reqAwak > 0)
            {
                if (reqAwak > 1) return "[巅峰] 一次觉醒参数无效";
                if (reqGrow == 0) return "[巅峰] 职业不符：未选择转职分支，无法完成一次觉醒";
                if (beforeLevel < QolPeakRules.AwakenMinLevel)
                    return $"[巅峰] 一次觉醒失败：角色需达到 {QolPeakRules.AwakenMinLevel} 级（当前等级 {beforeLevel} 级）";
                QolPeakRules.CareerNames(services.Pvf, services.Config, job, out _, out string[] gnames, out string[] anames);
                string gname = gnames[reqGrow - 1].Length > 0 ? gnames[reqGrow - 1] : ("分支" + reqGrow);
                if (anames[reqGrow - 1].Length == 0)
                    return $"[巅峰] 职业不符：{gname} 在 ACT8 数据中没有可用的一次觉醒名，无法生效";
            }
            // 2026-12-22 s168：模块2 瞬间专职必须满 18 级（模块1 若同次请求先升降级，beforeLevel 已是改后等级）
            if (beforeLevel < QolPeakRules.JobChangeMinLevel)
                return $"[巅峰] 瞬间专职失败：角色需达到 {QolPeakRules.JobChangeMinLevel} 级（当前等级 {beforeLevel} 级）";
            int curGrow = character.selectedCharacter.GrowType;
            int curAwak = character.selectedCharacter.AwakeningType;
            if (curGrow != reqGrow || curAwak != reqAwak)
            {
                if (!services.CareerSkillSet((byte)job, (byte)reqGrow, (byte)reqAwak, out List<CharacterSkill> careerSet))
                    return "[巅峰] 职业不符：当前职业无法转职为该分支/觉醒（无对应技能树）";
                if (!services.Characters.GmChangeCareer(accountId, charId, (byte)job, (byte)reqGrow, (byte)reqAwak, careerSet, services.ExperienceThresholds))
                    return "[巅峰] 转职/觉醒失败（角色数据校验未通过）";
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshedCareer))
                {
                    ioOk = false;
                    return "[巅峰] 转职后读取角色失败";
                }
                character.selectedCharacter = refreshedCareer;
                var identity = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.USERINFO,
                    Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                        character.selectedCharacter,
                        character.selectedActorId,
                        services.Characters.ListItems(character.selectedCharacter.CharacterId),
                        services.ChannelServerGroup),
                };
                services.Town.Refresh(character.actorConnection, identity.Body);
                if (!TcpServer.SendAll(client, codec.EncodeServer(identity))) ioOk = false;
                var skills = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_19,
                    Body = WorldAndPvpPackets.BuildSkillInfo(character.selectedCharacter),
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(skills))) ioOk = false;
                if (!sendUpdatedStats()) ioOk = false;
                string afterLine = QolPeakRules.CareerLine(services.Pvf, services.Config, job, reqGrow, reqAwak);
                logs.Add(reqAwak > 0
                    ? $"模块2 瞬间专职 · 极速觉醒：{afterLine}"
                    : $"模块2 瞬间专职：{afterLine}");
                DnfLog.Info("qol", $"peak career character={charId} job={job} grow={reqGrow} awaken={reqAwak} -> {afterLine}");
            }
            else logs.Add("模块2 瞬间专职：职业无变化");
        }

        // ---------- 模块3 完成任务 ----------
        if (modes.Count > 0)
        {
            if (modes.Contains("all")) modes = ["all"];
            var qa = new List<string>();
            foreach (string mode in modes)
            {
                string summary;
                try
                {
                    Handle_GmQuestClear(mode, out summary);
                }
                catch (Exception ex)
                {
                    summary = "[GM任务] 执行异常: " + ex.Message;
                    DnfLog.Err("gm", $"peak questclear mode={mode} failed: {ex}");
                }
                qa.Add($"{mode}:{summary}");
                DnfLog.Info("qol", $"peak questclear character={charId} mode={mode} => {summary}");
            }
            logs.Add("模块3 完成任务：" + string.Join(" | ", qa));
        }

        // ---------- 模块4 强化必成 / 强化成功率（s234：活动 60 开启期间锁定管家模块4，修改无法保存也不生效） ----------
        int enhanceWant = -2;
        if (enhance >= 0)
            enhanceWant = enhance == 1 ? 100 : -1;
        if (enhancePct != -2)
        {
            if (enhancePct < -1 || enhancePct > 100)
                return $"[巅峰] 无效：强化成功率 {enhancePct}% 超出范围（需 0–100；-1=关闭）";
            enhanceWant = enhancePct;
        }
        if (enhanceWant != -2)
        {
            int enhanceCur = services.Qol.PeakEnhancePercent(charId);
            if (services.IsEventActive(EventEnhanceRateRules.EventId, forceRefresh: true))
            {
                // s234：活动 60 开启 → 管家模块4 锁定：不保存新值；若存在残留设置则清为 -1，确保活动期间管家强化不生效
                if (enhanceCur >= 0)
                    services.Qol.SetPeakEnhancePercent(charId, -1);
                if (enhanceWant >= 0 || enhanceCur >= 0)
                {
                    logs.Add("模块4 强化成功率：活动60「装备强化乐翻天」开启中，管家强化设置已锁定（本次修改未保存且不生效，活动关闭后才可设置）");
                    DnfLog.Info("qol", $"peak enhance-pct locked by event60 character={charId} want={enhanceWant} clearedResidual={(enhanceCur >= 0 ? 1 : 0)}");
                }
            }
            else
            {
                services.Qol.SetPeakEnhancePercent(charId, enhanceWant);
                bool legacySure = enhance >= 0 && enhancePct == -2;
                if (legacySure)
                    logs.Add(enhanceWant >= 0 ? "模块4 强化必成：已开启（装备强化必定成功，长期生效；取消勾选并保存才关闭）" : "模块4 强化必成：已关闭（强化恢复原成功率）");
                else if (enhanceWant < 0) logs.Add("模块4 强化成功率：已关闭（不启用，强化按原概率判定）");
                else if (enhanceWant == 0) logs.Add("模块4 强化成功率：0%（强化必定失败，长期生效）");
                else if (enhanceWant >= 100) logs.Add("模块4 强化成功率：100%（装备强化必定成功，长期生效）");
                else logs.Add($"模块4 强化成功率：{enhanceWant}%（每次强化按该成功率判定，长期生效）");
                DnfLog.Info("qol", legacySure
                    ? $"peak enhance-sure character={charId} on={(enhanceWant >= 0 ? 1 : 0)}"
                    : $"peak enhance-pct character={charId} pct={enhanceWant}");
            }
        }
        // s238：模块4「免金币免材料」—— 活动 60 开启期间同样锁定不可保存（与强化成功率同一锁定域）
        if (enhanceFree != -2)
        {
            bool efOn = enhanceFree == 1;
            bool efCur = services.Qol.PeakEnhanceFree(charId);
            if (services.IsEventActive(EventEnhanceRateRules.EventId, forceRefresh: true))
            {
                if (efCur)
                    services.Qol.SetPeakEnhanceFree(charId, false);
                if (efOn || efCur)
                {
                    logs.Add("模块4 免金币免材料：活动60「装备强化乐翻天」开启中，管家强化设置已锁定（本次修改未保存且不生效，活动关闭后才可设置）");
                    DnfLog.Info("qol", $"peak enhance-free locked by event60 character={charId} want={(efOn ? 1 : 0)} clearedResidual={(efCur ? 1 : 0)}");
                }
            }
            else
            {
                services.Qol.SetPeakEnhanceFree(charId, efOn);
                logs.Add(efOn ? "模块4 免金币免材料：已开启（普通强化不扣金币、不扣炉岩炭等材料，长期生效）" : "模块4 免金币免材料：已关闭（强化正常消耗金币与材料）");
                DnfLog.Info("qol", $"peak enhance-free character={charId} on={(efOn ? 1 : 0)}");
            }
        }

        // ---------- 模块5 合成必中 / 合成必中率（s234：活动 59 开启期间锁定管家模块5，修改无法保存也不生效） ----------
        int composeWant = -2;
        if (compose >= 0)
            composeWant = compose == 1 ? 100 : -1;
        if (composePct != -2)
        {
            if (composePct < -1 || composePct > 100)
                return $"[巅峰] 无效：合成必中率 {composePct}% 超出范围（需 0–100；-1=关闭）";
            composeWant = composePct;
        }
        if (composeWant != -2)
        {
            int composeCur = services.Qol.PeakComposePercent(charId);
            if (services.IsEventActive(EventComposeRateRules.EventId, forceRefresh: true))
            {
                // s234：活动 59 开启 → 管家模块5 锁定：不保存新值；若存在残留设置则清为 -1，确保活动期间管家合成不生效
                if (composeCur >= 0)
                    services.Qol.SetPeakComposePercent(charId, -1);
                if (composeWant >= 0 || composeCur >= 0)
                {
                    logs.Add("模块5 合成必中率：活动59「天空套的合同旅途」开启中，管家合成设置已锁定（本次修改未保存且不生效，活动关闭后才可设置）");
                    DnfLog.Info("qol", $"peak compose-pct locked by event59 character={charId} want={composeWant} clearedResidual={(composeCur >= 0 ? 1 : 0)}");
                }
            }
            else
            {
                services.Qol.SetPeakComposePercent(charId, composeWant);
                bool legacySure = compose >= 0 && composePct == -2;
                if (legacySure)
                    logs.Add(composeWant >= 0 ? "模块5 合成必中：已开启（任何装扮合成器 100% 出同部位稀有装扮，长期生效；取消勾选并保存才关闭）" : "模块5 合成必中：已关闭（装扮合成恢复原概率）");
                else if (composeWant < 0) logs.Add("模块5 合成必中率：已关闭（不启用，装扮合成按原概率）");
                else if (composeWant == 0) logs.Add("模块5 合成必中率：0%（装扮合成不出稀有，只出普通，长期生效）");
                else if (composeWant >= 100) logs.Add("模块5 合成必中率：100%（任何装扮合成器必出同部位稀有装扮，长期生效）");
                else logs.Add($"模块5 合成必中率：{composeWant}%（每次装扮合成按该概率出稀有，长期生效）");
                DnfLog.Info("qol", legacySure
                    ? $"peak compose-sure character={charId} on={(composeWant >= 0 ? 1 : 0)}"
                    : $"peak compose-pct character={charId} pct={composeWant}");
            }
        }
        // s238：模块5「免金币免材料」—— 活动 59 开启期间同样锁定不可保存（与合成必中率同一锁定域）
        if (composeFree != -2)
        {
            bool cfOn = composeFree == 1;
            bool cfCur = services.Qol.PeakComposeFree(charId);
            if (services.IsEventActive(EventComposeRateRules.EventId, forceRefresh: true))
            {
                if (cfCur)
                    services.Qol.SetPeakComposeFree(charId, false);
                if (cfOn || cfCur)
                {
                    logs.Add("模块5 免金币免材料：活动59「天空套的合同旅途」开启中，管家合成设置已锁定（本次修改未保存且不生效，活动关闭后才可设置）");
                    DnfLog.Info("qol", $"peak compose-free locked by event59 character={charId} want={(cfOn ? 1 : 0)} clearedResidual={(cfCur ? 1 : 0)}");
                }
            }
            else
            {
                services.Qol.SetPeakComposeFree(charId, cfOn);
                logs.Add(cfOn ? "模块5 免金币免材料：已开启（装扮合成不扣金币、不扣装扮合成器，长期生效）" : "模块5 免金币免材料：已关闭（装扮合成正常消耗金币与合成器）");
                DnfLog.Info("qol", $"peak compose-free character={charId} on={(cfOn ? 1 : 0)}");
            }
        }

        // ---------- 模块6 副职业专职（s187） ----------
        if (reqExpertJob != 0)
        {
            if (reqExpertJob < 1 || reqExpertJob > 4)
                return "[巅峰] 副职业专职失败：副职业编号无效（1 附魔师 / 2 炼金术师 / 3 分解师 / 4 控偶师）";
            if (reqExpertLv < 1 || reqExpertLv > 11)
                return "[巅峰] 副职业专职失败：副职业等级需在 1–11 之间";
            if (character.selectedCharacter.Level < QolPeakRules.ExpertJobMinLevel)
                return $"[巅峰] 副职业专职失败：角色需达到 {QolPeakRules.ExpertJobMinLevel} 级（当前等级 {character.selectedCharacter.Level} 级）";
            if (!services.ExpertProduction.TryGetValue((uint)reqExpertJob, out ExpertProductionRules? ejRules) || ejRules is null)
                return "[巅峰] 副职业专职失败：副职业规则缺失（PVF expertjob.lst）";
            byte jobNow = character.selectedCharacter.Job;
            ushort newSkillKey = CharacterGrowthAndSkillRules.CareerSkillKey(jobNow, (byte)reqExpertJob);
            if (!services.ExpertSkills.TryGetValue(newSkillKey, out List<CharacterSkill>? newSkills) || newSkills is null || newSkills.Count == 0)
                return "[巅峰] 副职业专职失败：当前职业没有该副职业的初始技能";
            byte oldJob = character.selectedCharacter.ExpertJob;
            var oldSkills = new List<CharacterSkill>();
            if (oldJob >= 1 && oldJob <= 4)
            {
                ushort oldSkillKey = CharacterGrowthAndSkillRules.CareerSkillKey(jobNow, oldJob);
                if (services.ExpertSkills.TryGetValue(oldSkillKey, out List<CharacterSkill>? os) && os is not null)
                    oldSkills.AddRange(os);
            }
            // 等级映射：分解师 1–11 = 分解机等级（熟练度经验固定 0 → 熟练度 Lv1，耐久=初始值）；
            // 附魔师/炼金术师/控偶师 1–11 = 熟练度等级，PVF 的 [expertness exp] 上限 7 级 → 填 8–11 按 7 级封顶
            int expMaxLv = ejRules.ExperienceUpperBounds.Count > 0 ? ejRules.ExperienceUpperBounds.Count : 1;
            int mappedLv = reqExpertJob == 3 ? 1 : Math.Min(reqExpertLv, expMaxLv);
            uint expertExp = 0;
            if (mappedLv >= 2)
                expertExp = mappedLv - 2 < ejRules.ExperienceUpperBounds.Count
                    ? ejRules.ExperienceUpperBounds[mappedLv - 2] + 1
                    : ejRules.ExperienceUpperBounds[^1];
            uint machineLv = reqExpertJob == 3 ? (uint)Math.Clamp(reqExpertLv, 1, 11) : 1;
            uint endurance = reqExpertJob == 3 ? ejRules.InitialEndurance : 0;
            if (!services.Characters.GmSetExpertJob(accountId, charId, jobNow, oldJob, oldSkills, (byte)reqExpertJob, expertExp, machineLv, endurance, newSkills))
                return "[巅峰] 副职业专职失败：数据库更新未通过（需 GM 账号 gm_enabled=1）";
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshedExpert))
            {
                ioOk = false;
                return "[巅峰] 副职业专职后读取角色失败";
            }
            character.selectedCharacter = refreshedExpert;
            bool syncedExpert = syncExpertProgress(syncSkills: true);
            if (!syncedExpert) ioOk = false;
            string ejName = reqExpertJob switch { 1 => "附魔师", 2 => "炼金术师", 3 => "分解师", _ => "控偶师" };
            if (reqExpertJob == 3)
                logs.Add($"模块6 副职业专职：{ejName}（分解机等级 Lv{Math.Clamp(reqExpertLv, 1, 11)}）" + (syncedExpert ? "" : "（技能/副本信息下发失败）"));
            else
                logs.Add($"模块6 副职业专职：{ejName}（熟练度 Lv{mappedLv}" + (reqExpertLv > expMaxLv ? $"，填 {reqExpertLv} 按 PVF 上限 {expMaxLv} 级" : "") + "）" + (syncedExpert ? "" : "（技能/副本信息下发失败）"));
            DnfLog.Info("qol", $"peak expert-job character={charId} oldJob={oldJob} newJob={reqExpertJob} reqLv={reqExpertLv} mappedLv={mappedLv} exp={expertExp} machine={machineLv} endurance={endurance} sync={(syncedExpert ? 1 : 0)}");
        }

        if (logs.Count == 0)
            logs.Add("未作任何修改（对应活动开启中，管家设置已锁定）");
        return "[巅峰] " + string.Join("；", logs);
    }
}