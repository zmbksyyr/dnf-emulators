using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class GameConnectionState(long connectionId, int localPort, IPacketSink sink, LogicalSession session)
{
	private CharacterProjectionSink? projectionSink;
	private IPacketSink? townProjectionSink;

	private readonly CancellationTokenSource _disconnected = new CancellationTokenSource();

	internal LogicalSession.IdentityStamp? AdventureOwner { get; private set; }

	private QuestAdventureState? questAdventure;

    internal (LogicalSession.IdentityStamp Owner, uint Town, uint Area, DateTimeOffset Until)? RecentDungeonAbandon { get; set; }

	internal IReadOnlyDictionary<int, long>? PublishedRoster { get; set; }
    internal bool HadHiddenCharacters { get; set; }
    internal Cn110RaidCounterView? AsrahanRaidCounterView { get; set; }
    internal (LogicalSession.IdentityStamp Owner, string Week, int Limit)? TotalWarEntryView { get; set; }

    public long ConnectionId { get; } = connectionId;

	public int LocalPort { get; } = localPort;

	internal Func<GameConnectionState, long, CancellationToken, Task>? RestoreTownBuffBindings { get; set; }

	public Func<GameConnectionState, long, long, CancellationToken, Task>? RestoreTownCompanionSelection { get; set; }

	/// <summary>
	/// True while a companion-only town party (1 human leader + 1..3 offline same-account AI companions)
	/// has had its client-side town party frame temporarily dissolved before dungeon entry so DNF.exe
	/// enters solo (allowing gf115_elite_companion.dll to activate mode=2 AI companions) and automatically
	/// restores the native town party HUD on town return.
	/// </summary>
	public bool CompanionTownPartySuspended { get; set; }

	public Action<GameConnectionState, QuestAdventureState>? BindAiCompanionRun { get; set; }

	// Standalone raid-board scenes have no QuestAdventureState. Empty id denotes a noncombat field.
	internal string? BoardAiRunId { get; set; }

	internal long? AiCompanionLoginInitializedCharId { get; set; }

	/// <summary>
	/// True once this client process has completed at least one dungeon load (C37), ensuring
	/// ACE/TenProtect has decrypted dungeon-only code pages and gf115_elite_companion.dll has
	/// installed its N28/N29/StartMap hooks.
	/// </summary>
	internal bool AiCompanionHooksWarmed { get; set; }

	// Only a positive response from this game connection's launcher bridge permits
	// external guest slots. A room load (C37) is not a capability advertisement.
	internal long? TownCompanionBridgeAccount { get; set; }
	public bool CanDeployTownVisitors => TownCompanionBridgeAccount is long account && Session.AccountId == account;

	internal bool AiCompanionDungeonSelectionArmed { get; set; }

	internal DateTimeOffset AiCompanionLastColdStartRearmUtc { get; set; }

	internal (long LeaderCharacterId, long[] CompanionIds)? PendingAiCompanionDeployment { get; set; }

    public bool LocalPeer { get; set; }

    public System.Net.IPAddress? PeerAddress { get; init; }
    public System.Net.IPAddress? PeerPublicAddress { get; set; }
    public System.Net.IPAddress? PeerLocalAddress { get; set; }
    public ushort? PeerUdpPort { get; set; }
    public byte PeerNatType { get; set; }
    public uint? PeerUdpMtu { get; set; }
    public ulong RelaySessionKey { get; set; } = AllocateRelaySessionKey();
    internal string? LastUdpEndpointHex { get; set; }
    internal Cn115ChannelHandoffs.Proof? ChannelProof { get; set; }

    private static ulong AllocateRelaySessionKey()
    {
        Span<byte> bytes = stackalloc byte[8];
        ulong value;
        do
        {
            RandomNumberGenerator.Fill(bytes);
            value = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        } while (value == 0);
        return value;
    }

	public IPacketSink Sink
	{
		get
		{
			if (townProjectionSink != null) return townProjectionSink;
			if (projectionSink != null)
			{
				return projectionSink;
			}
			return sink;
		}
	}

	internal bool DungeonLifeReadyPending { get; set; }

	internal LogicalSession.IdentityStamp? AchievementOwner { get; set; }

	internal LogicalSession.IdentityStamp? FullInventorySent { get; set; }

	public long CharacterProjectionRevision => projectionSink?.Revision ?? 0;

	public CancellationToken Disconnected => _disconnected.Token;

	public Action? CloseTransport { get; set; }

	public LogicalSession Session { get; } = session;

	public GameFrameSplitter Splitter { get; } = new GameFrameSplitter();

	public GamePacketWriterUs110 Writer { get; } = new GamePacketWriterUs110();

	public List<string> Seen { get; } = new List<string>();

	public int SeenTotal { get; private set; }

	public int SeenOmitted { get; private set; }

	private readonly HashSet<uint> seenKeys = new HashSet<uint>();

	public void NoteSeen(byte category, ushort opCode)
	{
		SeenTotal++;
		uint key = ((uint)category << 16) | opCode;
		if (seenKeys.Contains(key))
		{
			return;
		}
		if (Seen.Count < 64)
		{
			seenKeys.Add(key);
			Seen.Add($"({category},{opCode})");
		}
		else
		{
			SeenOmitted++;
		}
	}

	public byte[]? Cn115KeyMaterial { get; set; }

	public (long Character, bool Active, string Day)? BlackDiamondProjection { get; set; }

	public byte Cn115ServerNo { get; set; }

	public byte Cn115ChannelNo { get; set; }

	public byte[]? CheckedCharacterName { get; set; }

	public ushort? RosterBackgroundSequence { get; set; }

	public byte[]? RosterBackgroundRequest { get; set; }

	public HashSet<ushort> CharacterDeletionRequests { get; } = new HashSet<ushort>();

	public Dictionary<ushort, (byte[] Body, bool Success)> CharacterOrderRequests { get; } = new Dictionary<ushort, (byte[], bool)>();

	public HashSet<(long Character, ushort Sequence)> MagicSealRequests { get; } = new HashSet<(long, ushort)>();

	public HashSet<(long Character, ushort Sequence)> QuestAbandonRequests { get; } = new HashSet<(long, ushort)>();

	public HashSet<(long Character, ushort Sequence)> ArtifactAvatarRequests { get; } = new HashSet<(long, ushort)>();

	public Action? ResetArtifactAvatar { get; set; }

	public Action? ResetDisguise { get; set; }

	public string ImageCommunicationSession { get; } = Guid.NewGuid().ToString("N");

	public HashSet<(long Character, ushort Sequence)> ImageCommunicationRequests { get; } = new HashSet<(long, ushort)>();

	public Dictionary<long, DateTimeOffset> ImageCommunicationUntil { get; } = new Dictionary<long, DateTimeOffset>();

	public long? DungeonSelectionCharacterId { get; set; }

	public bool SceneEntrySent { get; set; }

	public bool LoadingReplySent { get; set; }

	public byte[]? LastFatigueEnvelope { get; set; }

	public HashSet<ushort> SceneMonsterIds { get; } = new HashSet<ushort>();

	public HashSet<ushort> DeadSceneMonsterIds { get; } = new HashSet<ushort>();

	public byte SceneRoomIndex { get; set; }

	public uint? TutorialDungeonId { get; set; }

	public ushort TutorialEntityId { get; set; }

	public HashSet<ushort> NonBlockingSceneEntities { get; } = new HashSet<ushort>();

	public bool TutorialClearSent { get; set; }

	internal bool TutorialConfirmationSaved { get; set; }

	public bool TutorialSettlementSent { get; set; }

	public bool TutorialSettlementKeyRequested { get; set; }

	public bool TutorialReturnSent { get; set; }

	public Cn115GmDungeonUsage? GmUsage { get; set; }

	public Func<bool>? GmPotionDisplayReady { get; set; }

	public Action? GmPotionDisplayRelease { get; set; }

	public QuestAdventureState? QuestAdventure
	{
		get
		{
			return questAdventure;
		}
		set
		{
			if (value != null && value != questAdventure)
			{
				RecentDungeonAbandon = null;
				GmUsage?.Capture(this, value);
				BindAiCompanionRun?.Invoke(this, value);
			}
			if (value != null && value != questAdventure)
			{
				ResetArtifactAvatar?.Invoke();
			}
			if (value != null) BoardAiRunId = null;
			if (value != questAdventure) AdventureOwner = value == null ? null : Session.ReadIdentity();
			questAdventure = value;
		}
	}

	public (long Character, InventoryItemRecord Compass)? SelectedWeiyangCompass { get; set; }

	public Dictionary<(long Character, ushort Sequence), (sbyte Mode, int Slot, byte[] Response)> WeiyangRequests { get; } = new Dictionary<(long, ushort), (sbyte, int, byte[])>();

	public bool WeiyangRecoveryPending { get; set; }

	public int NextOrdinaryMonster { get; set; } = 10000;

	public uint NextOrdinaryDrop { get; set; } = 1u;

	public QuestAdventureProfile? PendingQuestContinuation { get; set; }

	public QuestAdventureProfile? PreviousQuestSettlement { get; set; }

	public QuestAdventureProfile? ReturnedQuestCinematic { get; set; }

	public (long Character, uint Town, uint Area, ushort Quest)? EnteredTownCinematic { get; set; }

	public bool QuestDungeonMenu { get; set; }

	internal sealed record PastQuestPreview(LogicalSession.IdentityStamp Owner, DateTimeOffset Until, IReadOnlySet<ushort> Quests)
	{
		internal bool Valid(LogicalSession session, DateTimeOffset now) => now < Until && session.Owns(Owner);

		// Never apply a partial plan: later rows can depend on a newly eligible earlier row.
		internal IReadOnlyList<ushort> Confirm(IReadOnlyList<ushort> current)
		{
			foreach (ushort id in current)
				if (!Quests.Contains(id)) return Array.Empty<ushort>();
			return current;
		}
	}

	internal PastQuestPreview? PastQuestsPending { get; set; }

	public bool QuestContinuationRetryRequested { get; set; }

	public uint QuestTownArea { get; set; }

	public uint? QuestTownId { get; set; }

	public (long Character, uint Cosmetic)? PendingTownTeleport { get; set; }

	public HashSet<int> QuestObservedCinematics { get; } = new HashSet<int>();

	public ushort QuestTownX { get; set; }

	public ushort QuestTownY { get; set; }

	public bool QuestProgressChanged { get; set; }

	public (long Character, byte[] Body)? ItemUseCountsView { get; set; }

	public (long Character, int Gauge)? WatcherGaugeView { get; set; }

	public (long Character, int Records, int Primeval)? AsrahanLibraryGaugeView { get; set; }

	public (long Character, int Gauge, int Safety)? ArbitratorGaugeView { get; set; }

	public Dictionary<ushort, PendingNpcRangeCallback> PendingNpcRangeCallbacks { get; } = new Dictionary<ushort, PendingNpcRangeCallback>();

	public HashSet<long> ProjectedSocialCompanionIds { get; } = new HashSet<long>();

	public ushort? LastReturnSelectionSequence { get; set; }

	public ushort? LastExitSequence { get; set; }

	public bool ReturnRosterPending { get; set; }

	public long? PendingReturnTownCharacterId { get; set; }

	public ushort PendingReturnTownSequence { get; set; }

	public byte? SkillLevelSent { get; set; }

	public byte? CombatLevelSent { get; set; }

	public uint? ExplorerLevelSent { get; set; }

	public (long Character, Cn110GuildCombatBonus Bonus)? LastGuildCombatBonusSent { get; set; }

	public long? SkillSlotsReadyCharacter { get; set; }

	public long? HotkeysReadyCharacter { get; set; }

	public long? ClientSettingsReadyCharacter { get; set; }

	public long? RaidReadyCharacter { get; set; }

	public ushort? ChatShortcutSequence { get; set; }
	public ushort? HotkeySequence { get; set; }

	public byte[]? HotkeyRequest { get; set; }

	public byte[]? HotkeyReply { get; set; }

	public ushort SkillSlotOperation { get; set; } = 28;

	public ushort? SkillSlotSequence { get; set; }

	public byte[]? SkillSlotRequest { get; set; }

	public byte[]? SkillSlotResponse { get; set; }

	public bool CompleteSkillCustomization { get; set; }

	public bool MailReady { get; set; }

	public long MailPollAt { get; set; }

	public string? MailSnapshot { get; set; }

	public bool StreamBroken { get; set; }

	public void TrackTownProjection(Action<ReadOnlyMemory<byte>> observe)
	{
		TrackCharacterProjection();
		townProjectionSink ??= new TownProjectionSink(projectionSink!, observe);
	}

	public void TrackCharacterProjection()
	{
		if (projectionSink == null)
		{
			projectionSink = new CharacterProjectionSink(sink);
		}
	}

	public System.Threading.Tasks.Task SendTownPeerAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct) => sink.SendAsync(frame, description, ct);

	public void CancelPendingOperations()
	{
		_disconnected.Cancel();
		ResetArtifactAvatar?.Invoke();
		ResetDisguise?.Invoke();
	}

	public void AbortConnection()
	{
		CancelPendingOperations();
		CloseTransport?.Invoke();
	}

	public void ResetCharacterState()
	{
		ItemUseCountsView = null;
		WatcherGaugeView = null;
		ArbitratorGaugeView = null;
		AsrahanLibraryGaugeView = null;
		HotkeysReadyCharacter = null;
		ChatShortcutSequence = null;
		HotkeySequence = null;
		HotkeyRequest = null;
		HotkeyReply = null;
		ClientSettingsReadyCharacter = null;
		RaidReadyCharacter = null;
		CheckedCharacterName = null;
		DungeonSelectionCharacterId = null;
		RecentDungeonAbandon = null;
		CombatLevelSent = null;
		ExplorerLevelSent = null;
		SkillLevelSent = null;
		SkillSlotsReadyCharacter = null;
		SkillSlotSequence = null;
		SkillSlotRequest = null;
		SkillSlotResponse = null;
		MailReady = false;
		MailPollAt = 0L;
		MailSnapshot = null;
		PendingReturnTownCharacterId = null;
		PendingReturnTownSequence = 0;
		SceneEntrySent = false;
		LoadingReplySent = false;
		SceneRoomIndex = 0;
		LastFatigueEnvelope = null;
		TutorialDungeonId = null;
		TutorialEntityId = 0;
		SceneMonsterIds.Clear();
		DeadSceneMonsterIds.Clear();
		NonBlockingSceneEntities.Clear();
		TutorialClearSent = false;
		TutorialConfirmationSaved = false;
		TutorialSettlementSent = false;
		TutorialSettlementKeyRequested = false;
		TutorialReturnSent = false;
		QuestAdventure = null;
		PendingAiCompanionDeployment = null;
		BoardAiRunId = null;
		AiCompanionLoginInitializedCharId = null;
		AiCompanionDungeonSelectionArmed = false;
		CompanionTownPartySuspended = false;
		PendingAiCompanionDeployment = null;
		ProjectedSocialCompanionIds.Clear();
		PendingQuestContinuation = null;
		SelectedWeiyangCompass = null;
		WeiyangRecoveryPending = false;
		WeiyangRequests.Clear();
		PreviousQuestSettlement = null;
		QuestDungeonMenu = false;
		QuestContinuationRetryRequested = false;
		NextOrdinaryMonster = 10000;
		NextOrdinaryDrop = 1u;
		QuestTownArea = 0u;
		QuestTownId = null;
		QuestTownX = 0;
		QuestTownY = 0;
		QuestObservedCinematics.Clear();
		QuestProgressChanged = false;
		ReturnedQuestCinematic = null;
		EnteredTownCinematic = null;
		PastQuestsPending = null;
		PendingNpcRangeCallbacks.Clear();
		PendingTownTeleport = null;
		ProjectedSocialCompanionIds.Clear();
	}
}
