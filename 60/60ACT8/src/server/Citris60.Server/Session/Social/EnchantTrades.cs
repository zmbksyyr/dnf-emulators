namespace Citris60.Server;

/// <summary>
/// 附魔师跨玩家双向邀请与双人附魔交易状态机（对应 DNF.exe peerType 6/7/8/9、CMD 178/179/180 与 NOTI 168/169/170）。
/// </summary>
public sealed partial class EnchantTrades
{
    internal sealed class Invitation
    {
        public TownPresence.Connection? Source { get; init; }
        public TownPresence.Connection? Target { get; init; }
        public byte PeerType { get; init; }
        public long ExpiresTick { get; init; }
        public long SourceAccount { get; init; }
        public long SourceCharacter { get; init; }
        public ushort SourceSlot { get; init; }
        public long TargetAccount { get; init; }
        public long TargetCharacter { get; init; }
        public ushort TargetSlot { get; init; }
    }

    internal sealed class Session
    {
        public TownPresence.Connection? Enchanter { get; init; }
        public TownPresence.Connection? Customer { get; init; }
        public long EnchanterAccount { get; init; }
        public long EnchanterCharacter { get; init; }
        public ushort EnchanterSlot { get; init; }
        public long CustomerAccount { get; init; }
        public long CustomerCharacter { get; init; }
        public ushort CustomerSlot { get; init; }
        public byte PeerType { get; init; }
        public bool EnchanterProvidesCard => PeerType is 6 or 7;

        public bool HasEquipment { get; set; }
        public byte EquipSpace { get; set; }
        public ushort EquipSlot { get; set; }
        public uint EquipItemKey { get; set; }

        public bool HasCard { get; set; }
        public byte CardSpace { get; set; }
        public ushort CardSlot { get; set; }
        public uint CardItemKey { get; set; }

        public uint GoldFee { get; set; }
        public bool Proposed { get; set; }
        public uint ProposedCardId { get; set; }
        public ushort ProposedRate { get; set; }
    }

    private readonly object _mutex = new();
    private readonly Dictionary<(ushort Source, ushort Target), Invitation> _invitations = [];
    private readonly Dictionary<ushort, Session> _sessions = [];

    public bool Contains(TownPresence.Connection? player)
    {
        if (player is null)
            return false;

        lock (_mutex)
        {
            return FindLocked(player) is not null;
        }
    }

    private Session? FindLocked(TownPresence.Connection? player)
    {
        if (player is null)
            return null;
        if (!_sessions.TryGetValue(player.ActorId, out Session? session))
            return null;
        return ReferenceEquals(session.Enchanter, player) || ReferenceEquals(session.Customer, player)
            ? session
            : null;
    }

    private static bool ValidSession(GameServices services, Session session)
    {
        if (!SocialSessionHelpers.IsAlive(session.Enchanter) || !SocialSessionHelpers.IsAlive(session.Customer))
            return false;
        if (!services.Town.Snapshot(session.Enchanter, out TownPresenceState eState) ||
            eState.CharacterId != session.EnchanterCharacter)
        {
            return false;
        }
        return services.Town.Lookup(session.Enchanter, session.Customer!.ActorId, out TownPresenceState cState, out TownPresence.Connection? found) &&
               ReferenceEquals(found, session.Customer) &&
               cState.CharacterId == session.CustomerCharacter;
    }

    private void CloseLocked(GameServices services, Session session, bool sendCancelNotice)
    {
        if (session.Enchanter is not null)
            _sessions.Remove(session.Enchanter.ActorId);
        if (session.Customer is not null)
            _sessions.Remove(session.Customer.ActorId);

        if (!sendCancelNotice)
            return;

        var cancel = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CANCEL_ENCHANT,
            Body = [],
        };
        if (SocialSessionHelpers.IsAlive(session.Enchanter))
            services.Town.Send(session.Enchanter, cancel, session.EnchanterCharacter);
        if (SocialSessionHelpers.IsAlive(session.Customer))
            services.Town.Send(session.Customer, cancel, session.CustomerCharacter);
    }

    public void Tick(GameServices services, TownPresence.Connection? actorConnection)
    {
        if (actorConnection is null)
            return;

        lock (_mutex)
        {
            Session? session = FindLocked(actorConnection);
            if (session is not null && !ValidSession(services, session))
                CloseLocked(services, session, sendCancelNotice: true);
        }
    }

    public bool BeforeCommand(GameServices services, TownPresence.Connection? actorConnection, WireFrame frame)
    {
        if (actorConnection is null || frame is null)
            return false;

        var command = (ClientCommand)frame.ProtocolId;
        if (command is not (
            ClientCommand.SET_USER_AREA or
            ClientCommand.TELEPORT or
            ClientCommand.SELECT_DUNGEON or
            ClientCommand.START_GAME or
            ClientCommand.RETURN_SELECT_CHARACTER or
            ClientCommand.GIVEUP_GAME or
            ClientCommand.EXIT))
        {
            return false;
        }

        lock (_mutex)
        {
            Session? session = FindLocked(actorConnection);
            if (session is null)
                return false;

            CloseLocked(services, session, sendCancelNotice: true);
            return true;
        }
    }

    public void Cancel(GameServices services, TownPresence.Connection? actorConnection)
    {
        if (actorConnection is null)
            return;

        lock (_mutex)
        {
            Session? session = FindLocked(actorConnection);
            if (session is not null)
                CloseLocked(services, session, sendCancelNotice: true);
        }
    }

    public byte Invite(GameServices services, TownPresence.Connection? source, ushort targetActor, byte peerType, uint argument)
    {
        if (peerType is < 6 or > 9)
            return 19;

        lock (_mutex)
        {
            long now = Environment.TickCount64;
            var expired = new List<(ushort Source, ushort Target)>();
            foreach (var kv in _invitations)
            {
                if (kv.Value.ExpiresTick <= now ||
                    !SocialSessionHelpers.IsAlive(kv.Value.Source) ||
                    !SocialSessionHelpers.IsAlive(kv.Value.Target))
                {
                    expired.Add(kv.Key);
                }
            }
            foreach (var key in expired)
                _invitations.Remove(key);

            if (source is null ||
                !services.Town.Snapshot(source, out TownPresenceState sourceState) ||
                !services.Town.Lookup(source, targetActor, out TownPresenceState targetState, out TownPresence.Connection? targetConn) ||
                targetConn is null ||
                ReferenceEquals(source, targetConn))
            {
                return 3;
            }

            if (FindLocked(source) is not null || FindLocked(targetConn) is not null)
                return 18;

            if (!services.Characters.Get(sourceState.AccountId, sourceState.Slot, out CharacterRecord sourceChar) ||
                !services.Characters.Get(targetState.AccountId, targetState.Slot, out CharacterRecord targetChar))
            {
                return 19;
            }

            // peerType 6/8：客户向附魔师申请（目标必须是附魔师 ExpertJob == 1）
            // peerType 7/9：附魔师向客户邀请（发起者必须是附魔师 ExpertJob == 1）
            bool sourceIsEnchanter = peerType is 7 or 9;
            CharacterRecord enchanterRec = sourceIsEnchanter ? sourceChar : targetChar;
            if (enchanterRec.ExpertJob != 1)
                return 19;

            var body = new ByteBuffer(7);
            body.U16(source.ActorId);
            body.U8(peerType);
            body.U32(argument);
            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = 7,
                Body = body.Raw(),
            };
            if (!services.Town.Send(targetConn, notice, targetState.CharacterId))
                return 3;

            _invitations[(source.ActorId, targetConn.ActorId)] = new Invitation
            {
                Source = source,
                Target = targetConn,
                PeerType = peerType,
                ExpiresTick = now + 30_000L,
                SourceAccount = sourceState.AccountId,
                SourceCharacter = sourceState.CharacterId,
                SourceSlot = sourceState.Slot,
                TargetAccount = targetState.AccountId,
                TargetCharacter = targetState.CharacterId,
                TargetSlot = targetState.Slot,
            };
            return 0;
        }
    }

    public byte Reject(GameServices services, TownPresence.Connection? responder, ushort initiatorActor, byte peerType)
    {
        if (responder is null)
            return 19;

        lock (_mutex)
        {
            if (!_invitations.TryGetValue((initiatorActor, responder.ActorId), out Invitation? inv))
                return 0;

            _invitations.Remove((initiatorActor, responder.ActorId));
            if (SocialSessionHelpers.IsAlive(inv.Source))
            {
                var body = new ByteBuffer(7);
                body.U16(responder.ActorId);
                body.U8(0);
                body.U32(0);
                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 8,
                    Body = body.Raw(),
                };
                services.Town.Send(inv.Source, notice, inv.SourceCharacter);
            }
            return 0;
        }
    }

    public byte Accept(GameServices services, TownPresence.Connection? responder, ushort initiatorActor, byte peerType)
    {
        if (responder is null || peerType is < 6 or > 9)
            return 19;

        lock (_mutex)
        {
            if (!_invitations.TryGetValue((initiatorActor, responder.ActorId), out Invitation? inv) ||
                inv.PeerType != peerType)
            {
                return 19;
            }
            _invitations.Remove((initiatorActor, responder.ActorId));

            if (inv.ExpiresTick <= Environment.TickCount64 ||
                !SocialSessionHelpers.IsAlive(inv.Source) ||
                !SocialSessionHelpers.IsAlive(inv.Target) ||
                !ReferenceEquals(inv.Target, responder))
            {
                return 3;
            }

            if (FindLocked(inv.Source) is not null || FindLocked(responder) is not null)
                return 18;

            if (!services.Town.Snapshot(responder, out TownPresenceState rState) ||
                rState.CharacterId != inv.TargetCharacter ||
                !services.Town.Lookup(responder, initiatorActor, out TownPresenceState sState, out TownPresence.Connection? sConn) ||
                !ReferenceEquals(sConn, inv.Source) ||
                sState.CharacterId != inv.SourceCharacter)
            {
                return 3;
            }

            bool sourceIsEnchanter = peerType is 7 or 9;
            var session = new Session
            {
                Enchanter = sourceIsEnchanter ? inv.Source : responder,
                Customer = sourceIsEnchanter ? responder : inv.Source,
                EnchanterAccount = sourceIsEnchanter ? inv.SourceAccount : inv.TargetAccount,
                EnchanterCharacter = sourceIsEnchanter ? inv.SourceCharacter : inv.TargetCharacter,
                EnchanterSlot = sourceIsEnchanter ? inv.SourceSlot : inv.TargetSlot,
                CustomerAccount = sourceIsEnchanter ? inv.TargetAccount : inv.SourceAccount,
                CustomerCharacter = sourceIsEnchanter ? inv.TargetCharacter : inv.SourceCharacter,
                CustomerSlot = sourceIsEnchanter ? inv.TargetSlot : inv.SourceSlot,
                PeerType = peerType,
            };

            _sessions[inv.Source!.ActorId] = session;
            _sessions[responder.ActorId] = session;

            var body = new ByteBuffer(7);
            body.U16(responder.ActorId);
            body.U8(peerType);
            body.U32(1);
            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = 8,
                Body = body.Raw(),
            };
            services.Town.Send(inv.Source, notice, inv.SourceCharacter);
            return 0;
        }
    }

    internal bool TryGetSnapshot(TownPresence.Connection? player, out Session? session, out bool isEnchanter)
    {
        session = null;
        isEnchanter = false;
        if (player is null)
            return false;

        lock (_mutex)
        {
            Session? found = FindLocked(player);
            if (found is null)
                return false;

            session = found;
            isEnchanter = ReferenceEquals(found.Enchanter, player);
            return true;
        }
    }

    internal byte PutItemOrGold(
        GameServices services,
        TownPresence.Connection? actor,
        ReadOnlySpan<byte> body)
    {
        if (actor is null || body.IsEmpty || services.Pvf is null)
            return 19;

        byte opKind = body[0];
        lock (_mutex)
        {
            Session? session = FindLocked(actor);
            if (session is null || !ValidSession(services, session))
            {
                if (session is not null)
                    CloseLocked(services, session, sendCancelNotice: true);
                return 19;
            }

            bool isEnchanter = ReferenceEquals(session.Enchanter, actor);
            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            // opKind == 0：客户输入手续费金币（5B: U8(0) + U32 goldFee -> 下行 NOTI 169 U8(2) + U32 goldFee）
            if (opKind == 0)
            {
                if (isEnchanter || !RequestPackets.ExpertRequestLength(body, 5))
                    return 19;

                uint goldFee = RequestPackets.ExpertRequestDword(body, 1);
                if (goldFee > int.MaxValue ||
                    !services.Characters.Get(session.CustomerAccount, session.CustomerSlot, out CharacterRecord custRec) ||
                    !services.Characters.Get(session.EnchanterAccount, session.EnchanterSlot, out CharacterRecord enchRec))
                {
                    return 19;
                }
                if (custRec.Gold < goldFee)
                    return 21;

                uint maxGold = (uint)int.MaxValue;
                if (GoldLimitRules.ReadGoldLimits(services.Pvf.ReadText("etc/goldlimitbylevel.etc"), out uint[] limits) &&
                    enchRec.Level < limits.Length &&
                    limits[enchRec.Level] > 0)
                {
                    maxGold = Math.Min(maxGold, limits[enchRec.Level]);
                }
                if (goldFee > 0 && (ulong)enchRec.Gold + goldFee > maxGold)
                    return 10;

                session.GoldFee = goldFee;
                session.Proposed = false;

                var notiBody = new ByteBuffer(5);
                notiBody.U8(2);
                notiBody.U32(goldFee);
                services.Town.Send(
                    session.Enchanter,
                    new WireFrame { Type = 0, ProtocolId = (ushort)ServerNotification.PUT_ITEM_FOR_ENCHANT, Body = notiBody.Raw() },
                    session.EnchanterCharacter);
                return 0;
            }

            // opKind == 1：客户放入待附魔装备（4B: U8(1) + U8 space + U16 slot -> 下行 NOTI 169 U8(0) + U32 itemKey）
            if (opKind == 1)
            {
                if (isEnchanter || !RequestPackets.ExpertRequestLength(body, 4))
                    return 19;

                byte space = body[1];
                ushort slot = RequestPackets.ExpertRequestWord(body, 2);
                if (space != 0 && space != 3)
                    return 19;

                List<CharacterItem> custItems = services.Characters.ListItems(session.CustomerCharacter);
                CharacterItem? found = null;
                for (int i = 0; i < custItems.Count; i++)
                {
                    if (custItems[i].Space == space && custItems[i].SlotIndex == slot)
                    {
                        found = custItems[i];
                        break;
                    }
                }
                if (found is null || found.ItemCount == 0 || found.CreatureUid != 0)
                    return 19;

                var locks = new List<ItemLockState>();
                if (services.Characters.ListItemLocks(session.CustomerCharacter, locks))
                {
                    foreach (ItemLockState lk in locks)
                    {
                        if (lk.State != 0 && lk.Space == space && lk.Slot == slot)
                            return 23;
                    }
                }

                if (!services.EquipmentList.TryGetValue(found.ItemKey, out string? eqPath))
                    return 23;

                ItemDefinition def = services.ResolveItemDefinition(found.ItemKey);
                EquipmentRule eqRule = EquipmentRules.ReadEquipmentRule(services.Pvf.ReadText("equipment/" + eqPath));
                bool slotAllowed = space == 0
                    ? (PvfScriptHelpers.FitsMainBagSlot(def, found.SlotIndex) || found.SlotIndex is >= 3 and <= 8)
                    : (slot <= 22 && eqRule.Slot == slot);
                if (!def.Valid || def.Stackable || !slotAllowed || !eqRule.Valid)
                    return 23;

                session.HasEquipment = true;
                session.EquipSpace = space;
                session.EquipSlot = slot;
                session.EquipItemKey = found.ItemKey;
                session.Proposed = false;

                var notiBody = new ByteBuffer(5);
                notiBody.U8(0);
                notiBody.U32(found.ItemKey);
                services.Town.Send(
                    session.Enchanter,
                    new WireFrame { Type = 0, ProtocolId = (ushort)ServerNotification.PUT_ITEM_FOR_ENCHANT, Body = notiBody.Raw() },
                    session.EnchanterCharacter);
                return 0;
            }

            // opKind == 2：放卡方放入附魔卡片（4B: U8(2) + U8 space(0) + U16 slot -> 下行 NOTI 169 U8(1) + U32 cardId）
            if (opKind == 2)
            {
                if (isEnchanter != session.EnchanterProvidesCard || !RequestPackets.ExpertRequestLength(body, 4))
                    return 19;

                byte space = body[1];
                ushort slot = RequestPackets.ExpertRequestWord(body, 2);
                if (space != 0 || slot < 3 || slot > 231)
                    return 19;

                long cardOwnerChar = session.EnchanterProvidesCard ? session.EnchanterCharacter : session.CustomerCharacter;
                List<CharacterItem> ownerItems = services.Characters.ListItems(cardOwnerChar);
                CharacterItem? card = null;
                for (int i = 0; i < ownerItems.Count; i++)
                {
                    if (ownerItems[i].Space == 0 && ownerItems[i].SlotIndex == slot)
                    {
                        card = ownerItems[i];
                        break;
                    }
                }
                if (card is null || card.ItemCount == 0 ||
                    !services.StackableList.TryGetValue(card.ItemKey, out string? cardPath))
                {
                    return 19;
                }

                var locks = new List<ItemLockState>();
                if (services.Characters.ListItemLocks(cardOwnerChar, locks))
                {
                    foreach (ItemLockState lk in locks)
                    {
                        if (lk.State != 0 && lk.Space == 0 && lk.Slot == slot)
                            return 23;
                    }
                }

                string cardText = services.Pvf.ReadText("stackable/" + cardPath);
                if (!cardText.Contains("[enchant]", StringComparison.Ordinal))
                    return 23;

                session.HasCard = true;
                session.CardSpace = 0;
                session.CardSlot = slot;
                session.CardItemKey = card.ItemKey;
                session.Proposed = false;

                TownPresence.Connection? otherConn = isEnchanter ? session.Customer : session.Enchanter;
                long otherChar = isEnchanter ? session.CustomerCharacter : session.EnchanterCharacter;
                var notiBody = new ByteBuffer(5);
                notiBody.U8(1);
                notiBody.U32(card.ItemKey);
                services.Town.Send(
                    otherConn,
                    new WireFrame { Type = 0, ProtocolId = (ushort)ServerNotification.PUT_ITEM_FOR_ENCHANT, Body = notiBody.Raw() },
                    otherChar);
                return 0;
            }

            return 19;
        }
    }

    internal byte ProposeEnchant(GameServices services, TownPresence.Connection? actor, uint requestedRecipeOrCard)
    {
        if (actor is null || services.Pvf is null)
            return 19;

        lock (_mutex)
        {
            Session? session = FindLocked(actor);
            if (session is null || !ReferenceEquals(session.Enchanter, actor) || !ValidSession(services, session))
            {
                if (session is not null)
                    CloseLocked(services, session, sendCancelNotice: true);
                return 19;
            }

            if (!session.HasEquipment ||
                !services.Characters.Get(session.EnchanterAccount, session.EnchanterSlot, out CharacterRecord enchRec) ||
                enchRec.ExpertJob != 1 ||
                !services.ExpertProduction.TryGetValue(1, out ExpertProductionRules? rules))
            {
                return 19;
            }

            uint cardItemId = session.HasCard ? session.CardItemKey : 0u;
            ExpertRecipeEntry? recipeEntry = rules.FindRecipe(requestedRecipeOrCard);
            if (cardItemId == 0 && session.EnchanterProvidesCard)
            {
                cardItemId = recipeEntry?.RelatedItem ?? requestedRecipeOrCard;
            }
            if (cardItemId == 0 ||
                (session.HasCard &&
                 requestedRecipeOrCard != cardItemId &&
                 (recipeEntry is null || recipeEntry.RelatedItem != cardItemId)))
            {
                return 19;
            }

            if (!BuildMutualEnchantPlan(
                    services,
                    rules,
                    enchRec,
                    session.EnchanterProvidesCard,
                    session.EquipItemKey,
                    cardItemId,
                    out ExpertCompoundRate? rate,
                    out _,
                    out byte planError) ||
                rate is null)
            {
                return planError != 0 ? planError : (byte)19;
            }

            session.Proposed = true;
            session.ProposedCardId = cardItemId;
            session.ProposedRate = (ushort)rate.Percent;

            var notiBody = new ByteBuffer(8);
            notiBody.U8(1);
            notiBody.U16(session.ProposedRate);
            notiBody.U8(1);
            notiBody.U32(cardItemId);
            services.Town.Send(
                session.Customer,
                new WireFrame { Type = 0, ProtocolId = (ushort)ServerNotification.TRY_ENCHANT, Body = notiBody.Raw() },
                session.CustomerCharacter);
            return 0;
        }
    }

    internal byte AgreeOrCancel(
        GameServices services,
        TownPresence.Connection? actor,
        byte agreeCode,
        out bool shouldSendAgreeReply,
        out byte[] agreeReplyBody,
        out bool customerEquipChangedInWearSlot)
    {
        shouldSendAgreeReply = false;
        agreeReplyBody = [];
        customerEquipChangedInWearSlot = false;

        if (actor is null)
            return 19;

        lock (_mutex)
        {
            Session? session = FindLocked(actor);
            if (session is null)
                return 19;

            if (agreeCode == 2)
            {
                CloseLocked(services, session, sendCancelNotice: true);
                return 0;
            }

            if (!ReferenceEquals(session.Customer, actor))
                return 19;

            if (agreeCode == 0)
            {
                CloseLocked(services, session, sendCancelNotice: true);
                shouldSendAgreeReply = true;
                agreeReplyBody = [0, 17];
                return 0;
            }

            if (agreeCode != 1 || !session.Proposed || !ValidSession(services, session) || services.Pvf is null)
            {
                CloseLocked(services, session, sendCancelNotice: true);
                shouldSendAgreeReply = true;
                agreeReplyBody = [0, 19];
                return 19;
            }

            if (!services.Characters.Get(session.EnchanterAccount, session.EnchanterSlot, out CharacterRecord enchRec) ||
                !services.Characters.Get(session.CustomerAccount, session.CustomerSlot, out CharacterRecord custRec) ||
                enchRec.ExpertJob != 1 ||
                !services.ExpertProduction.TryGetValue(1, out ExpertProductionRules? rules))
            {
                CloseLocked(services, session, sendCancelNotice: true);
                shouldSendAgreeReply = true;
                agreeReplyBody = [0, 19];
                return 19;
            }

            uint cardItemId = session.ProposedCardId;
            if (!BuildMutualEnchantPlan(
                    services,
                    rules,
                    enchRec,
                    session.EnchanterProvidesCard,
                    session.EquipItemKey,
                    cardItemId,
                    out ExpertCompoundRate? rate,
                    out List<EntryItemCost> enchMaterials,
                    out byte planErr) ||
                rate is null)
            {
                CloseLocked(services, session, sendCancelNotice: true);
                shouldSendAgreeReply = true;
                agreeReplyBody = [0, planErr != 0 ? planErr : (byte)19];
                return 19;
            }

            List<CharacterItem> custItems = services.Characters.ListItems(session.CustomerCharacter);
            CharacterItem? targetEquip = null;
            CharacterItem? custCardItem = null;
            for (int i = 0; i < custItems.Count; i++)
            {
                CharacterItem row = custItems[i];
                if (targetEquip is null &&
                    row.Space == session.EquipSpace &&
                    row.SlotIndex == session.EquipSlot &&
                    row.ItemKey == session.EquipItemKey)
                {
                    targetEquip = row;
                }
                if (!session.EnchanterProvidesCard &&
                    custCardItem is null &&
                    row.Space == session.CardSpace &&
                    row.SlotIndex == session.CardSlot &&
                    row.ItemKey == cardItemId)
                {
                    custCardItem = row;
                }
            }

            if (targetEquip is null || (!session.EnchanterProvidesCard && custCardItem is null))
            {
                CloseLocked(services, session, sendCancelNotice: true);
                shouldSendAgreeReply = true;
                agreeReplyBody = [0, 19];
                return 19;
            }

            bool enchantSucceeded = (uint)Random.Shared.Next(100) < rate.Percent;
            uint prevLevel = rules.LevelAt(enchRec.ExpertExperience);
            uint maxExp = rules.ExperienceUpperBounds[^1];
            var expertTrade = new ExpertTrade
            {
                Job = 1,
                Enchant = true,
                DirectCardEnchant = true,
                Revision = enchRec.ExpertRevision,
                PreviousExperience = enchRec.ExpertExperience,
                ExperienceCap = maxExp,
                Experience = Math.Min(enchRec.ExpertExperience, maxExp),
            };

            if (enchantSucceeded)
            {
                ulong nextExp = (ulong)enchRec.ExpertExperience +
                                (uint)Random.Shared.NextInt64(rate.MinimumExperience, (long)rate.MaximumExperience + 1L);
                expertTrade.Experience = (uint)Math.Min(nextExp, (ulong)maxExp);
                uint nextLevel = rules.LevelAt(expertTrade.Experience);
                if (nextLevel != prevLevel && nextLevel <= byte.MaxValue)
                {
                    ushort skillKey = CharacterGrowthAndSkillRules.CareerSkillKey(enchRec.Job, 1);
                    if (services.ExpertSkills.TryGetValue(skillKey, out List<CharacterSkill>? foundSkills))
                    {
                        expertTrade.Skills = new List<CharacterSkill>(foundSkills.Count);
                        for (int i = 0; i < foundSkills.Count; i++)
                        {
                            CharacterSkill s = foundSkills[i];
                            s.Level = (byte)nextLevel;
                            expertTrade.Skills.Add(s);
                        }
                    }
                }
            }

            uint maxEnchanterGold = (uint)int.MaxValue;
            if (GoldLimitRules.ReadGoldLimits(services.Pvf.ReadText("etc/goldlimitbylevel.etc"), out uint[] goldLimits) &&
                enchRec.Level < goldLimits.Length &&
                goldLimits[enchRec.Level] > 0)
            {
                maxEnchanterGold = Math.Min(maxEnchanterGold, goldLimits[enchRec.Level]);
            }

            var enchanterConsumed = new List<CharacterItem>();
            var customerConsumed = new List<CharacterItem>();
            byte txError = services.Characters.ExecuteMutualEnchant(
                session.EnchanterAccount,
                session.EnchanterCharacter,
                expertTrade,
                enchMaterials,
                maxEnchanterGold,
                session.CustomerAccount,
                session.CustomerCharacter,
                targetEquip,
                custCardItem,
                session.GoldFee,
                enchantSucceeded ? cardItemId : 0u,
                enchanterConsumed,
                customerConsumed,
                out uint newEnchanterGold,
                out uint newCustomerGold);

            CloseLocked(services, session, sendCancelNotice: false);
            shouldSendAgreeReply = true;

            if (txError != 0)
            {
                agreeReplyBody = [0, txError];
                var cancel = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CANCEL_ENCHANT,
                    Body = [],
                };
                services.Town.Send(session.Enchanter, cancel, session.EnchanterCharacter);
                return txError;
            }

            agreeReplyBody = [1, enchantSucceeded ? (byte)1 : (byte)0];

            // 1) 向客户同步最新背包/穿戴栏与金币槽
            List<CharacterItem> updatedCustItems = services.Characters.ListItems(session.CustomerCharacter);
            var custMainUpdates = new List<CharacterItem>
            {
                new() { Space = 0, SlotIndex = 0, ItemKey = 0, ItemCount = newCustomerGold },
            };
            var custWearUpdates = new List<CharacterItem>();

            CharacterItem? refreshedEquip = null;
            for (int i = 0; i < updatedCustItems.Count; i++)
            {
                if (updatedCustItems[i].Space == session.EquipSpace && updatedCustItems[i].SlotIndex == session.EquipSlot)
                {
                    refreshedEquip = updatedCustItems[i];
                    break;
                }
            }
            if (refreshedEquip is not null)
            {
                if (session.EquipSpace == 0)
                    custMainUpdates.Add(refreshedEquip);
                else if (session.EquipSpace == 3)
                {
                    custWearUpdates.Add(refreshedEquip);
                    customerEquipChangedInWearSlot = enchantSucceeded;
                }
            }

            if (!session.EnchanterProvidesCard)
            {
                CharacterItem? refreshedCard = null;
                for (int i = 0; i < updatedCustItems.Count; i++)
                {
                    if (updatedCustItems[i].Space == 0 && updatedCustItems[i].SlotIndex == session.CardSlot)
                    {
                        refreshedCard = updatedCustItems[i];
                        break;
                    }
                }
                custMainUpdates.Add(refreshedCard ?? new CharacterItem
                {
                    Space = 0,
                    SlotIndex = session.CardSlot,
                    ItemKey = uint.MaxValue,
                    ItemCount = 0,
                });
            }

            services.Town.Send(
                session.Customer,
                new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, custMainUpdates, 0, includeCargoCapacity: false),
                },
                session.CustomerCharacter);

            if (custWearUpdates.Count > 0)
            {
                services.Town.Send(
                    session.Customer,
                    new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                        Body = InventoryPackets.BuildInventorySync(3, custWearUpdates, 0, includeCargoCapacity: false),
                    },
                    session.CustomerCharacter);
            }

            // 2) 向附魔师发送 CMD 179 Reply (12 + 7 * N 字节) 并同步背包与熟练度
            List<CharacterItem> updatedEnchItems = services.Characters.ListItems(session.EnchanterCharacter);
            var enchSlots = new List<(byte Space, ushort Slot, uint Remaining)>(enchanterConsumed.Count);
            var enchBagUpdates = new List<CharacterItem>
            {
                new() { Space = 0, SlotIndex = 0, ItemKey = 0, ItemCount = newEnchanterGold },
            };
            var seenSlots = new HashSet<(byte, uint)>();
            foreach (CharacterItem c in enchanterConsumed)
            {
                if (!seenSlots.Add((c.Space, c.SlotIndex)))
                    continue;

                CharacterItem? remainingRow = null;
                for (int i = 0; i < updatedEnchItems.Count; i++)
                {
                    if (updatedEnchItems[i].Space == c.Space && updatedEnchItems[i].SlotIndex == c.SlotIndex)
                    {
                        remainingRow = updatedEnchItems[i];
                        break;
                    }
                }
                uint remainCount = remainingRow?.ItemCount ?? 0u;
                enchSlots.Add((c.Space, (ushort)c.SlotIndex, remainCount));
                enchBagUpdates.Add(remainingRow ?? new CharacterItem
                {
                    Space = c.Space,
                    SlotIndex = c.SlotIndex,
                    ItemKey = uint.MaxValue,
                    ItemCount = 0,
                });
            }

            var enchReplyBuf = new ByteBuffer(12 + enchSlots.Count * 7);
            enchReplyBuf.U8(1);
            enchReplyBuf.U8(1);
            enchReplyBuf.U8(enchantSucceeded ? (byte)1 : (byte)0);
            enchReplyBuf.U32(expertTrade.Experience);
            enchReplyBuf.U32(newEnchanterGold);
            enchReplyBuf.U8((byte)enchSlots.Count);
            foreach (var s in enchSlots)
            {
                enchReplyBuf.U8(s.Space);
                enchReplyBuf.U16(s.Slot);
                enchReplyBuf.U32(s.Remaining);
            }

            services.Town.Send(
                session.Enchanter,
                new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.TRY_ENCHANT,
                    Body = enchReplyBuf.Raw(),
                },
                session.EnchanterCharacter);

            services.Town.Send(
                session.Enchanter,
                new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, enchBagUpdates, 0, includeCargoCapacity: false),
                },
                session.EnchanterCharacter);

            if (session.Enchanter is not null)
                session.Enchanter.DisjointUpdated = true;

            return 0;
        }
    }

    private static bool BuildMutualEnchantPlan(
        GameServices services,
        ExpertProductionRules rules,
        CharacterRecord enchanter,
        bool enchanterProvidesCard,
        uint equipItemKey,
        uint cardItemId,
        out ExpertCompoundRate? rate,
        out List<EntryItemCost> enchanterMaterials,
        out byte error)
    {
        rate = null;
        enchanterMaterials = [];
        error = 19;

        if (services.Pvf is null ||
            !services.StackableList.TryGetValue(cardItemId, out string? cardPath) ||
            !services.EquipmentList.TryGetValue(equipItemKey, out string? equipPath))
        {
            return false;
        }

        string cardText = services.Pvf.ReadText("stackable/" + cardPath);
        if (!cardText.Contains("[enchant]", StringComparison.Ordinal))
        {
            error = 23;
            return false;
        }

        EquipmentRule eqRule = EquipmentRules.ReadEquipmentRule(services.Pvf.ReadText("equipment/" + equipPath));
        if (!eqRule.Valid || !EquipmentRules.CardAllowsEquipment(cardText, eqRule.Type))
        {
            error = 23;
            return false;
        }

        ExpertRecipeEntry? related = rules.FindRecipeByRelatedItem(cardItemId);
        uint requiredExpertLevel = related?.Level ?? 1u;
        uint currentLevel = rules.LevelAt(enchanter.ExpertExperience);
        if (currentLevel == 0 || requiredExpertLevel > currentLevel + 2)
        {
            error = 19;
            return false;
        }

        rate = rules.RateAt((int)requiredExpertLevel - (int)currentLevel);
        if (rate is null)
            return false;

        List<CharacterItem> enchItems = services.Characters.ListItems(enchanter.CharacterId);
        var recipe = new ExpertRecipe();
        if (related is not null &&
            services.StackableList.TryGetValue(related.Recipe, out string? relPath) &&
            ExpertJobRules.ReadExpertRecipe(services.Pvf.ReadText("stackable/" + relPath), out ExpertRecipe relRecipe) &&
            relRecipe.Products.Count == 0)
        {
            bool hasAux = true;
            foreach (var mat in relRecipe.Materials)
            {
                if (!enchanterProvidesCard && mat.Id == cardItemId)
                    continue;
                ulong owned = 0;
                foreach (CharacterItem inv in enchItems)
                {
                    if (inv.Space == 0 && inv.SlotIndex >= 3 && inv.ItemKey == mat.Id)
                        owned += inv.ItemCount;
                }
                if (owned < mat.Amount)
                {
                    hasAux = false;
                    break;
                }
            }

            if (hasAux)
                recipe = relRecipe;
            else if (enchanterProvidesCard)
                recipe.Materials.Add((cardItemId, 1u));
        }
        else if (enchanterProvidesCard)
        {
            recipe.Materials.Add((cardItemId, 1u));
        }

        foreach (var mat in recipe.Materials)
        {
            if (!enchanterProvidesCard && mat.Id == cardItemId)
                continue;

            ulong owned = 0;
            foreach (CharacterItem inv in enchItems)
            {
                if (inv.Space == 0 && inv.SlotIndex >= 3 && inv.ItemKey == mat.Id)
                    owned += inv.ItemCount;
            }
            if (owned < mat.Amount)
            {
                error = 21;
                return false;
            }

            enchanterMaterials.Add(new EntryItemCost
            {
                Item = mat.Id,
                Count = mat.Amount,
                Consume = true,
            });
        }

        if (enchanterProvidesCard)
        {
            bool hasCardInList = false;
            foreach (EntryItemCost c in enchanterMaterials)
            {
                if (c.Item == cardItemId)
                {
                    hasCardInList = true;
                    break;
                }
            }
            if (!hasCardInList)
            {
                ulong owned = 0;
                foreach (CharacterItem inv in enchItems)
                {
                    if (inv.Space == 0 && inv.SlotIndex >= 3 && inv.ItemKey == cardItemId)
                        owned += inv.ItemCount;
                }
                if (owned < 1)
                {
                    error = 21;
                    return false;
                }
                enchanterMaterials.Add(new EntryItemCost
                {
                    Item = cardItemId,
                    Count = 1,
                    Consume = true,
                });
            }
        }

        error = 0;
        return true;
    }
}
