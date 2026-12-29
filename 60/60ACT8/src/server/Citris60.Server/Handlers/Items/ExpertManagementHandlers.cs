namespace Citris60.Server;

/// <summary>
/// 副职业遗忘放弃与分解机升级/修理耐久度管理处理器
/// （1:1 对应 C++ handlers/expert_management.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    // 60ACT8 客户端命令号：修理=253 / 放弃=256 / 升级=257（内部枚举 255/258/259），回包回显 replyProtocolId。
    internal DispatchResult Handle_EXPERT_MANAGEMENT(WireFrame frame, ushort replyProtocolId = 0)
    {
        ushort echoId = replyProtocolId != 0 ? replyProtocolId : frame.ProtocolId;
        bool giveup = frame.ProtocolId == (ushort)ClientCommand.GIVEUP_EXPERT_JOB;
        bool upgrade = frame.ProtocolId == (ushort)ClientCommand.UPGRADE_DISJOINT_MACHINE;
        byte error = 19;
        byte count = 0;
        uint gold = 0;
        uint level = 0;
        uint endurance = 0;

        if ((frame.Body.Length == 0 ||
             (frame.Body.Length == 16 && ItemScriptSectionHelpers.AllZero(frame.Body))) &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.areaInitialized &&
            character.dungeon.activeDungeonId == 0 &&
            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
        {
            CharacterRecord current = character.selectedCharacter;
            if (services.ExpertProduction.TryGetValue(current.ExpertJob, out ExpertProductionRules? rules))
            {
                if (giveup)
                {
                    ushort skillKey = CharacterGrowthAndSkillRules.CareerSkillKey(current.Job, current.ExpertJob);
                    if (services.ExpertSkills.TryGetValue(skillKey, out List<CharacterSkill>? skills))
                    {
                        error = services.Characters.GiveupExpertJob(
                            accountId,
                            current,
                            rules,
                            skills,
                            out gold,
                            out count);
                    }
                }
                else if (current.ExpertJob == 3)
                {
                    error = services.Characters.ChangeExpertMachine(
                        accountId,
                        current.CharacterId,
                        current.ExpertRevision,
                        rules,
                        upgrade,
                        out gold,
                        out level,
                        out endurance);
                }
            }
        }

        var body = new ByteBuffer(9);
        body.U8(error != 0 ? (byte)0 : (byte)1);
        if (error != 0)
        {
            body.U8(error);
        }
        else
        {
            body.U32(gold);
            if (giveup)
                body.U8(count);
            else
                body.U32(upgrade ? level : endurance);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = echoId,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris expert management command={frame.ProtocolId} character={character.selectedCharacter.CharacterId} error={error} gold={gold} level={level} endurance={endurance} giveups={count}");

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (error == 0)
        {
            if (!closeDisjointShop())
                return DispatchResult.Disconnect;

            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                !syncExpertProgress(syncSkills: giveup))
            {
                return DispatchResult.Disconnect;
            }
        }

        return DispatchResult.Continue;
    }
}
