namespace Citris60.Server;

/// <summary>
/// 角色虚弱体力（Stamina）恢复、购买、强退惩罚与会话析构清理
/// （1:1 对应 C++ session/stamina.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_RECOVER_STAMINA(WireFrame frame)
    {
        byte error = 19;
        uint cost = 0;
        uint balance = 0;

        if (frame.Body.Length == 0 &&
            character.selectedCharacterValid &&
            character.characterLease is not null &&
            character.characterLease.IsActive &&
            character.characterLease.CharacterId == character.selectedCharacter.CharacterId &&
            character.areaInitialized &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.dungeonLoadingPending &&
            services.Pvf is not null)
        {
            if (!recoverStamina(false, false, false) ||
                !services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshed))
            {
                return DispatchResult.Disconnect;
            }
            character.selectedCharacter = refreshed;

            CharacterRecord selected = character.selectedCharacter;
            error = selected.Stamina >= 100 ? (byte)18 : (byte)19;
            List<double> table = DropRules.DropNumbers(
                DropRules.ReadDropSections(services.Pvf.ReadText("etc/serverparameter.etc")),
                "[stamina recovery cost]");

            if (selected.Stamina < 100 && selected.Level > 0 && table.Count > 0)
            {
                double baseCost = table[Math.Min((int)selected.Level, table.Count) - 1];
                if (baseCost >= 0 && baseCost <= int.MaxValue && Math.Floor(baseCost) == baseCost)
                {
                    cost = (uint)((ulong)baseCost * (uint)(100 - selected.Stamina) / 90UL);
                    error = 22;
                    long now = Math.Max(UnixNow(), selected.StaminaUpdatedAt);
                    if (services.Characters.BuyStaminaRecovery(accountId, selected, cost, now, out balance))
                    {
                        selected.Gold = balance;
                        selected.Stamina = 100;
                        selected.StaminaUpdatedAt = now;
                        error = 0;
                    }
                }
            }
        }

        var body = new ByteBuffer(5);
        body.U8(error != 0 ? (byte)0 : (byte)1);
        if (error != 0)
            body.U8(error);
        else
            body.U32(balance);

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = body.Raw(),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        DnfLog.Info("server", $"Citris stamina purchase character={character.selectedCharacter.CharacterId} cost={cost} error={error}");
        if (!TcpServer.SendAll(client, bytes) || (error == 0 && !syncStamina(false)))
            return DispatchResult.Disconnect;

        return DispatchResult.Continue;
    }

    internal bool recoverStamina(bool offline, bool resetClock, bool notify)
    {
        if (!character.selectedCharacterValid ||
            character.characterLease is null ||
            !character.characterLease.IsActive ||
            character.characterLease.CharacterId != character.selectedCharacter.CharacterId)
        {
            return true;
        }

        CharacterRecord selected = character.selectedCharacter;
        long now = Math.Max(UnixNow(), selected.StaminaUpdatedAt);
        var next = new StaminaState(selected.Stamina, selected.StaminaUpdatedAt);
        if (offline || character.dungeon.activeDungeonId == 0)
            next = ExperienceAndFatigueRules.RecoverStamina(next, now, offline ? 6u : 60u, offline ? (byte)1 : (byte)9);
        if (resetClock)
            next.UpdatedAt = now;

        if (next.Value == selected.Stamina && next.UpdatedAt == selected.StaminaUpdatedAt)
            return true;

        bool changed = next.Value != selected.Stamina;
        if (!services.Characters.CompareExchangeStamina(
                accountId,
                selected.CharacterId,
                selected.Stamina,
                selected.StaminaUpdatedAt,
                next.Value,
                next.UpdatedAt))
        {
            DnfLog.Err("database", $"stamina recovery conflict character={selected.CharacterId}");
            return false;
        }

        selected.Stamina = next.Value;
        selected.StaminaUpdatedAt = next.UpdatedAt;
        if (changed)
            DnfLog.Info("server", $"stamina recovered character={selected.CharacterId} value={selected.Stamina} offline={(offline ? 1u : 0u)}");

        return !changed || !notify || syncStamina(false);
    }

    internal bool finishStamina()
    {
        if (!recoverStamina(false, true, false))
            return false;

        if (!character.selectedCharacterValid || character.characterLease is null || !character.characterLease.IsActive)
            return true;

        DungeonSessionState dungeon = character.dungeon;
        CharacterRecord selected = character.selectedCharacter;
        bool hasBlackDiamond = selected.BlackDiamond ||
                               PremiumRules.PremiumActive(character.premiums, PremiumKind.BlackDiamond, UnixNow());
        if (dungeon.activeDungeonId == 0 ||
            !dungeon.dungeonFatigueCharged ||
            dungeon.World().dungeonClearSent ||
            dungeon.weaknessExempt ||
            dungeon.weaknessApplied ||
            hasBlackDiamond ||
            character.tutorialActive ||
            selected.Level < 18 ||
            services.Config.NoWeakness)
        {
            return true;
        }

        if (!services.Characters.CompareExchangeStamina(
                accountId,
                selected.CharacterId,
                selected.Stamina,
                selected.StaminaUpdatedAt,
                10,
                selected.StaminaUpdatedAt))
        {
            return false;
        }

        selected.Stamina = 10;
        dungeon.weaknessApplied = true;
        DnfLog.Info("server", $"stamina penalty character={selected.CharacterId} level={selected.Level} dungeon={dungeon.activeDungeonId} value=10");
        return true;
    }

    internal bool syncStamina(bool penalty)
    {
        if (!character.selectedCharacterValid)
            return false;

        var codec = new WireCodec(services.Config.Mode);
        var update = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)(penalty ? ServerNotification.CITRIS_NOTIFICATION_33 : ServerNotification.CITRIS_NOTIFICATION_4),
            Body = [character.selectedCharacter.Stamina],
        };
        byte[] bytes = codec.EncodeServer(update);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        update.ProtocolId = (ushort)ServerNotification.USERINFO;
        update.Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
            character.selectedCharacter,
            character.selectedActorId,
            services.Characters.ListItems(character.selectedCharacter.CharacterId),
            services.ChannelServerGroup);
        services.Town.Refresh(character.actorConnection, update.Body);
        if (character.dungeon.activeDungeonId != 0)
            return true;

        bytes = codec.EncodeServer(update);
        return TcpServer.SendAll(client, bytes);
    }

    internal bool recoverStaminaOnLevelUp()
    {
        if (!character.selectedCharacterValid ||
            character.characterLease is null ||
            !character.characterLease.IsActive ||
            character.characterLease.CharacterId != character.selectedCharacter.CharacterId)
        {
            return true;
        }

        CharacterRecord selected = character.selectedCharacter;
        if (selected.Stamina >= 100)
            return true;

        long now = Math.Max(UnixNow(), selected.StaminaUpdatedAt);
        if (!services.Characters.CompareExchangeStamina(
                accountId,
                selected.CharacterId,
                selected.Stamina,
                selected.StaminaUpdatedAt,
                100,
                now))
        {
            DnfLog.Err("database", $"level-up stamina recovery conflict character={selected.CharacterId}");
            return false;
        }

        selected.Stamina = 100;
        selected.StaminaUpdatedAt = now;
        DnfLog.Info("server", $"Citris level-up stamina recovered character={selected.CharacterId} level={selected.Level} value=100");
        return syncStamina(false);
    }

    partial void OnDailyTick(long day, ref bool ok)
    {
        if (!character.selectedCharacterValid || character.selectedCharacter.FatigueDay >= day)
            return;

        if (!services.Characters.RefreshDailyFatigue(character.selectedCharacter.CharacterId, day, out bool refreshed))
        {
            ok = false;
            return;
        }

        character.selectedCharacter.FatigueDay = day;
        if (refreshed)
        {
            character.selectedCharacter.UsedFatigue = 0;
            character.selectedCharacter.CumulativeFatigue = 0;
            character.selectedCharacter.FatigueBuff = 0;
            character.selectedCharacter.Fatigue = character.selectedCharacter.MaxFatigue;

            DnfLog.Info(
                "server",
                $"Citris daily fatigue refreshed character={character.selectedCharacter.CharacterId} day={day} boundary=06:00+08:00");

            if (character.areaInitialized &&
                !syncFatigue(character.dungeon.activeDungeonId != 0 && !character.dungeon.dungeonLoadingPending))
            {
                ok = false;
            }
        }
    }

    partial void CleanupSession()
    {
        try
        {
            using var partyGuard = lockPartyRun();
            if (character.selectedCharacterValid && !finishVillageSiege(false))
                DnfLog.Err("database", $"session siege finalization failed account={accountId}");

            leavePartyRun();
            services.Stores.Close(services, character.actorConnection, false);
            services.DisjointShops.Close(services, character.actorConnection, false);
            services.Trades.Cancel(services, character.actorConnection);
            services.Pvp.Leave(services, character.actorConnection, false);
            services.Parties.Leave(services.Town, character.actorConnection);

            if (character.selectedCharacterValid)
            {
                if (!services.Mentors.Settle(services, character.selectedCharacter.CharacterId))
                    DnfLog.Err("mentor", $"logout contribution settlement failed character={character.selectedCharacter.CharacterId}");

                services.Mentors.Presence(services, character.actorConnection, false);
                if (character.mentorOnlineAnnounced)
                {
                    GuildPresence.NotifyGuildPresence(services, character.actorConnection, false);
                    character.mentorOnlineAnnounced = false;
                }
            }

            services.Town.Leave(character.actorConnection, forgetCharacter: true);
            character.actorConnection?.MarkClosed();

            if (!clearTowerItems(false))
                DnfLog.Err("database", $"session tower cleanup failed account={accountId}");
            if (!tickCreature(true))
                DnfLog.Err("database", $"session creature finalization failed account={accountId}");
            if (!finishStamina())
                DnfLog.Err("database", $"session stamina finalization failed account={accountId}");
        }
        catch (Exception ex)
        {
            DnfLog.Err("database", $"session stamina finalization exception account={accountId}: {ex.Message}");
        }
        finally
        {
            character.actorConnection?.MarkClosed();
            character.characterLease?.Dispose();
            character.characterLease = null;
            if (accountRegistered)
            {
                services.AccountSessions.Unregister(accountId, this);
                accountRegistered = false;
            }
            relayLease?.Dispose();
            relayLease = null;
        }
    }
}
