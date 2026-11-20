// Client38 validation router. Opcode and body compatibility are still under real-client validation.
// Do not treat the older V34 CSV or synthetic replay tests as proof of current client behavior.
// Measured requests include compact roster8, select4, scene-ready120 and tutorial dungeon7115.
using System.Net;
using System.Text;
using DnfServer.Game;
using DnfServer.Game.Characters;
using DnfServer.Game.Dungeon;
using DnfServer.Game.Guild;
using DnfServer.Game.Items;
using DnfServer.Game.Party;
using DnfServer.Game.Quests;
using DnfServer.Game.Raid;
using DnfServer.Game.Shop;
using DnfServer.Game.Skills;
using DnfServer.Game.Town;
using DnfServer.Infrastructure;
using DnfServer.Protocol;
using DnfServer.Protocol.S4;

namespace DnfServer.Host;

public sealed class S4GamePacketRouter
{
    private const string ExpectedMid = "10000001";

    private readonly GameSession _session;
    private readonly AccountStore _accounts;
    private readonly CharacterStore _characters;
    private readonly QuestStore _quests;
    private readonly SkillStore _skills;
    private readonly SubProfessionStore _subProfs;
    private readonly CombatService _combat;
    private readonly DropService _drops;
    private readonly EnhancementService _enhance;
    private readonly TownRoomRegistry _rooms;
    private readonly PartyManager _parties;
    private readonly CashShopStore _shop;
    private readonly GuildStore _guilds;

    public S4GamePacketRouter(GameSession session, AccountStore accounts, CharacterStore characters, QuestStore quests, SkillStore skills, SubProfessionStore subProfs, CombatService combat, DropService drops, EnhancementService enhance, TownRoomRegistry rooms, PartyManager parties, CashShopStore shop, GuildStore guilds)
    {
        _session = session;
        _accounts = accounts;
        _characters = characters;
        _quests = quests;
        _skills = skills;
        _subProfs = subProfs;
        _combat = combat;
        _drops = drops;
        _enhance = enhance;
        _rooms = rooms;
        _parties = parties;
        _shop = shop;
        _guilds = guilds;
    }

    // Handle one decoded client packet. Returns the replies to send,
    // in order (empty = no reply).
    public IReadOnlyList<GameReply> Handle(ushort opcode, byte[] body)
    {
        LogPacket(opcode, body);
        switch (opcode)
        {            case 3: // Measured client end-game request; acknowledge before client shutdown.
                if (body.Length != 0 && body.AsSpan().IndexOfAnyExcept((byte)0) >= 0)
                    return new[] { new GameReply(3, 1, new byte[] { 0, 3, 0 }) };
                Console.WriteLine($"[s4] session={_session.Id} end-game acknowledged");
                return new[] { new GameReply(3, 1, new byte[] { 1 }) };
            case 1436:
            case 1430: return HandleAdventureName(opcode, body);

            case S4Opcodes.ChannelList: // op1554 prelogin
                return HandlePrelogin(body);
            case S4Opcodes.Login: // op1 C2S LOGIN
                return HandleLogin(body);
            case S4Opcodes.SetUdpIpPort: // op2 SET_UDP_IP_PORT -- parse + store, no reply
                return HandleSetUdpIpPort(body);
            case S4Opcodes.CreateCharacter: // op5 CREATE_CHARACTER (S4 body: job + name + 12B tail)
                return HandleCreateCharacter(body);
            case S4Opcodes.CheckDoubleCharacterName: // op693 name check (CSV cmd 693)
            case S4Opcodes.CheckCharacterName684: // op684 name check (Codex tree; CSV disagrees -- see S4Opcodes)
                return HandleNameCheck(opcode, body);
            case S4Opcodes.GetUserInfo: // op8 character list / user info
                return HandleUserInfo(body);
            case S4Opcodes.SelectCharacter: // op4 select character -> town entry
                return HandleCharacterSelect(body);
            case 120: // S4 op120 REQUEST_BLACKLIST (CSV) -- NOT scene-ready.
                // The client sends it once to check the blacklist; it does not
                // accept noti 124 from it. Log only, no reply. Only op37
                // (FINISH_LOADING) triggers HandleFinishLoading.
                Console.WriteLine($"[s4] session={_session.Id} op120 request blacklist ({body.Length}B); request received");
                return Array.Empty<GameReply>();
            case S4Opcodes.FinishLoading: // op37 finish loading -> noti 124
                return HandleFinishLoading(body);
            case S4Opcodes.EnterSelectDungeon: // op15 enter dungeon selection
                return HandleEnterSelectDungeon(body);
            case S4Opcodes.SelectDungeon: // op16 select dungeon -> StartMap
                return HandleSelectDungeon(body);
            case S4Opcodes.VeryDifficultHellParty: // op1043 hell-party/abyss select -> arm hell mode, no reply
                return HandleVeryDifficultHellParty(body);
            case S4Opcodes.MoveMap: // op45 C2S MOVE_MAP -> next room's StartMap
                return HandleMoveMap(body);
            case S4Opcodes.BackToVillage: // op132 BACK_2_VILLAGE -> return to town
                return HandleBackToVillage(body);
            case S4Opcodes.CreateRaid: // op665 CREATE_RAID -> raid group (solo for now)
                return HandleCreateRaid(body);
            case S4Opcodes.LeaveRaid: // op666 LEAVE_RAID -> leave group (+ town return if in raid dungeon)
                return HandleLeaveRaid(body);
            case S4Opcodes.StartRaid: // op667 START_RAID -> raid dungeon StartMap (Boss)
                return HandleStartRaid(body);
            case S4Opcodes.RaidMonsterHp: // op696 RAID_MONSTER_HP -> Boss HP query
                return HandleRaidMonsterHp(body);
            case S4Opcodes.SelectRaidRewardCard: // op661 SELECT_RAID_REWARD_CARD -> pick a reward card -> op661 ack + noti 14
                return HandleSelectRaidRewardCard(body);
            case S4Opcodes.ChangeTutorialFlag: // op143 C2S tutorial flag (6B) -- log only
                Console.WriteLine($"[s4] session={_session.Id} op143 tutorial flag ({body.Length}B); request received");
                return _session.SelectedCharacter != null && body.Length >= 6 ? new[] { new GameReply(opcode, 1, new byte[]{1}) } : Array.Empty<GameReply>();
            case S4Opcodes.IncreaseStatus: // op30 C2S -- never observed; log only
                Console.WriteLine($"[s4] session={_session.Id} op30 C2S ({body.Length}B); request received");
                return Array.Empty<GameReply>();
            case S4Opcodes.DprotoCallback: // op1270 sync ping -- drains one room notice
            case S4Opcodes.Sync1715: // op1715 sync ping -- drains one room notice
                return HandleDungeonSync(opcode, body);
            case S4Opcodes.State1930: // op1930 state/movement sync -- parse header, log, NO reply
                return HandleState1930(body);
            case S4Opcodes.SetUserArea: // op36 C2S SET_USER_AREA (21B) -- log only, no reply
                return HandleSetUserArea(body);
            case S4Opcodes.UseSkill: // op38 C2S USE_SKILL (15B) -> damage + DIE_MONSTER (+ drops)
                return HandleUseSkill(body);
            case S4Opcodes.GetItem: // op43 C2S GET_ITEM (4B groundId) -> noti 39 + noti 14
                return HandleGetItem(body);
            case S4Opcodes.BuySkill: // op29 BUY_SKILL -> ack op29
                return HandleBuySkill(body);
            case S4Opcodes.UpgradeItem: // op80 UPGRADE_ITEM (Kelly reinforcement) -> op80 result + noti 14
                return HandleUpgradeItem(body);
            case S4Opcodes.InvestItemAmplifyOption: // op205 INVEST_ITEM_AMPLIFY_OPTION (amplification) -> op205 result + noti 14
                return HandleAmplify(body);
            case S4Opcodes.InstantReinforce: // op562 REQUEST_INSTANT_REINFORCE -- no layout defined anywhere; log only
                Console.WriteLine($"[s4] session={_session.Id} op562 request-instant-reinforce ({body.Length}B); request received");
                return Array.Empty<GameReply>();
            case S4Opcodes.RequestCharacSkillInfo: // op485 REQUEST_CHARAC_SKILL_INFO -- log only (noti 19 SKILLINFO not built yet)
                Console.WriteLine($"[s4] session={_session.Id} op485 request-charac-skill-info ({body.Length}B); request received");
                return Array.Empty<GameReply>();
            case S4Opcodes.SetPartyInfo: // op12 SET_PARTY_INFO -- create party -> noti 9
                return HandleSetPartyInfo(body);
            case S4Opcodes.LeaveParty: // op13 LEAVE_PARTY -> noti 9 (empty to leaver, updated to the rest)
                return HandleLeaveParty(body);
            case S4Opcodes.WalkoutPartyMember: // op14 WALKOUT_PARTY_MEMBER -- leader kicks a member -> noti 9
                return HandleWalkoutPartyMember(body);
            case S4Opcodes.EntryIntoParty: // op706 ENTRY_INTO_PARTY -- leader invites -> noti 658 to the invitee
                return HandleEntryIntoParty(body);
            case S4Opcodes.EntryIntoPartyFinish: // op707 ENTRY_INTO_PARTY_FINISH -- invitee accepts -> noti 9 + noti 659
                return HandleEntryIntoPartyFinish(body);
            case S4Opcodes.Cera: // op63 CERA (0B) -> noti 53 balance
                return HandleCera();
            case S4Opcodes.BuyCerashopItem: // op64 BUY_CERASHOP_ITEM (8B) -> noti 53 + noti 14 + noti 316
                return HandleBuyCerashopItem(body);
            case S4Opcodes.BuyCerashopLimitItem: // op252 BUY_CERASHOP_LIMIT_ITEM (8B) -> same buy flow as op64, incl. limit check (step 2)
                return HandleBuyCerashopLimitItem(body);
            case S4Opcodes.CashInventory: // op363 CASH_INVENTORY -> noti 316 purchase history
                return HandleCashInventory();
            case S4Opcodes.CheckShopEntrance: // op876 CHECK_SHOP_ENTRANCE (0B) -> opcode-876 catalog reply
                return HandleCheckShopEntrance();
            case S4Opcodes.PickupCeraItem: // op362 PICKUP_CERA_ITEM -- log only (items go straight to the bag)
                Console.WriteLine($"[s4] session={_session.Id} op362 pickup-cera-item ({body.Length}B); request received (items go straight to the bag)");
                return Array.Empty<GameReply>();
            case S4Opcodes.GenCeraticket: // op65 GEN_CERATICKET -- log only (step 1)
            case S4Opcodes.RefundCeraItem: // op361 REFUND_CERA_ITEM -- log only (step 1)
            case S4Opcodes.ShopPurchaseCount: // op716 SHOP_PURCHASE_COUNT -- log only (step 1)
                Console.WriteLine($"[s4] session={_session.Id} op{opcode} shop ({body.Length}B); request received");
                return Array.Empty<GameReply>();
            case S4Opcodes.CheckGuildNameDouble: // op156 CHECK_GUILD_NAME_DOUBLE -> same-opcode ack
                return HandleCheckGuildNameDouble(body);
            case S4Opcodes.RequestGuildCreatePermit: // op740 REQUEST_GUILD_CREATE_PERMIT -> noti 71 + noti 70
                return HandleRequestGuildCreatePermit(body);
            case S4Opcodes.RequestJoinGuild: // op348 REQUEST_JOIN_GUILD -> noti 58 + noti 70 + noti 127 (direct join, step 1)
                return HandleRequestJoinGuild(body);
            case S4Opcodes.GuildAllMemberList: // op140 GUILD_ALL_MEMBER_LIST (measured 4B [u32 guildId], 0 = my guild) -> noti 127 + noti 70
            case S4Opcodes.GuildMemberList: // op67 GUILD_MEMER_LIST -- alias of op140
                return HandleGuildMemberList(body);
            case S4Opcodes.GuildInfo: // op74 GUILD_INFO -> noti 70 (own guild)
                return HandleGuildInfo();
            case S4Opcodes.RequestGuildSecede: // op153 REQ_GUILD_SECEDE -> noti 59 (+ noti 61 when the master disbands)
                return HandleRequestGuildSecede();
            case S4Opcodes.OpenGuildCreateWindow: // op158 OPEN_GUILD_CREATE_WINDOW -- log only (step 1)
                Console.WriteLine($"[s4] session={_session.Id} op158 open-guild-create-window ({body.Length}B); request received");
                return Array.Empty<GameReply>();
            case S4Opcodes.AcceptQuest: // op31 ACCEPT_QUEST (4B) -> refreshed op21
                return HandleAcceptQuest(body);
            case S4Opcodes.GiveUpQuest: // op32 GIVEUP_QUEST (4B) -> refreshed op21
                return HandleGiveUpQuest(body);
            case S4Opcodes.SetQuestTrigger: // op33 SET_QUEST_TRIGGER (body unknown) -- log only
                Console.WriteLine($"[s4] session={_session.Id} op33 set-quest-trigger ({body.Length}B); request received");
                return Array.Empty<GameReply>();
            case S4Opcodes.FinishQuest: // op34 FINISH_QUEST (4B) -> refreshed op21
                return HandleFinishQuest(body);
            default:
                Console.WriteLine($"[s4] session={_session.Id} unhandled opcode {opcode}; ignored");
                return Array.Empty<GameReply>();
        }
    }

    // Packet log for S4 calibration: opcode, body length, first 16 body
    // bytes in hex. Total frame length is body length + 13 (C2S header).
    private void LogPacket(ushort opcode, byte[] body)
    {
        int n = Math.Min(16, body.Length);
        string hex = n > 0 ? Convert.ToHexString(body, 0, n) : "(empty)";
        Console.WriteLine($"[s4] session={_session.Id} RX opcode={opcode} body={body.Length}B first16={hex}");
    }

    private IReadOnlyList<GameReply> HandlePrelogin(byte[] body)
    {
        if (_session.PreloginAccepted)
            throw new InvalidDataException("Duplicate prelogin request.");
        (string mid, byte webSite) = Prelogin.Parse(body);
        _session.PreloginMid = mid;
        _session.PreloginAccepted = true;
        Console.WriteLine($"[s4] session={_session.Id} prelogin mid={mid} website={webSite}");
        return new[] { new GameReply(S4Opcodes.ChannelList, 1, new byte[1] { 1 }) };
    }

    private IReadOnlyList<GameReply> HandleLogin(byte[] body)
    {
        LoginRequest login = LoginRequest.Parse(body);
        Console.WriteLine($"[s4] session={_session.Id} login mid={login.MidText} version={login.VersionFront}/{login.VersionBack}/{login.PackedVersion} group={login.ServerGroup}");
        Account account = ResolveAccount(login.MidText);
        _session.Account = account;
        _session.LoginAt = DateTimeOffset.UtcNow;
        Console.WriteLine($"[s4] session={_session.Id} login admitted accountId={account.Id} mid={account.Mid}");
        uint wireAccount = uint.TryParse(account.Mid, out uint numericMid) ? numericMid : checked((uint)account.Id);
        byte[] loginFrame = ChannelInfoPacket.BuildOp1LoginChannel(unchecked((int)wireAccount), _session.AdvertisedGameIp);
        // Adventure-name state: named accounts get it here (no dialog).
        // Unnamed accounts do NOT get it yet -- it would pop the naming
        // dialog on top of the anti-addiction notice screen. It is sent
        // later, from the character-select heartbeat (HandleDungeonSync),
        // once the notice has had time to be dismissed.
        if (_accounts.GetAdventureName(account.Id) != null)
        {
            _session.AdventureNameStateSent = true;
            return new[]
            {
                new GameReply(1, 1, loginFrame.AsSpan(WireFrame.ServerHeaderSize).ToArray()),
                BuildAdventureNameState(account.Id),
            };
        }
        return new[] { new GameReply(1, 1, loginFrame.AsSpan(WireFrame.ServerHeaderSize).ToArray()) };
    }

    private IReadOnlyList<GameReply> HandleSetUdpIpPort(byte[] body)
    {
        // SET_UDP_IP_PORT (cmd 2): the client reports its UDP endpoint
        // for P2P relay (party/PVP/town sync). Body layout,
        // little-endian, at least 15 bytes -- taken from the
        // 11-16/live7 handler's UdpEndpointReport parse (the S4 doc and
        // CSVs name the opcode but define NO body layout and NO reply,
        // and no real S4 capture of this packet exists yet, so the
        // layout is provisional -- the raw bytes are logged below so a
        // real capture can correct it):
        //   [0]     u8  NAT type
        //   [1:5]   IPv4 inner (LAN) address
        //   [5:9]   IPv4 outer (public) address
        //   [9:11]  u16 port (non-zero)
        //   [11:15] u32 MTU (576..1500)
        // No reply: neither Protocol.md nor the noti CSV defines an S2C
        // reply to cmd 2. (Noti 11 USER_UDP_IP_PORT and noti 26
        // UDP_HOST are separate server-initiated notifications, not
        // replies to this command, and their bodies are also
        // undefined -- they are not sent here.)
        if (!TryParseUdpEndpoint(body, out byte natType, out IPAddress? inner, out IPAddress? outer, out ushort port, out uint mtu, out string failure))
        {
            Console.WriteLine($"[s4] session={_session.Id} op2 SET_UDP_IP_PORT rejected ({failure}, {body.Length}B) body={Convert.ToHexString(body)}; ignored, no reply");
            return Array.Empty<GameReply>();
        }
        _session.UdpNatType = natType;
        _session.UdpInnerIp = inner;
        _session.UdpOuterIp = outer;
        _session.UdpPort = port;
        _session.UdpMtu = mtu;
        Console.WriteLine($"[s4] session={_session.Id} op2 SET_UDP_IP_PORT nat={natType} inner={inner} outer={outer} port={port} mtu={mtu}; stored, no reply");
        return Array.Empty<GameReply>();
    }

    private static bool TryParseUdpEndpoint(byte[] body, out byte natType, out IPAddress? inner, out IPAddress? outer, out ushort port, out uint mtu, out string failure)
    {
        natType = 0;
        inner = null;
        outer = null;
        port = 0;
        mtu = 0;
        failure = "";
        if (body.Length < 15)
        {
            failure = "short";
            return false;
        }
        IPAddress innerIp = new(body.AsSpan(1, 4).ToArray());
        IPAddress outerIp = new(body.AsSpan(5, 4).ToArray());
        if (!IsUsableIpv4(innerIp))
        {
            failure = "inner-ip-class";
            return false;
        }
        if (!IsUsableIpv4(outerIp))
        {
            failure = "outer-ip-class";
            return false;
        }
        ushort p = BitConverter.ToUInt16(body, 9);
        if (p == 0)
        {
            failure = "zero-port";
            return false;
        }
        uint m = BitConverter.ToUInt32(body, 11);
        if (m < 576 || m > 1500)
        {
            failure = "mtu-range";
            return false;
        }
        natType = body[0];
        inner = innerIp;
        outer = outerIp;
        port = p;
        mtu = m;
        return true;
    }

    // IPv4, first octet non-zero and below 224 (same rule as the
    // 11-16/live7 ReportedUdpEndpointState check).
    private static bool IsUsableIpv4(IPAddress ip)
    {
        byte[] b = ip.GetAddressBytes();
        return b.Length == 4 && b[0] != 0 && b[0] < 224;
    }

    private IReadOnlyList<GameReply> HandleNameCheck(ushort opcode, byte[] body)
    {
        // S4 name check (op693 per the CSV, op684 per the Codex S4
        // tree -- both accepted, reply echoes the request opcode):
        // body [nameLen u32 LE][name bytes], zero padding. Success
        // 1B {1}; failure 3B [0][code u16 LE] (duplicate=20,
        // invalid=159). On success the name bytes are stored as
        // CheckedName for the op5 create gate.
        if (_session.Account == null)
            _session.Account = ResolveAccount(null);
        if (!CreateCharacter.TryParseNameCheck(body, out byte[]? nameBytes, out string failure))
        {
            Console.WriteLine($"[s4] session={_session.Id} op{opcode} name-check bad body ({failure}, {body.Length}B); reply invalid");
            _session.CheckedName = null;
            return new[] { new GameReply(opcode, 1, CreateCharacter.BuildNameCheckFailure(CreateCharacter.NameCheckInvalid)) };
        }
        string name = Encoding.GetEncoding("GBK").GetString(nameBytes);
        if (_characters.IsNameTaken(name))
        {
            Console.WriteLine($"[s4] session={_session.Id} op{opcode} name-check '{name}': duplicate; reply 20");
            _session.CheckedName = null;
            return new[] { new GameReply(opcode, 1, CreateCharacter.BuildNameCheckFailure(CreateCharacter.NameCheckDuplicateName)) };
        }
        _session.CheckedName = nameBytes.ToArray();
        Console.WriteLine($"[s4] session={_session.Id} op{opcode} name-check '{name}': available; stored CheckedName");
        return new[] { new GameReply(opcode, 1, CreateCharacter.BuildNameCheckSuccess()) };
    }

    private IReadOnlyList<GameReply> HandleCreateCharacter(byte[] body)
    {
        // S4 C2S op5 CREATE_CHARACTER (Skipjack-encrypted on the
        // wire, decrypted by GameServer before this runs):
        // [job u8][nameLen u32 LE][name][12B tail]. Success: op5
        // type 1, (7+n)B ack [1][charId u16][nameLen u32][name], then
        // a noti 2 subtype-2 roster push so the select screen
        // renders the new character. Failure: op5 type 1, 3B
        // [0][code u16 LE] (duplicate=18, full=4, invalid=159).
        if (_session.Account == null)
            _session.Account = ResolveAccount(null);
        int accountId = _session.Account.Id;
        if (!CreateCharacter.TryParseCreate(body, out CreateCharacter.CreateRequest? req, out string failure))
        {
            Console.WriteLine($"[s4] session={_session.Id} op5 create bad body ({failure}, {body.Length}B); reply invalid");
            return new[] { new GameReply(S4Opcodes.CreateCharacter, 1, CreateCharacter.BuildCreateFailure(CreateCharacter.FailureInvalid)) };
        }
        if (_characters.CountByAccount(accountId) >= CreateCharacter.MaxCharactersPerAccount)
        {
            Console.WriteLine($"[s4] session={_session.Id} op5 create '{req.Name}' job={req.Job}: account full; reply 4");
            return new[] { new GameReply(S4Opcodes.CreateCharacter, 1, CreateCharacter.BuildCreateFailure(CreateCharacter.FailureFull)) };
        }
        if (_characters.IsNameTaken(req.Name))
        {
            Console.WriteLine($"[s4] session={_session.Id} op5 create '{req.Name}' job={req.Job}: duplicate; reply 18");
            return new[] { new GameReply(S4Opcodes.CreateCharacter, 1, CreateCharacter.BuildCreateFailure(CreateCharacter.FailureDuplicateName)) };
        }
        if (_session.CheckedName != null && !_session.CheckedName.SequenceEqual(req.NameBytes))
        {
            Console.WriteLine($"[s4] session={_session.Id} op5 create '{req.Name}' job={req.Job}: name differs from checked name; reply invalid");
            return new[] { new GameReply(S4Opcodes.CreateCharacter, 1, CreateCharacter.BuildCreateFailure(CreateCharacter.FailureInvalid)) };
        }
        if (_session.CheckedName == null)
            Console.WriteLine($"[s4] session={_session.Id} op5 create '{req.Name}' job={req.Job}: no prior name check; proceeding");
        Character character;
        try
        {
            character = _characters.CreateCharacter(accountId, req.Name, req.Job, req.SelectedGrow);
        }
        catch (InvalidOperationException)
        {
            Console.WriteLine($"[s4] session={_session.Id} op5 create '{req.Name}' job={req.Job}: slot race/full; reply 4");
            return new[] { new GameReply(S4Opcodes.CreateCharacter, 1, CreateCharacter.BuildCreateFailure(CreateCharacter.FailureFull)) };
        }
        _session.CheckedName = null;
        Console.WriteLine($"[s4] session={_session.Id} op5 create ok: charId={character.Id} '{character.Name}' job={character.Job} grow={character.GrowType} slot={character.Slot}");
        IReadOnlyList<Character> roster = _characters.ListByAccount(accountId);
        IReadOnlyDictionary<int, IReadOnlyList<AppearanceRow>> appearances = _characters.LoadAppearances(roster);
        byte[] rosterBody = CharacterListPacket.Build(roster, appearances);
        return new[]
        {
            new GameReply(S4Opcodes.CreateCharacter, 1, CreateCharacter.BuildCreateSuccess((ushort)character.Id, req.NameBytes)),
            new GameReply(S4Opcodes.UserInfo, 0, rosterBody),
        };
    }

    private IReadOnlyList<GameReply> HandleUserInfo(byte[] body)
    {
        // Measured S4 roster request: FFFF (u16), subtype 2 (u16), zero cipher padding.
        bool compact = body.Length >= 4 && BitConverter.ToUInt16(body,0) == ushort.MaxValue
            && BitConverter.ToUInt16(body,2) == 2 && body.AsSpan(4).IndexOfAnyExcept((byte)0) < 0;
        bool legacy = body.Length >= 19 && body[12] == 2;
        if (!compact && !legacy)
        {
            Console.WriteLine($"[s4] session={_session.Id} unsupported roster request {Convert.ToHexString(body)}");
            return Array.Empty<GameReply>();
        }        if (_session.Account == null)
            _session.Account = ResolveAccount(null);
        // Bootstrap: first login gets a default character so the client
        // can enter the town immediately (no create-character flow yet).
        // S4 accounts start empty; characters are created only by an accepted create request.
        IReadOnlyList<Character> roster = _characters.ListByAccount(_session.Account.Id);
        IReadOnlyDictionary<int, IReadOnlyList<AppearanceRow>> appearances = _characters.LoadAppearances(roster);
        byte[] rosterBody = CharacterListPacket.Build(roster, appearances);
        Console.WriteLine($"[s4] session={_session.Id} op8 subtype-2 roster: {roster.Count} characters, {rosterBody.Length}B");
        // Step 2: noti 706 purchase-limit info rides on the roster
        // reply (one entry per roster character, real names only --
        // the "123" entry in both captures is NOT reproduced).
        // Slot values are the per-character purchased counts for the
        // limited catalog items (slots 0..9 = the 10 fashion items);
        // -100 = never purchased (the capture sentinel). The extra
        // frame shifts every S4 test's op8 read by one -- all
        // /tmp/test_*_s4.py readers were updated with it.
        var limitEntries = new List<(string Name, int[] SlotValues)>();
        foreach (Character c in roster)
        {
            int[] slots = new int[56];
            Array.Fill(slots, -100);
            for (int i = 0; i < CashShop.LimitedItems.Count && i < 56; i++)
            {
                int bought = _shop.GetPurchasedCount(c.Id, CashShop.LimitedItems[i].ItemId);
                if (bought > 0)
                    slots[i] = bought;
            }
            limitEntries.Add((c.Name, slots));
        }
        byte[] limitBody = CashShopPackets.PurchaseLimitInfo(limitEntries);
        // noti 1363 is NOT sent here: op8 runs before the C2S op1 login,
        // so it would pop the naming dialog before the character-select
        // screen appears. It rides on the op1 login reply instead
        // (HandleLogin), when the select screen is showing.
        return new[]
        {
            new GameReply(S4Opcodes.UserInfo, 0, rosterBody),
            new GameReply(S4Opcodes.CashShopPurchaseLimitInfo, 0, limitBody),
        };
    }

    private IReadOnlyList<GameReply> HandleCharacterSelect(byte[] body)
    {
        // C2S op4 body is 2 bytes: the roster slot (u16 LE) to enter with.
        if (body.Length < 2)
        {
            Console.WriteLine($"[s4] session={_session.Id} op4 too short ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        int slot = BitConverter.ToUInt16(body, 0);
        if (_session.Account == null)
            _session.Account = ResolveAccount(null);
        IReadOnlyList<Character> roster = _characters.ListByAccount(_session.Account.Id);
        Character? character = roster.FirstOrDefault(c => c.Slot == slot);
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op4 slot {slot}: no character; ignored");
            return Array.Empty<GameReply>();
        }
        _session.SelectedCharacter = character;
        _session.SceneReadyCompleted = false;
        // Full MP at select (Lv.1: 1400, matching Type1); skill use
        // deducts from it. Reset here so a re-select refills. Max MP
        // scales with level (Leveling.MaxMp).
        _session.CurrentMp = (int)Leveling.MaxMp(character.Level);

        // Spawn: quest 3149 (Rescue Seria) completed -> Seria's room
        // 38/1 (450,234, private); otherwise Elvenguard 38/0 (1677,222).
        (int townId, int areaId, int x, int y) = _quests.IsQuestCompleted(character.Id, QuestCatalog.RescueSeriaQuestId)
            ? TownEntryPackets.PostQuest3149Spawn()
            : TownEntryPackets.PreQuest3149Spawn();
        _session.TownId = townId;
        _session.AreaId = areaId;
        _session.X = x;
        _session.Y = y;
        // 38/1 is private by design (one room per session); 38/0 is shared.
        TownRoom room = areaId == 1
            ? _rooms.CreatePrivate(townId, areaId)
            : _rooms.GetOrCreateShared(townId, areaId);
        room.Join(_session);
        Console.WriteLine($"[s4] session={_session.Id} op4 slot {slot} char '{character.Name}' -> {townId}/{areaId} ({x},{y}) room members={room.Count}");

        // Push the updated roster to the members who were already here.
        {
            var allPositions = room.Members.Select(m => (m.X, m.Y)).ToList();
            byte[] updated = TownEntryPackets.TownRoster(townId, allPositions);
            foreach (GameSession other in room.Members)
            {
                if (other.Id != _session.Id && other.SendAsync != null)
                    _ = other.SendAsync(new GameReply(S4Opcodes.AreaUsers, 0, updated));
            }
        }

        // S4 town entry sequence: subtype-0, subtype-1, noti 23, noti 24.
        // Client38 profile includes the measured town-phase notification.
        IReadOnlyDictionary<int, IReadOnlyList<AppearanceRow>> appearances = _characters.LoadAppearances(new[] { character });
        IReadOnlyList<AppearanceRow> rows = appearances.TryGetValue(character.Id, out var found) ? found : Array.Empty<AppearanceRow>();
        byte groupId = 1;
        byte channelId = (byte)(_session.ChannelId);
        byte[] sub0 = SelfProfilePacket.Build(groupId, channelId, (ushort)_session.ServerId,
            character.Name, character.Job, character.GrowType, character.Level,
            _accounts.GetAdventureName(_session.Account.Id) ?? "", rows);
        byte[] sub1 = Type1Packet.Build(groupId, channelId, (ushort)_session.ServerId,
            exp: (ulong)character.Exp, hp: Leveling.MaxHp(character.Level), mp: Leveling.MaxMp(character.Level), appearances: rows);
        byte[] enter = TownEntryPackets.TownEnter(townId, areaId, x, y);
        var positions = room.Members.Select(m => (m.X, m.Y)).ToList();
        byte[] townRoster = TownEntryPackets.TownRoster(townId, positions);
        return new[]
        {
            new GameReply(S4Opcodes.SelectCharacter, 1, SelectCharacterReply.Build(character with { TownId = townId, AreaId = areaId }, checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()), tutorialComplete: false)),
            new GameReply(S4Opcodes.UserInfo, 0, sub0),
            new GameReply(S4Opcodes.UserInfo, 0, sub1),
            new GameReply(Opcodes.TownPhase, 0, TownEntryPackets.TownPhase(40)),
            new GameReply(S4Opcodes.UserArea, 0, enter),
            new GameReply(S4Opcodes.AreaUsers, 0, townRoster),
        };
    }

    private IReadOnlyList<GameReply> HandleFinishLoading(byte[] body)
    {        if (_session.SelectedCharacter == null || _session.SceneReadyCompleted || body.Length != 0)
            return Array.Empty<GameReply>();
        _session.SceneReadyCompleted = true;
        // S4 C2S op37 FINISH_LOADING -> S2C noti 124 enter-gameworld-complete.
        // 37.8 uses op120 (TownReady) for the same step; S4's op120 is
        // REQUEST_BLACKLIST, so the trigger here is op37.
        // The acceptable quest list (noti 21) rides along: HF frame #76
        // and game-24 send-0071 both show op21 after town entry, and the
        // client needs the list to show/accept quests. Its exact trigger
        // in the real server is unproven (it arrives well after entry in
        // both captures, possibly on a client request); sending it here
        // is the earliest town-complete point.
        Console.WriteLine($"[s4] session={_session.Id} op37 finish loading ({body.Length}B); enter-gameworld-complete");
        var replies = new List<GameReply>
        {
            new GameReply(S4Opcodes.EnterGameworldComplete, 0, TownEntryPackets.SceneComplete()),
        };
        GameReply? quests = AcceptableQuestListReply();
        if (quests != null)
            replies.Add(quests);
        return replies;
    }

    // S2C noti 21 acceptable quest list for the selected character
    // (null when no character is selected yet).
    private GameReply? AcceptableQuestListReply()
    {
        Character? character = _session.SelectedCharacter;
        if (character == null)
            return null;
        IReadOnlyList<int> ids = _quests.ListAcceptable(character.Id, character.Level);
        // Awakening quest (S4 only): the quest for the character's next
        // stage, when eligible. QuestCatalog does not know it (placeholder
        // IDs, see Awakening.cs), so it is merged here, not in ListAcceptable.
        // Sub-profession learn quests (S4 only): the four learn quests,
        // when the character has no sub-profession yet (placeholder IDs,
        // see SubProfession.cs), merged the same way.
        var allIds = ids.ToList();
        allIds.AddRange(Awakening.ListAcceptableIds(character, qid => _quests.GetState(character.Id, qid)));
        allIds.AddRange(SubProfession.ListAcceptableIds(character, qid => _quests.GetState(character.Id, qid)));
        ids = allIds;
        byte[] body = QuestPackets.AcceptableQuestList((byte)character.Level, ids);
        Console.WriteLine($"[s4] session={_session.Id} noti 21 acceptable quests: [{string.Join(",", ids)}] ({body.Length}B)");
        return new GameReply(S4Opcodes.AcceptableQuestList, 0, body);
    }

    // ---- Guild (公会) step 1, S4 only ----
    // Create (op156 name check + op740 create permit) + join (op348
    // direct join) + member list (op140/op67) + own info (op74) +
    // leave (op153). All body layouts are first-principles designs
    // (see Guild.cs); the only measured guild packet is C2S op140
    // with a 4B zero body at town entry (game-24 recv-0021).

    private IReadOnlyList<GameReply> HandleCheckGuildNameDouble(byte[] body)
    {
        // C2S op156 body [u32 nameLen LE][name GBK]. Reply echoes the
        // request opcode: success 1B {1}; failure 3B [0][code u16]
        // (duplicate=20, invalid=159 -- same codes as the character
        // name check).
        if (!GuildPackets.TryParseNameBody(body, out string name) || !GuildPackets.IsValidName(name))
        {
            Console.WriteLine($"[s4] session={_session.Id} op156 guild-name-check bad body ({body.Length}B); reply invalid");
            return new[] { new GameReply(S4Opcodes.CheckGuildNameDouble, 1, GuildPackets.BuildNameCheckFailure(GuildPackets.NameCheckInvalid)) };
        }
        if (_guilds.IsNameTaken(name))
        {
            Console.WriteLine($"[s4] session={_session.Id} op156 guild-name-check '{name}': duplicate; reply 20");
            return new[] { new GameReply(S4Opcodes.CheckGuildNameDouble, 1, GuildPackets.BuildNameCheckFailure(GuildPackets.NameCheckDuplicate)) };
        }
        Console.WriteLine($"[s4] session={_session.Id} op156 guild-name-check '{name}': available");
        return new[] { new GameReply(S4Opcodes.CheckGuildNameDouble, 1, GuildPackets.BuildNameCheckSuccess()) };
    }

    private IReadOnlyList<GameReply> HandleRequestGuildCreatePermit(byte[] body)
    {
        // C2S op740 body [u32 nameLen LE][name GBK]. Creates the guild
        // with the selected character as master. Reply: noti 71
        // GUILD_CREATE (result) + noti 70 GUILD_INFO on success.
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op740 guild-create ({body.Length}B); no character selected");
            return new[] { new GameReply(S4Opcodes.GuildCreateNoti, 0, GuildPackets.GuildCreateResult(false, 0, GuildPackets.CreateNoCharacter)) };
        }
        if (!GuildPackets.TryParseNameBody(body, out string name) || !GuildPackets.IsValidName(name))
        {
            Console.WriteLine($"[s4] session={_session.Id} op740 guild-create bad name ({body.Length}B); reply invalid");
            return new[] { new GameReply(S4Opcodes.GuildCreateNoti, 0, GuildPackets.GuildCreateResult(false, 0, GuildPackets.CreateInvalidName)) };
        }
        if (_guilds.GetByCharacter(character.Id) != null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op740 guild-create '{name}': char '{character.Name}' already in a guild");
            return new[] { new GameReply(S4Opcodes.GuildCreateNoti, 0, GuildPackets.GuildCreateResult(false, 0, GuildPackets.CreateAlreadyInGuild)) };
        }
        if (_guilds.IsNameTaken(name))
        {
            Console.WriteLine($"[s4] session={_session.Id} op740 guild-create '{name}': duplicate name");
            return new[] { new GameReply(S4Opcodes.GuildCreateNoti, 0, GuildPackets.GuildCreateResult(false, 0, GuildPackets.CreateDuplicateName)) };
        }
        Guild? guild = _guilds.Create(name, character.Id);
        if (guild == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op740 guild-create '{name}': store rejected (race/duplicate)");
            return new[] { new GameReply(S4Opcodes.GuildCreateNoti, 0, GuildPackets.GuildCreateResult(false, 0, GuildPackets.CreateDuplicateName)) };
        }
        Console.WriteLine($"[s4] session={_session.Id} op740 guild-create ok: guild {guild.Id} '{guild.Name}' master='{character.Name}'");
        return new[]
        {
            new GameReply(S4Opcodes.GuildCreateNoti, 0, GuildPackets.GuildCreateResult(true, guild.Id, GuildPackets.CreateOk)),
            new GameReply(S4Opcodes.GuildInfoNoti, 0, GuildPackets.GuildInfo(guild, character.Name, 1)),
        };
    }

    private IReadOnlyList<GameReply> HandleRequestJoinGuild(byte[] body)
    {
        // C2S op348 body [u32 guildId LE]. Step 1 joins DIRECTLY
        // (auto-approve); the apply (348) + master approve (350) /
        // deny (351) round-trip is step 2. Name fallback: when the
        // id lookup fails and the body is longer than 4 bytes, the
        // body may be [u32 nameLen LE][name GBK] instead (same
        // ambiguity handling as the party target parse).
        // Reply to the joiner: noti 58 GUILD_ENTER + noti 70
        // GUILD_INFO + noti 127 GUILD_MEMBER_INFO. Failures are
        // silent (no reply), like the other gated handlers.
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op348 guild-join ({body.Length}B); no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        if (_guilds.GetByCharacter(character.Id) != null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op348 guild-join: char '{character.Name}' already in a guild; ignored");
            return Array.Empty<GameReply>();
        }
        Guild? guild = null;
        if (GuildPackets.TryParseGuildId(body, out int guildId))
            guild = _guilds.GetById(guildId);
        if (guild == null && GuildPackets.TryParseNameBody(body, out string name))
            guild = _guilds.GetByName(name);
        if (guild == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op348 guild-join: guild not found ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        if (!_guilds.Join(guild.Id, character.Id))
        {
            Console.WriteLine($"[s4] session={_session.Id} op348 guild-join: guild {guild.Id} full or race; ignored");
            return Array.Empty<GameReply>();
        }
        Console.WriteLine($"[s4] session={_session.Id} op348 guild-join ok: char '{character.Name}' -> guild {guild.Id} '{guild.Name}'");
        return GuildEnterReplies(guild);
    }

    // noti 58 + noti 70 + noti 127 for a guild the session's
    // character just joined (or is already in).
    private IReadOnlyList<GameReply> GuildEnterReplies(Guild guild)
    {
        var members = _guilds.ListMembers(guild.Id);
        Character? master = _characters.GetById(guild.MasterCharacterId);
        return new[]
        {
            new GameReply(S4Opcodes.GuildEnterNoti, 0, GuildPackets.GuildEnter(guild)),
            new GameReply(S4Opcodes.GuildInfoNoti, 0, GuildPackets.GuildInfo(guild, master?.Name ?? "", members.Count)),
            new GameReply(S4Opcodes.GuildMemberInfoNoti, 0, GuildPackets.GuildMemberInfo(members)),
        };
    }

    private IReadOnlyList<GameReply> HandleGuildMemberList(byte[] body)
    {
        // C2S op140 (measured: 4B [u32 guildId LE], 0 = my guild) or
        // op67 (alias). Reply: noti 127 GUILD_MEMBER_INFO + noti 70
        // GUILD_INFO. A guildless character gets NO reply (matches
        // game-24: the 11-16 server sent nothing for op140).
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op140/67 guild-member-list ({body.Length}B); no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        Guild? guild = null;
        if (GuildPackets.TryParseGuildId(body, out int guildId) && guildId != 0)
            guild = _guilds.GetById(guildId);
        guild ??= _guilds.GetByCharacter(character.Id);
        if (guild == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op140/67 guild-member-list: char '{character.Name}' in no guild; no reply");
            return Array.Empty<GameReply>();
        }
        var members = _guilds.ListMembers(guild.Id);
        Character? master = _characters.GetById(guild.MasterCharacterId);
        Console.WriteLine($"[s4] session={_session.Id} op140/67 guild-member-list: guild {guild.Id} '{guild.Name}' {members.Count} members");
        return new[]
        {
            new GameReply(S4Opcodes.GuildMemberInfoNoti, 0, GuildPackets.GuildMemberInfo(members)),
            new GameReply(S4Opcodes.GuildInfoNoti, 0, GuildPackets.GuildInfo(guild, master?.Name ?? "", members.Count)),
        };
    }

    private IReadOnlyList<GameReply> HandleGuildInfo()
    {
        // C2S op74 GUILD_INFO: own guild info -> noti 70. Guildless
        // characters get no reply.
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op74 guild-info; no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        Guild? guild = _guilds.GetByCharacter(character.Id);
        if (guild == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op74 guild-info: char '{character.Name}' in no guild; no reply");
            return Array.Empty<GameReply>();
        }
        var members = _guilds.ListMembers(guild.Id);
        Character? master = _characters.GetById(guild.MasterCharacterId);
        Console.WriteLine($"[s4] session={_session.Id} op74 guild-info: guild {guild.Id} '{guild.Name}' {members.Count} members");
        return new[] { new GameReply(S4Opcodes.GuildInfoNoti, 0, GuildPackets.GuildInfo(guild, master?.Name ?? "", members.Count)) };
    }

    private IReadOnlyList<GameReply> HandleRequestGuildSecede()
    {
        // C2S op153 REQ_GUILD_SECEDE: leave the guild. Reply noti 59
        // GUILD_SECEDE to the leaver. When the MASTER leaves, the
        // guild is disbanded (all members removed); the leaver also
        // gets noti 61 GUILD_DISMISS. No broadcast to other online
        // members in step 1 (they learn on their next op140/op74).
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op153 guild-secede; no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        (Guild Guild, bool Disbanded)? left = _guilds.Leave(character.Id);
        if (left == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op153 guild-secede: char '{character.Name}' in no guild; ignored");
            return Array.Empty<GameReply>();
        }
        Console.WriteLine($"[s4] session={_session.Id} op153 guild-secede: char '{character.Name}' left guild {left.Value.Guild.Id} '{left.Value.Guild.Name}' disbanded={left.Value.Disbanded}");
        if (left.Value.Disbanded)
            return new[]
            {
                new GameReply(S4Opcodes.GuildSecedeNoti, 0, GuildPackets.GuildSecede()),
                new GameReply(S4Opcodes.GuildDismissNoti, 0, GuildPackets.GuildDismiss(left.Value.Guild.Id)),
            };
        return new[] { new GameReply(S4Opcodes.GuildSecedeNoti, 0, GuildPackets.GuildSecede()) };
    }

    private IReadOnlyList<GameReply> HandleAcceptQuest(byte[] body)
    {
        if (!QuestPackets.TryParseQuestAction(body, S4Opcodes.AcceptQuest, out ushort questId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op31 accept-quest bad body ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op31 accept-quest {questId}: no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        QuestDefinition? quest = QuestCatalog.Get(questId) ?? Awakening.GetQuestDefinition(questId) ?? SubProfession.GetQuestDefinition(questId);
        if (quest == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op31 accept-quest {questId}: unknown quest; ignored");
            return Array.Empty<GameReply>();
        }
        if (Awakening.IsAwakeningQuest(questId) && !Awakening.IsEligibleForStage(character, Awakening.QuestStage(questId), qid => _quests.GetState(character.Id, qid)))
        {
            Console.WriteLine($"[s4] session={_session.Id} op31 accept-quest {questId} '{quest.Name}': not eligible (needs Lv.{Awakening.RequiredLevelForStage(Awakening.QuestStage(questId))} + current stage {Awakening.QuestStage(questId) - 1}); ignored");
            return Array.Empty<GameReply>();
        }
        if (SubProfession.IsLearnQuest(questId) && SubProfession.HasAny(qid => _quests.GetState(character.Id, qid)))
        {
            Console.WriteLine($"[s4] session={_session.Id} op31 accept-quest {questId} '{quest.Name}': character already has a sub-profession (one per character); ignored");
            return Array.Empty<GameReply>();
        }
        if (quest.PrerequisiteQuestId.HasValue
            && !_quests.IsQuestCompleted(character.Id, quest.PrerequisiteQuestId.Value))
        {
            Console.WriteLine($"[s4] session={_session.Id} op31 accept-quest {questId} '{quest.Name}': prerequisite {quest.PrerequisiteQuestId} not completed; ignored");
            return Array.Empty<GameReply>();
        }
        if (!_quests.Accept(character.Id, questId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op31 accept-quest {questId} '{quest.Name}': already accepted/completed; ignored");
            return Array.Empty<GameReply>();
        }
        Console.WriteLine($"[s4] session={_session.Id} op31 accept-quest {questId} '{quest.Name}' accepted");
        GameReply? list = AcceptableQuestListReply();
        return list == null ? Array.Empty<GameReply>() : new[] { list };
    }

    private IReadOnlyList<GameReply> HandleGiveUpQuest(byte[] body)
    {
        if (!QuestPackets.TryParseQuestAction(body, S4Opcodes.GiveUpQuest, out ushort questId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op32 giveup-quest bad body ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op32 giveup-quest {questId}: no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        if (!_quests.GiveUp(character.Id, questId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op32 giveup-quest {questId}: not in progress; ignored");
            return Array.Empty<GameReply>();
        }
        Console.WriteLine($"[s4] session={_session.Id} op32 giveup-quest {questId}: given up, acceptable again");
        GameReply? list = AcceptableQuestListReply();
        return list == null ? Array.Empty<GameReply>() : new[] { list };
    }

    // Grant exp to the selected character (kill or quest turn-in).
    // Replies: one noti 37 EXP (96B, type 0, [1:5] = gained exp --
    // game-19-10 send-0094/0101, each following a DIE_MONSTER, one
    // EXP packet per kill); when the gain levels the character up,
    // a refreshed subtype-1 (Type1, new total exp + new HP/MP max)
    // follows it, and the session's character record + MP are
    // refreshed (level-up refills MP to the new max). The
    // subtype-1-as-level-up-reply is PROVISIONAL: no capture shows
    // a level-up moment, and no CSV noti is the level-up
    // announcement (noti 416 MANAGE_LEVEL_UP is a management
    // packet, not sent here) -- a real S4 client test must confirm
    // the client accepts a mid-dungeon subtype-1. No reply when
    // there is no selected character or amount <= 0.
    private IReadOnlyList<GameReply> GrantExp(long amount, string source)
    {
        Character? character = _session.SelectedCharacter;
        if (character == null || amount <= 0)
            return Array.Empty<GameReply>();
        (long total, byte newLevel, bool leveledUp) = _characters.AddExp(character.Id, amount);
        var replies = new List<GameReply>
        {
            new GameReply(S4Opcodes.ExpNoti, 0, RoomInteractionPackets.ExpGain((uint)Math.Min(amount, uint.MaxValue))),
        };
        // Refresh the session's character record so later packets
        // (quest list level, abyss/raid gates, SP totals) see the
        // new level/exp.
        _session.SelectedCharacter = _characters.GetById(character.Id) ?? character;
        if (leveledUp)
        {
            _session.CurrentMp = (int)Leveling.MaxMp(newLevel);
            IReadOnlyDictionary<int, IReadOnlyList<AppearanceRow>> expAppearances = _characters.LoadAppearances(new[] { character });
            IReadOnlyList<AppearanceRow> expRows = expAppearances.TryGetValue(character.Id, out var expFound) ? expFound : Array.Empty<AppearanceRow>();
            byte[] sub1 = Type1Packet.Build(1, (byte)_session.ChannelId, (ushort)_session.ServerId,
                (ulong)total, Leveling.MaxHp(newLevel), Leveling.MaxMp(newLevel), appearances: expRows);
            replies.Add(new GameReply(S4Opcodes.UserInfo, 0, sub1));
            Console.WriteLine($"[s4] session={_session.Id} exp +{amount} ({source}): LEVEL UP {character.Level} -> {newLevel}, total={total}, hp={Leveling.MaxHp(newLevel)} mp={Leveling.MaxMp(newLevel)}");
        }
        else
        {
            Console.WriteLine($"[s4] session={_session.Id} exp +{amount} ({source}): total={total} level={newLevel}");
        }
        return replies;
    }

    private IReadOnlyList<GameReply> HandleFinishQuest(byte[] body)
    {
        if (!QuestPackets.TryParseQuestAction(body, S4Opcodes.FinishQuest, out ushort questId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op34 finish-quest bad body ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op34 finish-quest {questId}: no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        QuestDefinition? quest = QuestCatalog.Get(questId) ?? Awakening.GetQuestDefinition(questId) ?? SubProfession.GetQuestDefinition(questId);
        if (quest == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op34 finish-quest {questId}: unknown quest; ignored");
            return Array.Empty<GameReply>();
        }
        if (!_quests.Finish(character.Id, questId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op34 finish-quest {questId} '{quest.Name}': not in progress; ignored");
            return Array.Empty<GameReply>();
        }
        // Sub-profession learn quest: finishing it learns the
        // sub-profession at level 1 (see SubProfession.cs -- no
        // dedicated learn opcode exists in the S4 CSVs; the learn
        // quest IS the selection). The Delivered row is the learn
        // record; the store row is the level record. The refreshed
        // op21 below is the confirmation (the learn quest leaves the
        // acceptable list).
        if (SubProfession.IsLearnQuest(questId))
        {
            byte subId = SubProfession.SubProfessionForQuest(questId)!.Value;
            bool learned = _subProfs.Learn(character.Id, subId);
            Console.WriteLine($"[s4] session={_session.Id} op34 finish-quest {questId} '{quest.Name}': sub-profession {SubProfession.ChineseName(subId)} learned at level 1, stored={learned}");
        }
        // Quest exp is granted here (kill exp is granted in
        // HandleUseSkill). Gold is still logged only -- no
        // gold-grant packet is wired yet.
        Console.WriteLine($"[s4] session={_session.Id} op34 finish-quest {questId} '{quest.Name}' delivered, reward exp={quest.RewardExp} gold={quest.RewardGold} (gold logged only)");
        var replies = new List<GameReply>();
        replies.AddRange(GrantExp(quest.RewardExp, $"quest {questId}"));
        GameReply? list = AcceptableQuestListReply();
        if (list != null)
            replies.Add(list);
        return replies;
    }

    private IReadOnlyList<GameReply> HandleEnterSelectDungeon(byte[] body)
    {
        // C2S op15 body is a bare 4-byte u32 (the area id). Reply noti 27
        // (dungeon selection info); the client needs it before it will
        // send op16 (select dungeon). Minimal noti 27 is all zero; the
        // area id is recorded for the real mapping.
        uint areaId = body.Length >= 4 ? BitConverter.ToUInt32(body, 0) : 0;
        _session.SelectDungeonAreaId = areaId;
        byte[] select = DungeonSelectPacket.Build();
        Console.WriteLine($"[s4] session={_session.Id} op15 enter-select-dungeon area={areaId} -> noti 27 selection info {select.Length}B");
        return new[] { new GameReply(S4Opcodes.EnterSelectDungeonNoti, 0, select) };
    }

    private IReadOnlyList<GameReply> HandleSelectDungeon(byte[] body)
    {
        // C2S op16 body is a bare 21-byte body (padded 25/32 also seen):
        // [0:4] dungeonId u32, [4] difficulty u8 (<= 4).
        if (body.Length < 5)
        {
            Console.WriteLine($"[s4] session={_session.Id} op16 select-dungeon too short ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        uint dungeonId = BitConverter.ToUInt32(body, 0);
        byte difficulty = body[4];
        Console.WriteLine($"[s4] session={_session.Id} op16 select-dungeon id={dungeonId} difficulty={difficulty}");

        // Abyss (hell party): the client armed hell mode with cmd 1043
        // (HellPartySelected), or op16's difficulty byte is 4 (hell).
        // Same flow, different room table + monster HP. The flag is
        // consumed by this op16 either way.
        bool wantAbyss = _session.HellPartySelected || difficulty >= AbyssDungeon.HellDifficulty;
        _session.HellPartySelected = false;
        uint mapId;
        IReadOnlyList<StartMapActor> actors;
        if (wantAbyss)
        {
            // Entrance condition: level 100 ("100级以后的深渊").
            // Below that the client gets no reply and stays in town.
            Character? character = _session.SelectedCharacter;
            if (character == null || character.Level < AbyssDungeon.MinLevel)
            {
                Console.WriteLine($"[s4] session={_session.Id} op16 abyss level gate: level {(character == null ? -1 : character.Level)} < {AbyssDungeon.MinLevel}; ignored");
                return Array.Empty<GameReply>();
            }
            AbyssDungeon.TryGetRoom(0, 0, out mapId, out actors);
            _session.AbyssEpicDrops = 0;
            Console.WriteLine($"[s4] session={_session.Id} op16 abyss mode: dungeon={dungeonId} difficulty={difficulty} level={character.Level} -> map {mapId}");
        }
        else
        {
            // Minimal loop: room 1 is always map 76020, grid (0,0).
            if (dungeonId == ClientTutorialRooms.DungeonId)
                ClientTutorialRooms.TryGetRoom(0, 0, out mapId, out actors);
            else
                RoomActors.TryGetRoom(0, 0, out mapId, out actors);
        }
        _session.CurrentMapId = mapId;
        _session.CurrentGridX = 0;
        _session.CurrentGridY = 0;
        _session.GroundItems.Clear();
        CombatService.SpawnRoom(_session, actors);
        if (wantAbyss)
        {
            // Abyss monsters use the abyss stand-in HP (SpawnRoom gives 100).
            foreach (StartMapActor actor in actors)
                _session.MonsterHp[actor.EntityId] = AbyssDungeon.MonsterMaxHp;
        }

        // Leave the town room and push the updated roster to whoever remains.
        TownRoom? room = _session.CurrentRoom;
        if (room != null)
        {
            int townId = room.TownId;
            room.Leave(_session);
            var allPositions = room.Members.Select(m => (m.X, m.Y)).ToList();
            byte[] updated = TownEntryPackets.TownRoster(townId, allPositions);
            foreach (GameSession other in room.Members)
            {
                if (other.SendAsync != null)
                    _ = other.SendAsync(new GameReply(S4Opcodes.AreaUsers, 0, updated));
            }
        }

        byte[] startMap = StartMapPacket.Build(0, 0, mapId, actors);
        Console.WriteLine($"[s4] session={_session.Id} noti 29 StartMap map={mapId} grid=(0,0) {startMap.Length}B");
        // Queue the per-room notices (noti 143, noti 37, noti 30);
        // the client paces them with sync packets (op1270 / op1715).
        // Refilled on every StartMap, so each room gets its own set.
        foreach (GameReply notice in RoomInteractionPackets.RoomSequenceForRoom(0, 0,
            S4Opcodes.DeathTowerMapNoti, S4Opcodes.ExpNoti, S4Opcodes.FinishLoadingNoti))
            if (notice.Type == 0) _session.PendingRoomNotices.Enqueue(notice);
        return new[] { new GameReply(S4Opcodes.SelectDungeon, 1, new byte[]{1}), new GameReply(28, 0, DungeonInfoPacket.Build(dungeonId, difficulty)), new GameReply(S4Opcodes.StartMap, 0, startMap) };
    }

    private IReadOnlyList<GameReply> HandleVeryDifficultHellParty(byte[] body)
    {
        // C2S cmd 1043 VERY_DIFFICULT_HELL_PARTY: the client selected
        // hell-party (abyss) mode in the dungeon-select UI. Body layout
        // is undefined in the CSV and Protocol.md and no capture of it
        // exists, so any length is accepted and only the first bytes
        // are logged. No reply is defined either (noti 679
        // HELL_PARTY_MONSTER_INFO is the candidate reply, but its
        // body is also undefined, so it is NOT sent -- a real S4
        // client test must confirm whether the client waits for one).
        // The flag is consumed by the next op16, which then starts
        // the abyss room table instead of the normal one.
        string hex = body.Length > 0 ? Convert.ToHexString(body, 0, Math.Min(16, body.Length)) : "(empty)";
        _session.HellPartySelected = true;
        Console.WriteLine($"[s4] session={_session.Id} op1043 very-difficult-hell-party ({body.Length}B body={hex}); hell mode armed for next op16, no reply");
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleMoveMap(byte[] body)
    {
        // C2S op45 MOVE_MAP: [4]=target gridX, [5]=target gridY
        // (same shape as 37.8, game-19-10 recv-0047). S4 has no
        // move-map ack noti (noti 45 is START_PVP), so the reply is
        // noti 29 alone. Whether the real S4 client accepts that
        // is unconfirmed -- a real S4 client test must check it.
        if (body.Length < 6)
        {
            Console.WriteLine($"[s4] session={_session.Id} op45 move-map too short ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        byte gridX = body[4];
        byte gridY = body[5];
        // Abyss navigation: while in an abyss map (76030-76032) the
        // target room comes from the abyss table, not the tutorial one.
        bool inAbyss = _session.InAbyss;
        uint mapId;
        IReadOnlyList<StartMapActor> actors;
        bool found = inAbyss
            ? AbyssDungeon.TryGetRoom(gridX, gridY, out mapId, out actors)
            : _session.CurrentMapId is uint currentMap && ClientTutorialRooms.IsMap(currentMap)
                ? ClientTutorialRooms.TryGetRoom(gridX, gridY, out mapId, out actors)
                : RoomActors.TryGetRoom(gridX, gridY, out mapId, out actors);
        if (!found)
        {
            Console.WriteLine($"[s4] session={_session.Id} op45 move-map to unmapped room ({gridX},{gridY}); ignored");
            return Array.Empty<GameReply>();
        }
        _session.CurrentMapId = mapId;
        _session.CurrentGridX = gridX;
        _session.CurrentGridY = gridY;
        _session.GroundItems.Clear();
        CombatService.SpawnRoom(_session, actors);
        if (inAbyss)
        {
            // Abyss monsters use the abyss stand-in HP (SpawnRoom gives 100).
            foreach (StartMapActor actor in actors)
                _session.MonsterHp[actor.EntityId] = AbyssDungeon.MonsterMaxHp;
        }
        byte[] startMap = StartMapPacket.Build(gridX, gridY, mapId, actors);
        Console.WriteLine($"[s4] session={_session.Id} op45 move-map -> ({gridX},{gridY}) map={mapId} actors={actors.Count} noti 29 StartMap {startMap.Length}B");
        foreach (GameReply notice in RoomInteractionPackets.RoomSequenceForRoom(gridX, gridY,
            S4Opcodes.DeathTowerMapNoti, S4Opcodes.ExpNoti, S4Opcodes.FinishLoadingNoti))
            if (notice.Type == 0) _session.PendingRoomNotices.Enqueue(notice);
        return new[] { new GameReply(S4Opcodes.StartMap, 0, startMap) };
    }

    private IReadOnlyList<GameReply> HandleBackToVillage(byte[] body)
    {
        // C2S op132 BACK_2_VILLAGE: return from a dungeon to town.
        // No op132 in any capture (game-19-10/11/12, cap-game24: 0 hits),
        // so the body length is unknown; the live7 handler does not parse
        // it either. Accept any length, log first bytes.
        // Reply mirrors the S4 op4 town entry sequence (noti 2 sub0/sub1,
        // noti 23, noti 24); the client then sends op37 -> noti 124
        // (already wired in HandleFinishLoading). live7 instead sends
        // op3 (user state) -> op23 -> op24 -> op202; op3 is Disconnect
        // in this codebase and there is no op202 builder, so the
        // town-entry sequence is used -- a real S4 client test must
        // confirm the client accepts it.
        string hex = body.Length > 0 ? Convert.ToHexString(body, 0, Math.Min(16, body.Length)) : "(empty)";
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op132 back-to-village ({body.Length}B body={hex}); no character selected; ignored");
            return Array.Empty<GameReply>();
        }

        // Clear dungeon state: room, grid, queued room notices, monsters, ground items.
        _session.CurrentMapId = null;
        _session.CurrentGridX = 0;
        _session.CurrentGridY = 0;
        _session.PendingRoomNotices.Clear();
        _session.MonsterHp.Clear();
        _session.MonsterKind.Clear();
        _session.GroundItems.Clear();
        _session.AbyssEpicDrops = 0;
        _session.HellPartySelected = false;

        // Leave the previous town room if still in one (defensive:
        // op16 already left it, but op132 sent from town must not
        // double-join) and push the updated roster to whoever remains.
        TownRoom? oldRoom = _session.CurrentRoom;
        if (oldRoom != null)
        {
            int oldTownId = oldRoom.TownId;
            oldRoom.Leave(_session);
            var oldPositions = oldRoom.Members.Select(m => (m.X, m.Y)).ToList();
            byte[] oldUpdated = TownEntryPackets.TownRoster(oldTownId, oldPositions);
            foreach (GameSession other in oldRoom.Members)
            {
                if (other.SendAsync != null)
                    _ = other.SendAsync(new GameReply(S4Opcodes.AreaUsers, 0, oldUpdated));
            }
        }

        // Spawn: quest 3149 (Rescue Seria) completed -> Seria's room
        // 38/1 (450,234, private); otherwise Elvenguard 38/0 (1677,222).
        (int townId, int areaId, int x, int y) = _quests.IsQuestCompleted(character.Id, QuestCatalog.RescueSeriaQuestId)
            ? TownEntryPackets.PostQuest3149Spawn()
            : TownEntryPackets.PreQuest3149Spawn();
        _session.TownId = townId;
        _session.AreaId = areaId;
        _session.X = x;
        _session.Y = y;
        // 38/1 is private by design (one room per session); 38/0 is shared.
        TownRoom room = areaId == 1
            ? _rooms.CreatePrivate(townId, areaId)
            : _rooms.GetOrCreateShared(townId, areaId);
        room.Join(_session);
        Console.WriteLine($"[s4] session={_session.Id} op132 back-to-village char '{character.Name}' -> {townId}/{areaId} ({x},{y}) room members={room.Count}");

        // Push the updated roster to the members who were already here.
        {
            var allPositions = room.Members.Select(m => (m.X, m.Y)).ToList();
            byte[] updated = TownEntryPackets.TownRoster(townId, allPositions);
            foreach (GameSession other in room.Members)
            {
                if (other.Id != _session.Id && other.SendAsync != null)
                    _ = other.SendAsync(new GameReply(S4Opcodes.AreaUsers, 0, updated));
            }
        }

        // Town entry sequence (same builders as op4).
        IReadOnlyDictionary<int, IReadOnlyList<AppearanceRow>> appearances = _characters.LoadAppearances(new[] { character });
        IReadOnlyList<AppearanceRow> rows = appearances.TryGetValue(character.Id, out var found) ? found : Array.Empty<AppearanceRow>();
        byte groupId = 1;
        byte channelId = (byte)(_session.ChannelId);
        string advName = _session.Account == null ? "" : _accounts.GetAdventureName(_session.Account.Id) ?? "";
        byte[] sub0 = SelfProfilePacket.Build(groupId, channelId, (ushort)_session.ServerId,
            character.Name, character.Job, character.GrowType, character.Level,
            advName, rows);
        byte[] sub1 = Type1Packet.Build(groupId, channelId, (ushort)_session.ServerId,
            exp: (ulong)character.Exp, hp: Leveling.MaxHp(character.Level), mp: Leveling.MaxMp(character.Level), appearances: rows);
        byte[] enter = TownEntryPackets.TownEnter(townId, areaId, x, y);
        var positions = room.Members.Select(m => (m.X, m.Y)).ToList();
        byte[] townRoster = TownEntryPackets.TownRoster(townId, positions);
        return new[]
        {
            new GameReply(S4Opcodes.UserInfo, 0, sub0),
            new GameReply(S4Opcodes.UserInfo, 0, sub1),
            new GameReply(Opcodes.TownPhase, 0, TownEntryPackets.TownPhase(40)),
            new GameReply(S4Opcodes.UserArea, 0, enter),
            new GameReply(S4Opcodes.AreaUsers, 0, townRoster),
        };
    }

    // ---- Raid (团本) framework, S4 only ----
    // op665 CREATE_RAID / op666 LEAVE_RAID / op667 START_RAID /
    // op696 RAID_MONSTER_HP (CSV cmd rows). Body layouts are
    // undefined in the CSVs/docs and no raid packet appears in any
    // capture, so every handler below accepts any body length and
    // every reply body is a minimal provisional shape (RaidPackets).
    // Entry mirrors the op15/op16 dungeon flow: create the group,
    // start it, and the raid dungeon is entered via noti 29
    // StartMap (map 76040, Boss actor). Solo entry for now --
    // 待接组队 (Party system not landed yet).

    private IReadOnlyList<GameReply> HandleCreateRaid(byte[] body)
    {
        // C2S op665 CREATE_RAID: create a raid group for the first
        // raid and make this session its leader. Entry gate: a
        // selected character at or above the raid's MinLevel.
        // Reply: noti 591 RAID_LIST (provisional: [u32 count=1]
        // [u32 groupId]) + noti 588 RAID_STATE (1B {0} = waiting).
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op665 create-raid ({body.Length}B); no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        RaidDefinition raid = RaidCatalog.FirstRaid;
        if (character.Level < raid.MinLevel)
        {
            Console.WriteLine($"[s4] session={_session.Id} op665 create-raid: level {character.Level} < {raid.MinLevel}; ignored");
            return Array.Empty<GameReply>();
        }
        if (_session.RaidGroupId.HasValue)
        {
            Console.WriteLine($"[s4] session={_session.Id} op665 create-raid: already in raid group {_session.RaidGroupId}; ignored");
            return Array.Empty<GameReply>();
        }
        RaidGroup group = RaidManager.Create(raid.Id, _session, raid.BossMaxHp);
        _session.RaidGroupId = group.GroupId;
        Console.WriteLine($"[s4] session={_session.Id} op665 create-raid ok: raid {raid.Id} map={raid.MapId} group={group.GroupId} leader='{character.Name}'");
        return new[]
        {
            new GameReply(S4Opcodes.RaidList, 0, RaidPackets.RaidListBody(group.GroupId)),
            new GameReply(S4Opcodes.RaidState, 0, RaidPackets.RaidStateBody(0)),
        };
    }

    private IReadOnlyList<GameReply> HandleLeaveRaid(byte[] body)
    {
        // C2S op666 LEAVE_RAID: leave the raid group. In a raid
        // dungeon -> leave the group and return to town via the
        // op132 path (same town entry sequence). Waiting in town
        // -> just leave the group, reply noti 588 RAID_STATE
        // 1B {0} (provisional).
        if (_session.RaidGroupId is not int groupId)
        {
            Console.WriteLine($"[s4] session={_session.Id} op666 leave-raid ({body.Length}B); not in a raid; ignored");
            return Array.Empty<GameReply>();
        }
        RaidManager.Leave(groupId, _session);
        _session.RaidGroupId = null;
        Console.WriteLine($"[s4] session={_session.Id} op666 leave-raid: left group {groupId}");
        if (_session.InDungeon)
            return HandleBackToVillage(body);
        return new[] { new GameReply(S4Opcodes.RaidState, 0, RaidPackets.RaidStateBody(0)) };
    }

    private IReadOnlyList<GameReply> HandleStartRaid(byte[] body)
    {
        // C2S op667 START_RAID: enter the raid dungeon. Requires
        // an existing raid group (op665 first) + a selected
        // character. Mirrors op16: leave the town room (broadcast
        // updated noti 24), set the raid map 76040 grid (0,0),
        // spawn the Boss, reply noti 596 START_RAID (1B {1},
        // provisional) + noti 29 StartMap with the Boss actor,
        // and queue the per-room notices.
        if (_session.RaidGroupId is not int groupId
            || !RaidManager.TryGet(groupId, out RaidGroup? group)
            || group == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op667 start-raid ({body.Length}B); no raid group; ignored");
            return Array.Empty<GameReply>();
        }
        if (_session.SelectedCharacter == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op667 start-raid: no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        RaidDefinition raid = RaidCatalog.FirstRaid;
        group.State = RaidState.Started;

        // Leave the town room and push the updated roster to whoever remains.
        TownRoom? room = _session.CurrentRoom;
        if (room != null)
        {
            int townId = room.TownId;
            room.Leave(_session);
            var allPositions = room.Members.Select(m => (m.X, m.Y)).ToList();
            byte[] updated = TownEntryPackets.TownRoster(townId, allPositions);
            foreach (GameSession other in room.Members)
            {
                if (other.SendAsync != null)
                    _ = other.SendAsync(new GameReply(S4Opcodes.AreaUsers, 0, updated));
            }
        }

        _session.CurrentMapId = raid.MapId;
        _session.CurrentGridX = 0;
        _session.CurrentGridY = 0;
        IReadOnlyList<StartMapActor> actors = new[] { RaidCatalog.BossActor(raid) };
        CombatService.SpawnRoom(_session, actors);
        // Boss HP override: SpawnRoom gives every monster 100 HP;
        // the raid Boss uses the raid's stand-in max HP instead.
        _session.MonsterHp[raid.BossEntityId] = raid.BossMaxHp;
        byte[] startMap = StartMapPacket.Build(0, 0, raid.MapId, actors);
        Console.WriteLine($"[s4] session={_session.Id} op667 start-raid: group {groupId} map={raid.MapId} boss={raid.BossTemplateId} hp={raid.BossMaxHp} noti 29 StartMap {startMap.Length}B");
        foreach (GameReply notice in RoomInteractionPackets.RoomSequenceForRoom(0, 0,
            S4Opcodes.DeathTowerMapNoti, S4Opcodes.ExpNoti, S4Opcodes.FinishLoadingNoti))
            if (notice.Type == 0) _session.PendingRoomNotices.Enqueue(notice);
        return new[]
        {
            new GameReply(S4Opcodes.StartRaidNoti, 0, RaidPackets.StartRaidBody()),
            new GameReply(S4Opcodes.StartMap, 0, startMap),
        };
    }

    private IReadOnlyList<GameReply> HandleRaidMonsterHp(byte[] body)
    {
        // C2S op696 RAID_MONSTER_HP: the client asks for the Boss
        // HP. Reply noti 635 RAID_MONSTER_HP, provisional minimal
        // body [u32 hp][u32 maxHp]. Outside a raid dungeon ->
        // ignored.
        if (_session.RaidGroupId is not int groupId
            || !RaidManager.TryGet(groupId, out RaidGroup? group)
            || group == null
            || !_session.InDungeon)
        {
            Console.WriteLine($"[s4] session={_session.Id} op696 raid-monster-hp ({body.Length}B); not in a raid dungeon; ignored");
            return Array.Empty<GameReply>();
        }
        RaidDefinition raid = RaidCatalog.FirstRaid;
        int hp = _session.MonsterHp.TryGetValue(raid.BossEntityId, out int h) ? h : 0;
        Console.WriteLine($"[s4] session={_session.Id} op696 raid-monster-hp: boss hp={hp}/{raid.BossMaxHp}");
        return new[] { new GameReply(S4Opcodes.RaidMonsterHpNoti, 0, RaidPackets.RaidMonsterHpBody(hp, raid.BossMaxHp)) };
    }

    private IReadOnlyList<GameReply> HandleSelectRaidRewardCard(byte[] body)
    {
        // C2S op661 SELECT_RAID_REWARD_CARD: pick one of the reward
        // cards offered by noti 601 after the Boss died. Body is
        // 4B [u32 cardIndex LE] (designed -- the CSV names the
        // opcode only, no capture exists). 4B is not Twofish
        // block-aligned (661 % 14 = 3), so it arrives as plaintext.
        // Success: the card's item goes to the bag, reply op661 ack
        // (same-opcode ack, op29/op80 precedent) + noti 14 bag
        // refresh (DropPackets builder, same as pickup). Any
        // failure (no character, no raid group, Boss not dead yet,
        // no cards offered, card already claimed, index out of
        // range): log only, no reply -- a stale/duplicate pick must
        // not disconnect the client, same fire-and-forget rule as
        // op43 pickup.
        if (!RaidPackets.TryParseSelectRewardCard(body, out uint cardIndex))
        {
            Console.WriteLine($"[s4] session={_session.Id} op661 select-raid-reward-card bad body ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op661 select-reward-card {cardIndex}: no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        if (_session.RaidGroupId is not int groupId
            || !RaidManager.TryGet(groupId, out RaidGroup? group)
            || group == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op661 select-reward-card {cardIndex}: not in a raid group; ignored");
            return Array.Empty<GameReply>();
        }
        if (!group.TryClaimReward((int)cardIndex, out uint itemId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op661 select-reward-card {cardIndex}: no cards offered / already claimed / index out of range (group {groupId}, state {group.State}); ignored");
            return Array.Empty<GameReply>();
        }
        _characters.AddInventoryItem(character.Id, itemId, 1);
        uint gold = _characters.GetGold(character.Id);
        IReadOnlyList<(uint ItemId, uint Count)> items = _characters.GetInventory(character.Id);
        Console.WriteLine($"[s4] session={_session.Id} op661 select-reward-card {cardIndex}: char '{character.Name}' picked raid reward item {itemId} (gold {gold}, bag rows {items.Count})");
        return new[]
        {
            new GameReply(S4Opcodes.SelectRaidRewardCard, 0,
                RaidPackets.RaidRewardPickAckBody((byte)cardIndex, itemId)),
            new GameReply(S4Opcodes.UpdateItemList, 0,
                DropPackets.UpdateItemList(gold, items)),
        };
    }

    // ---- end raid ----

    private IReadOnlyList<GameReply> HandleState1930(byte[] body)
    {
        // C2S op1930 (96-212B): fire-and-forget client state sync.
        // Proven by game-19-10: NO S2C reply follows it (17 op1930s
        // in session 9fea80c7 -> 0 S2C op38; noti 38 is DIE_MONSTER,
        // not a movement echo). Body = 22B fixed prefix + opaque
        // blob; no position is decodable, so nothing is updated.
        if (MovementPackets.TryParseState1930(body, out var header))
        {
            Console.WriteLine($"[s4] session={_session.Id} op1930 state ({body.Length}B) wellFormed={header.IsWellFormed} lenField={header.LengthField} innerLen={header.InnerLength} field21={header.Field21}; request received");
        }
        else
        {
            Console.WriteLine($"[s4] session={_session.Id} op1930 state too short ({body.Length}B); request received");
        }
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleSetUserArea(byte[] body)
    {
        // C2S op36 SET_USER_AREA (21B): no S2C reply follows it.
        // Single sample, fields unconfirmed -- log raw bytes.
        string hex = body.Length > 0 ? Convert.ToHexString(body) : "(empty)";
        Console.WriteLine($"[s4] session={_session.Id} op36 set-user-area ({body.Length}B) body={hex}; request received");
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleUseSkill(byte[] body)
    {
        // C2S op38 USE_SKILL (15B): [1:3]=skill id u16. Combat:
        // MP + cooldown + learned checks, damage to every alive
        // monster in the room, DIE_MONSTER (noti 38) per kill.
        // No reply when nothing dies / the use has no effect.
        // Drops: monsters that died in this use (diff of the room's
        // monster table before/after combat) each roll drops via
        // DropService; the noti 40 replies follow the DIE_MONSTER
        // replies in the same packet batch.
        if (!MovementPackets.TryParseUseSkill(body, out ushort skillId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op38 use-skill too short ({body.Length}B); request received");
            return Array.Empty<GameReply>();
        }
        Dictionary<int, uint> before = _session.MonsterKind.ToDictionary(kv => kv.Key, kv => kv.Value);
        IReadOnlyList<GameReply> deaths = _combat.UseSkill(_session, skillId, S4Opcodes.DieMonster);
        if (deaths.Count == 0)
            return deaths;
        var replies = new List<GameReply>(deaths);
        // EXP: one noti 37 (96B) per killed monster, in entity order
        // -- game-19-10: a 96B EXP (exp u32 at [1:5]) follows each
        // DIE_MONSTER. The raid Boss pays the raid placeholder
        // instead of its template rate (its template is 75025).
        foreach (var kv in before)
        {
            if (_session.MonsterKind.ContainsKey(kv.Key))
                continue;
            long gain = _session.RaidGroupId.HasValue && kv.Key == RaidCatalog.FirstRaid.BossEntityId
                ? Leveling.ExpForRaidBoss
                : Leveling.ExpForKill(kv.Value);
            replies.AddRange(GrantExp(gain, $"kill template {kv.Value} (entity {kv.Key})"));
        }
        foreach (var kv in before)
        {
            if (_session.MonsterKind.ContainsKey(kv.Key))
                continue;
            replies.AddRange(_drops.RollForKill(_session, kv.Value));
            // ABYSS EPIC: this entity's death rolled an epic hit in
            // combat (see GameSession.EpicDropEntities). Turn it into
            // a real ground item (noti 40) right after this kill's
            // normal drops, so op43 can pick it up. Consumed here, so
            // the entry never survives past this call.
            if (_session.EpicDropEntities.TryGetValue(kv.Key, out int epicOrdinal))
            {
                _session.EpicDropEntities.Remove(kv.Key);
                replies.AddRange(_drops.GrantEpicDrop(_session, epicOrdinal));
            }
        }
        // RAID: if this cast killed the raid Boss, the raid is cleared:
        // append noti 602 RAID_RESULT (1B {1}, provisional) and mark
        // the group Finished. (The Boss death already produced a
        // DIE_MONSTER + drops above; this only adds the clear notice.)
        if (_session.RaidGroupId is int raidGroupId
            && before.ContainsKey(RaidCatalog.FirstRaid.BossEntityId)
            && !_session.MonsterKind.ContainsKey(RaidCatalog.FirstRaid.BossEntityId)
            && RaidManager.TryGet(raidGroupId, out RaidGroup? raidGroup)
            && raidGroup != null)
        {
            raidGroup.State = RaidState.Finished;
            Console.WriteLine($"[s4] session={_session.Id} raid boss died; raid group {raidGroupId} cleared -> noti 602 RAID_RESULT");
            replies.Add(new GameReply(S4Opcodes.RaidResult, 0, RaidPackets.RaidResultBody()));
            // REWARD (step 1): offer the 4 reward cards and send the
            // list (noti 601) right after the clear notice. The
            // client picks one with op661; the pick is validated
            // against the group state (see HandleSelectRaidRewardCard).
            raidGroup.OfferRewards(RaidCatalog.RewardCardItemIds);
            replies.Add(new GameReply(S4Opcodes.RaidRewardList, 0,
                RaidPackets.RaidRewardListBody(RaidCatalog.RewardCardItemIds)));
        }
        return replies;
    }

    private IReadOnlyList<GameReply> HandleGetItem(byte[] body)
    {
        // C2S op43 GET_ITEM (pickup request, 4B [u32 groundId LE]):
        // DropService grants the item (or logs + ignores a stale /
        // unknown ground id, with no reply).
        if (!DropPackets.TryParseGetItem(body, out uint groundId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op43 get-item bad body ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        return _drops.Pickup(_session, groundId);
    }

    private IReadOnlyList<GameReply> HandleBuySkill(byte[] body)
    {
        // C2S op29 BUY_SKILL: [0]=page, [1]=count, 4B entries
        // (u16 skillId, refund flag, level operand), context byte,
        // folded-MD5 trailer when the business body is <= 400B.
        // Reply is the op29 ack (success: remainSp/remainTp + entries;
        // failure: [0]=0, [1]=errorCode).
        if (!SkillCatalog.TryParseBuySkill(body, out var request) || request == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op29 buy-skill bad body ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op29 buy-skill: no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        var results = new List<(ushort SkillId, byte Level)>();
        foreach (var entry in request.Entries)
        {
            var (code, newLevel, remainSp) = _skills.Apply(character.Id, character.Job, character.Level,
                entry.SkillId, entry.IsRefund, entry.LevelOperand);
            if (code != 0)
            {
                Console.WriteLine($"[s4] session={_session.Id} op29 buy-skill skill={entry.SkillId} refund={entry.IsRefund} operand={entry.LevelOperand}: failed code={code}");
                return new[] { new GameReply(S4Opcodes.BuySkill, 0, SkillCatalog.BuildBuySkillError((byte)code)) };
            }
            Console.WriteLine($"[s4] session={_session.Id} op29 buy-skill skill={entry.SkillId} refund={entry.IsRefund} operand={entry.LevelOperand}: level={newLevel} remainSp={remainSp}");
            results.Add((entry.SkillId, (byte)newLevel));
        }
        int remain = _skills.RemainingSp(character.Id, character.Job, character.Level);
        byte[] ack = SkillCatalog.BuildBuySkillAck(request.Page, (ushort)remain, 0, results);
        return new[] { new GameReply(S4Opcodes.BuySkill, 0, ack) };
    }

    private IReadOnlyList<GameReply> HandleUpgradeItem(byte[] body)
    {
        // C2S op80 UPGRADE_ITEM (Kelly reinforcement, 4B [u32 itemId
        // LE] -- designed layout, UNVERIFIED, see
        // EnhancementPackets). The body arrives already XOR-decrypted
        // by the host (op80 -> cipher index 10, 4-byte blocks); a
        // non-aligned body arrives as plaintext and is parsed the
        // same way. EnhancementService validates ownership, gold
        // and max level, rolls, stores the new level, and replies
        // op80 result + noti 14 (bag refresh).
        if (!EnhancementPackets.TryParseUpgradeItem(body, out uint itemId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op80 upgrade-item bad body ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        return _enhance.Enhance(_session, itemId);
    }

    private IReadOnlyList<GameReply> HandleAmplify(byte[] body)
    {
        // C2S op205 INVEST_ITEM_AMPLIFY_OPTION (amplification, 4B
        // [u32 itemId LE] -- designed layout, UNVERIFIED, see
        // EnhancementPackets). The body arrives as plaintext (op205
        // -> cipher index 9, no algorithm assigned). The service
        // validates ownership, mutual exclusion with reinforcement,
        // gold and max level, rolls, stores the new amplify level,
        // and replies op205 result + noti 14 (bag refresh).
        if (!EnhancementPackets.TryParseAmplify(body, out uint itemId))
        {
            Console.WriteLine($"[s4] session={_session.Id} op205 amplify bad body ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        return _enhance.Amplify(_session, itemId);
    }

    private IReadOnlyList<GameReply> HandleDungeonSync(ushort opcode, byte[] body)
    {
        // C2S op1270 (0B) / op1715 (17B): client sync pings, sent
        // continuously in town and in dungeons. While in a dungeon
        // with queued room notices, each sync drains exactly one
        // (noti 143 -> noti 37 -> noti 30 per room, game-19-10).
        // In town, or with an empty queue, they are just pings.
        if (_session.InDungeon && _session.PendingRoomNotices.Count > 0)
        {
            GameReply next = _session.PendingRoomNotices.Dequeue();
            Console.WriteLine($"[s4] session={_session.Id} op{opcode} sync -> room notice noti {next.Opcode} ({next.Body.Length}B, {_session.PendingRoomNotices.Count} left)");
            return new[] { next };
        }
        // Character-select heartbeat: an unnamed account gets noti 1363
        // (adventure-name state) here, once, so the naming dialog pops
        // AFTER the anti-addiction notice screen ends -- not on top of
        // it. The notice takes a few seconds to dismiss; wait 4s after
        // login. Only at character select (no character picked yet).
        if (!_session.AdventureNameStateSent && _session.SelectedCharacter == null
            && _session.Account != null && _session.LoginAt != null
            && _accounts.GetAdventureName(_session.Account.Id) == null
            && (DateTimeOffset.UtcNow - _session.LoginAt.Value).TotalSeconds >= 4)
        {
            _session.AdventureNameStateSent = true;
            Console.WriteLine($"[s4] session={_session.Id} adventure-name dialog (noti 1363) after login +4s");
            return new[] { BuildAdventureNameState(_session.Account.Id) };
        }
        return Array.Empty<GameReply>();
    }

    // --- Party (S4 only; CSV opcodes + first principles, no 37.8 source) ---

    private IReadOnlyList<GameReply> HandleSetPartyInfo(byte[] body)
    {
        // C2S op12 SET_PARTY_INFO: create a party. The body layout is
        // undefined (no capture, no doc section) -- any length is
        // accepted, logged, and ignored. The sender becomes the leader.
        // Reply: noti 9 PARTY_INFO (1 member) to the creator.
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op12 set-party-info ({body.Length}B); no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        if (_parties.Create(_session) == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op12 set-party-info: already in a party; ignored");
            return Array.Empty<GameReply>();
        }
        Console.WriteLine($"[s4] session={_session.Id} op12 set-party-info: party created, leader '{character.Name}' (char {character.Id})");
        return new[] { new GameReply(S4Opcodes.PartyInfo, 0, PartyPackets.PartyInfo(_parties.MembersOf(_session))) };
    }

    private IReadOnlyList<GameReply> HandleLeaveParty(byte[] body)
    {
        // C2S op13 LEAVE_PARTY: leave the party. Body layout unknown --
        // any length accepted. The leaver gets noti 9 with 0 members
        // (panel clears); the remaining members get noti 9 with the
        // updated list. If the leader leaves, the next member in join
        // order becomes leader (PartyManager.Leave promotes implicitly:
        // Members[0] is always the leader).
        GameSession[]? remaining = _parties.Leave(_session);
        if (remaining == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op13 leave-party ({body.Length}B); not in a party; ignored");
            return Array.Empty<GameReply>();
        }
        Console.WriteLine($"[s4] session={_session.Id} op13 leave-party: left, remaining={remaining.Length}");
        if (remaining.Length > 0)
        {
            byte[] info = PartyPackets.PartyInfo(remaining);
            foreach (GameSession other in remaining)
            {
                if (other.SendAsync != null)
                    _ = other.SendAsync(new GameReply(S4Opcodes.PartyInfo, 0, info));
            }
        }
        return new[] { new GameReply(S4Opcodes.PartyInfo, 0, PartyPackets.EmptyPartyInfo()) };
    }

    private IReadOnlyList<GameReply> HandleWalkoutPartyMember(byte[] body)
    {
        // C2S op14 WALKOUT_PARTY_MEMBER: the leader kicks a member.
        // Body: [u32 targetCharacterId LE] at [0:4] (first-principles;
        // name fallback like op706). The kicked member gets noti 9
        // with 0 members; the remaining members (including the leader)
        // get noti 9 with the updated list.
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op14 walkout-party-member ({body.Length}B); no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        GameSession? target = ResolvePartyTarget(body);
        if (target == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op14 walkout-party-member: target not found in this town; ignored");
            return Array.Empty<GameReply>();
        }
        GameSession? kicked = _parties.Kick(_session, target.SelectedCharacter?.Id ?? 0);
        if (kicked == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op14 walkout-party-member: not leader, or target not in party; ignored");
            return Array.Empty<GameReply>();
        }
        GameSession[] remaining = _parties.MembersOf(_session);
        byte[] info = PartyPackets.PartyInfo(remaining);
        Console.WriteLine($"[s4] session={_session.Id} op14 walkout-party-member: kicked '{target.SelectedCharacter?.Name}' (char {target.SelectedCharacter?.Id}), remaining={remaining.Length}");
        if (kicked.SendAsync != null)
            _ = kicked.SendAsync(new GameReply(S4Opcodes.PartyInfo, 0, PartyPackets.EmptyPartyInfo()));
        foreach (GameSession other in remaining)
        {
            if (other.Id != _session.Id && other.SendAsync != null)
                _ = other.SendAsync(new GameReply(S4Opcodes.PartyInfo, 0, info));
        }
        return new[] { new GameReply(S4Opcodes.PartyInfo, 0, info) };
    }

    private IReadOnlyList<GameReply> HandleEntryIntoParty(byte[] body)
    {
        // C2S op706 ENTRY_INTO_PARTY: the party leader invites a player
        // to enter the party. Body: [u32 targetCharacterId LE] at [0:4]
        // (first-principles; a name body [u32 len][name] is accepted as
        // fallback when the id lookup fails). The invitee gets noti 658
        // ENTRY_PARTY_WAIT; the leader gets no reply here -- the
        // invitee's op707 accept triggers the noti 9 broadcast.
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op706 entry-into-party ({body.Length}B); no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        GameSession? target = ResolvePartyTarget(body);
        if (target == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op706 entry-into-party: target not found in this town; ignored");
            return Array.Empty<GameReply>();
        }
        if (!_parties.Invite(_session, target))
        {
            Console.WriteLine($"[s4] session={_session.Id} op706 entry-into-party: invite rejected (not leader / target busy / party full); ignored");
            return Array.Empty<GameReply>();
        }
        Console.WriteLine($"[s4] session={_session.Id} op706 entry-into-party: '{character.Name}' invited '{target.SelectedCharacter?.Name}' (char {target.SelectedCharacter?.Id}); noti 658 sent");
        if (target.SendAsync != null)
            _ = target.SendAsync(new GameReply(S4Opcodes.EntryPartyWait, 0, PartyPackets.EntryPartyWait(_session)));
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleEntryIntoPartyFinish(byte[] body)
    {
        // C2S op707 ENTRY_INTO_PARTY_FINISH: the invitee accepts a
        // pending invite and enters the party. Body layout unknown --
        // any length accepted. AcceptInvite is atomic (pending-invite
        // check + add under one lock), so two accepts cannot race past
        // the 4-member cap. Reply to the acceptor: noti 9 (full list)
        // + noti 659 (joined char id); the same two go to the other
        // members via SendAsync.
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op707 entry-into-party-finish ({body.Length}B); no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        Party? party = _parties.AcceptInvite(_session);
        if (party == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op707 entry-into-party-finish: no pending invite, or party full/gone; ignored");
            return Array.Empty<GameReply>();
        }
        GameSession[] members = _parties.MembersOf(_session);
        byte[] info = PartyPackets.PartyInfo(members);
        byte[] joined = PartyPackets.EntryIntoPartyFinish(character.Id);
        Console.WriteLine($"[s4] session={_session.Id} op707 entry-into-party-finish: '{character.Name}' joined party, members={members.Length}");
        foreach (GameSession other in members)
        {
            if (other.Id != _session.Id && other.SendAsync != null)
            {
                _ = other.SendAsync(new GameReply(S4Opcodes.PartyInfo, 0, info));
                _ = other.SendAsync(new GameReply(S4Opcodes.EntryIntoPartyFinishNoti, 0, joined));
            }
        }
        return new[]
        {
            new GameReply(S4Opcodes.PartyInfo, 0, info),
            new GameReply(S4Opcodes.EntryIntoPartyFinishNoti, 0, joined),
        };
    }

    // --- Cash shop (商城), S4 only, step 1: list + buy + cera deduction ---
    // Evidence: C2S op63 CERA is 0B (HF/game-24, sent during town
    // entry); S2C noti 53 is 16B CAPTURED ([0]=01, [1:5]=cera u32 LE).
    // The buy body (8B, [u32 itemId LE][u32 count LE]) and the list /
    // cash-inventory bodies are DESIGNED (see CashShopPackets) -- no
    // list packet exists in the S4 CSVs, the catalog is client-side
    // data in the real client. Cera lives on the ACCOUNT (see
    // CashShopStore); bought items go straight to the character's
    // bag (character_inventory), not to a cash-inventory staging
    // area -- that is why op362 PICKUP_CERA_ITEM is log-only.

    private IReadOnlyList<GameReply> HandleCera()
    {
        // C2S op63 CERA (0B): the client asks its cera balance
        // (town entry, after op4). Reply: noti 53 (16B, [0]=01,
        // [1:5]=balance u32 LE). Cipher index 11 = passthrough, so
        // both the 0B request and the 16B reply are plaintext even
        // with --s4-encrypt-replies.
        if (_session.Account == null)
            _session.Account = ResolveAccount(null);
        uint cera = _shop.GetCera(_session.Account.Id);
        Console.WriteLine($"[s4] session={_session.Id} op63 cera: account {_session.Account.Id} balance={cera}");
        return new[] { new GameReply(S4Opcodes.CeraNoti, 0, CashShopPackets.CeraBalance(cera)) };
    }

    private IReadOnlyList<GameReply> HandleCheckShopEntrance()
    {
        // C2S op876 CHECK_SHOP_ENTRANCE (0B): the client asks what
        // the shop sells. Reply echoes the request opcode (876),
        // type 1, with the server catalog -- the same echo pattern
        // as the name-check replies (op693/684). Body (designed):
        // [u32 count LE][per item: u32 itemId LE][u32 priceCera LE]
        // [u8 kind]. 0B request is XTEA passthrough (op876 ->
        // cipher index 8, non-aligned); the reply is plaintext by
        // default, XTEA-encrypted with --s4-encrypt-replies.
        Console.WriteLine($"[s4] session={_session.Id} op876 check-shop-entrance: catalog {CashShop.Catalog.Count} items");
        return new[] { new GameReply(S4Opcodes.CheckShopEntrance, 1, CashShopPackets.ShopList(CashShop.Catalog)) };
    }

    private IReadOnlyList<GameReply> HandleCashInventory()
    {
        // C2S op363 CASH_INVENTORY: the client asks its shop purchase
        // history. Reply: noti 316 (designed: [u32 count LE][per
        // purchase: u32 itemId LE][u32 count LE][u32 priceCera LE]).
        // Cipher index 13 = passthrough, so the request is plaintext.
        if (_session.Account == null)
            _session.Account = ResolveAccount(null);
        IReadOnlyList<CashPurchase> purchases = _shop.ListPurchases(_session.Account.Id);
        Console.WriteLine($"[s4] session={_session.Id} op363 cash-inventory: {purchases.Count} purchases");
        return new[] { new GameReply(S4Opcodes.CashInventoryNoti, 0, CashShopPackets.CashInventory(purchases)) };
    }

    private IReadOnlyList<GameReply> HandleBuyCerashopItem(byte[] body)
        => BuyCerashopItem(body, S4Opcodes.BuyCerashopItem);

    // C2S op252 BUY_CERASHOP_LIMIT_ITEM (step 2): the dedicated
    // limited-item buy command (CSV cmd 252). Same 8B body
    // ([u32 itemId LE][u32 count LE], XTEA-decrypted by the host --
    // op252 -> cipher index 0) and the same buy flow as op64,
    // including the limit check. Which opcode the real client uses
    // for a limited item (op64 or op252) is unproven -- both paths
    // are wired so either works.
    private IReadOnlyList<GameReply> HandleBuyCerashopLimitItem(byte[] body)
        => BuyCerashopItem(body, S4Opcodes.BuyCerashopLimitItem);

    private IReadOnlyList<GameReply> BuyCerashopItem(byte[] body, ushort opcode)
    {
        // C2S BUY (8B, [u32 itemId LE][u32 count LE] -- the body
        // arrives XTEA-decrypted by the host). Validate (known item,
        // count 1..99, per-character limit, balance covers price x
        // count) -> atomic cera deduction -> grant to the bag ->
        // record the purchase. Replies, in order: noti 53 (new
        // balance), noti 14 (bag refresh, same builder as pickup),
        // noti 316 (purchase history).
        // Failure modes: unknown item / invalid count / no character
        // -> log, no reply (no error packet is defined in the CSVs);
        // insufficient cera / purchase limit reached -> log + noti 53
        // with the UNCHANGED balance (the client can show "点券不足"
        // from that alone; no packet exists to carry a distinct
        // limit-rejection code, so the two rejections look the same
        // on the wire and differ only in the server log).
        if (!CashShopPackets.TryParseBuy(body, out uint itemId, out uint count))
        {
            Console.WriteLine($"[s4] session={_session.Id} op{opcode} buy-cerashop-item bad body ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        Character? character = _session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op{opcode} buy item={itemId} x{count}: no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        if (_session.Account == null)
            _session.Account = ResolveAccount(null);
        CashShopItem? item = CashShop.TryGet(itemId);
        if (item == null)
        {
            Console.WriteLine($"[s4] session={_session.Id} op{opcode} buy item={itemId} x{count}: unknown item; ignored");
            return Array.Empty<GameReply>();
        }
        if (count < 1 || count > 99)
        {
            Console.WriteLine($"[s4] session={_session.Id} op{opcode} buy item={itemId} x{count}: invalid count; ignored");
            return Array.Empty<GameReply>();
        }
        // Step 2: per-character purchase limit (fashion items: 1).
        // Checked before the cera deduction so a refused buy never
        // touches the balance.
        if (item.IsLimited)
        {
            int bought = _shop.GetPurchasedCount(character.Id, itemId);
            if (bought + (int)count > (int)item.LimitPerCharacter)
            {
                uint balance = _shop.GetCera(_session.Account.Id);
                Console.WriteLine($"[s4] session={_session.Id} op{opcode} buy item={itemId} x{count}: purchase limit reached (bought {bought}, limit {item.LimitPerCharacter} per character); reply noti 53 unchanged");
                return new[] { new GameReply(S4Opcodes.CeraNoti, 0, CashShopPackets.CeraBalance(balance)) };
            }
        }
        uint totalPrice = item.PriceCera * count;
        if (!_shop.TryDeductCera(_session.Account.Id, totalPrice))
        {
            uint balance = _shop.GetCera(_session.Account.Id);
            Console.WriteLine($"[s4] session={_session.Id} op{opcode} buy item={itemId} x{count}: insufficient cera (need {totalPrice}, have {balance}); reply noti 53 unchanged");
            return new[] { new GameReply(S4Opcodes.CeraNoti, 0, CashShopPackets.CeraBalance(balance)) };
        }
        _characters.AddInventoryItem(character.Id, itemId, (int)count);
        _shop.RecordPurchase(_session.Account.Id, character.Id, itemId, count, totalPrice);
        uint newBalance = _shop.GetCera(_session.Account.Id);
        uint gold = _characters.GetGold(character.Id);
        IReadOnlyList<(uint ItemId, uint Count)> items = _characters.GetInventory(character.Id);
        IReadOnlyList<CashPurchase> purchases = _shop.ListPurchases(_session.Account.Id);
        Console.WriteLine($"[s4] session={_session.Id} op{opcode} buy item={itemId} x{count}: ok, -{totalPrice} cera (balance {newBalance}), granted to '{character.Name}' bag");
        return new[]
        {
            new GameReply(S4Opcodes.CeraNoti, 0, CashShopPackets.CeraBalance(newBalance)),
            new GameReply(S4Opcodes.UpdateItemList, 0, DropPackets.UpdateItemList(gold, items)),
            new GameReply(S4Opcodes.CashInventoryNoti, 0, CashShopPackets.CashInventory(purchases)),
        };
    }

    // Resolve an invite/kick target inside the sender's current town
    // room (same-town only for now): by character id first
    // ([u32 charId LE] at [0:4]), then by name fallback ([u32 len][name]).
    private GameSession? ResolvePartyTarget(byte[] body)
    {
        TownRoom? room = _session.CurrentRoom;
        if (room == null)
            return null;
        if (PartyPackets.TryParseTargetCharacterId(body, out int charId))
        {
            GameSession? byId = room.Members.FirstOrDefault(m => m.SelectedCharacter?.Id == charId);
            if (byId != null)
                return byId;
        }
        if (PartyPackets.TryParseTargetName(body, out string name))
            return room.Members.FirstOrDefault(m => m.SelectedCharacter?.Name == name);
        return null;
    }

    // Resolve an account by Mid, creating it on first sight.
    // Order: launcher-verified Mid for this IP -> login MidText ->
    // PreloginMid -> the default ExpectedMid.
    private Account ResolveAccount(string? loginMidText)
    {
        string? mid = _accounts.GetMidByLoginSessionIp(_session.RemoteIp.ToString())
            ?? loginMidText
            ?? _session.PreloginMid;
        if (string.IsNullOrEmpty(mid) || mid == "0")
            mid = _session.PreloginMid;
        if (string.IsNullOrEmpty(mid) || mid == "0")
            mid = ExpectedMid;
        Account account = _accounts.GetOrCreateByMid(mid);
        _accounts.UpdateLastLogin(account.Id, _session.RemoteIp.ToString());
        return account;
    }
    private IReadOnlyList<GameReply> HandleAdventureName(ushort opcode,byte[] body)
    {
        ushort status=159;byte[] bytes=Array.Empty<byte>();
        if(_session.Account!=null && body.Length>=4){
            uint length=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body);
            if(length is >=2 and <=16 && length<=body.Length-4 && body.AsSpan(4+(int)length).IndexOfAnyExcept((byte)0)<0){
                bytes=body.AsSpan(4,(int)length).ToArray();
                try{
                    var gbk=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                    string name=gbk.GetString(bytes);
                    if(name.Length>0 && !string.IsNullOrWhiteSpace(name) && !name.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)) && gbk.GetBytes(name).SequenceEqual(bytes))
                        status=_accounts.CheckAdventureName(_session.Account.Id,name,opcode==1430);
                }catch(DecoderFallbackException){}catch(EncoderFallbackException){}
            }
        }
        byte[] response;
        if(status==0){response=new byte[5+bytes.Length];response[0]=1;System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(1),(uint)bytes.Length);bytes.CopyTo(response,5);}
        else{response=new byte[3];System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(1),status);}
        Console.WriteLine($"[s4-adventure] account={_session.Account?.Id} opcode={opcode} result={status} commit={opcode==1430}");
        return new[]{new GameReply(opcode,1,response)};
    }    private GameReply BuildAdventureNameState(int accountId)
    {
        byte[] name=Encoding.GetEncoding(936).GetBytes(_accounts.GetAdventureName(accountId) ?? "");
        byte[] body=new byte[5+name.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,(uint)name.Length);
        name.CopyTo(body,4);
        return new GameReply(1363,0,body);
    }}














