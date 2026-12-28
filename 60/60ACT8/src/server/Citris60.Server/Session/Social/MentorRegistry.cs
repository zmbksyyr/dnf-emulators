namespace Citris60.Server;

/// <summary>
/// 师徒在线邀请注册表、名册同步、亲密度脉搏与奖励结算（对应 C++ session/mentor_registry.h、session/mentor_registry.cpp、session/mentor_progress.cpp）。
/// </summary>
public sealed partial class MentorRegistry
{
    private sealed class Invitation
    {
        public TownPresence.Connection? Source { get; init; }
        public TownPresence.Connection? Target { get; init; }
        public TownPresenceState SourceState { get; init; } = new();
        public TownPresenceState TargetState { get; init; } = new();
    }

    private readonly object _mutex = new();
    private readonly SortedDictionary<long, Invitation> _invitations = new();

    private static bool RequestResult(TownPresence town, TownPresence.Connection? player, ReadOnlySpan<byte> nameBytes, byte error)
    {
        var body = new ByteBuffer(6 + nameBytes.Length);
        body.U8(error != 0 ? (byte)0 : (byte)1);
        body.WireString(nameBytes);
        if (error != 0)
            body.U8(error);

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = 79,
            Body = body.Raw(),
        };
        return town.Send(player, reply);
    }

    private static bool SameCharacter(TownPresence town, TownPresence.Connection? player, TownPresenceState expected)
    {
        return SocialSessionHelpers.IsAlive(player) &&
               town.Snapshot(player, out TownPresenceState current, false) &&
               current.CharacterId == expected.CharacterId &&
               current.AccountId == expected.AccountId;
    }

    public bool Request(GameServices services, TownPresence.Connection? player, string target)
    {
        lock (_mutex)
        {
            TownPresence town = services.Town;

            var staleKeys = new List<long>();
            foreach (var kv in _invitations)
            {
                Invitation inv = kv.Value;
                TownPresence.Connection? invSource = SocialSessionHelpers.IsAlive(inv.Source) ? inv.Source : null;
                TownPresence.Connection? invTarget = SocialSessionHelpers.IsAlive(inv.Target) ? inv.Target : null;
                if (!SameCharacter(town, invSource, inv.SourceState) ||
                    !SameCharacter(town, invTarget, inv.TargetState))
                {
                    staleKeys.Add(kv.Key);
                }
            }
            foreach (long key in staleKeys)
                _invitations.Remove(key);

            bool nameResolved = SocialSessionHelpers.ResolveClientName(target, 30, out string lookupName, out byte[] targetWireBytes);
            if (!nameResolved)
                targetWireBytes = SocialSessionHelpers.EncodeWireBytes(target, 30);

            TownPresence.Connection? peer = nameResolved
                ? SocialSessionHelpers.FindOnlineByName(town, lookupName, target)
                : null;

            byte error = 49;
            TownPresenceState sourceState = new();
            TownPresenceState targetState = new();

            if (town.Snapshot(player, out sourceState, false) &&
                peer is not null &&
                town.Snapshot(peer, out targetState, false))
            {
                if (_invitations.ContainsKey(targetState.CharacterId))
                {
                    error = 41;
                }
                else if (_invitations.TryGetValue(sourceState.CharacterId, out Invitation? reverse) &&
                         reverse.SourceState.CharacterId == targetState.CharacterId)
                {
                    error = 41;
                }
                else
                {
                    error = services.Characters.JoinMentors(
                        sourceState.AccountId,
                        sourceState.CharacterId,
                        targetState.AccountId,
                        targetState.CharacterId,
                        services.MentorDefinitions(),
                        false,
                        out _);
                }
            }

            if (error != 0)
                return RequestResult(town, player, targetWireBytes, error);

            if (!services.Characters.Get(sourceState.AccountId, sourceState.Slot, out CharacterRecord character) ||
                character.CharacterId != sourceState.CharacterId)
            {
                return RequestResult(town, player, targetWireBytes, 49);
            }

            byte[] sourceNameBytes = SocialSessionHelpers.EncodeWireBytes(sourceState.Name, 30);
            var body = new ByteBuffer(6 + sourceNameBytes.Length);
            body.U16(character.Level);
            body.WireString(sourceNameBytes);

            var invite = new WireFrame
            {
                Type = 0,
                ProtocolId = 73,
                Body = body.Raw(),
            };
            if (!town.Send(peer, invite))
                return RequestResult(town, player, targetWireBytes, 49);

            _invitations[targetState.CharacterId] = new Invitation
            {
                Source = player,
                Target = peer,
                SourceState = sourceState.Clone(),
                TargetState = targetState.Clone(),
            };
            return RequestResult(town, player, targetWireBytes, 0);
        }
    }

    public bool Reply(GameServices services, TownPresence.Connection? player, byte decision)
    {
        lock (_mutex)
        {
            TownPresence town = services.Town;
            if (decision > 4 || !town.Snapshot(player, out TownPresenceState responder, false))
                return false;

            if (!_invitations.TryGetValue(responder.CharacterId, out Invitation? invitation))
            {
                var emptyReply = new WireFrame { Type = 1, ProtocolId = 80, Body = [0] };
                return town.Send(player, emptyReply);
            }

            _invitations.Remove(responder.CharacterId);

            TownPresence.Connection? source = SocialSessionHelpers.IsAlive(invitation.Source) ? invitation.Source : null;
            TownPresence.Connection? expectedTarget = SocialSessionHelpers.IsAlive(invitation.Target) ? invitation.Target : null;
            if (!ReferenceEquals(expectedTarget, player) ||
                !SameCharacter(town, source, invitation.SourceState) ||
                !SameCharacter(town, player, invitation.TargetState))
            {
                var staleReply = new WireFrame { Type = 1, ProtocolId = 80, Body = [0] };
                return town.Send(player, staleReply);
            }

            long upper = 0;
            bool accepted = decision <= 1;
            if (accepted)
            {
                byte error = services.Characters.JoinMentors(
                    invitation.SourceState.AccountId,
                    invitation.SourceState.CharacterId,
                    responder.AccountId,
                    responder.CharacterId,
                    services.MentorDefinitions(),
                    true,
                    out upper);

                if (error != 0)
                {
                    var failReply = new WireFrame { Type = 1, ProtocolId = 80, Body = [0] };
                    town.Send(player, failReply);
                    byte[] responderNameBytes = SocialSessionHelpers.EncodeWireBytes(responder.Name, 30);
                    return RequestResult(town, source, responderNameBytes, error);
                }
            }

            if (accepted)
            {
                // s257：活动 24「师徒情深与恩断义绝」—— 只有本轮活动生效期间（设了单独时间段则只在时段内）新形成的师徒关系才发奖励；
                // 活动开始前已经是师徒的不会再走 JoinMentors，因此不会补发。时间段外 Current=null，不奖励。
                if (EventMentorRules.Current is EventMentorConfig mentorCfg && mentorCfg.IsUsable)
                {
                    bool sourceIsMentor = upper == invitation.SourceState.CharacterId;
                    TownPresenceState mentorState = sourceIsMentor ? invitation.SourceState : responder;
                    TownPresenceState apprenticeState = sourceIsMentor ? responder : invitation.SourceState;
                    AwardMentorEvent(services, mentorCfg, mentorState, apprenticeState);
                }
            }

            if (!services.Characters.Get(invitation.SourceState.AccountId, invitation.SourceState.Slot, out CharacterRecord first) ||
                !services.Characters.Get(responder.AccountId, responder.Slot, out CharacterRecord second) ||
                first.CharacterId != invitation.SourceState.CharacterId ||
                second.CharacterId != responder.CharacterId)
            {
                return false;
            }

            byte[] secondNameBytes = SocialSessionHelpers.EncodeWireBytes(second.Name, 30);
            var body = new ByteBuffer(8 + secondNameBytes.Length);
            body.U8(accepted ? (byte)1 : decision);
            body.U8(accepted ? (upper == second.CharacterId ? (byte)1 : (byte)2) : (byte)0);
            body.U8(second.Level);
            body.WireString(secondNameBytes);

            var notice = new WireFrame { Type = 0, ProtocolId = 74, Body = body.Raw() };
            town.Send(source, notice);

            if (!accepted)
                return true;

            byte[] firstNameBytes = SocialSessionHelpers.EncodeWireBytes(first.Name, 30);
            var replyBody = new ByteBuffer(8 + firstNameBytes.Length);
            replyBody.U8(1);
            replyBody.U8(upper == first.CharacterId ? (byte)1 : (byte)2);
            replyBody.U8(first.Level);
            replyBody.WireString(firstNameBytes);

            var reply = new WireFrame { Type = 1, ProtocolId = 80, Body = replyBody.Raw() };
            if (!town.Send(player, reply))
                return false;

            return List(services, source) && List(services, player);
        }
    }

    public bool List(GameServices services, TownPresence.Connection? player)
    {
        if (!services.Town.Snapshot(player, out TownPresenceState owner, false))
            return false;
        return ListForCharacter(services, player, owner.CharacterId);
    }

    public bool ListForCharacter(GameServices services, TownPresence.Connection? player, long character)
    {
        if (!SocialSessionHelpers.IsAlive(player) || character <= 0)
            return false;

        var members = new List<MentorMember>();
        if (!services.Characters.ReadMentors(character, members))
            return false;

        MentorRules rules = services.MentorDefinitions();
        if (members.Count > 0 && (!rules.Valid || rules.Experience.Count < 2))
            return false;

        var body = new ByteBuffer();
        body.U8(1);

        void AppendMember(MentorMember? member)
        {
            TownPresence.Connection? peer = member is not null ? services.Town.FindOnlineName(member.Name) : null;
            byte channel = byte.MaxValue;
            if (member is not null &&
                peer is not null &&
                services.Town.Snapshot(peer, out TownPresenceState online, false) &&
                online.CharacterId == member.CharacterId)
            {
                channel = online.Channel;
            }

            body.U8(channel);
            body.U8(member?.Level ?? 0);
            byte[] nameBytes = member is not null ? SocialSessionHelpers.EncodeWireBytes(member.Name, 30) : [];
            body.WireString(nameBytes);
            body.U8(0);

            if (member is null)
            {
                body.U8(0);
                body.U32(0);
                body.U32(0);
                return;
            }

            byte level = SocialAndGuildRules.MentorExperienceLevel(rules, member.Experience);
            uint baseExp = rules.Experience[level - 1];
            uint endExp = rules.Experience[level];
            body.U8(level);
            body.U32(Math.Min(member.Experience, endExp) - baseExp);
            body.U32(endExp - baseExp);
        }

        MentorMember? upper = null;
        int studentCount = 0;
        foreach (MentorMember member in members)
        {
            if (member.Upper)
                upper ??= member;
            else
                studentCount++;
        }

        AppendMember(upper);
        if (studentCount > 10)
            return false;

        body.U8((byte)studentCount);
        foreach (MentorMember member in members)
        {
            if (!member.Upper)
                AppendMember(member);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = 82,
            Body = body.Raw(),
        };
        return services.Town.Send(player, reply);
    }

    public bool Remove(GameServices services, TownPresence.Connection? player, string name)
    {
        lock (_mutex)
        {
            if (!services.Town.Snapshot(player, out TownPresenceState owner, false))
                return false;

            long peerId = 0;
            // s257：活动 24「师徒情深与恩断义绝」—— 活动生效期间（含单独时段内）解除师徒关系：
            // 师徒双方各自向系统（神明）支付 DissolveGold 金币，任何一方不足则服务端拒绝解除（removed=0，关系保留）；
            // 时间段外 / 活动关闭 Current=null → 不收金币，按原版免费解除。
            EventMentorConfig? mentorCfg = EventMentorRules.Current;
            uint dissolveFee = mentorCfg is { IsUsable: true } ? mentorCfg.DissolveGold : 0;
            bool removed = SocialSessionHelpers.ResolveClientName(name, 30, out string decoded, out byte[] nameWireBytes) &&
                           services.Characters.RemoveMentor(owner.AccountId, owner.CharacterId, decoded, out peerId, dissolveFee);

            var body = new ByteBuffer(6 + nameWireBytes.Length);
            body.U8(removed ? (byte)1 : (byte)0);
            if (removed)
                body.WireString(nameWireBytes);

            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = 81,
                Body = body.Raw(),
            };
            if (!services.Town.Send(player, reply))
                return false;

            if (!removed)
                return true;

            if (dissolveFee > 0)
                SyncMentorGold(services, player, owner);

            _invitations.Remove(owner.CharacterId);
            _invitations.Remove(peerId);

            TownPresence.Connection? peer = SocialSessionHelpers.FindOnlineByName(services.Town, decoded, name);
            if (peer is not null &&
                services.Town.Snapshot(peer, out TownPresenceState state, false) &&
                state.CharacterId == peerId)
            {
                byte[] ownerNameBytes = SocialSessionHelpers.EncodeWireBytes(owner.Name, 30);
                var text = new ByteBuffer(4 + ownerNameBytes.Length);
                text.WireString(ownerNameBytes);

                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 77,
                    Body = text.Raw(),
                };
                services.Town.Send(peer, notice);
                if (dissolveFee > 0)
                    SyncMentorGold(services, peer, state);
                if (!List(services, peer))
                    return false;
            }

            return List(services, player);
        }
    }

    public bool AwardExperience(
        GameServices services,
        TownPresence.Connection? player,
        uint baseExp,
        uint mentorBase,
        bool minimumBonus,
        out uint bonus,
        out uint total,
        out byte level)
    {
        bonus = 0;
        total = 0;
        level = 0;

        lock (_mutex)
        {
            if (!services.Town.Snapshot(player, out TownPresenceState owner, false))
            {
                DnfLog.Warn("mentor", "AwardExperience failed: player has no town presence snapshot");
                return false;
            }

            var members = new List<MentorMember>();
            if (!services.Characters.ReadMentors(owner.CharacterId, members))
            {
                DnfLog.Warn("mentor", $"AwardExperience failed: ReadMentors character={owner.CharacterId}");
                return false;
            }

            long upper = 0;
            foreach (MentorMember member in members)
            {
                if (!member.Upper)
                    continue;

                TownPresence.Connection? peer = services.Town.FindOnlineName(member.Name);
                if (peer is not null &&
                    services.Town.Snapshot(peer, out TownPresenceState state, false) &&
                    state.CharacterId == member.CharacterId)
                {
                    upper = member.CharacterId;
                }
            }

            bool added = services.Characters.AddExperienceWithMentor(
                owner.CharacterId,
                upper,
                baseExp,
                mentorBase,
                services.MentorDefinitions(),
                minimumBonus,
                out bonus,
                out total,
                services.ExperienceThresholds,
                out level);
            if (!added)
                DnfLog.Warn("mentor", $"AwardExperience failed: AddExperienceWithMentor character={owner.CharacterId} base={baseExp}");
            return added;
        }
    }

    public bool Settle(GameServices services, long character)
    {
        lock (_mutex)
        {
            var rewards = new List<MentorReward>();
            if (!services.Characters.SettleMentorContributions(character, rewards))
                return false;

            foreach (MentorReward reward in rewards)
            {
                TownPresence.Connection? peer = services.Town.FindOnlineCharacter(reward.CharacterId);
                if (peer is null)
                    continue;

                byte[] sourceBytes = SocialSessionHelpers.EncodeWireBytes(reward.Source, 30);
                var body = new ByteBuffer(10 + sourceBytes.Length);
                body.U32(reward.Gold);
                body.U16(reward.Fatigue);
                body.WireString(sourceBytes);

                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 76,
                    Body = body.Raw(),
                };
                services.Town.Send(peer, notice);
            }

            return true;
        }
    }

    public bool Presence(GameServices services, TownPresence.Connection? player, bool online)
    {
        lock (_mutex)
        {
            if (!services.Town.Snapshot(player, out TownPresenceState owner, false))
                return true;

            var members = new List<MentorMember>();
            if (!services.Characters.ReadMentors(owner.CharacterId, members))
                return false;

            byte[] ownerNameBytes = SocialSessionHelpers.EncodeWireBytes(owner.Name, 30);
            foreach (MentorMember member in members)
            {
                TownPresence.Connection? peer = services.Town.FindOnlineCharacter(member.CharacterId);
                if (peer is null)
                    continue;

                var body = new ByteBuffer(7 + ownerNameBytes.Length);
                body.U8(online ? (byte)1 : (byte)0);
                body.U8(owner.Channel);
                body.U8(member.Upper ? (byte)2 : (byte)1);
                body.WireString(ownerNameBytes);

                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 72,
                    Body = body.Raw(),
                };
                services.Town.Send(peer, notice);
            }

            return true;
        }
    }

    public bool Pulse(GameServices services, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            if (!services.Town.Snapshot(player, out TownPresenceState owner, false))
                return true;

            var members = new List<MentorMember>();
            if (!services.Characters.ReadMentors(owner.CharacterId, members))
                return false;
            if (members.Count == 0)
                return true;

            MentorRules rules = services.MentorDefinitions();
            if (!rules.Valid)
                return false;

            var online = new List<long>();
            foreach (MentorMember member in members)
            {
                TownPresence.Connection? peer = services.Town.FindOnlineName(member.Name);
                if (peer is not null &&
                    services.Town.Snapshot(peer, out TownPresenceState state, false) &&
                    state.CharacterId == member.CharacterId)
                {
                    online.Add(member.CharacterId);
                }
            }

            return services.Characters.AdvanceMentorExperience(owner.CharacterId, online, rules.Experience[^1]);
        }
    }

    /// <summary>s257：活动 24 解约扣金币后，把最新金币余额同步给在线客户端（UPDATE_ITEM_LIST space 0 / slot 0）。</summary>
    private static void SyncMentorGold(GameServices services, TownPresence.Connection? conn, TownPresenceState state)
    {
        if (!SocialSessionHelpers.IsAlive(conn))
            return;
        if (!services.Characters.Get(state.AccountId, state.Slot, out CharacterRecord rec))
            return;
        var rows = new List<CharacterItem>
        {
            new() { Space = 0, SlotIndex = 0, ItemKey = 0, ItemCount = rec.Gold },
        };
        var frame = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
            Body = InventoryPackets.BuildInventorySync(0, rows),
        };
        services.Town.Send(conn, frame);
    }

    /// <summary>
    /// s257：活动 24「师徒情深与恩断义绝」—— 新形成师徒关系时发奖：
    /// 徒弟 3 封系统邮件各 1 件装备（三个槽都必填、只能选装备）；师父 1 封系统邮件发金币 + 点券。
    /// source_key 带本轮 Stamp + 师父 + 徒弟 + 槽位：同一轮同一对师徒只发一次（解除后再结也不会重复发）。
    /// </summary>
    private static void AwardMentorEvent(GameServices services, EventMentorConfig cfg, TownPresenceState mentor, TownPresenceState apprentice)
    {
        long mentorId = mentor.CharacterId;
        long apprenticeId = apprentice.CharacterId;
        if (mentorId <= 0 || apprenticeId <= 0 || mentorId == apprenticeId)
            return;

        long stamp = cfg.Stamp > 0 ? cfg.Stamp : 1;
        ushort[] items = [cfg.Item1, cfg.Item2, cfg.Item3];
        for (int i = 0; i < items.Length; i++)
        {
            ushort itemKey = items[i];
            if (itemKey == 0)
                continue;
            var mail = new MailAttachment
            {
                Sender = "系统",
                Subject = "师徒情深活动奖励",
                Body = $"你与「{mentor.Name}」在本轮活动期间结为师徒，获得约定装备奖励（第 {i + 1} 件，共 3 件）。",
                Item = new CharacterItem { ItemKey = itemKey, ItemCount = 1, SlotIndex = ushort.MaxValue },
            };
            bool ok = services.Characters.CreateSystemMail(
                apprenticeId, $"ev24mentor:{stamp}:{mentorId}:{apprenticeId}:item{i + 1}", mail);
            DnfLog.Info("event",
                $"mentor24 apprentice item slot={i + 1} item={itemKey} mentor={mentorId} apprentice={apprenticeId} mail={(ok ? 1 : 0)}");
            if (!ok)
                DnfLog.Warn("event", $"mentor24 apprentice mail failed slot={i + 1} item={itemKey} apprentice={apprenticeId}");
        }

        if (cfg.MasterGold == 0 && cfg.MasterCera == 0)
            return;
        var masterMail = new MailAttachment
        {
            Sender = "系统",
            Subject = "师徒情深活动奖励",
            Body = $"你与「{apprentice.Name}」在本轮活动期间结为师徒，获得师父奖励：{cfg.MasterGold} 金币 + {cfg.MasterCera} 点券。",
            Item = new CharacterItem { ItemKey = 0, ItemCount = 0, SlotIndex = ushort.MaxValue },
            Gold = cfg.MasterGold,
            Cera = cfg.MasterCera,
        };
        bool masterOk = services.Characters.CreateSystemMail(
            mentorId, $"ev24mentor:{stamp}:{mentorId}:{apprenticeId}:master", masterMail);
        DnfLog.Info("event",
            $"mentor24 master gold={cfg.MasterGold} cera={cfg.MasterCera} mentor={mentorId} apprentice={apprenticeId} mail={(masterOk ? 1 : 0)}");
        if (!masterOk)
            DnfLog.Warn("event", $"mentor24 master mail failed mentor={mentorId} apprentice={apprenticeId}");
    }
}
