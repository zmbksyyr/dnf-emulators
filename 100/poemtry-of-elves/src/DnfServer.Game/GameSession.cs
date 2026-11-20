// One game connection = one session. All state lives here, per connection.
// Nothing in a session is shared with another session; the only shared
// structure is TownRoom (explicit, per town), which sessions join/leave.

using System.Net;
using DnfServer.Game.Dungeon;
using DnfServer.Game.Items;
using DnfServer.Protocol;

namespace DnfServer.Game;

public sealed class GameSession
{
    public string AdvertisedGameIp { get; set; } = "127.0.0.1";

    public GameSession(Guid id, IPAddress remoteIp)
    {
        Id = id;
        RemoteIp = remoteIp;
    }

    public Guid Id { get; }
    public IPAddress RemoteIp { get; }

    // Send one framed reply to this session. Set by the host when the
    // connection is accepted; null until then. Used for room broadcasts
    // (a join/leave in the town pushes an updated op24 to the others).
    // The host serializes writes, so this is safe to call from another
    // session's handler.
    public Func<GameReply, Task>? SendAsync { get; set; }

    // Mid the client sent in prelogin (op1554). May be "0"/empty.
    public string? PreloginMid { get; set; }
    public bool PreloginAccepted { get; set; }

    // Per-session cipher key material (334 random bytes) and seed, sent to
    // the client in the on-connect op1. Used by the game cipher once it is
    // negotiated; in plaintext mode they are carried but not applied.
    public byte[] KeyMaterial { get; set; } = Array.Empty<byte>();
    public uint Seed { get; set; }

    // Resolved account (set at login). Null until login succeeds.
    public Account? Account { get; set; }

    // Channel this session connected on (set at accept). The channel id
    // is echoed in subtype-0 / subtype-1 (game-24: channel 24 -> 0x18).
    public int ChannelId { get; set; }

    // Server id echoed in subtype-0 / subtype-1 (game-24: 1).
    public int ServerId { get; set; } = 1;

    // Selected character (set at character select, op4).
    public Character? SelectedCharacter { get; set; }
    public bool SceneReadyCompleted { get; set; }

    // When the C2S op1 login completed (used to time the adventure-name
    // dialog: it must pop after the anti-addiction notice screen ends,
    // not on top of it). Null until login.
    public DateTimeOffset? LoginAt { get; set; }
    // Whether noti 1363 (adventure-name state) has been sent this session.
    public bool AdventureNameStateSent { get; set; }

    // Name bytes from a successful S4 name check (op693 / op684).
    // The op5 create gate requires the created name to match this
    // (the S4 client checks the name first, then creates with the
    // same name). Null when no name check has succeeded yet; the
    // create handler logs and proceeds in that case instead of
    // disconnecting. Cleared after a successful create (one-time).
    public byte[]? CheckedName { get; set; }

    // Current town location (set at town entry). Null while at select.
    public int? TownId { get; set; }
    public int? AreaId { get; set; }
    public int X { get; set; }
    public int Y { get; set; }

    // The town room this session is currently visible in, if any.
    public TownRoom? CurrentRoom { get; set; }

    // Area id from C2S op15 (enter dungeon selection). Recorded when
    // the client opens the selection screen; the minimal op27 reply
    // does not use it yet (all zero), it is kept for the real mapping.
    public uint? SelectDungeonAreaId { get; set; }

    // UDP endpoint reported by C2S op2 SET_UDP_IP_PORT (S4 only; 37.8
    // has no such packet -- its op2 is GET_USERINFO). Stored for P2P
    // relay (party/PVP/town sync); the server sends no reply to op2.
    // Layout (see S4GamePacketRouter.HandleSetUdpIpPort): NAT type,
    // inner (LAN) IPv4, outer (public) IPv4, port, MTU.
    public byte UdpNatType { get; set; }
    public IPAddress? UdpInnerIp { get; set; }
    public IPAddress? UdpOuterIp { get; set; }
    public ushort UdpPort { get; set; }
    public uint UdpMtu { get; set; }

    // Current dungeon room (set at dungeon entry, op16 -> op29).
    // Null while in town / at select.
    public uint? CurrentMapId { get; set; }
    public byte CurrentGridX { get; set; }
    public byte CurrentGridY { get; set; }

    // Raid group this session belongs to (S4 raid framework).
    // Null when not in a raid. Set at CREATE_RAID (op665), cleared
    // at LEAVE_RAID (op666). Solo entry for now -- 待接组队.
    // Note: returning to town with op132 does NOT clear this (the
    // player is still in the group, just not in the dungeon);
    // LEAVE_RAID is the clean exit.
    public int? RaidGroupId { get; set; }

    // Current MP (Lv.1: 1400, matching Type1). Set at character select;
    // skill use deducts from it. There is no MP-update packet yet, so
    // the client is not re-synced after a cast -- the value is tracked
    // here for gating only.
    public int CurrentMp { get; set; } = 1400;

    // Monsters alive in the current dungeon room: EntityId -> HP,
    // EntityId -> monster template id. Populated by CombatService
    // .SpawnRoom at every StartMap; cleared on leaving the dungeon.
    // HP is a server-side stand-in (100 per tutorial monster); the
    // client owns the real monster stats.
    public Dictionary<int, int> MonsterHp { get; } = new();
    public Dictionary<int, uint> MonsterKind { get; } = new();

    // Ground items in the current dungeon room: GroundId -> item.
    // Populated by DropService.RollForKill at monster death; consumed
    // by pickup (C2S op43 GET_ITEM). Cleared when entering a new
    // room (op16/op45) or returning to town (op132), so a drop never
    // survives into another room.
    public Dictionary<uint, GroundItem> GroundItems { get; } = new();

    // Next ground id to assign, per session, from 1. Monotonic:
    // ids are never reused within a session, so a stale pickup
    // request can never match a newer drop.
    public uint NextGroundId { get; set; } = 1;

    // Total monsters this session has killed in dungeons (feeds the
    // DIE_MONSTER firstByte; the capture's 9/7 read as kill counts).
    public int KillsInDungeon { get; set; }

    // Last use time per skill id, for cooldown gating.
    public Dictionary<ushort, DateTime> LastSkillUse { get; } = new();

    // True while the session is inside a dungeon room.
    public bool InDungeon => CurrentMapId.HasValue;

    // Abyss (hell party) mode, S4 only. HellPartySelected is set by
    // C2S cmd 1043 VERY_DIFFICULT_HELL_PARTY and consumed by the
    // next op16 (SELECT_DUNGEON). InAbyss is derived from the
    // current map id (76030-76032), so leaving the dungeon (op132
    // clears CurrentMapId) clears it automatically.
    public bool HellPartySelected { get; set; }
    public bool InAbyss => CurrentMapId.HasValue && AbyssDungeon.IsAbyssMap(CurrentMapId.Value);

    // Epic drops this session has rolled in the current abyss run
    // (feeds the DIE_MONSTER tailCount, the capture's drop-count
    // guess). Reset on abyss entry and on leaving the dungeon.
    public int AbyssEpicDrops { get; set; }

    // Entities whose death rolled an epic hit in abyss mode, mapped
    // to their epic ordinal (1-based, the value of AbyssEpicDrops
    // at roll time). Set by CombatService.UseSkill when the roll
    // hits; consumed by the router's drop loop in the SAME
    // HandleUseSkill call (DropService.GrantEpicDrop turns each
    // entry into a noti 40 ground item, then removes it). Never
    // survives past the call that created it, so no reset is
    // needed on room change / return to town.
    public Dictionary<int, int> EpicDropEntities { get; } = new();

    // Room notices queued at StartMap (op29), drained one per client
    // sync packet (C2S op1270 / op1715). Per room: op143, op37, op30
    // (game-19-10: one of each per room, paced by client syncs).
    public Queue<GameReply> PendingRoomNotices { get; } = new();
}


