using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Persistence.Model;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SelectCharacterHandler : IGameMessageHandler
{
	private sealed record TownQuestSelection(long Account, long Character, byte Group, byte[] Keys, string? Session,
		Cn115TitleSync.SelectionToken Selection, IReadOnlyList<QuestRecord> Active, ushort Sequence);

	private readonly ConditionalWeakTable<GameConnectionState, TownQuestSelection> townQuestSelections = new();

	private static bool IsCurrentTownSelection(GameConnectionState connection, TownQuestSelection selection, CancellationToken ct)
		=> !ct.IsCancellationRequested && connection.Cn115ServerNo == selection.Group
			&& ReferenceEquals(connection.Cn115KeyMaterial, selection.Keys) && ReferenceEquals(connection.Session.Token, selection.Session)
			&& Cn115TitleSync.IsCurrentSelection(connection, selection.Account, selection.Character, selection.Selection);

	private readonly ICharacterStore _characters;

	private readonly IAccountStore _accounts;

	private readonly IProtocolLog _log;

	private readonly Cn115BootstrapOptions _options;

	private readonly byte[] _prefix;

	private readonly byte[] _context;

	private readonly byte[] _flags;

	private readonly byte[] _entityState;

	private readonly byte[] _entityTail;

	private readonly byte[] _statsState;

	private readonly byte[] _combat;

	private readonly byte[] _skills;

	private readonly byte[] _statsFooter;

	private readonly byte[] _completeBody;

	private readonly byte[] _skillInfo = Array.Empty<byte>();

	private readonly Cn115Progression? _progression;

	private readonly Cn115Inventory? _inventory;

	private readonly Cn115Premiums? _premiums;

	private readonly Cn115SkillSlots? _skillSlots;

	private readonly Cn115RandomBoxes? _randomBoxes;

	private readonly SqliteUiGuideStore? _uiGuides;

	private readonly Cn115DefaultSkins? _defaultSkins;

	private readonly Cn115SynopsisReadHandler? _synopsis;

	private readonly Cn115StoryDigestHandler? _storyDigest;

	public Cn115CashBalanceHandler? CurrencyBalances { get; init; }

	public Cn115ExplorerClub? ExplorerClub { get; init; }

	public Cn115BoostUpTraining? Training { get; init; }

	public Cn115Odyssey? Odyssey { get; init; }

	public Cn115Storage? Storage { get; init; }

	public Cn115Skins? Skins { get; init; }

	public Cn115Hotkeys? Hotkeys { get; init; }

	public Cn115ClientSettingsHandler? ClientSettings { get; init; }

	public Cn115Fatigue? Fatigue { get; init; }

	public Cn115BlackDiamond? BlackDiamond { get; init; }

	public Cn115WishItemsHandler? Wishes { get; init; }

	public Cn115ActivityEvents? ActivityEvents { get; init; }

	/// <summary>Authenticated selection initializes only a missing PVF-backed machine.</summary>
	public Cn115ExpertStores? ExpertMachines { get; set; }

	public Cn115ExpertShopLifecycle? ExpertShops { get; set; }

	public Cn115ClientNotice469Handler? ClientNotices { get; set; }

    public Cn115WeeklyDungeon783Handler? WeeklyDungeonLayout { get; set; }

	public Cn115RawOption1394Handler? RawOption1394 { get; set; }

	public byte Category => 1;

	public ushort OpCode => 4;

	public Func<GameConnectionState, CharacterRecord, CancellationToken, Task>? RestoreAdventureAsync { get; set; }
	public Func<GameConnectionState, CharacterRecord, CancellationToken, Task> RestoreEndkeeperAsync { get; set; }

	public Func<GameConnectionState, CharacterRecord, CharacterRecord?>? ProjectChannelTown { get; init; }

	public Cn115SelectCharacterHandler(ICharacterStore characters, IAccountStore accounts, Cn115BootstrapOptions options, IProtocolLog log, Cn115Progression? progression = null, Cn115Inventory? inventory = null, Cn115Premiums? premiums = null, Cn115SkillSlots? skillSlots = null, Cn115RandomBoxes? randomBoxes = null, SqliteUiGuideStore? uiGuides = null, Cn115DefaultSkins? defaultSkins = null, Cn115SynopsisReadHandler? synopsis = null, Cn115StoryDigestHandler? storyDigest = null)
	{
		Cn115SelectCharacterHandler cn115SelectCharacterHandler = this;
		_characters = characters;
		_accounts = accounts;
		_options = options;
		_log = log;
		_progression = progression;
		_inventory = inventory;
        _inventory?.BindExpertJobs(characters);
		_premiums = premiums;
		_skillSlots = skillSlots;
		_randomBoxes = randomBoxes;
		_uiGuides = uiGuides;
		_defaultSkins = defaultSkins;
		_synopsis = synopsis;
		_storyDigest = storyDigest;
		UiGuideCn115.Build(Array.Empty<byte>(), Convert.FromHexString(options.UiGuideTrailerHex));
		if (options.SelectionStorageInitializationEnabled)
		{
			StorageInitializationCn115.Build(2, options.SelectionStorageCapacity);
		}
		byte supportedTownMaximumLevel = options.SupportedTownMaximumLevel;
		if ((supportedTownMaximumLevel < 1 || supportedTownMaximumLevel > 115) ? true : false)
		{
			throw new ArgumentException("Town restoration is only supported through the captured level-nine form");
		}
		_prefix = Convert.FromHexString(options.SelectionPrefixHex);
		_context = Convert.FromHexString(options.SelectionContextHex);
		_flags = Convert.FromHexString(options.TutorialFlagsHex);
		_entityState = Convert.FromHexString(options.TownEntityStateHex);
		_entityTail = Convert.FromHexString(options.TownEntityTailHex);
		_statsState = Convert.FromHexString(options.TownStatsStateHex);
		_combat = Convert.FromHexString(options.TownCombatHex);
		_skills = Convert.FromHexString(options.TownSkillsHex);
		_statsFooter = Convert.FromHexString(options.TownStatsFooterHex);
		_completeBody = Convert.FromHexString(options.TownCompleteBodyHex);
		if (options.TownCompleteEnabled && (!options.TownStatsEnabled || _completeBody.Length != 16))
		{
			throw new ArgumentException("Invalid completion notification trial configuration");
		}
		if (options.TownStatsEnabled && (!options.TownEntityEnabled || _statsState.Length != 252 || _combat.Length != 87 || _skills.Length % 3 != 0 || _skills.Length > 765 || _statsFooter.Length != 19))
		{
			throw new ArgumentException("Invalid town stats trial configuration");
		}
		if (options.TownEntityEnabled && (_entityState.Length != 164 || _entityTail.Length != 261))
		{
			throw new ArgumentException("Invalid town entity trial configuration");
		}
		if (_prefix.Length != 17 || _prefix[0] != 1 || _context.Length != 24 || _flags.Length > 255)
		{
			throw new ArgumentException("Invalid selection trial configuration");
		}
		if (options.TownSkillInfoEnabled)
		{
			if (!options.TownStatsEnabled || options.TownSkillSlots.Count != _skills.Length / 3 || options.TownSkillCommandsHex.Length != _skills.Length / 3)
			{
				throw new ArgumentException("Skill notification must match the mode1 skill list");
			}
			InitialSkillInfoCn115.Skill[] skills = (from i in Enumerable.Range(0, _skills.Length / 3)
				select new InitialSkillInfoCn115.Skill(options.TownSkillSlots[i], BinaryPrimitives.ReadUInt16LittleEndian(cn115SelectCharacterHandler._skills.AsSpan(i * 3)), cn115SelectCharacterHandler._skills[i * 3 + 2], Convert.FromHexString(options.TownSkillCommandsHex[i]))).ToArray();
			_skillInfo = InitialSkillInfoCn115.Build(options.TownSkillInfoHeader, skills);
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!_options.SelectionEnabled || connection.Session.State != SessionState.RosterReady)
		{
			_log.Write(ProtocolLogLevel.Warn, "SELECT", $"gate1 enabled={_options.SelectionEnabled} state={connection.Session.State}", connection.ConnectionId);
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long accountId2 = accountId.GetValueOrDefault();
		string accountName = connection.Session.AccountName;
		if (accountName == null)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length != 29)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
		if (((ReadOnlySpan<byte>)array.AsSpan(2)).IndexOfAnyExcept((byte)0) >= 0)
		{
			return;
		}
		ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(array);
		CharacterRecord character = _characters.List(accountId2).FirstOrDefault((CharacterRecord row) => row.Slot == slot);
		AccountRecord accountRecord = _accounts.FindAccount(accountName);
		if ((object)character == null || (object)accountRecord == null || accountRecord.AccountId != accountId2)
		{
			_log.Write(ProtocolLogLevel.Warn, "SELECT", "Requested slot is not owned by the authenticated account", connection.ConnectionId);
			return;
		}
		if (ProjectChannelTown != null && (object)ProjectChannelTown(connection, character) == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "SELECT", "Character cannot enter the selected special channel", connection.ConnectionId);
			return;
		}
		if (character.IsOdyssey && character.Level < (Odyssey?.Catalog.MaximumLevel ?? 115))
		{
			Cn115Odyssey? odyssey = Odyssey;
			if (odyssey == null || !odyssey.CanUseChannel(connection))
			{
				_log.Write(ProtocolLogLevel.Warn, "SELECT", "Odyssey character cannot enter this native channel type", connection.ConnectionId);
				return;
			}
		}
		if (_characters is ILeveledTutorialStateRepair tutorialRepair)
		{
			CharacterRecord? repaired = tutorialRepair.RepairLegacyTutorialGate(accountId2, character.Id);
			if (repaired == null)
			{
				_log.Write(ProtocolLogLevel.Warn, "SELECT", "Selected character disappeared during legacy tutorial-state repair", connection.ConnectionId);
				return;
			}
			if (!character.TutorialCompleted && repaired.TutorialCompleted)
			{
				_log.Write(ProtocolLogLevel.Info, "QUEST", $"Repaired stale tutorial gate for existing character={character.Id} level={character.Level}; no tutorial rewards granted", connection.ConnectionId);
			}
			character = repaired;
		}
		character = Training?.PrepareSelection(character) ?? character;
		if ((object)Training?.State(character) == null)
		{
			character = Odyssey?.PrepareSelection(character) ?? character;
		}
		if (_inventory != null && (!character.CreatedAsOdyssey || !character.TutorialCompleted) && !_inventory.EnsureStartingEquipment(character))
		{
			_log.Write(ProtocolLogLevel.Warn, "INVENTORY", $"Starting equipment could not be saved for character={character.Id}; selection deferred", connection.ConnectionId);
			return;
		}
		character = _progression?.RepairStoryExperience(character) ?? character;
		uint storyDigestLevel = _storyDigest?.Read(accountId2, character.Id) ?? 0;
		byte[] array2 = _prefix.ToArray();
		checked
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(1), (uint)accountRecord.CreatedAt.ToUnixTimeSeconds());
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(5), (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(9), (ushort)character.Id);
			Cn115Fatigue fatigue = Fatigue;
			if (fatigue != null)
			{
				CharacterFatigueState characterFatigueState = fatigue.Balance(accountId2, character.Id, fatigue.Clock.GetUtcNow());
				array2 = FatigueCn115.Selection(array2, characterFatigueState.Used, characterFatigueState.Limit);
			}
			byte[] emptySlot = new byte[6] { 255, 255, 0, 0, 0, 0 };
			IReadOnlyList<QuestRecord> source = _progression?.VisibleActive(accountId2, character.Id) ?.ToArray() ?? Array.Empty<QuestRecord>();
			byte[] firstSlots = RoleSelectionCn115.BuildQuestSlots((from q in source.Take(30)
				select (Id: q.Id, Remaining: q.Remaining)).ToArray());
			byte[][] lastSlots = (from _ in Enumerable.Range(0, 160)
				select emptySlot).ToArray();
			IReadOnlyList<byte> second = (_characters as ITutorialFlagStore)?.TutorialFlags(accountId2, character.Id) ?? Array.Empty<byte>();
			byte[] array3 = (character.TutorialCompleted ? Convert.FromHexString(_options.CompletedTutorialFlagsHex) : _flags).Concat(second).Distinct().Order()
				.ToArray();
			if (array3.Length > 101)
			{
				throw new InvalidDataException("115CN selection supports at most 101 tutorial flags");
			}
			// 黑钻特权族的运行期依赖：结算/翻牌/图标三条路径都要读 account_black_diamond，
			// 但 host 只把 Cn115BlackDiamond 注入到处理器（Game.dll 无法改 Server.dll 的装配），
			// 因此在最早可用点绑定一次（选角必先于任何副本结算）。
			Cn115BlackDiamondPremium.Bind(BlackDiamond);
			// 礼遇（独立系统，非 premium type）：host 装配无法注入新服务，同样在最早可用点自举，
			// 并按「账号+档位+角色+日」结算每日礼盒 / `[buy benefit]` 的一次性投递（邮件通道，幂等）。
			// 依据：etc/chn_privilegeservice.etc 全文 + 礼盒链，见 Cn115PrivilegeService 文件头。
			// 开关 DFO_PREMIUM_PRIVILEGE / _ACCOUNT 全 0 时本调用直接返回，不读库。
			Cn115PrivilegeRuntime.SettleOnSelect(accountId2, character.Id, _log);
			byte[][] privileges = (from row in (_premiums?.SelectionPrivileges(accountId2) ?? Array.Empty<byte[]>()).Concat(BlackDiamond?.SelectionPrivileges(accountId2) ?? Array.Empty<byte[]>())
				group row by row[0] into @group
				select @group.OrderByDescending((byte[] row) => BinaryPrimitives.ReadInt64LittleEndian(row.AsSpan(1))).First()).ToArray();
			CharacterRecord characterRecord = ((ProjectChannelTown == null) ? character : (ProjectChannelTown(connection, character) ?? throw new InvalidDataException("Special channel admission changed during selection")));
			_log.Write(ProtocolLogLevel.Info, "SELECT", $"channel projection conn={connection.ConnectionId} in=({character.TownId},{character.AreaId}) out=({characterRecord.TownId},{characterRecord.AreaId})", connection.ConnectionId);

			byte[] context = RoleSelectionCn115.BuildContext(_context, (from q in source.Skip(30)
				select (Id: q.Id, Remaining: q.Remaining)).ToArray(), characterRecord.TownId);
			byte[] array4 = RoleSelectionCn115.Build(new RoleSelectionCn115.Body(array2, privileges, CurrencyBalances?.ReadPaidBalance(accountId2) ?? 0u, firstSlots, context, 0, array3, new byte[7], lastSlots, 0, Array.Empty<byte[]>()));
			using MemoryStream output = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(array4);
			}
			if (ClientSettings != null)
			{
				await ClientSettings.RestoreAccountAsync(connection, accountId2, ct);
			}
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 4, Cn115PacketCipher.Transform(keys, 4, output.ToArray(), encrypt: true), compressed: true), "CN115 selection reply (configured context and tutorial flags)", ct).ConfigureAwait(continueOnCapturedContext: false);
			connection.ResetArtifactAvatar?.Invoke();
			connection.ResetDisguise?.Invoke();
			connection.ResetExpertShop?.Invoke();
			connection.Session.SelectCharacter(character.Id);
            Cn115TitleSync.OnCharacterSelected(connection, accountId2, character.Id);
			var townQuests = new TownQuestSelection(accountId2, character.Id, connection.Cn115ServerNo, keys,
				connection.Session.Token, Cn115TitleSync.CaptureSelection(connection), source,
				BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
			townQuestSelections.AddOrUpdate(connection, townQuests);
			_inventory?.ArtifactAvatars?.Reset(character.Id);
			connection.HotkeysReadyCharacter = null;
			connection.ClientSettingsReadyCharacter = null;
			connection.RaidReadyCharacter = null;
			connection.HotkeySequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			connection.HotkeyRequest = null;
			connection.HotkeyReply = null;
			connection.SkillSlotsReadyCharacter = null;
			connection.SkillSlotSequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			connection.SkillSlotRequest = null;
			connection.SkillSlotResponse = null;
			connection.QuestObservedCinematics.Clear();
			connection.PendingQuestContinuation = null;
			connection.PreviousQuestSettlement = null;
			connection.SelectedWeiyangCompass = null;
			connection.WeiyangRecoveryPending = false;
			connection.ReturnedQuestCinematic = null;
			connection.EnteredTownCinematic = null;
			connection.QuestContinuationRetryRequested = false;
			connection.QuestTownId = null;
			connection.QuestProgressChanged = false;
			connection.PendingNpcRangeCallbacks.Clear();
				_inventory?.EnsureFixedExpirations(character);
				_inventory?.PruneExpiredItems(character);
			if (ExpertMachines != null)
			{
				try { Cn115ExpertRepairRegistration.InitializeSelected(ExpertMachines, connection, character); }
				catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or ArgumentException or OverflowException)
				{
					_log.Write(ProtocolLogLevel.Warn, "EXPERT-INIT", "Selected machine initialization pending: " + ex.Message, connection.ConnectionId);
				}
			}
			if (ExpertShops != null)
			{
				var expertShops = ExpertShops;
				connection.ResetExpertShop = () => expertShops.Reset(connection);
				try { expertShops.Selected(connection); }
				catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or ArgumentException or OverflowException)
				{
					_log.Write(ProtocolLogLevel.Warn, "EXPERT-SHOP", "Selected shop lifecycle pending: " + ex.Message, connection.ConnectionId);
				}
			}
		// C15 is gated on S124. Do not put the inventory, currencies, events or
		// cosmetic snapshots on the prologue's critical path, even on reselect.
		bool prologue = !character.TutorialCompleted && _options.TownEntityEnabled && _options.TownStatsEnabled
			&& _options.TownCompleteEnabled && (_skillSlots?.Learning != null || character.Job == 0)
			&& character.Level >= 1 && character.Level <= _options.SupportedTownMaximumLevel;
		if (prologue)
		{
			connection.PendingReturnTownCharacterId = null;
			await SendTownInitializationAsync(connection, character, keys, ct, townQuests, prologue: true);
			if (!IsCurrentTownSelection(connection, townQuests, ct)) return;
		}
			if (RestoreEndkeeperAsync != null)
				await RestoreEndkeeperAsync(connection, character, ct);
			if (CurrencyBalances is not null)
				await CurrencyBalances.SendAsync(connection, accountId2, ct);
			// 选角完成即排程称号簿分类容器同步（344 + 346），确保客户端打开称号簿前可拖拽。
			Cn115TitleSync.TrySchedule(connection, accountId2, character.Id, _log, "select");
			if (!prologue && Odyssey != null)
			{
				await Odyssey.SendProgressAsync(connection, character, ct);
			}
			if (_storyDigest != null)
			{
				await Cn115StoryDigestHandler.SendSnapshotAsync(connection, storyDigestLevel, ct);
			}
			if (_randomBoxes != null)
			{
				_randomBoxes.ActivateStoredContracts(character);
				await _randomBoxes.SendEventsAsync(connection, ct);
			}
			Cn115SpecEvents cn115SpecEvents = ActivityEvents?.SpecEvents;
			if (cn115SpecEvents != null)
			{
				await cn115SpecEvents.SendSelectionAsync(connection, character, ct);
			}
			if (_inventory != null)
			{
				await _inventory.SendBagsAsync(connection, character, ct);
				await _inventory.Armory.SendAsync(connection, character, ct);
				Cn115NpcFavor npcFavor = _inventory.NpcFavor;
				if (npcFavor != null)
				{
					await npcFavor.SendAsync(connection, character, ct);
				}
				Cn115OptionCollection optionCollection = _inventory.OptionCollection;
				if (optionCollection != null)
				{
					await optionCollection.SendAsync(connection, character, ct);
				}
			}
			if (Storage != null)
			{
				await Storage.SendSelectionAsync(connection, character, ct);
			}
			else if (_options.SelectionStorageInitializationEnabled)
			{
				byte[] array5 = new byte[2] { 2, 49 };
				foreach (byte b in array5)
				{
					await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 13, Cn115PacketCipher.Transform(keys, 13, StorageInitializationCn115.Build(b, _options.SelectionStorageCapacity), encrypt: true)), $"CN115 storage initialization space={b} capacity={_options.SelectionStorageCapacity} count=0", ct);
				}
			}
			if (_synopsis != null)
			{
				await _synopsis.SendSnapshotAsync(connection, accountId2, character.Id, ct);
			}
			if (Wishes != null)
			{
				await Wishes.RestoreAsync(connection, accountId2, character.Id, ct);
			}
			if (ClientNotices != null)
			{
				await ClientNotices.SendSnapshotAsync(connection, accountId2, character.Id, ct);
			}
            if (WeeklyDungeonLayout != null)
                await WeeklyDungeonLayout.SendSnapshotAsync(connection, accountId2, character.Id, ct);
			if (_uiGuides != null)
			{
				byte[] array6 = UiGuideCn115.Build(_uiGuides.Read(accountId2, character.Id), Convert.FromHexString(_options.UiGuideTrailerHex));
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 426, Cn115PacketCipher.Transform(keys, 426, array6, encrypt: true)), "CN115 saved UI guides", ct);
			}
			if (Skins != null)
			{
				await Skins.SendSnapshotAsync(connection, character, ct);
			}
			else if (_defaultSkins != null)
			{
				await _defaultSkins.SendAsync(connection, keys, ct);
			}
			if (_premiums != null)
			{
				await _premiums.SendAsync(connection, accountId2, ct);
			}
			// 黑钻存在独立表（account_black_diamond），不进 Cn115Premiums.SendAsync 的 account_premium 循环，
			// 因此 0/66 provider 帧一直漏发；这里按同一形状补一条（只通知有效黑钻，显式关闭除外）。
			await Cn115BlackDiamondPremium.SendIconAsync(connection, accountId2, _log, ct, BlackDiamond);
			await Cn115NativeAuctionRegistration.SendAvailabilityAsync(connection, keys, _log, ct);
			_log.Write(ProtocolLogLevel.Info, "SELECT", $"Selected local slot={slot} id={character.Id}; awaiting town request", connection.ConnectionId);
		if (prologue) return;
			if (!_options.ReturnTownWaitForClientReady || !connection.LastReturnSelectionSequence.HasValue)
			{
				await SendTownInitializationAsync(connection, character, keys, ct, townQuests);
				return;
			}
			connection.PendingReturnTownCharacterId = character.Id;
			connection.PendingReturnTownSequence = townQuests.Sequence;
			_log.Write(ProtocolLogLevel.Info, "SELECT", "Reentry selection acknowledged; waiting for client C120 before self initialization", connection.ConnectionId);
		}
	}

	public async Task HandleReturnTownReadyAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!_options.ReturnTownWaitForClientReady || frame.Length != 13 || connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? pendingReturnTownCharacterId = connection.PendingReturnTownCharacterId;
		if (!pendingReturnTownCharacterId.HasValue)
		{
			return;
		}
		long characterId = pendingReturnTownCharacterId.GetValueOrDefault();
		if (connection.Session.SelectedCharacterId != characterId)
		{
			return;
		}
		pendingReturnTownCharacterId = connection.Session.AccountId;
		if (!pendingReturnTownCharacterId.HasValue)
		{
			return;
		}
		long valueOrDefault = pendingReturnTownCharacterId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		ushort num = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)) - connection.PendingReturnTownSequence);
		if ((num < 32768 && num != 0) || 1 == 0)
		{
			CharacterRecord characterRecord = _characters.List(valueOrDefault).FirstOrDefault((CharacterRecord row) => row.Id == characterId);
			if ((object)characterRecord != null)
			{
				if (!townQuestSelections.TryGetValue(connection, out TownQuestSelection? selection)
					|| selection.Sequence != connection.PendingReturnTownSequence
					|| !IsCurrentTownSelection(connection, selection, ct)) return;
				await SendTownInitializationAsync(connection, characterRecord, cn115KeyMaterial, ct, selection);
				if (IsCurrentTownSelection(connection, selection, ct) && connection.PendingReturnTownSequence == selection.Sequence)
				{
					connection.PendingReturnTownCharacterId = null;
					_log.Write(ProtocolLogLevel.Info, "TOWN", $"C120 released reentry initialization for object={characterId}", connection.ConnectionId);
				}
			}
		}
	}

	private Task SendTownCompleteAsync(GameConnectionState connection, byte[] keys, CancellationToken ct)
	{
		byte[] array = Cn115PacketCipher.Transform(keys, 124, _completeBody, encrypt: true);
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 124, array), "CN115 town completion UI checks", ct);
	}

	private async Task SendTownInitializationAsync(GameConnectionState connection, CharacterRecord character, byte[] keys,
		CancellationToken ct, TownQuestSelection townSelection, bool prologue = false)
	{
		if (ProjectChannelTown != null)
		{
			character = ProjectChannelTown(connection, character) ?? throw new InvalidDataException("Special channel admission changed during selection");
		}
		if (!prologue && ExplorerClub != null)
		{
			await ExplorerClub.SendSnapshotAsync(connection, character.AccountId, character.Id, ct);
		}
		if (_options.TownEntityEnabled && (_skillSlots?.Learning != null || character.Job == 0) && character.Level >= 1 && character.Level <= _options.SupportedTownMaximumLevel)
		{
			// Selection and subsequent inventory refreshes must project the same collection bonuses.
			var selectedStats = _options.TownStatsEnabled ? _inventory?.CharacterStats(character) : null;
			uint fame = selectedStats?.Fame ?? _inventory?.Fame(character) ?? 0;
			// UI profession is the variable-tail profile field read by 1438EBD20,
            // not appearance[3]/[4] and not N205's separate expert state.
			CharacterExpertJobRecord? expertJob = _characters.FindExpertJob(character.AccountId, character.Id);
			byte[] array = TownSlayerEntityCn115.Build(new TownSlayerEntityCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, _inventory?.EntityState(character) ?? FameStateCn115.Entity(_entityState, fame), checked((ushort)character.Id), character.NameBytes, new byte[5]
			{
				character.Job,
				AwakeningCn115.PackGrowth(character.Growth, character.Awakening),
				character.Level,
				0,
				0
			}, _inventory?.Appearance(character) ?? Array.Empty<TownSlayerEntityCn115.Equipment>(), _inventory?.EntityTail(character) ?? Cn115ExpertJobProfileWire.Project(Cn115TitleAppearanceProjection.Project(Cn115TitleCollectWiring.TitleAppearances, character.AccountId, character.Id, OdysseyIdentityCn115.Entity(_entityTail, character.IsOdyssey)), expertJob?.Job ?? 0, expertJob?.Experience ?? 0)));
			var entitySelection = Cn115TitleSync.CaptureSelection(connection);
			await connection.Sink.SendAsync(Cn115PacketCipher.BuildOp2(keys, array, compressed: true), "CN115 single Slayer mode0 (configured state/tail; town initialization incomplete)", ct).ConfigureAwait(continueOnCapturedContext: false);
			if (Cn115TitleSync.IsCurrentSelection(connection, character.AccountId, character.Id, entitySelection))
				{
                ExpertShops?.TownEntityDelivered(connection, connection, character, array);
                if (ExpertShops != null) await ExpertShops.TownEntityReadyAsync(connection, character, array, _characters, ct).ConfigureAwait(false);
            }
			_log.Write(ProtocolLogLevel.Info, "TOWN", $"Sent mode0 for local object={character.Id}", connection.ConnectionId);
			if (!prologue && RawOption1394 != null && Cn115TitleSync.IsCurrentSelection(connection, character.AccountId, character.Id, entitySelection))
			{
				await RawOption1394.RestoreAsync(connection, character.AccountId, character.Id, ct).ConfigureAwait(false);
			}
			if (expertJob != null)
			{
				byte[]? expertInfo = Cn115ExpertJobInfoWire.BuildForCharacter(character.Id, expertJob, ExpertMachines);
				if (expertInfo != null) await connection.Sink.SendAsync(GamePacketCn115.Seal(0, Cn115ExpertJobInfoWire.OpCode, Cn115PacketCipher.Transform(keys, Cn115ExpertJobInfoWire.OpCode, expertInfo, encrypt: true)), "CN115 expert job info (op205)", ct).ConfigureAwait(continueOnCapturedContext: false);
				_log.Write(ProtocolLogLevel.Info, "EXPERT", $"N205 machine projection job={expertJob.Job} sent={expertInfo != null}; independent professionLevel={expertJob.Level}", connection.ConnectionId);
			}
			if (_options.TownStatsEnabled)
			{
				async Task SendSkillInfoAsync()
				{
				if (!_options.TownSkillInfoEnabled) return;
					byte[] obj = _skillSlots?.Build(connection.Session.AccountId.Value, character.Id, character.Level, character.Job) ?? _skillInfo;
					byte[] array2 = new byte[(obj.Length + 7) / 8 * 8];
					obj.CopyTo(array2, 0);
					await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 19, Cn115PacketCipher.Transform(keys, 19, array2, encrypt: true)), "CN115 initial skill pages/slots/commands", ct).ConfigureAwait(continueOnCapturedContext: false);
					connection.SkillSlotsReadyCharacter = character.Id;
					connection.SkillLevelSent = character.Level;
					Cn115Skills learning = _skillSlots?.Learning;
					if (learning != null)
					{
						await learning.RestorePresetAsync(connection, character, ct);
						await learning.RestoreCombosAsync(connection, character, ct);
					}
					_log.Write(ProtocolLogLevel.Info, "SKILLS", $"Sent notification19 object={character.Id} pages=2 skills={_skills.Length / 3}", connection.ConnectionId);
				}
				if (!prologue) await SendSkillInfoAsync();
				byte[][] skills = (from i in Enumerable.Range(0, _skills.Length / 3)
					select _skills.AsSpan(i * 3, 3).ToArray()).ToArray();
				TownSlayerStatsCn115.SkillPage[] pages = _skillSlots?.Learning?.Stats(character) ?? new TownSlayerStatsCn115.SkillPage[2]
				{
					new TownSlayerStatsCn115.SkillPage(skills, new byte[53]),
					new TownSlayerStatsCn115.SkillPage(skills, new byte[53])
				};
				Cn115ExplorerClub? explorerClub = ExplorerClub;
				uint? explorerLevel = ((explorerClub != null) ? new uint?(explorerClub.EffectLevel(character.AccountId)) : _inventory?.ExplorerLevel?.Invoke(character));
				byte[] array3;
				if (explorerLevel.HasValue)
				{
					uint valueOrDefault = explorerLevel.GetValueOrDefault();
					array3 = ExplorerEffectCn115.Footer(_statsFooter, valueOrDefault);
				}
				else
				{
					array3 = _statsFooter;
				}
				byte[] footer = array3;
				checked
				{
					byte[] array4 = TownSlayerStatsCn115.Build(new TownSlayerStatsCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, EquipmentSlotLocksCn115.Stats(FameStateCn115.Stats(_statsState, fame), character.EquipmentSlots), (ushort)character.Id, (ulong)character.Experience, selectedStats?.Combat ?? PvfCharacterStats.Default.Build(character, _combat), EquipmentSlotLocksCn115.ExtraEquipment(character.EquipmentSlots), _inventory?.Worn(character) ?? Array.Empty<byte[]>(), _inventory?.NameTagStats(character) ?? new byte[25], new byte[8], byte.MaxValue, pages, (_inventory?.Creatures?.WornLevel(character)).GetValueOrDefault(), Array.Empty<byte[]>(), footer), (_inventory == null) ? null : new Func<uint, TownEquipmentCn115.Shape>(_inventory.Shape));
					await connection.Sink.SendAsync(Cn115PacketCipher.BuildOp2(keys, array4, compressed: true), "CN115 mode1 PVF character combat and saved equipment/skills", ct).ConfigureAwait(continueOnCapturedContext: false);
					_log.Write(ProtocolLogLevel.Info, "TOWN", $"Sent mode1 for local object={character.Id}; town completion pending", connection.ConnectionId);
					if (prologue)
					{
						if (!IsCurrentTownSelection(connection, townSelection, ct)) return;
						await SendTownCompleteAsync(connection, keys, ct).ConfigureAwait(false);
						_log.Write(ProtocolLogLevel.Info, "TOWN", "Sent configured 124; awaiting prologue C15 (priority)", connection.ConnectionId);
						if (!IsCurrentTownSelection(connection, townSelection, ct)) return;
						await SendSkillInfoAsync();
						if (ExplorerClub != null) await ExplorerClub.SendSnapshotAsync(connection, character.AccountId, character.Id, ct);
						if (RawOption1394 != null && Cn115TitleSync.IsCurrentSelection(connection, character.AccountId, character.Id, entitySelection))
							await RawOption1394.RestoreAsync(connection, character.AccountId, character.Id, ct).ConfigureAwait(false);
					}
					Cn115Fatigue fatigue = Fatigue;
					if (fatigue != null)
					{
						byte[] body = fatigue.Project(connection, Convert.FromHexString(_options.TutorialReturnHex), onlyExisting: false);
						await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 36, Cn115PacketCipher.Transform(keys, 36, SkillLearningCn115.Pad(body, 8), encrypt: true)), "CN115 initial character fatigue", ct);
						Cn115BlackDiamond blackDiamond = BlackDiamond;
						if (blackDiamond != null)
						{
							connection.BlackDiamondProjection = (character.Id, blackDiamond.Active(character.AccountId), fatigue.Day(fatigue.Clock.GetUtcNow()));
						}
					}
					Cn115Creatures cn115Creatures = _inventory?.Creatures;
					if (cn115Creatures != null)
					{
						await cn115Creatures.SendGrowthAsync(connection, character, ct);
					}
					Cn115OathSelection cn115OathSelection = _inventory?.OathSelection;
					if (cn115OathSelection != null)
					{
						await cn115OathSelection.SendAsync(connection, character, ct);
					}
					connection.CombatLevelSent = character.Level;
					connection.ExplorerLevelSent = explorerLevel;
					_log.Write(ProtocolLogLevel.Info, "CHARACTER-STATS", $"PVF combat character={character.Id} job={character.Job} growth={character.Growth} level={character.Level}", connection.ConnectionId);
					
					if (expertJob != null)
					{
						byte[]? expertInfo2 = Cn115ExpertJobInfoWire.BuildForCharacter(character.Id, expertJob, ExpertMachines);
						if (expertInfo2 != null) await connection.Sink.SendAsync(GamePacketCn115.Seal(0, Cn115ExpertJobInfoWire.OpCode, Cn115PacketCipher.Transform(keys, Cn115ExpertJobInfoWire.OpCode, expertInfo2, encrypt: true)), "CN115 expert job info (op205 after mode1)", ct).ConfigureAwait(continueOnCapturedContext: false);
						_log.Write(ProtocolLogLevel.Info, "EXPERT", $"Sent op205 after mode1 job={expertJob.Job} level={expertJob.Level}", connection.ConnectionId);
						byte[] tableInfo = Cn115ExpertJobTableWire.BuildPlain((ushort)character.Id, (uint)expertJob.Level, (uint)expertJob.Experience);
						await connection.Sink.SendAsync(GamePacketCn115.Seal(0, Cn115ExpertJobTableWire.OpCode, Cn115PacketCipher.Transform(keys, Cn115ExpertJobTableWire.OpCode, tableInfo, encrypt: true)), "CN115 expert job table (op558)", ct).ConfigureAwait(continueOnCapturedContext: false);
						_log.Write(ProtocolLogLevel.Info, "EXPERT", $"Sent op558 id={character.Id} kind={Cn115ExpertJobTableWire.ExpertProgressKind} level={expertJob.Level}", connection.ConnectionId);
					}
					if (_progression != null)
					{
						await _progression.SendExperienceAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
						await _progression.SendCompletedQuestsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
						await _progression.SendQuestsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
						await _progression.SendTownGroupProgressAsync(connection, character, keys, townSelection.Group,
							townSelection.Active, ct, () => IsCurrentTownSelection(connection, townSelection, ct)).ConfigureAwait(false);
					}
					if (ClientSettings != null)
					{
						await ClientSettings.RestoreCharacterAsync(connection, character.AccountId, character.Id, ct);
					}
					if (Hotkeys != null)
					{
						await Hotkeys.RestoreAsync(connection, character.AccountId, character.Id, ct);
					}
					Cn115KnightShields cn115KnightShields = _inventory?.KnightShields;
					if (cn115KnightShields != null)
					{
						await cn115KnightShields.SendAsync(connection, character, ct);
					}
					// S124 finishes character initialization, not the tutorial. The client needs
					// this signal before requesting the prologue; only S23/S24 restore town.
					if (!prologue && _options.TownCompleteEnabled)
					{
						await SendTownCompleteAsync(connection, keys, ct).ConfigureAwait(continueOnCapturedContext: false);
						_log.Write(ProtocolLogLevel.Info, "TOWN", character.TutorialCompleted
							? "Sent configured 124; awaiting actual client progression"
							: "Sent configured 124; awaiting prologue C15 (town restore deferred)", connection.ConnectionId);
					}
					if (_progression != null && character.TutorialCompleted)
					{
						byte[] area = Convert.FromHexString(_options.TutorialAreaHex);
						byte[] users = Convert.FromHexString(_options.TutorialAreaUsersHex);
						BinaryPrimitives.WriteUInt16LittleEndian(area, (ushort)character.Id);
						BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(10), (ushort)character.Id);
						BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(2), character.TownId);
						BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(6), character.AreaId);
						BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(10), character.X);
						BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(12), character.Y);
						area[14] = character.TownState;
						BinaryPrimitives.WriteUInt32LittleEndian(users, character.TownId);
						BinaryPrimitives.WriteUInt32LittleEndian(users.AsSpan(4), character.AreaId);
						BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(12), character.X);
						BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(14), character.Y);
						users[16] = character.TownState;
						await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 23, Cn115PacketCipher.Transform(keys, 23, area, encrypt: true)), "CN115 saved town destination", ct);
						await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 24, Cn115PacketCipher.Transform(keys, 24, users, encrypt: true)), "CN115 saved town local user", ct);
						connection.TutorialReturnSent = true;
						connection.QuestTownId = character.TownId;
						connection.QuestTownArea = BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(6));
						connection.QuestTownX = BinaryPrimitives.ReadUInt16LittleEndian(area.AsSpan(10));
						connection.QuestTownY = BinaryPrimitives.ReadUInt16LittleEndian(area.AsSpan(12));
						if (RestoreAdventureAsync != null)
						{
							await RestoreAdventureAsync(connection, character, ct);
						}
					}
				}
			}
		}
        if(connection.MainMissions?.LocalWindows is {} epicWindow && IsCurrentTownSelection(connection,townSelection,ct))
        {
            try
            {
                epicWindow.EpicLogin(character.AccountId,character.Id,()=>
                {
                    if(!IsCurrentTownSelection(connection,townSelection,ct))throw new InvalidDataException("Selection changed before epic login");
                });
            }
            catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
            {
                _log.Write(ProtocolLogLevel.Warn,"EPIC-MISSION",$"Login credit deferred: {ex.GetType().Name}",connection.ConnectionId);
            }
        }
        if(connection.MainMissions?.StampTour is {} tour && IsCurrentTownSelection(connection,townSelection,ct))
        {
            try
            {
                void StampCurrent()
                {
                    if(!IsCurrentTownSelection(connection,townSelection,ct))throw new InvalidDataException("Selection changed before stamp sync");
                }
                tour.Login(character.AccountId,character.Id,StampCurrent);
                await Cn115StampTour1978Wire.SendSnapshotAsync(connection,
                    tour.Detail(character.AccountId,character.Id,StampCurrent),StampCurrent,ct).ConfigureAwait(false);
            }
            catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
            {
                _log.Write(ProtocolLogLevel.Warn,"STAMP-TOUR",$"Login credit deferred: {ex.GetType().Name}",connection.ConnectionId);
            }
        }
		// Activity login state is independent of the optional town entity/stat projection.
		// Characters above SupportedTownMaximumLevel still need the current activity state push.
		if (ActivityEvents != null)
		{
			await ActivityEvents.SendLoginAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		if (ClientSettings != null && connection.ClientSettingsReadyCharacter != character.Id)
		{
			await ClientSettings.RestoreCharacterAsync(connection, character.AccountId, character.Id, ct);
		}
		if (Hotkeys != null && connection.HotkeysReadyCharacter != character.Id)
		{
			await Hotkeys.RestoreAsync(connection, character.AccountId, character.Id, ct);
		}
		if (Odyssey != null)
		{
			await Odyssey.SendProgressAsync(connection, character, ct);
		}
	}
}
