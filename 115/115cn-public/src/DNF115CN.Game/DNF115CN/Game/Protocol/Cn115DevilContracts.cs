using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115DevilContracts(SqliteDevilContractStore store, SqliteInventoryStore items, PvfDevilContractCatalog catalog, TimeProvider? clock = null) : IGameMessageHandler
{
	private sealed class Observation
	{
		public long Second = -1L;

		public long HelperRetry;

		public long Character;

		public byte[] Body = Array.Empty<byte>();
	}

	private readonly ConditionalWeakTable<GameConnectionState, Observation> observations = new ConditionalWeakTable<GameConnectionState, Observation>();

	public byte Category => 1;

	public ushort OpCode => 897;

	public TimeProvider Clock { get; } = clock ?? TimeProvider.System;

	public PvfDevilContractCatalog Catalog => catalog;

	public Cn115ShopInventory? Delivery { get; set; }

	public Cn115RaidPreparation? Preparation { get; set; }

	public IProtocolLog Log { get; set; } = NullProtocolLog.Instance;

	public ushort OpaqueHeader { get; set; }

	public uint[] OpaqueRows { get; set; } = new uint[8];

	public int? QuestAssistantBonusPercent { get; set; }

	public Cn115GmDropRules? GmDrops { get; set; }

	public uint QuestMaterialCount(long account, long character, uint count, Random random)
	{
		int? questAssistantBonusPercent = QuestAssistantBonusPercent;
		if (questAssistantBonusPercent.HasValue)
		{
			int valueOrDefault = questAssistantBonusPercent.GetValueOrDefault();
			if (Active(account, character, 2))
			{
				if ((valueOrDefault < 1 || valueOrDefault > 100) ? true : false)
				{
					throw new InvalidDataException("Invalid local quest-assistant bonus");
				}
				ulong num = (ulong)count * (ulong)(uint)valueOrDefault;
				ulong num2 = num / 100 + (ulong)((num % 100 != 0 && random.Next(100) < (int)(num % 100)) ? 1 : 0);
				return (uint)Math.Min(4294967295uL, count + num2);
			}
		}
		return count;
	}

	public static int Day(DateTimeOffset time)
	{
		checked
		{
			return (int)unchecked(checked(time.ToUnixTimeSeconds() + 7200) / 86400);
		}
	}

	public DevilContractState[] States(long account, long character)
	{
		return store.List(account, character, Day(Clock.GetUtcNow()));
	}

	public bool Active(long account, long character, byte slot)
	{
		return States(account, character).Any((DevilContractState s) => s.Slot == slot && s.UntilSeconds > Clock.GetUtcNow().ToUnixTimeSeconds());
	}

	public DevilContractUse? PlanUse(long account, long character, byte slot, int? limit = null)
	{
		DateTimeOffset utcNow = Clock.GetUtcNow();
		int num = limit ?? (GmDrops?.Access.IgnoreItemPeriodLimits == true ? 255 : catalog.DailyLimit(slot));
		DevilContractState devilContractState = store.List(account, character, Day(utcNow)).SingleOrDefault((DevilContractState s) => s.Slot == slot);
		if (num <= 0 || (object)devilContractState == null || devilContractState.UntilSeconds <= utcNow.ToUnixTimeSeconds() || devilContractState.Used >= num)
		{
			return null;
		}
		return new DevilContractUse(slot, Day(utcNow), num, utcNow.ToUnixTimeSeconds());
	}

	public byte[] Snapshot(long account, long character)
	{
		long now = Clock.GetUtcNow().ToUnixTimeSeconds();
		return DevilContractCn115.State((from s in States(account, character)
			select checked(new DevilContractCn115.Service(s.Slot, (s.UntilSeconds > now) ? ((uint)s.UntilSeconds) : 0u, (byte)s.Used))).ToArray(), OpaqueHeader, OpaqueRows);
	}

	public async Task SendAsync(GameConnectionState connection, long account, CancellationToken ct)
	{
		if (connection.Session.AccountId != account)
		{
			return;
		}
		long? selectedCharacterId = connection.Session.SelectedCharacterId;
		if (!selectedCharacterId.HasValue)
		{
			return;
		}
		long character = selectedCharacterId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		Cn115ShopInventory delivery = Delivery;
		Observation orCreateValue;
		checked
		{
			if (delivery != null)
			{
				DevilContractUse devilContractUse = PlanUse(account, character, 2, 1);
				if ((object)devilContractUse != null)
				{
					try
					{
						long expires = (unchecked((long)devilContractUse.Day) + 1L) * 86400 - 7200;
						MailAttachment[] attachments = catalog.QuestHelpers.SelectMany((uint item) => (delivery.Plan(Array.Empty<InventoryItemRecord>(), new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((item, 1u))) ?? throw new InvalidDataException("Quest helper cannot be delivered")).NewItems).Select((CashShopDelivery row) =>
						{
							byte[] array = row.State.ToArray();
							BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(56), (uint)expires);
							return new MailAttachment(row.Item, 1u, array, row.Sockets, row.Auxiliary);
						}).ToArray();
						store.DeliverHelpers(account, character, devilContractUse, attachments, expires);
					}
					catch (InvalidDataException ex)
					{
						Log.Write(ProtocolLogLevel.Warn, "DEVIL", $"Quest helper delivery deferred character={character}: {ex.Message}", connection.ConnectionId);
					}
				}
			}
			byte[] snapshot = Snapshot(account, character);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 897, Cn115PacketCipher.Transform(cn115KeyMaterial, 897, snapshot, encrypt: true)), "CN115 devil contract account expiry and character usage", ct);
			orCreateValue = observations.GetOrCreateValue(connection);
			orCreateValue.Second = Clock.GetUtcNow().ToUnixTimeSeconds();
			orCreateValue.Character = character;
			orCreateValue.Body = snapshot;
		}
		orCreateValue.HelperRetry = orCreateValue.Second + 30;
	}

	public async Task ObserveAsync(GameConnectionState c, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		Observation orCreateValue = observations.GetOrCreateValue(c);
		long num = Clock.GetUtcNow().ToUnixTimeSeconds();
		if (orCreateValue.Character == valueOrDefault2 && (orCreateValue.Character != valueOrDefault2 || orCreateValue.Second != num))
		{
			orCreateValue.Second = num;
			if (!((ReadOnlySpan<byte>)Snapshot(valueOrDefault, valueOrDefault2).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)orCreateValue.Body) || (num >= orCreateValue.HelperRetry && Delivery != null && (object)PlanUse(valueOrDefault, valueOrDefault2, 2, 1) != null))
			{
				await SendAsync(c, valueOrDefault, ct);
			}
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 93 && Preparation != null && await Preparation.HandleDiregieLoadAsync(connection, 897, frame, ct))
		{
			return;
		}
		if (connection.Session.State != SessionState.CharacterSelected)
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
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 93)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 897, frame.Span.Slice(13), encrypt: false);
		ushort num;
		try
		{
			num = DevilContractCn115.Request(array);
		}
		catch (InvalidDataException)
		{
			return;
		}
		if ((uint)(num - 3) > 1u)
		{
			Log.Write(ProtocolLogLevel.Warn, "DEVIL", $"Unverified service action={num}; no mutation", connection.ConnectionId);
			return;
		}
		if (num == 3)
		{
			QuestAdventureState questAdventure = connection.QuestAdventure;
			if (questAdventure != null && !questAdventure.Settled)
			{
				string key = "devil-buff:" + questAdventure.RunId;
				byte[] array2 = new byte[1] { 3 };
				if ((object)items.FindUse(valueOrDefault, valueOrDefault2, key, array2) == null)
				{
					DevilContractUse devilContractUse = PlanUse(valueOrDefault, valueOrDefault2, 3);
					if ((object)devilContractUse != null)
					{
						SqliteInventoryStore sqliteInventoryStore = items;
						EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
						uint expectedGold = checked((uint)items.Gold(valueOrDefault, valueOrDefault2));
						EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
						byte[] response = new byte[1] { 1 };
						DevilContractUse devilUse = devilContractUse;
						sqliteInventoryStore.EnhanceOnce(valueOrDefault, valueOrDefault2, key, array2, null, null, materials, expectedGold, 0u, shared, response, null, null, null, null, null, null, null, null, null, null, null, returnDestroyedFusion: false, devilUse);
					}
				}
			}
		}
		await SendAsync(connection, valueOrDefault, ct);
	}
}
