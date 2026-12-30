using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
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

	public PvfDevilContractCatalog? DevilContracts { get; set; }
    public Cn115Storage? Storage { get; set; }
    public Cn110ConsumableSceneRules? SceneRules { get; set; }

	public byte Category => 1;

	public ushort OpCode => 44;

	private sealed class ExpertTownBuffState
	{
		public long CharacterId;
		public long ExpiresUnix;
	}

	private static readonly ConditionalWeakTable<GameConnectionState, ExpertTownBuffState> ExpertTownBuffs = new();

	private static long ExpertTownBuffExpiry(GameConnectionState connection, long characterId, long nowUnix)
	{
		ExpertTownBuffState state = ExpertTownBuffs.GetOrCreateValue(connection);
		lock (state)
		{
			if (state.CharacterId != characterId || state.ExpiresUnix <= nowUnix)
			{
				state.CharacterId = characterId;
				state.ExpiresUnix = nowUnix + 300;
			}
			return state.ExpiresUnix;
		}
	}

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
		var consumableIdentity = connection.Session.ReadIdentity();
		if (consumableIdentity.Account is not long valueOrDefault || consumableIdentity.Character is not long valueOrDefault2 ||
			!connection.Session.Owns(consumableIdentity))
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		if (!connection.Session.Owns(consumableIdentity)) return;
        byte[] array = new byte[16];
		Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false).CopyTo(array, 0);
		StackableUseCn115.Request request;
		try
		{
			request = Cn110VaultConsumables.Parse(array);
		}
		catch (InvalidDataException)
		{
			log.Write(ProtocolLogLevel.Warn, "SHOP", "Unverified C44 request; nothing consumed", connection.ConnectionId);
			return;
		}
		string key = Cn110ConsumableWireReplayR134.Key(valueOrDefault,valueOrDefault2,"stackable-use",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),array);
		byte[] array2;
        bool refreshPotionTimer = false;
        bool refreshOwlStorage = false;
        bool applyExpertTownBuff = false;
        long expertTownBuffExpiry = 0L;
		try
		{
			if (inventory.AccountItems != null && await inventory.AccountItems.TryUseCharacterScaleAsync(connection, character, request, array, key, ct)) return;
            InventoryUseResult inventoryUseResult = store.FindUse(valueOrDefault, valueOrDefault2, key, array);
			PvfContentRecord script;
			if ((object)inventoryUseResult != null)
			{
				array2 = inventoryUseResult.Response;
                refreshOwlStorage = request.Space == 0 && Cn110TownConsumables.IsOwl(delivery.Stackable(request.Item));
                refreshPotionTimer = request.Space == 0 && delivery.Stackable(request.Item) is {} replayItem && Cn110UpgradePotions.Matches(replayItem);
			}
			else
			{
				DungeonCharacterLife dungeonCharacterLife = connection.QuestAdventure?.Life;
				if ((object)dungeonCharacterLife != null && dungeonCharacterLife.Dead)
				{
					throw new InvalidDataException("Cannot use recovery items while dead");
				}
				InventoryItemRecord inventoryItemRecord = Cn110VaultConsumables.Source(Storage, inventory, character, request);
				script = delivery.Stackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Consumable configuration missing");
				if (request.Space == 0 && Cn115Inventory.IsExperiencePotion(request.Item))
                {
                    if (connection.QuestDungeonMenu || connection.QuestAdventure != null || connection.SceneEntrySent && !connection.TutorialReturnSent)
                        throw new InvalidDataException("Experience potion requires a town");
                    var now = clock.GetUtcNow();
                    if (!connection.Session.Owns(consumableIdentity)) return;
                    array2 = inventory.UseExperiencePotion(character, inventoryItemRecord, script, request, key, array, now).Response;
                }
                else if (request.Space == 0 && Cn110UpgradePotions.Matches(script))
                {
                    bool town = !connection.QuestDungeonMenu && connection.QuestAdventure == null && (!connection.SceneEntrySent || connection.TutorialReturnSent);
                    var now = clock.GetUtcNow();
                    if (!connection.Session.Owns(consumableIdentity)) return;
                    array2 = Cn110UpgradePotions.Use(store, inventory, character, request, key, array, inventoryItemRecord, script, town, now).Response;
                    refreshPotionTimer = true;
                }
                else if (request.Space == 7)
				{
					var now = clock.GetUtcNow();
					if (!connection.Session.Owns(consumableIdentity)) return;
					array2 = (inventory.Creatures ?? throw new InvalidDataException("Creature food service unavailable")).Feed(character, store, script, inventoryItemRecord, request, key, array, now).Response;
				}
				else
				{
					PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
					bool statPotion = PvfClientStatPotion.Validate(script);
                    bool townSpeed = rule.Type == "[town status potion]" && statPotion;
                    bool owl = Cn110TownConsumables.IsOwl(script);
                    bool expertTownPotion = Cn110TownConsumables.IsExpertTownPotion(script);
					// 原始“魔力果汁”(1085) 的 PVF 脚本只有 [waste] 类型和展示字段，
					// 30% 回蓝与无冷却效果由客户端按道具内置逻辑直接执行，没有 [mp recovery] 节。
					// 仅对这一个已知精确脚本放行正常扣数量，避免放行其他缺少效果定义的可疑 [waste] 道具。
					bool legacyClientManaPotion = rule.Item == 1085 && rule.Type == "[waste]" &&
						string.Equals(script.Path, "stackable/ade_mana.stk", StringComparison.OrdinalIgnoreCase) &&
						rule.Hp == null && rule.Mp == null && rule.Cure == null && rule.Sanity == null &&
						rule.Package.Length == 0 && rule.Cures.Length == 0;
                    if (townSpeed || owl || expertTownPotion)
                    {
                        if (request.Space != 0 || connection.QuestDungeonMenu || connection.QuestAdventure != null ||
                            connection.SceneEntrySent && !connection.TutorialReturnSent || owl && Storage == null)
                            throw new InvalidDataException("Town item requires a carried slot in town");
                        if (owl && (rule.Type != "[unlimited waste]" || rule.CooldownGroup != 70 || rule.CooldownMilliseconds != 3000))
                            throw new InvalidDataException("Unrecognized storage owl definition");
                        if (expertTownPotion && (rule.Type != "[expert town potion]" || statPotion || rule.Hp != null || rule.Mp != null ||
                            rule.Cure != null || rule.Sanity != null || rule.Package.Length != 0 || rule.Dungeons.Length != 0))
                            throw new InvalidDataException("Unrecognized expert town potion definition");
                    }
                    bool elementalPotion = Cn110CombatPotions.Elemental(script, rule);
                    if (elementalPotion && Cn115Storage.IsStorage(request.Space))
                        throw new InvalidDataException("Elemental potions require the carried inventory");
                    bool selfStatus = Cn110CombatPotions.SelfStatus(script, rule);
                    bool fateCoin = Cn110CombatPotions.FateCoin(script, rule);
                    if (selfStatus && Cn115Storage.IsStorage(request.Space))
                        throw new InvalidDataException("Self-status items require the carried inventory");
					PvfClientDisguise.Rule disguise = PvfClientDisguise.Read(script);
					if ((object)disguise != null && inventory.Disguises == null)
					{
						throw new InvalidDataException("Disguise service unavailable");
					}
					PvfDevilContractCatalog? devilContracts = DevilContracts;
					bool helper = devilContracts != null && devilContracts.QuestHelpers.Contains(inventoryItemRecord.Item) && PvfClientQuestHelper.Validate(script);
					PvfClientUnlimitedBuff.Rule unlimited = PvfClientUnlimitedBuff.Read(rule, script);
                    var compatibility = Cn110ConsumableCompatibility.Read(script, rule, character.Level, statPotion, helper, unlimited);
                    Cn110VaultConsumables.RequireRecovery(request, rule, statPotion, helper, disguise, unlimited, compatibility.UnlimitedRecovery);
					if (helper)
					{
						QuestAdventureState questAdventure = connection.QuestAdventure;
						if (questAdventure == null || !questAdventure.Loaded || questAdventure.Settled || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, clock.GetUtcNow(), permanent: false))
						{
							throw new InvalidDataException("Quest helper requires a live dungeon and an unexpired daily instance");
						}
					}
					if ((rule.Type != "[waste]" && !townSpeed && !owl && !expertTownPotion && (object)unlimited == null && (object)disguise == null && !compatibility.UnlimitedRecovery) || ((object)rule.Hp == null && (object)rule.Mp == null && (object)rule.Cure == null && (object)rule.Sanity == null && !fateCoin && !owl && !statPotion && !elementalPotion && !helper && (object)disguise == null && !expertTownPotion && !legacyClientManaPotion) || character.Level < rule.MinimumLevel || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire))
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
						return !flag3 && !compatibility.Handles(s) && (!statPotion || !PvfClientStatPotion.Handles(s)) && (!helper || !PvfClientQuestHelper.Handles(s)) && ((object)unlimited == null || !PvfClientUnlimitedBuff.Handles(s)) && ((object)disguise == null || !PvfClientDisguise.Handles(s))
                            && !(selfStatus && s == Cn110CombatPotions.SelfStatusTag)
                                && !(elementalPotion && s == Cn110CombatPotions.ElementTag)
                            && !(expertTownPotion && s == "[cooltime maintenance]")
                            && !(rule.Cures.Length != 0 && s == Cn110CombatPotions.ExceptionalCureTag)
                            && s != Cn110ConsumableRestrictions.ExcludedTag && s != Cn110ConsumableRestrictions.ExclusiveTag;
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
					if (rule.Cures.Any(recovery => recovery.Target != "myself"))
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
						bool flag3 = Cn110ConsumableSceneRules.CategoryAllowed(v, rule);
						return !flag3;
					}) || Strings("[impossible contents]").Any((string v) =>
					{
						bool flag3 = Cn110ConsumableSceneRules.ContentKnown(v);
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
					Cn110ConsumableRestrictions.ValidateDungeon(rule, connection);
                    Cn110ConsumableSceneRules.ValidateContent(Strings("[impossible contents]"), connection, SceneRules);
					Cn110ConsumableRestrictions.ValidateDungeon(rule, connection);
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
					bool practicePreserve = connection.QuestAdventure?.Profile.IsPractice == true;
					byte[] array4 = ((num == 1 && !owl && (object)unlimited == null && !compatibility.UnlimitedRecovery && !practicePreserve) ? null : inventoryItemRecord.State.ToArray());
					if (array4 != null && !owl && (object)unlimited == null && !compatibility.UnlimitedRecovery && !practicePreserve)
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
					if (!connection.Session.Owns(consumableIdentity)) return;
					InventoryUseResult inventoryUseResult2 = store.UseOnce(valueOrDefault, valueOrDefault2, key, array, inventoryItemRecord, array4, Array.Empty<InventoryGrant>(), array2, null, cooldown, null, 0L, null, null, null, null, null, specialDungeon, null, null, null, null, null, null, ((object)unlimited != null || owl || townSpeed || expertTownPotion) ? null : connection.GmUsage?.Prepare(connection, revive: false, inventoryItemRecord.Item), null, null, null, 0, recordTitleUse: !practicePreserve && inventory.TitleUseItems?.Contains(inventoryItemRecord.Item) == true) ?? throw new InvalidDataException("Consumable cooldown or inventory conflict");
					array2 = inventoryUseResult2.Response;
                    refreshOwlStorage = owl;
                    applyExpertTownBuff = expertTownPotion && !inventoryUseResult2.Replayed;
                    if (applyExpertTownBuff)
                    {
                        expertTownBuffExpiry = ExpertTownBuffExpiry(connection, character.Id, clock.GetUtcNow().ToUnixTimeSeconds());
                    }
					if ((object)disguise != null && !inventoryUseResult2.Replayed)
					{
						inventory.Disguises.Arm(connection, character, inventoryItemRecord.Item, disguise);
					}
					log.Write(ProtocolLogLevel.Info, "SHOP", owl ? $"Opened town storage with item={inventoryItemRecord.Item}" : compatibility.UnlimitedRecovery ? $"Used unlimited recovery item={inventoryItemRecord.Item} count={num} kept; server cooldown recorded" : ((object)unlimited == null) ? $"Consumed item={inventoryItemRecord.Item} remaining={num - 1}; client PVF effect acknowledged" : $"Used unlimited item={inventoryItemRecord.Item} count={num} kept; client PVF effect and cooldown acknowledged", connection.ConnectionId);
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
		if (!connection.Session.Owns(consumableIdentity)) return;
        byte[] array5 = new byte[array2.Length];
		Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array2, encrypt: true).CopyTo(array5, 0);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 44, array5), "CN115 consumable result", ct);
		if (!connection.Session.Owns(consumableIdentity)) return;
        if (applyExpertTownBuff && array2[0] == 1)
        {
            byte[] buff = new byte[17];
            buff[0] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(buff.AsSpan(1), 1397);
            BinaryPrimitives.WriteInt32LittleEndian(buff.AsSpan(5), checked((int)expertTownBuffExpiry));
            await Cn115TitleBookWire.SendAsync(connection, 0, 473, buff, "TOWN-SPEED-BUFF", log, ct);
        }
        if (!connection.Session.Owns(consumableIdentity)) return;
        if (refreshPotionTimer && array2[0] == 1) await inventory.SendUpgradePotionTimersAsync(connection, character, consumableIdentity, request.Item, log, ct);
		if (!connection.Session.Owns(consumableIdentity)) return;
		if (array2[0] != 1)
			await inventory.SendBagsAsync(connection, character, ct);
		else if (!Cn115Storage.IsStorage(request.Space))
		{
			await inventory.SendSpacesSnapshotAsync(connection, character, [request.Space], ct);
		}
        if ((Cn115Storage.IsStorage(request.Space) || refreshOwlStorage && array2[0] == 1) && Storage != null && connection.Session.Owns(consumableIdentity))
            await Storage.SendAsync(connection, character, ct);
		if (raids != null && connection.Session.Owns(consumableIdentity))
		{
			await raids.NotifyPotionsAsync(connection, ct);
		}
	}

	private SpecialDungeonCheckpoint? PreparePotion(GameConnectionState connection, uint item, PvfConsumableRules.Rule rules, bool statPotion)
	{
		SpecialDungeonCheckpoint result = ((connection.QuestAdventure?.Legion == null) ? null : (legions ?? throw new InvalidDataException("Legion item-use service is unavailable")).PreparePotion(connection, item));
		if (connection.QuestAdventure?.Raid != null || connection.QuestAdventure?.MichaelaLobbyId != null)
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
