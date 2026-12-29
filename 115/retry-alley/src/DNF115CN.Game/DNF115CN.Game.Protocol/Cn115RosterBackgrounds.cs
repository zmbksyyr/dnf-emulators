using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RosterBackgrounds(PvfRosterBackgroundCatalog catalog, SqliteRosterBackgroundStore store, SqliteInventoryStore items, PvfContentStore stackables, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	private static readonly HashSet<string> Metadata = new HashSet<string>
	{
		"[action type]", "[action expiration info]", "[action usable place]", "[icon marks]", "[item category]", "[string data]", "[hide booster info]", "[check already own]", "[purchase limit]", "[need material]",
		"[bidding start price]", "[mileage item version]", "[action target]", "[overlap skin storage check]", "[usable period]"
	};

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public void Select(long account, RosterBackgroundCn115.Selection selection)
	{
		RosterBackgroundRecord rosterBackgroundRecord = new RosterBackgroundRecord(selection.Background.Category, selection.Background.Id);
		if (!catalog.Backgrounds.Contains(rosterBackgroundRecord) || !store.Select(account, selection.Page, rosterBackgroundRecord, Clock.GetUtcNow().ToUnixTimeSeconds()))
		{
			throw new InvalidDataException("Background is absent, unowned or expired");
		}
	}

	public byte[] Snapshot(long account)
	{
		RosterBackgroundState rosterBackgroundState = store.Read(account, Clock.GetUtcNow().ToUnixTimeSeconds());
		RosterBackgroundUnlock[] owned = rosterBackgroundState.Owned.Where((RosterBackgroundUnlock b) => catalog.Backgrounds.Contains(b.Background)).ToArray();
		return RosterBackgroundCn115.Restore(rosterBackgroundState.Selected.Select((RosterBackgroundRecord b) => (!catalog.Backgrounds.Contains(b) || (b.Category != 0 && !owned.Any((RosterBackgroundUnlock o) => o.Background == b))) ? new RosterBackgroundCn115.Background(0, 0) : new RosterBackgroundCn115.Background(b.Category, b.Id)).ToArray(), owned.Select((RosterBackgroundUnlock b) => new RosterBackgroundCn115.Owned(new RosterBackgroundCn115.Background(b.Background.Category, b.Background.Id), checked((uint)b.ExpiresAt))).ToArray(), options.RosterBackgroundFlag);
	}

	public Task SendSnapshotAsync(GameConnectionState connection, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 1759, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 1759, SkillLearningCn115.Pad(Snapshot(connection.Session.AccountId.Value), 16), encrypt: true)), "CN115 account roster background ownership and five pages", ct);
	}

	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
	{
		EtcItemCn115.Request r = EtcItemCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (r.Action != 237 || r.SourceSpace != 0 || r.TargetSpace != 0 || r.TargetSlot != 0)
		{
			throw new InvalidDataException("Invalid background ticket action");
		}
		InventoryItemRecord inventoryItemRecord = items.List(character.AccountId, character.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing owned background ticket");
		PvfContentRecord pvfContentRecord = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Background ticket PVF missing");
		DateTimeOffset utcNow = Clock.GetUtcNow();
		RosterBackgroundUnlock rosterBackground = catalog.Ticket(pvfContentRecord, utcNow);
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire);
		if (rule.Type != "[waste]" || rule.UnhandledSections.Any((string s) => !Metadata.Contains(s)) || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || (object)rule.Sanity != null || rule.Dungeons.Length != 0 || character.Level < rule.MinimumLevel || inventoryItemRecord.State.Length != 212 || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains<string>(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Background ticket eligibility failed");
		}
		if (PvfUpgradeTicket.Values(pvfContentRecord, "[action target]").Any((JsonElement t) => t.GetString() != "[account]"))
		{
			throw new InvalidDataException("Invalid background ownership scope");
		}
		JsonElement[] array = PvfUpgradeTicket.Values(pvfContentRecord, "[usable period]");
		bool flag = array.Length != 0;
		if (flag)
		{
			bool flag2 = !inventory.ItemsNeverExpire;
			if (flag2)
			{
				uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(56));
				bool flag3 = ((num == 0 || num == uint.MaxValue) ? true : false);
				flag2 = flag3;
			}
			flag = flag2 || array.Length != 1 || !array[0].TryGetInt32(out var value) || value <= 0;
		}
		if (flag)
		{
			throw new InvalidDataException("Timed background ticket lacks an instance expiration");
		}
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		byte[] array2 = num2 switch
		{
			0u => throw new InvalidDataException("Empty background ticket"), 
			1u => null, 
			_ => inventoryItemRecord.State.ToArray(), 
		};
		if (array2 != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), num2 - 1);
		}
		object obj;
		if (rule.CooldownMilliseconds != 0)
		{
			int? cooldownGroup = rule.CooldownGroup;
			object key2;
			if (cooldownGroup.HasValue)
			{
				int valueOrDefault = cooldownGroup.GetValueOrDefault();
				key2 = $"group:{valueOrDefault}";
			}
			else
			{
				key2 = $"item:{inventoryItemRecord.Item}";
			}
			obj = new InventoryUseCooldown((string)key2, utcNow.ToUnixTimeMilliseconds(), checked(utcNow.ToUnixTimeMilliseconds() + rule.CooldownMilliseconds));
		}
		else
		{
			obj = null;
		}
		InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
		void BeforeCommit()
		{
			DateTimeOffset moment = Clock.GetUtcNow();
			if (Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, moment, inventory.ItemsNeverExpire)
				|| (rosterBackground.ExpiresAt != 0 && rosterBackground.ExpiresAt <= moment.ToUnixTimeSeconds()))
				throw new InvalidDataException("Background ticket or authorization expired before commit");
		}
		return items.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array2,
			Array.Empty<InventoryGrant>(), EtcItemCn115.Result(r, 0), cooldown: cooldown,
			rosterBackground: rosterBackground, ensureCurrentSelection: BeforeCommit)
			?? throw new InvalidDataException("Background already owned, ticket changed or on cooldown; no consumption");
	}

	public async Task UseAsync(GameConnectionState connection, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct)
	{
		InventoryUseResult inventoryUseResult;
		try
		{
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Background ticket requires town");
			}
			inventoryUseResult = Use(character, $"roster-bg:{instance}:{connection.ConnectionId}:{sequence}", identity);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "ROSTER-BG", "Background ticket rejected: " + ex.Message, connection.ConnectionId);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 507, EtcItemCn115.Result(request, options.AvatarChangeFailureCode), encrypt: true)), "CN115 background ticket rejected", ct);
			return;
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 507, inventoryUseResult.Response, encrypt: true)), "CN115 background ticket committed", ct);
		await SendSnapshotAsync(connection, ct);
		await inventory.SendBagsAsync(connection, character, ct);
	}
}
