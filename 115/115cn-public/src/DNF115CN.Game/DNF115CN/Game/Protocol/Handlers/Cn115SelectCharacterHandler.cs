using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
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

	public Cn115ExplorerClub? ExplorerClub { get; set; }

	public Cn115BoostUpTraining? Training { get; set; }

	public Cn115Odyssey? Odyssey { get; set; }

	public Cn110ExpertJobs? ExpertJobs { get; set; }

	public Cn115Storage? Storage { get; set; }

	public Cn115Skins? Skins { get; set; }

	public Cn115Hotkeys? Hotkeys { get; set; }

	public Cn115ClientSettingsHandler? ClientSettings { get; set; }

	public Cn115Fatigue? Fatigue { get; set; }

	public Cn115BlackDiamond? BlackDiamond { get; set; }

	public Cn115WishItemsHandler? Wishes { get; set; }

	public Cn115ActivityEvents? ActivityEvents { get; set; }
	public Cn115Marriage? Marriage { get; set; }

	public Cn115ConquestEntrySync? ConquestEntries { get; set; }

	public byte Category => 1;

	public ushort OpCode => 4;

	public Func<GameConnectionState, CharacterRecord, CancellationToken, Task>? RestoreAdventureAsync { get; set; }

	public Func<GameConnectionState, CharacterRecord, CancellationToken, Task>? AfterTownInitializedAsync { get; set; }

	public Func<GameConnectionState, CharacterRecord, CharacterRecord?>? ProjectChannelTown { get; set; }

	public Func<GameConnectionState, CharacterRecord, string?>? SpecialChannelRejectionNotice { get; set; }

	public Func<long, long, bool>? RetryClubReward { get; set; }

	public Func<long, int>? AccountCapacityR1795 { get; set; }

	public Action<CharacterRecord>? RemediateStoredItems { get; set; }

	public Cn115SelectCharacterHandler(ICharacterStore characters, IAccountStore accounts, Cn115BootstrapOptions options, IProtocolLog log, Cn115Progression? progression = null, Cn115Inventory? inventory = null, Cn115Premiums? premiums = null, Cn115SkillSlots? skillSlots = null, Cn115RandomBoxes? randomBoxes = null, SqliteUiGuideStore? uiGuides = null, Cn115DefaultSkins? defaultSkins = null, Cn115SynopsisReadHandler? synopsis = null, Cn115StoryDigestHandler? storyDigest = null)
	{
		Cn115SelectCharacterHandler cn115SelectCharacterHandler = this;
		_characters = characters;
		_accounts = accounts;
		_options = options;
		_log = log;
		_progression = progression;
		_inventory = inventory;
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
		if (supportedTownMaximumLevel < 1 || supportedTownMaximumLevel > 115)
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
		CharacterRecord character = _characters.List(accountId2).FirstOrDefault((CharacterRecord row) => row.Slot == slot && slot < (AccountCapacityR1795?.Invoke(accountId2) ?? BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(_options.RosterHeaderHex).AsSpan(3))) && (connection.PublishedRoster == null || (connection.PublishedRoster.TryGetValue(slot, out var value) && row.Id == value)));
		AccountRecord accountRecord = _accounts.FindAccount(accountName);
		if ((object)character == null || (object)accountRecord == null || accountRecord.AccountId != accountId2)
		{
			_log.Write(ProtocolLogLevel.Warn, "SELECT", "Requested slot is not owned by the authenticated account", connection.ConnectionId);
			return;
		}
		character = Cn115DungeonLife.LoginTown(character);
		if (ProjectChannelTown != null && (object)ProjectChannelTown(connection, character) == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "SELECT", "Character cannot enter the selected special channel", connection.ConnectionId);
			return;
		}
		if (character.IsOdyssey && character.Level < (Odyssey?.Catalog.MaximumLevel ?? 115))
		{
			Cn115Odyssey odyssey = Odyssey;
			if (odyssey == null || !odyssey.CanUseChannel(connection))
			{
				_log.Write(ProtocolLogLevel.Warn, "SELECT", "Odyssey character cannot enter this native channel type", connection.ConnectionId);
				return;
			}
		}
		IReadOnlyList<byte> second = (_characters as ITutorialFlagStore)?.TutorialFlags(accountId2, character.Id) ?? Array.Empty<byte>();
		bool flag = !character.TutorialCompleted;
		if (flag)
		{
			bool flag2 = second.Contains<byte>(31);
			if (!flag2)
			{
				byte job = character.Job;
				bool flag3 = (uint)(job - 9) <= 1u;
				flag2 = flag3 && second.Contains<byte>(66);
			}
			flag = flag2;
		}
		if (flag && _progression != null)
		{
			long finalExperience = Math.Max(_options.TutorialFinalExperience, (!character.CreatedAsOdyssey) ? 0 : (Odyssey?.MinimumExperience(2) ?? 0));
			character = _progression.Store.CompleteTutorial(accountId2, character.Id, finalExperience) ?? character;
			_log.Write(ProtocolLogLevel.Info, "TUTORIAL", $"Auto-healed skipped-tutorial character={character.Id} level={character.Level} tutorialCompleted={character.TutorialCompleted}", connection.ConnectionId);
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
		BoostUpTrainingState boostUpTrainingState = Training?.State(character);
		if (((object)boostUpTrainingState != null && !boostUpTrainingState.Completed) || character.CreatedAsOdyssey)
		{
			storyDigestLevel = Math.Max(storyDigestLevel, character.Level);
		}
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
			IReadOnlyList<QuestRecord> source = _progression?.VisibleActive(accountId2, character.Id) ?? Array.Empty<QuestRecord>();
			byte[] firstSlots = RoleSelectionCn115.BuildQuestSlots((from q in source.Take(30)
				select (Id: q.Id, Remaining: q.Remaining)).ToArray());
			byte[][] lastSlots = (from _ in Enumerable.Range(0, 160)
				select emptySlot).ToArray();
			byte[] array3 = (character.TutorialCompleted ? Convert.FromHexString(_options.CompletedTutorialFlagsHex) : _flags).Concat(second).Distinct().Order()
				.ToArray();
			if (array3.Length > 101)
			{
				throw new InvalidDataException("115CN selection supports at most 101 tutorial flags");
			}
			byte[][] privileges = (from row in (_premiums?.SelectionPrivileges(accountId2) ?? Array.Empty<byte[]>()).Concat(BlackDiamond?.SelectionPrivileges(accountId2) ?? Array.Empty<byte[]>())
				group row by row[0] into @group
				select @group.OrderByDescending((byte[] row) => BinaryPrimitives.ReadInt64LittleEndian(row.AsSpan(1))).First()).ToArray();
			uint num = ((ProjectChannelTown == null) ? character : (ProjectChannelTown(connection, character) ?? throw new InvalidDataException("Special channel admission changed during selection"))).TownId;
			Cn115BoostUpTraining training = Training;
			if (training != null && num == training.Catalog.Town && _progression != null && character.TutorialCompleted && _options.TownEntityEnabled && _options.TownStatsEnabled && (_skillSlots?.Learning != null || character.Job == 0) && character.Level >= 1 && character.Level <= _options.SupportedTownMaximumLevel)
			{
				num = 38u;
			}
			byte[] context = RoleSelectionCn115.BuildContext(_context, (from q in source.Skip(30)
				select (Id: q.Id, Remaining: q.Remaining)).ToArray(), num);
			byte[] array4 = RoleSelectionCn115.Build(new RoleSelectionCn115.Body(array2, privileges, 0u, firstSlots, context, 0, array3, new byte[7], lastSlots, 0, Array.Empty<byte[]>()));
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
			connection.Session.SelectCharacter(character.Id);
			connection.AchievementOwner = null;
			connection.DungeonLifeReadyPending = false;
			RetryClubReward?.Invoke(accountId2, character.Id);
			LogicalSession.IdentityStamp timerOwner = connection.Session.ReadIdentity();
			_inventory?.RecoverPlayerDrops(character);
			_inventory?.ArtifactAvatars?.Reset(character.Id);
			if (ExpertJobs != null)
			{
				await ExpertJobs.SendAsync(connection, character, ct);
			}
			if (Odyssey != null)
			{
				await Odyssey.SendProgressAsync(connection, character, ct);
			}
			connection.HotkeysReadyCharacter = null;
			connection.ClientSettingsReadyCharacter = null;
			connection.RaidReadyCharacter = null;
			connection.HotkeySequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			connection.ChatShortcutSequence = connection.HotkeySequence;
			connection.HotkeyRequest = null;
			connection.HotkeyReply = null;
			if (_storyDigest != null)
			{
				await Cn115StoryDigestHandler.SendSnapshotAsync(connection, storyDigestLevel, ct);
			}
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
			if (_randomBoxes != null)
			{
				_randomBoxes.ActivateStoredContracts(character);
				await _randomBoxes.SendEventsAsync(connection, ct);
			}
			RemediateStoredItems?.Invoke(character);
			Cn115SpecEvents cn115SpecEvents = ActivityEvents?.SpecEvents;
			if (cn115SpecEvents != null)
			{
				await cn115SpecEvents.SendSelectionAsync(connection, character, ct);
			}
			if (_inventory != null)
			{
				Cn110TutorialRewards tutorialRewards = _inventory.TutorialRewards;
				if (tutorialRewards != null)
				{
					foreach (byte item in second.Where(tutorialRewards.HasRule))
					{
						tutorialRewards.TryGrant(character, item);
					}
				}
				_inventory.RestoreMisplacedQuestItems(character);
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
				byte[] array6 = array5;
				foreach (byte b in array6)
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
			if (_uiGuides != null)
			{
				byte[] array7 = UiGuideCn115.Build(_uiGuides.Read(accountId2, character.Id), Convert.FromHexString(_options.UiGuideTrailerHex));
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 426, Cn115PacketCipher.Transform(keys, 426, array7, encrypt: true)), "CN115 saved UI guides", ct);
			}
			if (_inventory?.StoryBooks != null)
			{
				await _inventory.StoryBooks.RestoreAsync(connection, character, ct);
			}
			if (_inventory?.AccountItems != null)
			{
				await _inventory.AccountItems.RestoreAsync(connection, character, ct);
			}
			if (_inventory != null)
			{
				await _inventory.SendMonsterBookAsync(connection, character, null, ct);
			}
			if (_inventory != null)
			{
				await _inventory.SendUpgradePotionTimersAsync(connection, character, timerOwner, 0u, _log, ct);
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
			_log.Write(ProtocolLogLevel.Info, "SELECT", $"Selected local slot={slot} id={character.Id}; awaiting town request", connection.ConnectionId);
			if (!_options.ReturnTownWaitForClientReady || !connection.LastReturnSelectionSequence.HasValue)
			{
				await SendTownInitializationAsync(connection, character, keys, ct, timerOwner);
				return;
			}
			connection.PendingReturnTownCharacterId = character.Id;
			connection.PendingReturnTownSequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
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
		if (num < 32768 && num != 0)
		{
			CharacterRecord characterRecord = _characters.List(valueOrDefault).FirstOrDefault((CharacterRecord row) => row.Id == characterId);
			if ((object)characterRecord != null)
			{
				await SendTownInitializationAsync(connection, characterRecord, cn115KeyMaterial, ct);
				connection.PendingReturnTownCharacterId = null;
				_log.Write(ProtocolLogLevel.Info, "TOWN", $"C120 released reentry initialization for object={characterId}", connection.ConnectionId);
			}
		}
	}

	private Task SendTownCompleteAsync(GameConnectionState connection, byte[] keys, CancellationToken ct)
	{
		byte[] array = Cn115PacketCipher.Transform(keys, 124, _completeBody, encrypt: true);
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 124, array), "CN115 town completion UI checks", ct);
	}

	private async Task SendTownInitializationAsync(GameConnectionState connection, CharacterRecord character, byte[] keys, CancellationToken ct, LogicalSession.IdentityStamp? expected = null)
	{
		LogicalSession.IdentityStamp skillOwner = expected ?? connection.Session.ReadIdentity();
		if (!connection.Session.Owns(skillOwner) || skillOwner.Account != character.AccountId || skillOwner.Character != character.Id)
		{
			return;
		}
		connection.RestoreTownBuffBindings = async (GameConnectionState c, long actor, CancellationToken token) =>
		{
			Cn115BuffSwap cn115BuffSwap = _inventory?.BuffSwap;
			if (cn115BuffSwap != null && c.Session.SelectedCharacterId == actor)
			{
				long? accountId = c.Session.AccountId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					CharacterRecord characterRecord = _characters.Find(valueOrDefault2, actor);
					if ((object)characterRecord != null)
					{
						await cn115BuffSwap.SendAsync(c, characterRecord, force: true, token);
					}
				}
			}
		};
		Cn115TownQuestRefresh.BindTownOathSelection(connection, async (GameConnectionState c, long actor, CancellationToken token) =>
		{
			Cn115OathSelection? oathSelection = _inventory?.OathSelection;
			if (oathSelection != null && c.Session.SelectedCharacterId == actor)
			{
				long? accountId = c.Session.AccountId;
				if (accountId.HasValue)
				{
					CharacterRecord? characterRecord = _characters.Find(accountId.GetValueOrDefault(), actor);
					if (characterRecord != null)
					{
						await oathSelection.SendAsync(c, characterRecord, token, force: true);
					}
				}
			}
		});
		character = Cn115DungeonLife.LoginTown(character);
		string? specialRejectionNotice = SpecialChannelRejectionNotice?.Invoke(connection, character);
		if (ProjectChannelTown != null)
		{
			character = ProjectChannelTown(connection, character) ?? throw new InvalidDataException("Special channel admission changed during selection");
		}
		if (ExplorerClub != null)
		{
			await ExplorerClub.SendSnapshotAsync(connection, character.AccountId, character.Id, ct);
		}
		if (_inventory?.SeasonLevel != null && connection.Session.Owns(skillOwner))
		{
			await _inventory.SeasonLevel.SendAsync(connection, character, ct);
		}
		if (_inventory?.SkyExploration != null && connection.Session.Owns(skillOwner))
		{
			await _inventory.SkyExploration.SendAsync(connection, character, ct);
		}
		if (_options.TownEntityEnabled && (_skillSlots?.Learning != null || character.Job == 0) && character.Level >= 1 && character.Level <= _options.SupportedTownMaximumLevel)
		{
			uint fame = _inventory?.Fame(character) ?? 0;
			byte[] array = TownSlayerEntityCn115.Build(new TownSlayerEntityCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, _inventory?.EntityState(character) ?? FameStateCn115.Entity(_entityState, fame), checked((ushort)character.Id), character.NameBytes, new byte[5]
			{
				character.Job,
				AwakeningCn115.PackGrowth(character.Growth, character.Awakening),
				character.Level,
				0,
				0
			}, _inventory?.Appearance(character) ?? Array.Empty<TownSlayerEntityCn115.Equipment>(), _inventory?.EntityTail(character, connection.Cn115ServerNo) ?? Cn115Inventory.ApplyEntityTailServerNo(OdysseyIdentityCn115.Entity(_entityTail, character.IsOdyssey), connection.Cn115ServerNo)));
			await connection.Sink.SendAsync(Cn115PacketCipher.BuildOp2(keys, array, compressed: true), "CN115 single Slayer mode0 (configured state/tail; town initialization incomplete)", ct).ConfigureAwait(continueOnCapturedContext: false);
			_log.Write(ProtocolLogLevel.Info, "TOWN", $"Sent mode0 for local object={character.Id}", connection.ConnectionId);
			if (_options.TownStatsEnabled)
			{
				if (!connection.Session.Owns(skillOwner))
				{
					return;
				}
				Cn115Skills learning = _skillSlots?.Learning;
				SkillPageRecord[] skillPages = learning?.Read(character);
				if (_options.TownSkillInfoEnabled)
				{
					byte[] obj = ((learning != null) ? learning.Build(character, skillPages) : (_skillSlots?.Build(connection.Session.AccountId.Value, character.Id, character.Level) ?? _skillInfo));
					byte[] array2 = new byte[(obj.Length + 7) / 8 * 8];
					obj.CopyTo(array2, 0);
					if (!connection.Session.Owns(skillOwner))
					{
						return;
					}
					await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 19, Cn115PacketCipher.Transform(keys, 19, array2, encrypt: true)), "CN115 initial skill pages/slots/commands", ct).ConfigureAwait(continueOnCapturedContext: false);
					if (!connection.Session.Owns(skillOwner))
					{
						return;
					}
					connection.SkillSlotsReadyCharacter = character.Id;
					connection.SkillLevelSent = character.Level;
					if (learning != null)
					{
						await learning.RestorePresetAsync(connection, character, ct, skillPages);
						if (!connection.Session.Owns(skillOwner))
						{
							return;
						}
						await learning.RestoreCombosAsync(connection, character, ct, skillPages);
						if (!connection.Session.Owns(skillOwner))
						{
							return;
						}
						await learning.RestoreSwitchesAsync(connection, character, ct, skillPages);
						if (!connection.Session.Owns(skillOwner))
						{
							return;
						}
						await learning.RestoreEquipmentSkillAsync(connection, character, ct, skillPages);
						if (!connection.Session.Owns(skillOwner))
						{
							return;
						}
						if (learning.Guides != null)
						{
							await learning.Guides.RestoreAsync(connection, character, ct, skillPages);
						}
					}
					_log.Write(ProtocolLogLevel.Info, "SKILLS", $"Sent notification19 object={character.Id} pages=2 skills={_skills.Length / 3}", connection.ConnectionId);
				}
				byte[][] skills = (from i in Enumerable.Range(0, _skills.Length / 3)
					select _skills.AsSpan(i * 3, 3).ToArray()).ToArray();
				if (!connection.Session.Owns(skillOwner))
				{
					return;
				}
				TownSlayerStatsCn115.SkillPage[] pages = learning?.Stats(character, skillPages) ?? new TownSlayerStatsCn115.SkillPage[2]
				{
					new TownSlayerStatsCn115.SkillPage(skills, new byte[53]),
					new TownSlayerStatsCn115.SkillPage(skills, new byte[53])
				};
				Cn115ExplorerClub explorerClub = ExplorerClub;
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
				Cn110GuildCombatBonus cn110GuildCombatBonus = _inventory?.GuildCombatBonus?.Invoke(character) ?? Cn110GuildCombatBonus.Zero;
				byte[] combat = PvfCharacterStats.Default.Build(character, _combat, cn110GuildCombatBonus);
				checked
				{
					connection.TrackCharacterProjection();
					byte[] statsState = EquipmentSlotLocksCn115.Stats(FameStateCn115.Stats(_statsState, fame), character.EquipmentSlots);
					_inventory?.OathSelection?.ApplyStatsState(character, statsState);
					byte[] array4 = TownSlayerStatsCn115.Build(new TownSlayerStatsCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, statsState, (ushort)character.Id, (ulong)character.Experience, combat, EquipmentSlotLocksCn115.ExtraEquipment(character.EquipmentSlots), _inventory?.Worn(character) ?? Array.Empty<byte[]>(), _inventory?.NameTagStats(character) ?? new byte[25], new byte[8], byte.MaxValue, pages, (_inventory?.Creatures?.WornLevel(character)).GetValueOrDefault(), ConquestEntries?.BuildTownStatsIncountRows(character.AccountId, character.Id) ?? Array.Empty<byte[]>(), footer, _inventory?.WornOdds(character) ?? Array.Empty<TownSlayerStatsCn115.OddItem>()), (_inventory == null) ? null : new Func<uint, TownEquipmentCn115.Shape>(_inventory.Shape));
					connection.LastGuildCombatBonusSent = (character.Id, cn110GuildCombatBonus);
					await connection.Sink.SendAsync(Cn115PacketCipher.BuildOp2(keys, array4, compressed: true), "CN115 mode1 PVF character combat and saved equipment/skills", ct).ConfigureAwait(continueOnCapturedContext: false);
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
						await cn115OathSelection.SendAsync(connection, character, ct, force: true);
					}
					connection.CombatLevelSent = character.Level;
					connection.ExplorerLevelSent = explorerLevel;
					_log.Write(ProtocolLogLevel.Info, "CHARACTER-STATS", $"PVF combat character={character.Id} job={character.Job} growth={character.Growth} level={character.Level}", connection.ConnectionId);
					_log.Write(ProtocolLogLevel.Info, "TOWN", $"Sent mode1 for local object={character.Id}; town completion pending", connection.ConnectionId);
					if (_progression != null)
					{
						await _progression.SendExperienceAsync(connection, character, ct, character.Level < _options.SupportedTownMaximumLevel).ConfigureAwait(continueOnCapturedContext: false);
						await _progression.SendCompletedQuestsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
						await _progression.SendQuestsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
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
					if (ConquestEntries != null && connection.Session.Owns(skillOwner))
					{
						await ConquestEntries.SendAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (_options.TownCompleteEnabled)
					{
						await SendTownCompleteAsync(connection, keys, ct).ConfigureAwait(continueOnCapturedContext: false);
						_log.Write(ProtocolLogLevel.Info, "TOWN", "Sent configured 124; awaiting actual client progression", connection.ConnectionId);
						if (ActivityEvents != null)
						{
							await ActivityEvents.SendLoginAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
						}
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
		if (ClientSettings != null && connection.ClientSettingsReadyCharacter != character.Id)
		{
			await ClientSettings.RestoreCharacterAsync(connection, character.AccountId, character.Id, ct);
		}
		if (Hotkeys != null && connection.HotkeysReadyCharacter != character.Id)
		{
			await Hotkeys.RestoreAsync(connection, character.AccountId, character.Id, ct);
		}
		if (_inventory?.GoldCarry != null)
		{
			await _inventory.GoldCarry.RestoreAsync(connection, character, ct);
		}
		if (_inventory?.AvatarPresets != null)
		{
			await _inventory.AvatarPresets.RestoreAsync(connection, character, ct);
		}
		if (_inventory != null)
		{
			await _inventory.SendAvatarSourcePositionsAsync(connection, character, ct);
			await _inventory.SendTownArtifactVisualAsync(connection, character, ct);
		}
		if (ExpertJobs != null)
		{
			await ExpertJobs.SendAsync(connection, character, ct);
		}
		if (Odyssey != null)
		{
			await Odyssey.SendProgressAsync(connection, character, ct);
		}
		if (connection.QuestAdventure == null && connection.CombatLevelSent.HasValue)
		{
			await connection.RestoreTownBuffBindings(connection, character.Id, ct);
		}
		if (_inventory?.Achievements is { } achievements && connection.Session.Owns(skillOwner))
			await achievements.LoginAsync(connection, character, ct);
		if (AfterTownInitializedAsync != null && connection.Session.Owns(skillOwner))
		{
			await AfterTownInitializedAsync(connection, character, ct);
		}
		if (Marriage != null && connection.Session.Owns(skillOwner))
		{
			try
			{
				await Marriage.InitializeOnTownAsync(connection, character, ct);
			}
			catch (Exception ex) when (ex is InvalidDataException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
			{
				_log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"initialization skipped: {ex.Message}", connection.ConnectionId);
			}
		}
		if (Skins != null && connection.QuestAdventure == null && connection.Session.Owns(skillOwner))
			await Skins.ApplySavedWeaponAsync(connection, character, ct);
		if (connection.TutorialReturnSent && specialRejectionNotice is { Length: > 0 } && connection.Session.Owns(skillOwner))
		{
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 488, Cn115PacketCipher.Transform(keys, 488, SkillLearningCn115.Pad(Cn110RaidWave3.Notice(specialRejectionNotice), 16), encrypt: true)), "CN115 special channel fallback notice", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}
}
