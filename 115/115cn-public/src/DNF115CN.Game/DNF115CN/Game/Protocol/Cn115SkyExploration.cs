using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SkyExploration
{
	private readonly SqliteSkyExplorationStore _store;

	private readonly SqliteInventoryStore _inventoryStore;

	private readonly Cn115Inventory _inventory;

	private readonly Cn115ShopInventory _delivery;

	private readonly Cn115BootstrapOptions _options;

	private readonly PvfSkyExplorationCatalog _catalog;

	private readonly IProtocolLog _log;

	private readonly TimeProvider _clock;

	private readonly Func<int, int>? _nextRandom;

	public Cn115Storage? Storage { get; set; }

	public Cn115Mail? Mail { get; set; }

	public PvfSkyExplorationCatalog Catalog => _catalog;

	public SqliteSkyExplorationStore Store => _store;

	public Cn115SkyExploration(SqliteSkyExplorationStore store, SqliteInventoryStore inventoryStore, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, PvfSkyExplorationCatalog catalog, IProtocolLog log, TimeProvider? clock = null, Func<int, int>? nextRandom = null)
	{
		_store = store;
		_inventoryStore = inventoryStore;
		_inventory = inventory;
		_delivery = delivery;
		_options = options;
		_catalog = catalog;
		_log = log;
		_clock = clock ?? TimeProvider.System;
		_nextRandom = nextRandom;
	}

	public string CurrentWeekKey()
	{
		return Cn115Season.WeekKey(_clock.GetUtcNow());
	}

	public SkyExplorationState ProjectState(SkyExplorationState raw, uint nowUnix)
	{
		if (raw.State != 1)
		{
			return raw;
		}
		if (!_catalog.Routes.TryGetValue(raw.ActiveRoute, out PvfSkyExplorationCatalog.Route value))
		{
			return raw;
		}
		if (RemainingSeconds(raw, value, nowUnix) <= 0)
		{
			return raw with
			{
				State = 2
			};
		}
		return raw;
	}

	public long RemainingSeconds(SkyExplorationState state, PvfSkyExplorationCatalog.Route route, uint nowUnix)
	{
		long num = Math.Max(0L, (long)nowUnix - (long)state.StartUnixTime);
		long num2 = state.AccelCount * _catalog.AccelReduceSeconds;
		return Math.Max(0L, route.DurationSeconds - num - num2);
	}

	public async Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		LogicalSession.IdentityStamp identityStamp = connection.Session.ReadIdentity();
		if (identityStamp.Account == character.AccountId && identityStamp.Character == character.Id && connection.Session.Owns(identityStamp))
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				uint nowUnix = NowUnix();
				SkyExplorationState state = ProjectState(_store.Read(character.AccountId, CurrentWeekKey()), nowUnix);
				await SendInfoPayloadAsync(connection, cn115KeyMaterial, state, identityStamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	public async Task HandleStartAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length < 13)
		{
			return;
		}
		SkyExplorationCn115.StartRequest startRequest;
		try
		{
			startRequest = SkyExplorationCn115.ParseStart(Cn115PacketCipher.Transform(keys, 2425, frame.Span.Slice(13), encrypt: false));
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException) ? true : false)
		{
			_log.Write(ProtocolLogLevel.Warn, "SKY-EXPLORATION", "Rejected C2425 decode: " + ex.Message, connection.ConnectionId);
			await SendReplyAsync(connection, keys, 2425, SkyExplorationCn115.BuildFailure(3), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (!_catalog.Routes.TryGetValue(startRequest.RouteIndex, out PvfSkyExplorationCatalog.Route route))
		{
			_log.Write(ProtocolLogLevel.Warn, "SKY-EXPLORATION", $"Rejected C2425 unknown route={startRequest.RouteIndex}", connection.ConnectionId);
			await SendReplyAsync(connection, keys, 2425, SkyExplorationCn115.BuildFailure(3), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		uint nowUnix = NowUnix();
		string weekKey = CurrentWeekKey();
		SkyExplorationStartOutcome outcome = null;
		bool consumedVault = false;
		object obj = default;
		for (int i = 0; i < 3; i++)
		{
			SkyExplorationState skyExplorationState = _store.Read(character.AccountId, weekKey);
			if (skyExplorationState.State != 0)
			{
				await SendInfoPayloadAsync(connection, keys, ProjectState(skyExplorationState, nowUnix), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				await SendReplyAsync(connection, keys, 2425, SkyExplorationCn115.BuildFailure(19), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			bool flag = skyExplorationState.WeeklyFreeUsed[route.Index] < route.WeeklyFreeCount;
			EquipmentMaterialConsumption[] bagMaterials = Array.Empty<EquipmentMaterialConsumption>();
			EquipmentSharedConsumption[] sharedMaterials = Array.Empty<EquipmentSharedConsumption>();
			EquipmentMaterialConsumption[] array = Array.Empty<EquipmentMaterialConsumption>();
			checked
			{
				if (!flag)
				{
					Dictionary<uint, long> dictionary = new Dictionary<uint, long>();
					if (route.NeedMaterialItemId != 0 && route.NeedMaterialCount != 0)
					{
						dictionary[route.NeedMaterialItemId] = dictionary.GetValueOrDefault(route.NeedMaterialItemId) + route.NeedMaterialCount;
					}
					if (route.TicketItemId != 0 && route.TicketCount != 0)
					{
						dictionary[route.TicketItemId] = dictionary.GetValueOrDefault(route.TicketItemId) + route.TicketCount;
					}
					if (dictionary.Count > 0)
					{
						try
						{
							IReadOnlyList<InventoryItemRecord> owned = _inventoryStore.List(character.AccountId, character.Id);
							Cn110ArmoryCosts.Payment payment = Cn110EquipmentVault.Quote(_inventory, _inventoryStore, _delivery, _options, character, owned, dictionary);
							bagMaterials = payment.Bag.Materials;
							sharedMaterials = payment.Bag.Shared;
							array = payment.Vault;
						}
						catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? true : false)
						{
							_log.Write(ProtocolLogLevel.Info, "SKY-EXPLORATION", $"C2425 route={route.Index} insufficient materials: {ex2.Message}", connection.ConnectionId);
							await SendReplyAsync(connection, keys, 2425, SkyExplorationCn115.BuildFailure(22), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
							return;
						}
					}
				}
				int num = 0;
				try
				{
					outcome = _store.Start(character.AccountId, character.Id, route.Index, route.WeeklyFreeCount, weekKey, nowUnix, flag, bagMaterials, sharedMaterials, array, _options.SelectionStorageCapacity);
				}
				catch (SqliteException ex3)
				{
					obj = (object)ex3;
					num = 1;
				}
				if (num == 1)
				{
					SqliteException ex4 = (SqliteException)obj;
					_log.Write(ProtocolLogLevel.Warn, "SKY-EXPLORATION", "C2425 SQLite failure: " + ((Exception)(object)ex4).Message, connection.ConnectionId);
					await SendReplyAsync(connection, keys, 2425, SkyExplorationCn115.BuildFailure(3), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
					return;
				}
				if (outcome.Status != SkyExplorationMutationStatus.Conflict)
				{
					consumedVault = array.Length != 0;
					break;
				}
			}
		}
		if (outcome == null || outcome.Status != SkyExplorationMutationStatus.Success || outcome.State == null)
		{
			SkyExplorationStartOutcome skyExplorationStartOutcome = outcome;
			ushort err = (ushort)(((object)skyExplorationStartOutcome != null && skyExplorationStartOutcome.Status == SkyExplorationMutationStatus.AlreadyActive) ? 19 : 3);
			if (outcome?.State != null)
			{
				await SendInfoPayloadAsync(connection, keys, ProjectState(outcome.State, nowUnix), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			await SendReplyAsync(connection, keys, 2425, SkyExplorationCn115.BuildFailure(err), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		_log.Write(ProtocolLogLevel.Info, "SKY-EXPLORATION", $"Started route={route.Index} free={outcome.UsedFreeEntry} duration={route.DurationSeconds}s startUnix={nowUnix}", connection.ConnectionId);
		await SendInfoPayloadAsync(connection, keys, outcome.State, stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendReplyAsync(connection, keys, 2425, SkyExplorationCn115.BuildStartSuccess(route.Index, nowUnix), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (!outcome.UsedFreeEntry && connection.Session.Owns(stamp))
		{
			await _inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (consumedVault && Storage != null && connection.Session.Owns(stamp))
			{
				await Storage.SendAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	public async Task HandleAccelerateAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length < 13)
		{
			return;
		}
		SkyExplorationCn115.AccelerateRequest accelerateRequest;
		try
		{
			accelerateRequest = SkyExplorationCn115.ParseAccelerate(Cn115PacketCipher.Transform(keys, 2426, frame.Span.Slice(13), encrypt: false));
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException) ? true : false)
		{
			_log.Write(ProtocolLogLevel.Warn, "SKY-EXPLORATION", "Rejected C2426 decode: " + ex.Message, connection.ConnectionId);
			await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildFailure(3), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (accelerateRequest.Count == 0)
		{
			await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildFailure(19), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		uint nowUnix = NowUnix();
		string weekKey = CurrentWeekKey();
		SkyExplorationAccelerateOutcome outcome = null;
		bool consumedVault = false;
		object obj = default;
		for (int i = 0; i < 3; i++)
		{
			SkyExplorationState skyExplorationState = _store.Read(character.AccountId, weekKey);
			if (skyExplorationState.State == 0)
			{
				await SendInfoPayloadAsync(connection, keys, skyExplorationState, stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildFailure(19), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			if (!_catalog.Routes.TryGetValue(skyExplorationState.ActiveRoute, out PvfSkyExplorationCatalog.Route value))
			{
				await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildFailure(3), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			if (skyExplorationState.State == 2)
			{
				await SendInfoPayloadAsync(connection, keys, skyExplorationState, stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildFailure(102), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			long num = RemainingSeconds(skyExplorationState, value, nowUnix);
			if (num <= 0)
			{
				await SendInfoPayloadAsync(connection, keys, skyExplorationState with
				{
					State = 2
				}, stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildFailure(102), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			long val = (num + _catalog.AccelReduceSeconds - 1) / _catalog.AccelReduceSeconds;
			checked
			{
				uint num2 = (uint)Math.Min(accelerateRequest.Count, val);
				long value2 = unchecked((long)num2) * unchecked((long)_catalog.AccelMaterialCount);
				Dictionary<uint, long> costs = new Dictionary<uint, long> { [_catalog.AccelMaterialItemId] = value2 };
				Cn110ArmoryCosts.Payment payment;
				try
				{
					IReadOnlyList<InventoryItemRecord> owned = _inventoryStore.List(character.AccountId, character.Id);
					payment = Cn110EquipmentVault.Quote(_inventory, _inventoryStore, _delivery, _options, character, owned, costs);
				}
				catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? true : false)
				{
					_log.Write(ProtocolLogLevel.Info, "SKY-EXPLORATION", $"C2426 count={num2} insufficient materials: {ex2.Message}", connection.ConnectionId);
					await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildFailure(22), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
					return;
				}
				int num3 = 0;
				try
				{
					outcome = _store.Accelerate(character.AccountId, character.Id, skyExplorationState.ActiveRoute, skyExplorationState.StartUnixTime, skyExplorationState.AccelCount, value.DurationSeconds, _catalog.AccelReduceSeconds, num2, weekKey, nowUnix, payment.Bag.Materials, payment.Bag.Shared, payment.Vault, _options.SelectionStorageCapacity);
				}
				catch (SqliteException ex3)
				{
					obj = (object)ex3;
					num3 = 1;
				}
				if (num3 == 1)
				{
					SqliteException ex4 = (SqliteException)obj;
					_log.Write(ProtocolLogLevel.Warn, "SKY-EXPLORATION", "C2426 SQLite failure: " + ((Exception)(object)ex4).Message, connection.ConnectionId);
					await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildFailure(3), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
					return;
				}
				if (outcome.Status != SkyExplorationMutationStatus.Conflict)
				{
					consumedVault = payment.Vault.Length != 0;
					break;
				}
			}
		}
		if (outcome == null || outcome.Status != SkyExplorationMutationStatus.Success || outcome.State == null)
		{
			ushort err = outcome?.Status switch
			{
				SkyExplorationMutationStatus.AlreadyCompleted => (ushort)102, 
				SkyExplorationMutationStatus.NotExploring => (ushort)19, 
				_ => (ushort)3, 
			};
			if (outcome?.State != null)
			{
				await SendInfoPayloadAsync(connection, keys, ProjectState(outcome.State, nowUnix), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildFailure(err), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		_log.Write(ProtocolLogLevel.Info, "SKY-EXPLORATION", $"Accelerated route={outcome.State.ActiveRoute} used={outcome.UsedCount} reduced={outcome.ReducedSeconds}s remaining={outcome.RemainingSeconds}s state={outcome.State.State}", connection.ConnectionId);
		await SendInfoPayloadAsync(connection, keys, outcome.State, stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendReplyAsync(connection, keys, 2426, SkyExplorationCn115.BuildAccelerateSuccess(outcome.UsedCount, outcome.ReducedSeconds, outcome.RemainingSeconds), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (connection.Session.Owns(stamp))
		{
			await _inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (consumedVault && Storage != null && connection.Session.Owns(stamp))
			{
				await Storage.SendAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	public async Task HandleRewardAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length < 13)
		{
			return;
		}
		uint num = NowUnix();
		string weekKey = CurrentWeekKey();
		SkyExplorationState skyExplorationState = _store.Read(character.AccountId, weekKey);
		if (skyExplorationState.State == 0 || !_catalog.Routes.TryGetValue(skyExplorationState.ActiveRoute, out PvfSkyExplorationCatalog.Route value))
		{
			await SendInfoPayloadAsync(connection, keys, skyExplorationState, stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendReplyAsync(connection, keys, 2427, SkyExplorationCn115.BuildFailure(19), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (skyExplorationState.State == 1 && RemainingSeconds(skyExplorationState, value, num) > 0)
		{
			await SendInfoPayloadAsync(connection, keys, skyExplorationState, stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendReplyAsync(connection, keys, 2427, SkyExplorationCn115.BuildFailure(19), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		List<(uint ItemId, uint Count)> rolled = PvfSkyExplorationCatalog.RollRewards(value, _nextRandom);
		List<(uint, uint)> list = new List<(uint, uint)>();
		List<(uint, uint)> list2 = new List<(uint, uint)>();
		foreach (var (num2, item) in rolled)
		{
			if (SqliteAccountMaterialStore.Contains(num2))
			{
				list.Add((num2, item));
			}
			else
			{
				list2.Add((num2, item));
			}
		}
		SkyExplorationClaimOutcome outcome = null;
		string grantKeyPrefix = $"sky-exploration:{character.AccountId}:{character.Id}:{weekKey}:{skyExplorationState.ActiveRoute}:{skyExplorationState.StartUnixTime}";
		object obj = default;
		for (int i = 0; i < 3; i++)
		{
			IReadOnlyList<CashShopDelivery> bagDeliveries = null;
			IReadOnlyList<EquipmentReplacement> bagUpdates = null;
			List<MailAttachment> list3 = null;
			if (list2.Count > 0)
			{
				IReadOnlyList<InventoryItemRecord> stored = _inventoryStore.List(character.AccountId, character.Id);
				Cn115StackGrantPlanner.Plan plan = _delivery.Plan(stored, list2);
				if (plan != null)
				{
					bagDeliveries = plan.NewItems;
					bagUpdates = plan.Updates.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After)).ToArray();
				}
				else
				{
					Cn115StackGrantPlanner.Plan plan2 = _delivery.Plan(Array.Empty<InventoryItemRecord>(), list2);
					if (plan2 == null)
					{
						await SendReplyAsync(connection, keys, 2427, SkyExplorationCn115.BuildFailure(1), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
						return;
					}
					list3 = new List<MailAttachment>(plan2.NewItems.Length);
					CashShopDelivery[] newItems = plan2.NewItems;
					foreach (CashShopDelivery cashShopDelivery in newItems)
					{
						uint val = BinaryPrimitives.ReadUInt32LittleEndian(cashShopDelivery.State.AsSpan(6));
						list3.Add(new MailAttachment(cashShopDelivery.Item, Math.Max(1u, val), cashShopDelivery.State, cashShopDelivery.Sockets, cashShopDelivery.Auxiliary));
					}
				}
			}
			int num3 = 0;
			try
			{
				outcome = _store.ClaimReward(character.AccountId, character.Id, value.Index, value.DurationSeconds, _catalog.AccelReduceSeconds, weekKey, num, list, bagDeliveries, bagUpdates, value.MailSender, list3, grantKeyPrefix);
			}
			catch (SqliteException ex)
			{
				obj = (object)ex;
				num3 = 1;
			}
			if (num3 == 1)
			{
				SqliteException ex2 = (SqliteException)obj;
				_log.Write(ProtocolLogLevel.Warn, "SKY-EXPLORATION", "C2427 SQLite failure: " + ((Exception)(object)ex2).Message, connection.ConnectionId);
				await SendReplyAsync(connection, keys, 2427, SkyExplorationCn115.BuildFailure(3), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			if (outcome.Status != SkyExplorationMutationStatus.Conflict)
			{
				break;
			}
		}
		if (outcome == null || outcome.Status != SkyExplorationMutationStatus.Success || outcome.State == null)
		{
			await SendReplyAsync(connection, keys, 2427, SkyExplorationCn115.BuildFailure(outcome?.Status switch
			{
				SkyExplorationMutationStatus.MailboxFull => (ushort)1, 
				SkyExplorationMutationStatus.NotReady => (ushort)19, 
				_ => (ushort)3, 
			}), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		_log.Write(ProtocolLogLevel.Info, "SKY-EXPLORATION", $"Claimed route={value.Index} rewards=[{string.Join(',', rolled.Select(((uint ItemId, uint Count) r) => $"{r.ItemId}x{r.Count}"))}] mail={outcome.DeliveredByMail}", connection.ConnectionId);
		await SendInfoPayloadAsync(connection, keys, outcome.State, stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendReplyAsync(connection, keys, 2427, SkyExplorationCn115.BuildRewardSuccess(rolled), stamp, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (connection.Session.Owns(stamp))
		{
			await _inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (outcome.DeliveredByMail && Mail != null && connection.Session.Owns(stamp))
			{
				await Mail.RefreshAlarmAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private uint NowUnix()
	{
		return checked((uint)Math.Max(0L, _clock.GetUtcNow().ToUnixTimeSeconds()));
	}

	private static async Task SendInfoPayloadAsync(GameConnectionState connection, byte[] keys, SkyExplorationState state, LogicalSession.IdentityStamp stamp, CancellationToken ct)
	{
		if (connection.Session.Owns(stamp))
		{
			byte[] array = SkyExplorationCn115.BuildInfo(state.State, state.ActiveRoute, state.StartUnixTime, state.AccelCount, state.WeeklyFreeUsed);
			byte[] array2 = GamePacketCn115.Seal(0, 2870, Cn115PacketCipher.Transform(keys, 2870, array, encrypt: true));
			await connection.Sink.SendAsync(array2, "CN115 sky exploration info", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private static async Task SendReplyAsync(GameConnectionState connection, byte[] keys, ushort opCode, byte[] body, LogicalSession.IdentityStamp stamp, CancellationToken ct)
	{
		if (connection.Session.Owns(stamp))
		{
			byte[] array = GamePacketCn115.Seal(1, opCode, Cn115PacketCipher.Transform(keys, opCode, body, encrypt: true));
			await connection.Sink.SendAsync(array, $"CN115 sky exploration reply op={opCode}", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}
}

public sealed class Cn115SkyExplorationHandler(ushort opcode, ICharacterStore characters, Cn115SkyExploration service, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if (characterRecord == null)
		{
			return;
		}
		try
		{
			switch (opcode)
			{
			case 2425:
				await service.HandleStartAsync(connection, characterRecord, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 2426:
				await service.HandleAccelerateAsync(connection, characterRecord, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 2427:
				await service.HandleRewardAsync(connection, characterRecord, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "SKY-EXPLORATION", $"C{opcode} handler error: {ex.Message}", connection.ConnectionId);
		}
	}
}
