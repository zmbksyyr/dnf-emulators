using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115FatigueRecovery(Cn115Fatigue fatigue, SqliteInventoryStore items, PvfContentStore stackables, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
{
	private readonly string process = Guid.NewGuid().ToString("N");

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public InventoryUseResult Use(GameConnectionState c, CharacterRecord character, string key, byte[] identity)
	{
		EtcItemCn115.Request r = EtcItemCn115.Parse(identity);
		if (c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != character.AccountId || c.Session.SelectedCharacterId != character.Id || r.Action != PvfFatigueRecovery.Action || r.SourceSpace != 0 || r.TargetSpace != 0 || r.TargetSlot != 0)
		{
			throw new InvalidDataException("Invalid fatigue item owner or request");
		}
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		InventoryItemRecord inventoryItemRecord = items.List(character.AccountId, character.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing fatigue item");
		PvfContentRecord script = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing fatigue item PVF");
		PvfFatigueRecovery pvfFatigueRecovery = PvfFatigueRecovery.Read(script, inventory.ItemsNeverExpire);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		string text = inventory.JobToken(character);
		short sourceSlot = r.SourceSlot;
		if (((sourceSlot < 3 || sourceSlot > 8) && !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), r.SourceSlot, options)) || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || character.Level < pvfFatigueRecovery.Use.MinimumLevel || character.Level > pvfFatigueRecovery.MaximumLevel || (pvfFatigueRecovery.Use.Jobs.Length != 0 && !pvfFatigueRecovery.Use.Jobs.Contains("[all]") && !pvfFatigueRecovery.Use.Jobs.Contains(text)) || (pvfFatigueRecovery.Jobs.Length != 0 && !pvfFatigueRecovery.Jobs.Contains((text, character.Growth))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, pvfFatigueRecovery.Use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Fatigue item level, job, instance or expiration restriction");
		}
		bool flag = new string[4] { "[usable period]", "[daily delete item]", "[weekly delete item]", "[fatiguetime monthly delete]" }.Any((string tag) => script.Sections.TryGetProperty(tag, out var _)) && !inventory.ItemsNeverExpire;
		if (flag)
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(56));
			bool flag2 = ((num == 0 || num == uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Timed fatigue item has no instance deadline");
		}
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (!c.QuestDungeonMenu && (questAdventure != null || ((!c.SceneEntrySent || c.TutorialReturnSent) && pvfFatigueRecovery.Town)))
		{
			if (questAdventure == null)
			{
				goto IL_03b8;
			}
			if (pvfFatigueRecovery.Dungeon && questAdventure.Loaded && !questAdventure.Settled && !questAdventure.DeferredLayerMove)
			{
				DungeonCharacterLife life = questAdventure.Life;
				if (((object)life == null || !life.Dead) && (!pvfFatigueRecovery.AssaultRestricted || questAdventure.Assault == null))
				{
					goto IL_03b8;
				}
			}
		}
		throw new InvalidDataException("Fatigue item scene restriction");
		IL_03b8:
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		if (num2 == 0)
		{
			throw new InvalidDataException("Empty fatigue item");
		}
		int effectiveDailyUses = fatigue.GmDrops?.Access.IgnoreItemPeriodLimits == true ? 0 : pvfFatigueRecovery.DailyUses;
		CharacterFatigueRecovery fatigueRecovery = fatigue.Recovery(character, inventoryItemRecord.Item, pvfFatigueRecovery.Amount, effectiveDailyUses, utcNow);
		byte[] array = ((pvfFatigueRecovery.Reusable || num2 > 1) ? inventoryItemRecord.State.ToArray() : null);
		if (!pvfFatigueRecovery.Reusable && array != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num2 - 1);
		}
		object obj;
		if (pvfFatigueRecovery.Use.CooldownMilliseconds != 0)
		{
			int? cooldownGroup = pvfFatigueRecovery.Use.CooldownGroup;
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
			obj = new InventoryUseCooldown(key2, utcNow.ToUnixTimeMilliseconds(), checked(utcNow.ToUnixTimeMilliseconds() + pvfFatigueRecovery.Use.CooldownMilliseconds));
		}
		else
		{
			obj = null;
		}
		InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
		return items.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(r, 0, (!pvfFatigueRecovery.Reusable) ? 1u : 0u), null, cooldown, null, 0L, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, fatigueRecovery, 0) ?? throw new InvalidDataException("Fatigue quota, balance, cooldown or inventory changed; no consumption");
	}

	public async Task UseAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct)
	{
		InventoryUseResult inventoryUseResult;
		try
		{
			string operationKey = Cn110ServiceDurableWireReplayR420.Fatigue(character.AccountId, character.Id, sequence, identity);
			inventoryUseResult = Use(c, character, operationKey, identity);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "FATIGUE", "Potion retained: " + ex.Message, c.ConnectionId);
			await Send(c, 1, 507, EtcItemCn115.Result(request, options.AvatarChangeFailureCode), ct);
			return;
		}
		await Send(c, 1, 507, inventoryUseResult.Response, ct);
		await Send(c, 0, 36, fatigue.Project(c, c.LastFatigueEnvelope ?? Convert.FromHexString(options.TutorialReturnHex), onlyExisting: false), ct);
		await inventory.SendBagsAsync(c, character, ct);
	}

	private static Task Send(GameConnectionState c, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, SkillLearningCn115.Pad(body, (op == 507) ? 16 : 8), encrypt: true)), "CN115 fatigue recovery", ct);
	}
}
