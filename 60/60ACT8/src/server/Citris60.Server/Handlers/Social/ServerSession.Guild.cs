using System.Text;

namespace Citris60.Server;

/// <summary>
/// 公会注册、信息同步、等级升级、成员管理、名册分页与邀请应答处理器
/// （对应 C++ handlers/guild_registration.cpp、guild_management.cpp、guild_members.cpp、guild_invitation.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    private bool HasValidSelectedCharacterLease() =>
        character.selectedCharacterValid &&
        character.characterLease is not null &&
        character.characterLease.IsActive &&
        character.characterLease.CharacterId == character.selectedCharacter.CharacterId;

    internal DispatchResult Handle_GUILD_REGISTRATION(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease())
            return DispatchResult.Continue;

        if (frame.ProtocolId == (ushort)ClientCommand.OPEN_GUILD_CREATE_WINDOW)
        {
            if (frame.Body.Length == 0)
            {
                character.checkedGuildName = string.Empty;
                character.checkedGuildAddress = string.Empty;
            }
            return DispatchResult.Continue;
        }

        if (frame.ProtocolId == (ushort)ClientCommand.CALL_GUILD_CREATE_RIGHT)
        {
            byte error = 3;
            uint guild = 0;
            if (frame.Body.Length == 0)
            {
                if (string.IsNullOrEmpty(character.checkedGuildName))
                {
                    error = 109;
                }
                else if (string.IsNullOrEmpty(character.checkedGuildAddress))
                {
                    error = 113;
                }
                else if (services.Pvf is not null &&
                         QuestRules.QuestNumbers(
                             QuestRules.ReadQuestFields(services.Pvf.ReadText("etc/guild.etc")),
                             "[guild create cost]",
                             out List<int> cost) &&
                         cost.Count == 1 &&
                         cost[0] >= 0)
                {
                    // 活动 38「免费创建公会」：创建手续费归零。
                    uint createCost = (uint)cost[0];
                    if (services.ActiveEventEffects(out EventEffects guildEffects) && guildEffects.FreeGuildCreation)
                        createCost = 0;
                    error = services.Characters.CreateGuild(
                        accountId,
                        character.selectedCharacter.CharacterId,
                        character.checkedGuildName,
                        character.checkedGuildAddress,
                        createCost,
                        out guild,
                        out _);
                }
            }

            var createReply = new WireFrame
            {
                Type = 1,
                ProtocolId = frame.ProtocolId,
                Body = error != 0 ? [0, error] : [1],
            };
            if (!services.Town.Send(character.actorConnection, createReply))
                return DispatchResult.Disconnect;

            if (error == 0)
            {
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshed) ||
                    refreshed.CharacterId != character.selectedCharacter.CharacterId)
                {
                    return DispatchResult.Disconnect;
                }

                character.selectedCharacter = refreshed;
                byte[] guildNameBytes = SocialSessionHelpers.EncodeWireBytes(character.selectedCharacter.GuildName, 64);
                var created = new ByteBuffer(8 + guildNameBytes.Length);
                created.U32(guild);
                created.WireString(guildNameBytes);

                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 71,
                    Body = created.Raw(),
                };
                services.Town.Send(character.actorConnection, notice);

                var inventory = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, InventoryPackets.CharacterCurrencyItems(character.selectedCharacter)),
                };
                services.Town.Send(character.actorConnection, inventory);

                character.checkedGuildName = string.Empty;
                character.checkedGuildAddress = string.Empty;
                refreshTownPresence(true);
                if (!syncGuild())
                    return DispatchResult.Disconnect;
            }

            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (frame.ProtocolId == (ushort)ClientCommand.NOTIFY_MESSAGE_TO_GUILD)
        {
            byte msgError = 108;
            byte[] encodedBytes = [];
            var recipients = new List<long>();

            if (frame.Body.Length >= 4)
            {
                uint length = BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4));
                if (length <= 100 && SocialSessionHelpers.ValidPaddedSize(frame.Body, (int)length + 4))
                {
                    ReadOnlySpan<byte> encodedSpan = frame.Body.AsSpan(4, (int)length);
                    encodedBytes = encodedSpan.ToArray();

                    bool printable = true;
                    for (int i = 0; i < encodedSpan.Length; i++)
                    {
                        byte value = encodedSpan[i];
                        if (value < 32 || value == 127)
                        {
                            printable = false;
                            break;
                        }
                    }

                    if (printable && ClientText.DecodeClientText(encodedSpan, out string decoded))
                    {
                        msgError = services.Characters.SetGuildMessage(
                            accountId,
                            character.selectedCharacter.CharacterId,
                            decoded,
                            recipients);
                    }
                }
            }

            var msgReply = new WireFrame
            {
                Type = 1,
                ProtocolId = frame.ProtocolId,
                Body = msgError != 0 ? [0, msgError] : [1],
            };
            if (!services.Town.Send(character.actorConnection, msgReply))
                return DispatchResult.Disconnect;

            if (msgError == 0)
            {
                var body = new ByteBuffer(4 + encodedBytes.Length);
                body.WireString(encodedBytes);
                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 153,
                    Body = body.Raw(),
                };
                services.Town.SendToCharacters(recipients, notice);
            }

            DnfLog.Info("guild", $"message character={character.selectedCharacter.CharacterId} bytes={(uint)encodedBytes.Length} error={msgError}");
            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        bool address = frame.ProtocolId == (ushort)ClientCommand.CHECK_GUILD_ADDRESS_DOUBLE;
        if (address)
            character.checkedGuildAddress = string.Empty;
        else
            character.checkedGuildName = string.Empty;

        byte checkError = address ? (byte)110 : (byte)106;
        if (frame.Body.Length >= 4)
        {
            uint length = BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4));
            if (length > 0 &&
                length <= (address ? 12u : 22u) &&
                SocialSessionHelpers.ValidPaddedSize(frame.Body, (int)length + 4))
            {
                ReadOnlySpan<byte> encodedSpan = frame.Body.AsSpan(4, (int)length);
                bool valid = ClientText.DecodeClientText(encodedSpan, out string value) && !string.IsNullOrEmpty(value);
                if (address)
                {
                    valid = valid && encodedSpan[0] != (byte)'_';
                    for (int i = 0; valid && i < encodedSpan.Length; i++)
                    {
                        byte c = encodedSpan[i];
                        valid = (c >= (byte)'a' && c <= (byte)'z') ||
                                (c >= (byte)'A' && c <= (byte)'Z') ||
                                (c >= (byte)'0' && c <= (byte)'9') ||
                                c == (byte)'_';
                    }
                }
                else
                {
                    for (int i = 0; valid && i < encodedSpan.Length; i++)
                    {
                        byte c = encodedSpan[i];
                        if (c <= 32 || c == 127)
                            valid = false;
                    }
                }

                checkError = address ? (byte)112 : (byte)108;
                if (valid)
                {
                    if (!services.Characters.GuildIdentityAvailable(value, address, out bool available))
                    {
                        checkError = 3;
                    }
                    else if (!available)
                    {
                        checkError = address ? (byte)111 : (byte)107;
                    }
                    else
                    {
                        if (address)
                            character.checkedGuildAddress = value;
                        else
                            character.checkedGuildName = value;
                        checkError = 0;
                    }
                }
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = checkError != 0 ? [0, checkError] : [1],
        };
        DnfLog.Info("guild", $"registration check character={character.selectedCharacter.CharacterId} opcode={frame.ProtocolId} error={checkError}");
        return services.Town.Send(character.actorConnection, reply) && flushTownPresence()
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    internal bool syncGuild(bool forceSyncExperience = false)
    {
        if (!services.Characters.ReadGuild(character.selectedCharacter.CharacterId, out GuildState guild))
            return false;

        var grade = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.GUILD_MEMBER_GRADE,
            Body = [guild.Id != 0 ? guild.MemberGrade : (byte)5],
        };
        if (!services.Town.Send(character.actorConnection, grade))
            return false;

        DnfLog.Info("guild", $"Citris member grade character={character.selectedCharacter.CharacterId} guild={guild.Id} grade={(guild.Id != 0 ? guild.MemberGrade : 5u)}");
        if (guild.Id == 0)
        {
            character.syncedGuildId = 0;
            character.syncedGuildExperience = 0;
            character.guildExperienceDirty = false;
            character.guildInfoPacket = [];
            character.guildRosterAll = false;
            services.Town.WatchGuildMembers(character.actorConnection, []);
            return true;
        }

        if (!ClientText.EncodeClientText(guild.Name, 64, out byte[] nameBytes) ||
            !ClientText.EncodeClientText(guild.Message, 256, out byte[] messageBytes))
        {
            return false;
        }

        var body = new ByteBuffer();
        body.WireString(nameBytes);
        body.U8(guild.Master == character.selectedCharacter.CharacterId ? (byte)1 : (byte)0);
        body.U8(guild.Level);
        body.U8(guild.Level != 0 ? (byte)1 : (byte)0);
        body.U16(guild.Members);
        body.U8(2);
        body.U32(guild.Points);
        body.U8(guild.Rank);
        body.U32(guild.Experience);
        body.U16(guild.SkillPoints);
        body.U8((byte)guild.Skills.Count);
        foreach (GuildSkillLevel skill in guild.Skills)
        {
            body.U32(skill.Id);
            body.U8(skill.Level);
        }

        int messageOffset = body.Size;
        body.WireString(messageBytes);
        body.U8(0);
        body.U8(0);
        body.U32(0);

        byte[] rawPacket = body.Raw();
        var signatureList = new List<byte>(rawPacket);

        // Citris 通知 70 总会打印登录公告；单纯成员数变化由成员列表静默更新，不重发通知 70。
        int memberCountOffset = 4 + nameBytes.Length + 3;
        signatureList[memberCountOffset] = 0;
        signatureList[memberCountOffset + 1] = 0;

        // 日常他人刷图带来的公会经验增长不主动触发通知 70 重播公告；
        // 但客户端仅有 NOTI 70 会更新本地公会经验（面板经验条 + 博肯「公会升级」菜单判定），
        // 因此在：本角色刚通关涨了公会经验、公会经验首次跨过当前级升级门槛、或玩家打开公会面板拉取成员列表且经验已变化时，必须下发 NOTI 70。
        int experienceOffset = memberCountOffset + 2 + 1 + 4 + 1;
        for (int i = 0; i < 4; i++)
            signatureList[experienceOffset + i] = 0;

        // 公会公告编辑已通过通知 153 独立广播，不在后续成员变动时重播。
        signatureList.RemoveRange(messageOffset, 4 + messageBytes.Length);
        byte[] signature = signatureList.ToArray();

        bool experienceChanged = guild.Experience != character.syncedGuildExperience;
        bool reachedUpgradeThreshold = false;
        if (experienceChanged && services.Pvf is not null)
        {
            GuildRules rules = SocialAndGuildRules.ReadGuildRules(services.Pvf.ReadText("etc/guild.etc"));
            if (rules.Valid && guild.Level + 1 < rules.Levels.Count)
            {
                uint requiredExp = rules.Levels[guild.Level].Experience;
                reachedUpgradeThreshold =
                    character.syncedGuildExperience < requiredExp &&
                    guild.Experience >= requiredExp;
            }
        }

        bool shouldSyncExperience = experienceChanged &&
            (forceSyncExperience || character.guildExperienceDirty || reachedUpgradeThreshold);

        if (character.syncedGuildId != guild.Id ||
            !character.guildInfoPacket.AsSpan().SequenceEqual(signature) ||
            shouldSyncExperience)
        {
            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.GUILD_INFO,
                Body = rawPacket,
            };
            if (!services.Town.Send(character.actorConnection, notice))
                return false;

            character.syncedGuildId = guild.Id;
            character.syncedGuildExperience = guild.Experience;
            character.guildExperienceDirty = false;
            character.guildInfoPacket = signature;
        }

        return syncGuildMembers(character.guildRosterAll);
    }

    /// <summary>
    /// 向全体原公会在线成员广播公会解散通知（NOTI 61 GUILD_DISMISS + NOTI 139 GUILD_MEMBER_GRADE=5），并标记城镇外观与面板刷新。
    /// </summary>
    internal void BroadcastGuildDisband(IReadOnlyList<long> formerMembers)
    {
        if (formerMembers.Count == 0)
            return;

        var dismissNotice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.GUILD_DISMISS,
            Body = [],
        };
        var gradeNotice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.GUILD_MEMBER_GRADE,
            Body = [5],
        };

        services.Town.SendToCharacters(formerMembers, dismissNotice);
        services.Town.SendToCharacters(formerMembers, gradeNotice);
        services.Town.MarkGuildChanged(formerMembers);
    }

    internal DispatchResult Handle_GUILD_LEVEL_UP(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease())
            return DispatchResult.Continue;

        byte error = 3;
        var members = new List<long>();
        if (frame.Body.Length == 0 && services.Pvf is not null)
        {
            GuildRules rules = SocialAndGuildRules.ReadGuildRules(services.Pvf.ReadText("etc/guild.etc"));
            if (rules.Valid)
            {
                error = services.Characters.UpgradeGuild(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    rules.Levels,
                    members);
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error != 0 ? [0, error] : [1],
        };
        if (error == 0)
            services.Town.MarkGuildChanged(members);

        if (!services.Town.Send(character.actorConnection, reply))
            return DispatchResult.Disconnect;

        DnfLog.Info("guild", $"level up character={character.selectedCharacter.CharacterId} error={error}");
        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_GUILD_MANAGEMENT(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease())
            return DispatchResult.Continue;

        bool setGrade = frame.ProtocolId == (ushort)ClientCommand.SET_SUB_GUILD_MASTER;
        bool isDelegate = frame.ProtocolId == (ushort)ClientCommand.GUILD_MASTER_DELEGATE;
        byte[] raw = frame.Body;
        uint length = raw.Length >= 4 ? BinaryHelpers.RdU32(raw.AsSpan(0, 4)) : uint.MaxValue;
        long usedLong = 4L + length + (setGrade ? 1L : 0L);

        byte error = 3;
        bool disbanded = false;
        var change = new GuildMemberChange();
        GuildMemberAction action = GuildMemberAction.Grade;

        if (length < 30 &&
            (length != 0 || (!setGrade && !isDelegate)) &&
            usedLong <= raw.Length &&
            SocialSessionHelpers.ValidPaddedSize(raw, (int)usedLong))
        {
            ReadOnlySpan<byte> nameSpan = raw.AsSpan(4, (int)length);
            action = setGrade
                ? GuildMemberAction.Grade
                : isDelegate
                    ? GuildMemberAction.Delegate
                    : length != 0
                        ? GuildMemberAction.Expel
                        : GuildMemberAction.Leave;

            if (nameSpan.IndexOf((byte)0) < 0)
            {
                string rawName = length == 0 ? string.Empty : Encoding.Latin1.GetString(nameSpan);
                byte newGrade = setGrade ? raw[4 + (int)length] : (byte)0;
                error = services.Characters.ChangeGuildMember(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    rawName,
                    action,
                    newGrade,
                    out change,
                    out disbanded);
            }
        }

        var body = new ByteBuffer();
        body.U8(error != 0 ? (byte)0 : (byte)1);
        if (error != 0)
        {
            body.U8(error);
        }
        else if (setGrade)
        {
            body.U8(0);
            body.WireString(SocialSessionHelpers.EncodeWireBytes(change.TargetName, 30));
            body.U8(change.Grade);
        }
        else if (!isDelegate)
        {
            body.U8(action == GuildMemberAction.Leave ? (byte)1 : (byte)2);
            body.WireString(SocialSessionHelpers.EncodeWireBytes(change.GuildName, 64));
            body.WireString(SocialSessionHelpers.EncodeWireBytes(change.TargetName, 30));
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = body.Raw(),
        };
        if (!services.Town.Send(character.actorConnection, reply))
            return DispatchResult.Disconnect;

        if (error == 0)
        {
            if (disbanded)
            {
                BroadcastGuildDisband(change.Members);
            }
            else
            {
                services.Town.MarkGuildChanged(change.Members);
                if (setGrade)
                {
                    var notice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 152,
                        Body = [change.Grade],
                    };
                    services.Town.SendToCharacters([change.Target], notice);
                }
                else if (isDelegate)
                {
                    var announcement = new ByteBuffer();
                    announcement.WireString(SocialSessionHelpers.EncodeWireBytes(change.TargetName, 30));
                    var noticeAll = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 161,
                        Body = announcement.Raw(),
                    };
                    services.Town.SendToCharacters(change.Members, noticeAll);

                    var noticeTarget = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 162,
                        Body = [],
                    };
                    services.Town.SendToCharacters([change.Target], noticeTarget);
                }
                else
                {
                    var announcement = new ByteBuffer();
                    announcement.U32(change.Guild);
                    announcement.U32((uint)change.Target);
                    announcement.U8(action == GuildMemberAction.Leave ? (byte)1 : (byte)2);
                    announcement.WireString(SocialSessionHelpers.EncodeWireBytes(change.GuildName, 64));
                    announcement.WireString(SocialSessionHelpers.EncodeWireBytes(change.TargetName, 30));

                    var notice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 59,
                        Body = announcement.Raw(),
                    };
                    services.Town.SendToCharacters(change.Members, notice);
                }
            }
        }

        DnfLog.Info("guild", $"management opcode={frame.ProtocolId} character={character.selectedCharacter.CharacterId} target={change.Target} error={error}");
        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_GUILD_MEMBERS(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease() || frame.Body.Length != 0)
            return DispatchResult.Continue;

        character.guildRosterAll = frame.ProtocolId == (ushort)ClientCommand.CALL_GUILD_ALL_MEMBERS;
        bool synced;
        if (character.syncedGuildId != 0 &&
            services.Characters.ReadGuild(character.selectedCharacter.CharacterId, out GuildState guild) &&
            guild.Id != 0 &&
            guild.Experience != character.syncedGuildExperience)
        {
            synced = syncGuild(forceSyncExperience: true);
        }
        else
        {
            synced = syncGuildMembers(character.guildRosterAll);
        }

        return synced && flushTownPresence()
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    internal bool syncGuildMembers(bool all)
    {
        services.Town.TakeGuildRosterChanged(character.actorConnection);
        ushort command = (ushort)(all ? ClientCommand.CALL_GUILD_ALL_MEMBERS : ClientCommand.CALL_GUILD_MEMBERS);

        if (!services.Characters.ReadGuildRoster(accountId, character.selectedCharacter.CharacterId, out GuildRoster roster))
            return false;

        if (roster.Id == 0)
        {
            services.Town.WatchGuildMembers(character.actorConnection, []);
            var emptyReply = new WireFrame
            {
                Type = 1,
                ProtocolId = command,
                Body = [0],
            };
            return services.Town.Send(character.actorConnection, emptyReply);
        }

        var watched = new List<long>(roster.Members.Count);
        foreach (GuildRosterMember member in roster.Members)
            watched.Add(member.CharacterId);

        // 先订阅再快照，确保并发上下线要么反映在当前快照中，要么触发下一轮刷新，绝不遗漏。
        services.Town.WatchGuildMembers(character.actorConnection, watched);

        var entries = new List<(GuildRosterMember Member, byte Channel)>();
        foreach (GuildRosterMember member in roster.Members)
        {
            TownPresence.Connection? peer = services.Town.FindOnlineCharacter(member.CharacterId);
            bool online = false;
            byte memberChannel = byte.MaxValue;
            if (peer is not null &&
                services.Town.Snapshot(peer, out TownPresenceState state, false) &&
                state.CharacterId == member.CharacterId)
            {
                online = true;
                memberChannel = state.Channel;
            }

            if (online || all)
                entries.Add((member, memberChannel));
        }

        byte[] guildNameBytes = SocialSessionHelpers.EncodeWireBytes(roster.Name, 64);
        int offset = 0;
        do
        {
            int count = Math.Min(96, entries.Count - offset);
            var body = new ByteBuffer();
            body.U8(1);
            body.U32(roster.Id);
            if (offset == 0)
            {
                body.WireString(guildNameBytes);
                body.U32(roster.Points);
                body.U16((ushort)roster.Members.Count);
            }

            body.U8((byte)count);
            for (int i = offset; i < offset + count; i++)
            {
                (GuildRosterMember member, byte memberChannel) = entries[i];
                body.WireString(SocialSessionHelpers.EncodeWireBytes(member.Name, 30));
                body.WireString(SocialSessionHelpers.EncodeWireBytes(member.Memo, 20));
                body.U16(member.Level);
                body.U8(member.Job);
                body.U8(member.Grow);
                body.U8(memberChannel);
                body.U8(0);
                body.U8(0);
                body.U8(member.Grade);
                body.U32(0);
            }

            ushort replyId = offset != 0
                ? (ushort)(all ? ClientCommand.CALL_GUILD_ALL_MEMBERS_NEXT : ClientCommand.CALL_GUILD_MEMBERS_NEXT)
                : command;

            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = replyId,
                Body = body.Raw(),
            };
            if (!services.Town.Send(character.actorConnection, reply))
                return false;

            offset += count;
        }
        while (offset < entries.Count);

        int same = 0;
        int offline = 0;
        foreach (var row in entries)
        {
            if (row.Channel == channelId)
                same++;
            else if (row.Channel == byte.MaxValue)
                offline++;
        }

        DnfLog.Info("guild", $"Citris member list character={character.selectedCharacter.CharacterId} guild={roster.Id} command={command} total={roster.Members.Count} returned={entries.Count} channel={channelId} same={same} other={entries.Count - same - offline} offline={offline}");
        return true;
    }

    internal DispatchResult Handle_GUILD_INVITATION(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease())
            return DispatchResult.Continue;

        byte[] body = frame.Body;
        bool ok = false;
        bool joined = false;

        if (frame.ProtocolId == (ushort)ClientCommand.CALL_GUILD_INVITE)
        {
            uint size = body.Length >= 4 ? BinaryHelpers.RdU32(body.AsSpan(0, 4)) : 0u;
            if (size > 0 && size < 30 && SocialSessionHelpers.ValidPaddedSize(body, 4 + (int)size))
            {
                ReadOnlySpan<byte> nameSpan = body.AsSpan(4, (int)size);
                if (nameSpan.IndexOf((byte)0) < 0)
                {
                    string rawName = Encoding.Latin1.GetString(nameSpan);
                    ok = services.Guilds.Invite(services, character.actorConnection, rawName);
                }
            }
        }
        else if (SocialSessionHelpers.ValidPaddedSize(body, 1) && body[0] <= 1)
        {
            ok = services.Guilds.Reply(services, character.actorConnection, body[0], out joined);
        }

        if (joined)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current) ||
                current.CharacterId != character.selectedCharacter.CharacterId)
            {
                return DispatchResult.Disconnect;
            }

            character.selectedCharacter.GuildId = current.GuildId;
            character.selectedCharacter.GuildName = current.GuildName;
            character.selectedCharacter.GuildLevel = current.GuildLevel;

            var members = new List<long>();
            if (!services.Characters.GuildMembers(current.CharacterId, members))
                return DispatchResult.Disconnect;

            // 包含新加入成员；flushTownPresence 会消费该标记并统一刷新外观、技能与公会信息（含公告），此处不重复调用 syncGuild。
            services.Town.MarkGuildChanged(members);
        }

        if (!ok)
        {
            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = frame.ProtocolId,
                Body = [0, 3],
            };
            if (!services.Town.Send(character.actorConnection, reply))
                return DispatchResult.Disconnect;
        }

        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }
}
