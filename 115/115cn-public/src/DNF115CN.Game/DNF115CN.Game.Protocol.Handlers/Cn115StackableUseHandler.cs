using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115StackableUseHandler(ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, IProtocolLog log, TimeProvider? time = null, Cn115LegionPreparation? legions = null, Cn115RaidPreparation? raids = null, Cn115TotalWarPreparation? totalWar = null) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	private readonly TimeProvider clock = time ?? TimeProvider.System;

	public PvfDevilContractCatalog? DevilContracts { get; init; }

	public byte Category => 1;

	public ushort OpCode => 44;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 29)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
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
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		byte[] array = new byte[16];
		Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false).CopyTo(array, 0);
		StackableUseCn115.Request request;
		try
		{
			request = StackableUseCn115.Parse(array);
		}
		catch (InvalidDataException)
		{
			log.Write(ProtocolLogLevel.Warn, "SHOP", "Unverified C44 request; nothing consumed", connection.ConnectionId);
			return;
		}
		string key = $"use:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		byte[] array2;
		try
		{
			InventoryUseResult inventoryUseResult = store.FindUse(valueOrDefault, valueOrDefault2, key, array);
			PvfContentRecord script;
			if ((object)inventoryUseResult != null)
			{
				array2 = inventoryUseResult.Response;
			}
			else
			{
				DungeonCharacterLife dungeonCharacterLife = connection.QuestAdventure?.Life;
				if ((object)dungeonCharacterLife != null && dungeonCharacterLife.Dead)
				{
					throw new InvalidDataException("Cannot use recovery items while dead");
				}
				InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.Space, request.Slot) && i.Item == request.Item) ?? throw new InvalidDataException("Consumable source mismatch");
				script = delivery.Stackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Consumable configuration missing");
				if (request.Space == 7)
				{
					array2 = (inventory.Creatures ?? throw new InvalidDataException("Creature food service unavailable")).Feed(character, store, script, inventoryItemRecord, request, key, array, clock.GetUtcNow()).Response;
				}
				else
				{
					PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
					bool statPotion = PvfClientStatPotion.Validate(script);
					PvfClientDisguise.Rule disguise = PvfClientDisguise.Read(script);
					if ((object)disguise != null && inventory.Disguises == null)
					{
						throw new InvalidDataException("Disguise service unavailable");
					}
					PvfDevilContractCatalog? devilContracts = DevilContracts;
					bool helper = devilContracts != null && devilContracts.QuestHelpers.Contains(inventoryItemRecord.Item) && PvfClientQuestHelper.Validate(script);
					PvfClientUnlimitedBuff.Rule unlimited = PvfClientUnlimitedBuff.Read(rule, script);
					if (helper)
					{
						QuestAdventureState questAdventure = connection.QuestAdventure;
						if (questAdventure == null || !questAdventure.Loaded || questAdventure.Settled || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, clock.GetUtcNow(), permanent: false))
						{
							throw new InvalidDataException("Quest helper requires a live dungeon and an unexpired daily instance");
						}
					}
					if ((rule.Type != "[waste]" && (object)unlimited == null && (object)disguise == null) || ((object)rule.Hp == null && (object)rule.Mp == null && (object)rule.Cure == null && (object)rule.Sanity == null && !statPotion && !helper && (object)disguise == null) || character.Level < rule.MinimumLevel || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire))
					{
						goto IL_0563;
					}
					if (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]"))
					{
						string text = inventory.JobToken(character);
						if (text == null || !rule.Jobs.Contains(text))
						{
							goto IL_0563;
						}
					}
					if (rule.UnhandledSections.Any((string s) =>
					{
						bool flag3;
						switch (s)
						{
						case "[icon marks]":
						case "[item group name]":
						case "[inventory quick slot group]":
						case "[item category]":
						case "[impossible contents]":
						case "[action usable place]":
							flag3 = true;
							break;
						default:
							flag3 = false;
							break;
						}
						return !flag3 && (!statPotion || !PvfClientStatPotion.Handles(s)) && (!helper || !PvfClientQuestHelper.Handles(s)) && ((object)unlimited == null || !PvfClientUnlimitedBuff.Handles(s)) && ((object)disguise == null || !PvfClientDisguise.Handles(s));
					}))
					{
						goto IL_0563;
					}
					PvfConsumableRules.Recovery hp = rule.Hp;
					if ((object)hp != null && !(hp.Target == "myself"))
					{
						goto IL_0563;
					}
					hp = rule.Mp;
					if ((object)hp != null && !(hp.Target == "myself"))
					{
						goto IL_0563;
					}
					PvfConsumableRules.StatusRecovery cure = rule.Cure;
					if ((object)cure != null && !(cure.Target == "myself"))
					{
						goto IL_0563;
					}
					bool flag = (object)unlimited != null && unlimited.QuickSlotOnly;
					if (flag)
					{
						short slot = request.Slot;
						bool flag2 = ((slot < 3 || slot > 8) ? true : false);
						flag = flag2;
					}
					if (flag)
					{
						throw new InvalidDataException("Quick-slot item used outside the quick slots");
					}
					if (Strings("[item category]").Any((string v) =>
					{
						bool flag3 = ((v == "auction free" || v == "event") ? true : false);
						return !flag3;
					}) || Strings("[impossible contents]").Any((string v) =>
					{
						bool flag3 = ((v == "gift" || v == "ban redeemitem") ? true : false);
						return !flag3;
					}))
					{
						throw new InvalidDataException("Unverified item content restriction");
					}
					string[] array3 = Strings("[action usable place]");
					string value = ((connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent)) ? "[dungeon]" : "[village]");
					if (array3.Length != 0 && !array3.Contains(value))
					{
						throw new InvalidDataException("Consumable cannot be used here");
					}
					if (rule.Dungeons.Length != 0)
					{
						QuestAdventureState questAdventure2 = connection.QuestAdventure;
						if (questAdventure2 == null || !rule.Dungeons.Contains(checked((int)questAdventure2.Profile.Id)))
						{
							throw new InvalidDataException("Consumable cannot be used in this dungeon");
						}
					}
					if ((object)rule.Sanity != null)
					{
						Cn115RaidPreparation? cn115RaidPreparation = raids;
						if (cn115RaidPreparation == null || cn115RaidPreparation.Legacy?.Owns(connection) != true)
						{
							throw new InvalidDataException("Sanity recovery requires its owned legacy raid");
						}
					}
					uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
					if (num == 0)
					{
						throw new InvalidDataException("Empty consumable");
					}
					byte[] array4 = ((num == 1 && (object)unlimited == null) ? null : inventoryItemRecord.State.ToArray());
					if (array4 != null && (object)unlimited == null)
					{
						BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(6), num - 1);
					}
					long num2 = clock.GetUtcNow().ToUnixTimeMilliseconds();
					object obj;
					if ((object)unlimited == null)
					{
						int? cooldownGroup = rule.CooldownGroup;
						string key2;
						if (cooldownGroup.HasValue)
						{
							int valueOrDefault3 = cooldownGroup.GetValueOrDefault();
							key2 = $"group:{valueOrDefault3}";
						}
						else
						{
							key2 = $"item:{inventoryItemRecord.Item}";
						}
						obj = new InventoryUseCooldown(key2, num2, checked(num2 + rule.CooldownMilliseconds));
					}
					else
					{
						obj = null;
					}
					InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
					array2 = StackableUseCn115.BuildSuccess(request);
					SpecialDungeonCheckpoint specialDungeon = (((object)unlimited == null) ? PreparePotion(connection, inventoryItemRecord.Item, rule, statPotion) : null);
					inventory.BuildBags(connection, character);
					InventoryUseResult inventoryUseResult2 = store.UseOnce(valueOrDefault, valueOrDefault2, key, array, inventoryItemRecord, array4, Array.Empty<InventoryGrant>(), array2, null, cooldown, null, 0L, null, null, null, null, null, specialDungeon, null, null, null, null, null, null, ((object)unlimited != null) ? null : connection.GmUsage?.Prepare(connection, revive: false, inventoryItemRecord.Item), null, null, null, 0) ?? throw new InvalidDataException("Consumable cooldown or inventory conflict");
					array2 = inventoryUseResult2.Response;
					if ((object)disguise != null && !inventoryUseResult2.Replayed)
					{
						inventory.Disguises.Arm(connection, character, inventoryItemRecord.Item, disguise);
					}
					log.Write(ProtocolLogLevel.Info, "SHOP", ((object)unlimited == null) ? $"Consumed item={inventoryItemRecord.Item} remaining={num - 1}; client PVF effect acknowledged" : $"Used unlimited item={inventoryItemRecord.Item} count={num} kept; client PVF effect and cooldown acknowledged", connection.ConnectionId);
				}
			}
			goto end_IL_01b9;
			IL_0563:
			throw new InvalidDataException("Consumable effect or restriction requires another handler");
			end_IL_01b9:
			string[] Strings(string tag)
			{
				if (!script.Sections.TryGetProperty(tag, out var value2))
				{
					return Array.Empty<string>();
				}
				return value2.EnumerateArray().SelectMany((JsonElement g) => g.EnumerateArray()).Select((JsonElement v) =>
				{
					if (v.ValueKind != JsonValueKind.String)
					{
						throw new InvalidDataException("Invalid item restriction");
					}
					return v.GetString();
				})
					.ToArray();
			}
		}
		catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is OverflowException || ex2 is ArgumentException || ex2 is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "SHOP", "Consumable not consumed: " + ex2.Message, connection.ConnectionId);
			array2 = StackableUseCn115.BuildFailure(request);
		}
		byte[] array5 = new byte[array2.Length];
		Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array2, encrypt: true).CopyTo(array5, 0);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 44, array5), "CN115 consumable result", ct);
		await inventory.SendBagsAsync(connection, character, ct);
		if (raids != null)
		{
			await raids.NotifyPotionsAsync(connection, ct);
		}
	}

	private SpecialDungeonCheckpoint? PreparePotion(GameConnectionState connection, uint item, PvfConsumableRules.Rule rules, bool statPotion)
	{
		SpecialDungeonCheckpoint result = ((connection.QuestAdventure?.Legion == null) ? null : (legions ?? throw new InvalidDataException("Legion item-use service is unavailable")).PreparePotion(connection, item));
		if (connection.QuestAdventure?.Raid != null)
		{
			result = (raids ?? throw new InvalidDataException("Raid item-use service is unavailable")).PreparePotion(connection, item, rules, statPotion);
		}
		if (connection.QuestAdventure?.TotalWar != null)
		{
			result = (totalWar ?? throw new InvalidDataException("Total War item-use service is unavailable")).PreparePotion(connection, item);
		}
		OculusBattle oculusBattle = connection.QuestAdventure?.Oculus;
		if (oculusBattle != null)
		{
			result = oculusBattle.Preparation.PreparePotion(connection);
		}
		BlackPurgatoryBattle blackPurgatoryBattle = connection.QuestAdventure?.BlackPurgatory;
		if (blackPurgatoryBattle != null)
		{
			result = blackPurgatoryBattle.Preparation.PreparePotion(connection);
		}
		TayberrsBattle tayberrsBattle = connection.QuestAdventure?.Tayberrs;
		if (tayberrsBattle != null)
		{
			result = tayberrsBattle.Preparation.PreparePotion(connection);
		}
		ArbitratorBattle arbitratorBattle = connection.QuestAdventure?.Arbitrator;
		if (arbitratorBattle != null)
		{
			result = arbitratorBattle.Preparation.PreparePotion(connection);
		}
		AsrahanLibraryBattle asrahanLibraryBattle = connection.QuestAdventure?.AsrahanLibrary;
		if (asrahanLibraryBattle != null)
		{
			result = asrahanLibraryBattle.Preparation.PreparePotion(connection);
		}
		AsrahanScriptoriumBattle asrahanScriptoriumBattle = connection.QuestAdventure?.AsrahanScriptorium;
		if (asrahanScriptoriumBattle != null)
		{
			result = asrahanScriptoriumBattle.Preparation.PreparePotion(connection);
		}
		SpiritHeavenBattle spiritHeavenBattle = connection.QuestAdventure?.SpiritHeaven;
		if (spiritHeavenBattle != null)
		{
			result = spiritHeavenBattle.Preparation.PreparePotion(connection);
		}
		OriginBattle originBattle = connection.QuestAdventure?.Origin;
		if (originBattle != null)
		{
			result = originBattle.Preparation.PreparePotion(connection);
		}
		DazzlementBattle dazzlementBattle = connection.QuestAdventure?.Dazzlement;
		if (dazzlementBattle != null)
		{
			result = dazzlementBattle.Preparation.PreparePotion(connection);
		}
		GriefBattle griefBattle = connection.QuestAdventure?.Grief;
		if (griefBattle != null)
		{
			result = griefBattle.Preparation.PreparePotion(connection);
		}
		GraveBattle graveBattle = connection.QuestAdventure?.Grave;
		if (graveBattle != null)
		{
			result = graveBattle.Preparation.PreparePotion(connection);
		}
		AsrahanPreBattle asrahanPreBattle = connection.QuestAdventure?.AsrahanPre;
		if (asrahanPreBattle != null)
		{
			result = asrahanPreBattle.Preparation.PreparePotion(connection, item);
		}
		StormBattle stormBattle = connection.QuestAdventure?.Storm;
		if (stormBattle != null)
		{
			result = stormBattle.Preparation.PreparePotion(connection);
		}
		AssaultBattle assaultBattle = connection.QuestAdventure?.Assault;
		if (assaultBattle != null)
		{
			result = assaultBattle.Preparation.PreparePotion(connection);
		}
		RubyCurseBattle rubyCurseBattle = connection.QuestAdventure?.RubyCurse;
		if (rubyCurseBattle != null)
		{
			result = rubyCurseBattle.Preparation.PreparePotion(connection);
		}
		WatcherBattle watcherBattle = connection.QuestAdventure?.Watcher;
		if (watcherBattle != null)
		{
			result = watcherBattle.Preparation.PreparePotion(connection);
		}
		InflorescenceBattle inflorescenceBattle = connection.QuestAdventure?.Inflorescence;
		if (inflorescenceBattle != null)
		{
			result = inflorescenceBattle.Preparation.PreparePotion(connection);
		}
		return result;
	}
}
