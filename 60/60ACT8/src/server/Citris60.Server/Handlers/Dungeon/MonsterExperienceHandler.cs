namespace Citris60.Server;

/// <summary>
/// 地下城怪物击杀经验结算、塔内 APC 胜点奖励、任务击杀推进、COF 衰减、疲劳蓄电池/公会技能/师徒加成与升级属性刷新处理器
/// （对应 C++ handlers/monster_experience.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool awardMonsterKill(
        ushort monster,
        byte level,
        byte kind,
        byte members,
        bool alive,
        ushort experienceMultiplier = 1,
        uint towerPoints = 0)
    {
        bool KillFail(int step)
        {
            // 定位用：哪一步失败导致断线（原来是静默断开）
            DnfLog.Warn("server", $"Citris awardMonsterKill failed step={step} monster={monster} level={level} kind={kind} character={character.selectedCharacter.CharacterId}");
            return false;
        }

        if (members == 0 || members > 4 || experienceMultiplier == 0)
            return KillFail(1);

        if (!services.Characters.ReadCofPoints(character.selectedCharacter.CharacterId, out uint cofPoints))
            return KillFail(2);
        character.selectedCharacter.CofPoints = cofPoints;

        var dieCodec = new WireCodec(services.Config.Mode);
        if (towerPoints != 0)
        {
            // id=39「塔胜点活动」自定义模拟：塔 APC 胜点按百分比加成。
            if (services.ActiveEventEffects(out EventEffects towerEvents) && towerEvents.TowerWinPointsPercent > 0)
                towerPoints = (uint)((ulong)towerPoints * (ulong)(100 + towerEvents.TowerWinPointsPercent) / 100UL);
            if (!services.Characters.AddVictoryPoints(character.selectedCharacter.CharacterId, towerPoints, out uint winPoints))
                return KillFail(3);
            character.selectedCharacter.WinPoints = winPoints;

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_37,
                Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter),
            };
            byte[] bytes = dieCodec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, bytes))
                return KillFail(4);

            DnfLog.Info(
                "server",
                $"Citris tower APC victory points character={character.selectedCharacter.CharacterId} apc={monster} " +
                $"gained={towerPoints} total={character.selectedCharacter.WinPoints}");
        }

        byte role = MonsterLevelRules.MonsterRole(kind);
        bool named = kind < 5 && MonsterLevelRules.IsNamedMonster(monster);
        if (alive && kind <= 8 && !advanceQuestObjectives(monster, false, kind > 4 ? (byte)2 : (byte)1))
            return KillFail(5);

        ExperienceParameters expParams = services.ExperienceParametersData;
        if (alive &&
            character.selectedCharacterValid &&
            level != 0 &&
            role < expParams.MonsterKind.Length &&
            expParams.Valid &&
            character.dungeon.dungeonDifficulty < expParams.Difficulty.Length)
        {
            if (services.Characters.GetMonsterRewardExp(level, out uint baseExp))
            {
                int partyIndex = members - 1;
                int difficultyIndex = character.dungeon.dungeonDifficulty;
                double raw = (double)baseExp * experienceMultiplier / 2.0 *
                             expParams.Monster *
                             expParams.Party[partyIndex] *
                             expParams.Difficulty[difficultyIndex] *
                             character.dungeon.activeExperienceWeight *
                             expParams.MonsterKind[role] *
                             (named ? 3.0 : 1.0);

                float penalty = ExperienceAndFatigueRules.Act8ExperiencePenalty(character.selectedCharacter.Level, level);
                bool validRaw = double.IsFinite(raw) && raw >= 0.0 && raw <= uint.MaxValue;
                double distributed = validRaw ? (uint)raw * (double)penalty / members : -1.0;

                uint gained = double.IsFinite(distributed) && distributed >= 0.0 && distributed <= uint.MaxValue
                    ? CofRules.Experience(
                        (uint)distributed,
                        character.dungeon.dungeonUsesCof ? character.selectedCharacter.CofPoints : 0u)
                    : 0u;

                uint guildBase = gained;
                double partyRate = expParams.Party[partyIndex];
                uint partyBonus = partyRate > 1.0 ? gained - (uint)(gained / partyRate) : 0u;

                // 燃烧疲劳（疯狂疲劳值）：FatigueBuff 由 [burning fatigue event param] 按累计疲劳阶段写入，
                // 阶段 1..4 分别为 25/50/75/100，直接作为经验加成百分比；高塔区域不生效。
                uint fatigueBonus = character.selectedCharacter.FatigueBuff != 0 && character.dungeon.towerFloor == 0
                    ? (uint)((ulong)gained * character.selectedCharacter.FatigueBuff / 100UL)
                    : 0u;

                if (!guildSkillExperience(gained, out uint guildBonus) ||
                    (ulong)gained + guildBonus + fatigueBonus > uint.MaxValue)
                {
                    return KillFail(6);
                }

                gained += guildBonus + fatigueBonus;

                // s158：成长之幸运光环（7451，type 2）——频道光环按 value/10000 追加击杀经验（20000 → ×2.0）
                if (services.TryGetChannelAura(channelId, 2, out ChannelAuraEntry killAura) && killAura.Value > 10000)
                {
                    ulong auraExtra = (ulong)gained * (killAura.Value - 10000) / 10000UL;
                    if ((ulong)gained + auraExtra > uint.MaxValue)
                        return KillFail(6);
                    gained += (uint)auraExtra;
                }

                if (character.selectedCharacter.Level >= ExperienceAndFatigueRules.CharacterLevelLimit)
                    gained = 0;

                uint totalExp = character.selectedCharacter.Exp;
                byte previousLevel = character.selectedCharacter.Level;
                if (gained != 0)
                {
                    if (!services.Mentors.AwardExperience(
                            services,
                            character.actorConnection,
                            gained,
                            guildBase,
                            false,
                            out uint mentorBonus,
                            out uint nextTotalExp,
                            out byte nextLevel))
                    {
                        return KillFail(7);
                    }

                    totalExp = nextTotalExp;
                    character.selectedCharacter.Level = nextLevel;
                    DnfLog.Info("mentor", $"kill character={character.selectedCharacter.CharacterId} base={gained} bonus={mentorBonus}");

                    character.selectedCharacter.Exp = totalExp;
                    if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
                        return KillFail(8);

                    var expNotice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_37,
                        Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter),
                    };

                    // Citris Notification 37 经验分项回填：偏移 5 为组队加成、9 为师徒加成、21 为疲劳蓄电池加成。
                    static void WriteDetail(byte[] body, int offset, uint value)
                    {
                        for (int i = 0; i < 4; i++)
                            body[offset + i] = (byte)(value >> (8 * i));
                    }

                    WriteDetail(expNotice.Body, 5, partyBonus);
                    WriteDetail(expNotice.Body, 9, mentorBonus);
                    WriteDetail(expNotice.Body, 21, fatigueBonus);

                    byte[] expBytes = dieCodec.EncodeServer(expNotice);
                    bool expSent = TcpServer.SendAll(client, expBytes);
                    if (!expSent)
                        return KillFail(9);

                    if (character.selectedCharacter.Level > previousLevel &&
                        (!recoverStaminaOnLevelUp() || !sendUpdatedStats()))
                    {
                        return KillFail(10);
                    }

                    DnfLog.Info(
                        "server",
                        $"Citris kill-exp level={level} characterLevel={character.selectedCharacter.Level} base={baseExp} " +
                        $"penalty={penalty} gained={gained} total={totalExp} sent={(expSent ? 1u : 0u)} " +
                        $"kind={kind} kindRate={expParams.MonsterKind[role]} dungeonWeight={character.dungeon.activeExperienceWeight} " +
                        $"difficulty={character.dungeon.dungeonDifficulty} difficultyRate={expParams.Difficulty[difficultyIndex]} " +
                        $"named={(named ? 1u : 0u)} namedRate={(named ? 3u : 1u)}");
                }
            }
            else
            {
                DnfLog.Warn("server", $"Citris kill-exp reward missing level={level}");
            }
        }

        return true;
    }
}
