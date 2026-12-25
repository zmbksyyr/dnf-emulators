using System;
using System.Collections.Generic;
using System.Threading;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class GameConnectionState(long connectionId, int localPort, IPacketSink sink, LogicalSession session)
{
	private CharacterProjectionSink? projectionSink;

	private readonly CancellationTokenSource _disconnected = new CancellationTokenSource();

	private QuestAdventureState? questAdventure;

	public long ConnectionId { get; } = connectionId;

	public int LocalPort { get; } = localPort;

	public bool LocalPeer { get; init; }

	public IPacketSink Sink
	{
		get
		{
			if (projectionSink != null)
			{
				return projectionSink;
			}
			return sink;
		}
	}

	public long CharacterProjectionRevision => projectionSink?.Revision ?? 0;

	public CancellationToken Disconnected => _disconnected.Token;

	public Action? CloseTransport { get; init; }

	public LogicalSession Session { get; } = session;

	public GameFrameSplitter Splitter { get; } = new GameFrameSplitter();

	public GamePacketWriterUs110 Writer { get; } = new GamePacketWriterUs110();

	public List<string> Seen { get; } = new List<string>();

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

	public bool TutorialSettlementSent { get; set; }

	public bool TutorialSettlementKeyRequested { get; set; }

	public bool TutorialReturnSent { get; set; }

	public Cn115GmDungeonUsage? GmUsage { get; set; }

	public Func<bool>? GmPotionDisplayReady { get; set; }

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
				GmUsage?.Capture(this, value);
			}
			if (value != null && value != questAdventure)
			{
				ResetArtifactAvatar?.Invoke();
			}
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

	public bool PastQuestsPending { get; set; }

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

	public ushort? LastReturnSelectionSequence { get; set; }

	public ushort? LastExitSequence { get; set; }

	public bool ReturnRosterPending { get; set; }

	public long? PendingReturnTownCharacterId { get; set; }

	public ushort PendingReturnTownSequence { get; set; }

	public byte? SkillLevelSent { get; set; }

	public byte? CombatLevelSent { get; set; }

	public uint? ExplorerLevelSent { get; set; }

	public long? SkillSlotsReadyCharacter { get; set; }

	public long? HotkeysReadyCharacter { get; set; }

	public long? ClientSettingsReadyCharacter { get; set; }

	public long? RaidReadyCharacter { get; set; }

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

	public void TrackCharacterProjection()
	{
		if (projectionSink == null)
		{
			projectionSink = new CharacterProjectionSink(sink);
		}
	}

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
		HotkeySequence = null;
		HotkeyRequest = null;
		HotkeyReply = null;
		ClientSettingsReadyCharacter = null;
		RaidReadyCharacter = null;
		CheckedCharacterName = null;
		DungeonSelectionCharacterId = null;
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
		TutorialSettlementSent = false;
		TutorialSettlementKeyRequested = false;
		TutorialReturnSent = false;
		QuestAdventure = null;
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
		PastQuestsPending = false;
		PendingNpcRangeCallbacks.Clear();
		PendingTownTeleport = null;
	}
}
