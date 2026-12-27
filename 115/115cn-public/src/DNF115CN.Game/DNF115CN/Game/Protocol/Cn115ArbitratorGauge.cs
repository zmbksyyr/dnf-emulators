using System;
using System.Buffers.Binary;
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

public sealed class Cn115ArbitratorGauge(PvfArbitratorCatalog catalog, SqliteArbitratorProgressStore gauges, SqliteInventoryStore storage, SqliteCharacterStore characters, Func<uint, PvfContentRecord?> source, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
{
	private readonly string process = Guid.NewGuid().ToString("N");

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public InventoryUseResult Use(GameConnectionState c, CharacterRecord character, string key, byte[] identity)
	{
		EtcItemCn115.Request r = EtcItemCn115.Parse(identity);
		if (c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != character.AccountId || c.Session.SelectedCharacterId != character.Id || r.Action != 356 || r.SourceSpace != 0 || r.TargetSpace != 0 || r.TargetSlot != 0)
		{
			throw new InvalidDataException("Invalid Arbitrator gauge item owner/target");
		}
		InventoryUseResult inventoryUseResult = storage.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent) || !characters.CompletedQuests(character.AccountId, character.Id).Contains(checked((uint)catalog.Quest)))
		{
			throw new InvalidDataException("Arbitrator gauge item requires unlocked town character");
		}
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing gauge item");
		PvfContentRecord pvfContentRecord = source(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing gauge item rules");
		PvfArbitratorGaugeItem.Rule rule = PvfArbitratorGaugeItem.Read(pvfContentRecord, inventory.ItemsNeverExpire);
		PvfConsumableRules.Rule use = rule.Use;
		DateTimeOffset utcNow = Clock.GetUtcNow();
		if (!Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(pvfContentRecord), r.SourceSlot, options) || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || character.Level < use.MinimumLevel || (use.Jobs.Length != 0 && !use.Jobs.Contains("[all]") && !use.Jobs.Contains(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Gauge item eligibility failed");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		SavedArbitratorProgress savedArbitratorProgress = gauges.Read(new SpecialDungeonOwner(character.AccountId, character.Id)) ?? throw new InvalidDataException("Gauge owner missing");
		long num2 = (long)savedArbitratorProgress.Gauge + (long)rule.Amount;
		if (num == 0 || num2 > catalog.MaximumGauge)
		{
			throw new InvalidDataException("Gauge capacity or item count insufficient");
		}
		byte[] array = ((num == 1) ? null : inventoryItemRecord.State.ToArray());
		if (array != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - 1);
		}
		checked
		{
			object obj;
			if (use.CooldownMilliseconds != 0)
			{
				int? cooldownGroup = use.CooldownGroup;
				string key2;
				if (cooldownGroup.HasValue)
				{
					int valueOrDefault = cooldownGroup.GetValueOrDefault();
					key2 = $"group:{valueOrDefault}";
				}
				else
				{
					key2 = $"item:{inventoryItemRecord.Item}";
				}
				obj = new InventoryUseCooldown(key2, utcNow.ToUnixTimeMilliseconds(), utcNow.ToUnixTimeMilliseconds() + use.CooldownMilliseconds);
			}
			else
			{
				obj = null;
			}
			InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
			return storage.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(r, 0), null, cooldown, null, 0L, null, null, null, null, null, null, null, null, null, new ArbitratorProgressChange(savedArbitratorProgress, (int)num2, savedArbitratorProgress.Safety, catalog.MaximumGauge, catalog.SafetyMaximum), null, null, null, null, null, null, 0) ?? throw new InvalidDataException("Gauge/item/cooldown conflict");
		}
	}

	public async Task UseAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct)
	{
		byte[] body;
		try
		{
			string operationKey = Cn110ServiceDurableWireReplayR420.Gauge(character.AccountId, character.Id, "arbitrator", sequence, identity);
			body = Use(c, character, operationKey, identity).Response;
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "ARBITRATOR", "Gauge item retained: " + ex.Message, c.ConnectionId);
			body = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
		}
		await Send(c, 1, 507, body, ct);
		await inventory.SendBagsAsync(c, character, ct);
		await ReconcileAsync(c, ct);
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		if (c.Disconnected.IsCancellationRequested || c.Session.State != SessionState.CharacterSelected)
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
		long id = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		SavedArbitratorProgress state = gauges.Read(new SpecialDungeonOwner(valueOrDefault, id));
		if ((object)state != null)
		{
			(long, int, int)? arbitratorGaugeView = c.ArbitratorGaugeView;
			long num = id;
			int gauge = state.Gauge;
			int safety = state.Safety;
			bool hasValue = arbitratorGaugeView.HasValue;
			int num2;
			if (!hasValue)
			{
				num2 = 0;
			}
			else if (!hasValue)
			{
				num2 = 1;
			}
			else
			{
				(long, int, int) valueOrDefault2 = arbitratorGaugeView.GetValueOrDefault();
				num2 = ((valueOrDefault2.Item1 == num && valueOrDefault2.Item2 == gauge && valueOrDefault2.Item3 == safety) ? 1 : 0);
			}
			if (num2 == 0)
			{
				await Send(c, 0, 2436, ArbitratorCn115.Progress(state.Gauge, state.Safety), ct);
				c.ArbitratorGaugeView = (id, state.Gauge, state.Safety);
			}
		}
	}

	private static Task Send(GameConnectionState c, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		int num = op % 14;
		bool flag = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? true : false);
		int num2 = (flag ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, array, encrypt: true)), "CN115 Arbitrator gauge", ct);
	}
}
