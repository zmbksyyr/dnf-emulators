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

public sealed class Cn115AsrahanRecovery(PvfAsrahanPreCatalog catalog, SqliteSpecialDungeonStore counters, SqliteInventoryStore storage, Func<uint, PvfContentRecord?> source, Cn115Inventory inventory, Cn115BootstrapOptions options, Func<DateTimeOffset, string> period, Func<GameConnectionState, CancellationToken, Task> refresh, IProtocolLog log)
{
	private readonly string process = Guid.NewGuid().ToString("N");

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	internal Task RefreshAsync(GameConnectionState c, CancellationToken ct) => refresh(c, ct);

	public InventoryUseResult Use(GameConnectionState c, CharacterRecord character, string key, byte[] identity)
	{
		EtcItemCn115.Request r = EtcItemCn115.Parse(identity);
		if (c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != character.AccountId || c.Session.SelectedCharacterId != character.Id || !PvfAsrahanRecoveryItem.Handles(r.Action) || r.SourceSpace != 0 || r.TargetSpace != 0 || r.TargetSlot != 0)
		{
			throw new InvalidDataException("Invalid Asrahan quota item owner/target");
		}
		InventoryUseResult inventoryUseResult = storage.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent) || (object)counters.Find(character.AccountId, character.Id) != null)
		{
			throw new InvalidDataException("Asrahan quota item requires unlocked town character");
		}
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing quota item");
		PvfContentRecord pvfContentRecord = source(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing quota item rules");
		PvfAsrahanRecoveryItem.Rule rule = PvfAsrahanRecoveryItem.Read(pvfContentRecord, catalog.Dungeon, inventory.ItemsNeverExpire);
		PvfConsumableRules.Rule use = rule.Use;
		DateTimeOffset utcNow = Clock.GetUtcNow();
		if (r.Action != rule.Action || !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(pvfContentRecord), r.SourceSlot, options) || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || character.Level < use.MinimumLevel || (use.Jobs.Length != 0 && !use.Jobs.Contains("[all]") && !use.Jobs.Contains(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Quota item eligibility failed");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		string s = period(utcNow);
		int num2 = counters.Usage(character.AccountId, character.Id, "asrahan-pre", s, rule.Counter, catalog.Dungeon);
		int num3 = counters.Usage(character.AccountId, character.Id, "asrahan-pre", s, rule.Credit, catalog.Dungeon);
		int recoverable = num2 - num3;
		int creditAmount = rule.Amount < 0 ? recoverable : rule.Amount;
		if (num == 0 || creditAmount <= 0 || recoverable < creditAmount)
		{
			throw new InvalidDataException("No spent quota to recover");
		}
		long validUntil = new DateTimeOffset(DateOnly.ParseExact(s, "yyyy-MM-dd").AddDays(7).ToDateTime(new TimeOnly(options.Fatigue.ResetHour, 0)), TimeSpan.FromMinutes(options.Fatigue.UtcOffsetMinutes)).ToUnixTimeSeconds();
		byte[] array = ((num == 1) ? null : inventoryItemRecord.State.ToArray());
		if (array != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - 1);
		}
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
			obj = new InventoryUseCooldown(key2, utcNow.ToUnixTimeMilliseconds(), checked(utcNow.ToUnixTimeMilliseconds() + use.CooldownMilliseconds));
		}
		else
		{
			obj = null;
		}
		InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
		return storage.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(r, 0), null, cooldown, null, 0L, null, null, null, null, null, null, null, null, null, null, new SpecialDungeonQuotaCredit("asrahan-pre", s, catalog.Dungeon, rule.Counter, rule.Credit, num2, num3, creditAmount, validUntil), null, null, null, null, null, 0) ?? throw new InvalidDataException("Quota/item/cooldown conflict");
	}

	public async Task UseAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct)
	{
		byte[] body;
		try
		{
			string operationKey = Cn110ServiceDurableWireReplayR420.AsrahanRecovery(character.AccountId, character.Id, sequence, identity);
			body = Use(c, character, operationKey, identity).Response;
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "ASRAHAN-PRE", "Quota item retained: " + ex.Message, c.ConnectionId);
			body = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
		}
		await Send(c, 1, 507, body, ct);
		await inventory.SendBagsAsync(c, character, ct);
		await refresh(c, ct);
	}

	private static Task Send(GameConnectionState c, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		int num = op % 14;
		bool flag = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? true : false);
		int num2 = (flag ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, array, encrypt: true)), "CN115 Asrahan quota", ct);
	}
}
