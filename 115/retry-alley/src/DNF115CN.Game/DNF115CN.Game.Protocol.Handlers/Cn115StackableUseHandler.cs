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

	public Cn115TitleUseRuntime? TitleUse { get; init; }

    // The guide is attached after C44 registration; do not snapshot the uninitialized property.
    public Cn115MainMissionService? LocalMissions { get; init; }

	public byte Category => 1;

	public ushort OpCode => 44;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 29
			|| frame.Span[0] != Category || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != OpCode
			|| BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3)) != frame.Length)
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
		Cn115TitleSync.SelectionToken titleSelection = Cn115TitleSync.CaptureSelection(connection);
		CancellationToken requestCancellation = ct;
		using var operationLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, titleSelection.Cancellation, connection.Disconnected);
		ct = operationLifetime.Token;
		string? operationToken = connection.Session.Token;
		bool Current() => !ct.IsCancellationRequested && Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, valueOrDefault2, titleSelection)
			&& ReferenceEquals(connection.Session.Token, operationToken)
			&& ReferenceEquals(connection.Cn115KeyMaterial, cn115KeyMaterial);
		void BeforeCommit()
		{
			ct.ThrowIfCancellationRequested();
			if (!Current()) throw new OperationCanceledException("Consumable selection changed before commit");
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null || !Current())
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
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "SHOP", "Unverified C44 request; returning failure without mutation: " + ex.Message, connection.ConnectionId);
			// A fixed C44 body still contains the four fields echoed by the native
			// failure consumer.  Preserve those fields even when strict validation
			// rejects padding or source coordinates, so malformed uses do not leave
			// the client waiting for a response.  No inventory/PVF path is entered.
			if (StackableUseCn115.TryReadFailureIdentity(array, out StackableUseCn115.Request rejected)
				&& Current())
			{
				using var failureSend = CancellationTokenSource.CreateLinkedTokenSource(ct, titleSelection.Cancellation);
				try
				{
					byte[] failure = StackableUseCn115.BuildFailure(rejected);
					await connection.Sink.SendAsync(
						GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, failure, encrypt: true)),
						"CN115 malformed consumable failure", failureSend.Token);
				}
				catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
				{
					// The connection or selected character changed; no old projection is sent.
				}
			}
			return;
		}
		// Keep selection identity and unwrap the ordered connection-wide wire stream.
		// Re-observing the current sequence is stable, including direct handler retries.
		long sequence = GameDispatcher.ObserveRequestSequence(connection, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
		string key = $"use:{instance}:{connection.ConnectionId}:{titleSelection.Epoch}:{sequence}";
		byte[] array2;
		byte[]? consumableFollowUp = null;
		bool? titleUseReplayed = null;
		bool receiptIdentityValidated = false;
		bool creatureExperienceUse = false;
		try
		{
			InventoryUseResult inventoryUseResult = store.FindUse(valueOrDefault, valueOrDefault2, key, array);
			receiptIdentityValidated = true;
			PvfContentRecord script;
			if ((object)inventoryUseResult != null)
			{
				titleUseReplayed = inventoryUseResult.Replayed;
				array2 = inventoryUseResult.Response;
                creatureExperienceUse = delivery.Stackable(request.Item) is { } replayScript
                    && PvfStackableInventoryRules.Read(replayScript).Type == "[creature expitem]";
				consumableFollowUp = DNFOriginConsumableBridge.ReplayFollowUp(connection, character, inventory, delivery.Stackable(request.Item), array2);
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
                if (inventoryItemRecord.Item == Cn115ExileGuide.ExtraEntry)
                {
                    var guide=LocalMissions?.EvildomGuide??throw new InvalidDataException("Evildom guide unavailable");
                    var ticket=guide.UseTicket(connection,character,store,inventory,script,inventoryItemRecord,request,key,array,BeforeCommit);
                    array2=ticket.Response;
                    titleUseReplayed=ticket.Replayed;
                    goto end_IL_01b9;
                }
                if (inventoryItemRecord.Item == Cn115PersonalWar.Honor)
                {
                    void RequireTown()
                    {
                        BeforeCommit();
                        if (!connection.QuestTownId.HasValue || connection.QuestDungeonMenu || connection.QuestAdventure != null ||
                            (connection.SceneEntrySent && !connection.TutorialReturnSent)) throw new InvalidDataException("Honor requires town");
                    }
                    var honor = Cn115PersonalWar.Use(character,store,inventory,script,inventoryItemRecord,request,key,array,clock,RequireTown);
                    array2 = honor.Response;
                    titleUseReplayed = honor.Replayed;
                    goto end_IL_01b9;
                }
                if (inventoryItemRecord.Item == Cn115StudyCredit.Item)
                {
                    void RequireTown()
                    {
                        BeforeCommit();
                        if (!connection.QuestTownId.HasValue || connection.QuestDungeonMenu || connection.QuestAdventure != null ||
                            (connection.SceneEntrySent && !connection.TutorialReturnSent)) throw new InvalidDataException("Study requires town");
                    }
                    var study = Cn115StudyCredit.Use(character,store,inventory,script,inventoryItemRecord,request,key,array,clock,RequireTown);
                    array2 = study.Response;
                    titleUseReplayed = study.Replayed;
                    goto end_IL_01b9;
                }
				if (PvfStackableInventoryRules.Read(script).Type == "[creature expitem]")
				{
					BeforeCommit();
					array2 = (inventory.Creatures ?? throw new InvalidDataException("Creature experience service unavailable"))
						.UseExperienceItem(character, store, script, inventoryItemRecord, request, key, array, clock.GetUtcNow(), BeforeCommit).Response;
					creatureExperienceUse = true;
					log.Write(ProtocolLogLevel.Info, "SHOP", "Creature experience item committed item=" + inventoryItemRecord.Item, connection.ConnectionId);
					goto end_IL_01b9;
				}
                if (PvfStackableInventoryRules.Read(script).Type == "[guild contents]")
                {
                    // Guild icons belong to their proven purchase/benefit context.
                    // Resolve the current PVF references before any bridge use transaction.
                    string context = Cn115GuildContentsUse.DescribeCurrent(inventoryItemRecord.Item, script);
                    throw new InvalidDataException("Guild content direct use unavailable: " + context);
                }
				bool originHandled;
				string consumableNote;
				try
				{
					originHandled = DNFOriginConsumableBridge.TryHandle(connection, character, characters, inventory, store, delivery, script, inventoryItemRecord, request, key, array, clock, out array2, out consumableNote, out consumableFollowUp, TitleUse, BeforeCommit, replayed => titleUseReplayed = replayed);
					if (!originHandled)
					{
						log.Write(ProtocolLogLevel.Info, "CONSUMABLE", "bridge declined item=" + inventoryItemRecord.Item + " type=" + request.Space + "/" + request.Slot, connection.ConnectionId);
					}
				}
				catch (Exception originEx)
				{
					log.Write(ProtocolLogLevel.Warn, "CONSUMABLE", "bridge threw item=" + inventoryItemRecord.Item + ": " + originEx.GetType().Name + " " + originEx.Message, connection.ConnectionId);
					throw;
				}
				if (originHandled)
				{
					log.Write(ProtocolLogLevel.Info, "SHOP", "Consumed item=" + inventoryItemRecord.Item + "; DNFOrigin consumable route: " + consumableNote, connection.ConnectionId);
					goto end_IL_01b9;
				}
				if (request.Space == 7)
				{
					DateTimeOffset feedingAt = clock.GetUtcNow();
					BeforeCommit();
					array2 = (inventory.Creatures ?? throw new InvalidDataException("Creature food service unavailable")).Feed(character, store, script, inventoryItemRecord, request, key, array, feedingAt, BeforeCommit).Response;
				}
				else
				{
					PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
					// [SERVER_POLICY] A validated creation stamp is descriptive. A usage start
					// is inclusive, including when the item came from an older reward box.
					var itemDates = inventory.LocalCalendar?.ReadItemDates(script);
					if (itemDates?.MayUse(clock.GetUtcNow()) == false)
						throw new InvalidDataException("Consumable not yet usable");
					int? maximumLevel = PvfConsumableRules.MaximumLevel(script);
					bool statPotion = PvfClientStatPotion.Validate(script) || PvfClientAlchemyAppendagePotion.Validate(script);
                    bool selfBuffPotion = PvfClientSelfBuffPotion.Validate(script);
					bool fortuneCoin = PvfClientFortuneCoin.Validate(script);
                    // Pinned self HP/MP/status recovery tuples are validated by PvfConsumableRules.
                    // The alchemist descriptor does not add a second recovery effect or cost.
                    bool alchemistRecovery = inventoryItemRecord.Item switch
                    {
                        2600008u => script.Path == "stackable/professional/potion/ptn_greatmasterhp.stk" && string.Equals(script.Sha256, "5720004ff95e99d0a1adbab22d8fab82ad74deb28cd8dca5a4b415589fbb1d8f", StringComparison.OrdinalIgnoreCase),
                        2600009u => script.Path == "stackable/professional/potion/ptn_greatmastermp.stk" && string.Equals(script.Sha256, "c68b9a30d93bb9f0ec4ff995cc4cbe2bb17223bca9234794f7abc0ef1ed805ad", StringComparison.OrdinalIgnoreCase),
                        2600023u => script.Path == "stackable/professional/potion/ptn_heavenshp.stk" && string.Equals(script.Sha256, "2bba4e35ff04a613df983fa9055b36580d7b03db0515f5d1598bfa0354c7f62d", StringComparison.OrdinalIgnoreCase),
                        2600024u => script.Path == "stackable/professional/potion/ptn_heavensmp.stk" && string.Equals(script.Sha256, "d83a2cf6c4d614d212e233aec4dd35b1f37b9c737f5e73a1bd66d68589c48ead", StringComparison.OrdinalIgnoreCase),
                        2600028u => script.Path == "stackable/professional/potion/ptn_perfectcureheavens.stk" && string.Equals(script.Sha256, "124a03db13dbb2bfda17ac4b0a98ee44f504e901ff4de3aca5ffd4a807f771be", StringComparison.OrdinalIgnoreCase),
                        2600253u => script.Path == "stackable/professional/potion/ptn_besthp.stk" && string.Equals(script.Sha256, "c10826fcff20b71ecf86da771cd2a7fba385636c8d09165db75c46bd6b1b6a9d", StringComparison.OrdinalIgnoreCase),
                        2600254u => script.Path == "stackable/professional/potion/ptn_bestmp.stk" && string.Equals(script.Sha256, "12f6a2384f9cc149728333549f9dd8bb4dba37053a8a8e5f229c870ad1c45909", StringComparison.OrdinalIgnoreCase),
                        2600553u => script.Path == "stackable/professional/potion/ptn_enrichedhp.stk" && string.Equals(script.Sha256, "898378770b9588783f7ec513032f251b3847e67b58a7f0f8b7a235e6453a69bf", StringComparison.OrdinalIgnoreCase),
                        2600554u => script.Path == "stackable/professional/potion/ptn_enrichedmp.stk" && string.Equals(script.Sha256, "988cd23c62448d5d3a7be2b9cf5a78041c32627dc125cdb1174b081ee37b43ff", StringComparison.OrdinalIgnoreCase),
                        2600559u => script.Path == "stackable/professional/potion/ptn_lordhp.stk" && string.Equals(script.Sha256, "e88375316e7c7136a81099595147af2b391e2e949949a497b4ce549a8b1b672b", StringComparison.OrdinalIgnoreCase),
                        2600560u => script.Path == "stackable/professional/potion/ptn_lordmp.stk" && string.Equals(script.Sha256, "d7d6e3ec3e838ed3110e356fc9c34ced1b7087123ba84a1e603901a6b30cdbac", StringComparison.OrdinalIgnoreCase),
                        2600257u => script.Path == "stackable/professional/potion/mystery_toy.stk" && string.Equals(script.Sha256, "b11e5b75d5806c7e224fdffb41f6163907f734b387daba5843331fe641df78ad", StringComparison.OrdinalIgnoreCase),
                        _ => false
                    };
                    if (alchemistRecovery && (((object)rule.Hp == null && (object)rule.Mp == null && (object)rule.Cure == null)
                        || !script.Sections.TryGetProperty("[expert type]", out var expertSection)
                        || expertSection.ValueKind != JsonValueKind.Array || expertSection.GetArrayLength() != 1
                        || expertSection[0].ValueKind != JsonValueKind.Array || expertSection[0].GetArrayLength() != 1
                        || expertSection[0][0].ValueKind != JsonValueKind.String || expertSection[0][0].GetString() != "[alchemist]"))
                        throw new InvalidDataException("Unverified alchemist recovery metadata");
                    bool materialPotion = false;
                    if (script.Sections.TryGetProperty("[need material]", out var materialSection))
                    {
                        // [SERVER_POLICY] These pinned recovery items retain their NPC acquisition
                        // payment. C44 consumes one potion without a second material charge.
                        bool recoveryPurchasePrice =
                            ((inventoryItemRecord.Item == 1234 && script.Path == "stackable/consumption_1234.stk"
                                && string.Equals(script.Sha256, "445dcfbe33bdbfd30bb181756be127d3317c41de57d231db513f6d296c2c4a26", StringComparison.OrdinalIgnoreCase))
                             || (inventoryItemRecord.Item == 1235 && script.Path == "stackable/consumption_1235.stk"
                                && string.Equals(script.Sha256, "ea96ec9bff880ab62153755efeac0478d7737e17430490294b77b0a260c098b7", StringComparison.OrdinalIgnoreCase)))
                            && materialSection.ValueKind == JsonValueKind.Array && materialSection.GetArrayLength() == 1
                            && materialSection[0].ValueKind == JsonValueKind.Array && materialSection[0].GetArrayLength() == 2
                            && materialSection[0][0].TryGetUInt32(out var priceMaterial) && priceMaterial == 3269
                            && materialSection[0][1].TryGetUInt32(out var priceCount) && priceCount == 12;
                        // [SERVER_POLICY] ACT885 shelf 11: the material is its purchase price, not a use fee.
                        recoveryPurchasePrice |= inventoryItemRecord.Item == 490041697 && script.Id == inventoryItemRecord.Item
                            && script.Path == "stackable/490041001/chn_490041697.stk"
                            && string.Equals(script.Sha256, "3c5600fe42b020d0d785fd575ca40e39ede6433cf48a09c53b659403224abf57", StringComparison.OrdinalIgnoreCase)
                            && materialSection.ValueKind == JsonValueKind.Array && materialSection.GetArrayLength() == 1
                            && materialSection[0].ValueKind == JsonValueKind.Array && materialSection[0].GetArrayLength() == 2
                            && materialSection[0][0].TryGetUInt32(out var miraclePriceId) && miraclePriceId == 10417671
                            && materialSection[0][1].TryGetUInt32(out var miraclePriceCount) && miraclePriceCount == 5;
                        if (!recoveryPurchasePrice)
                        {
                            // The alchemist route retains the independently tested material policy.
                            materialPotion = inventoryItemRecord.Item == 2600655 && statPotion
                                && script.Path == "stackable/professional/potion/ptn_warrior.stk"
                                && string.Equals(script.Sha256, "19de111b57a0d0888118167e99875fcac1abde3c2c587b66b9af81a75a497fce", StringComparison.OrdinalIgnoreCase)
                                && materialSection.ValueKind == JsonValueKind.Array && materialSection.GetArrayLength() == 1
                                && materialSection[0].ValueKind == JsonValueKind.Array && materialSection[0].GetArrayLength() == 2
                                && materialSection[0][0].TryGetUInt32(out var materialId) && materialId == 3037
                                && materialSection[0][1].TryGetUInt32(out var materialCount) && materialCount == 20;
                            if (!materialPotion) throw new InvalidDataException("Unverified consumable material metadata");
                        }
                    }
					bool townPotion = Cn115TownMovePotion.IsConsumeOnly(script, rule);
					if (townPotion && Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire))
					{
						throw new InvalidDataException("Town potion expired: pvf=" + (rule.ExpirationLocal.HasValue ? rule.ExpirationLocal.Value.ToString("yyyy-MM-dd HH:mm:ss") : "none") + " state56=" + BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(Cn115ItemExpiration.Offset)) + " permanent=" + inventory.ItemsNeverExpire);
					}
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
					if ((rule.Type != "[waste]" && (object)unlimited == null && (object)disguise == null && !townPotion) || ((object)rule.Hp == null && (object)rule.Mp == null && (object)rule.Cure == null && (object)rule.Sanity == null && !statPotion && !selfBuffPotion && !fortuneCoin && !helper && (object)disguise == null && !townPotion) || character.Level < rule.MinimumLevel || (maximumLevel.HasValue && character.Level > maximumLevel.Value) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire))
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
					if (rule.UnhandledSections.Any(delegate(string s)
					{
						bool flag3;
						switch (s)
						{
						case "[maximum level]":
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
						return !flag3 && (!alchemistRecovery || s != "[expert type]") && (!materialPotion || s != "[need material]") && itemDates?.Handles(s) != true && (!statPotion || !PvfClientStatPotion.Handles(s)) && (!selfBuffPotion || !PvfClientSelfBuffPotion.Handles(s)) && (!fortuneCoin || !PvfClientFortuneCoin.Handles(s)) && (!helper || !PvfClientQuestHelper.Handles(s)) && ((object)unlimited == null || !PvfClientUnlimitedBuff.Handles(s)) && ((object)disguise == null || !PvfClientDisguise.Handles(s)) && (!townPotion || !Cn115TownMovePotion.Handles(s));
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
					if (Strings("[item category]").Any(delegate(string v)
					{
						bool flag3 = ((v == "auction free" || v == "event") ? true : false);
						return !flag3;
					}) || Strings("[impossible contents]").Any(delegate(string v)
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
					// Positive place allowances do not override an authored Assault exclusion.
					if (array3.Contains(Cn115TownMovePotion.NoAssault) && connection.QuestAdventure?.Assault != null)
					{
						throw new InvalidDataException("Consumable cannot be used in an assault battle");
					}
					if (rule.Dungeons.Length != 0)
					{
						QuestAdventureState questAdventure2 = connection.QuestAdventure;
						if (questAdventure2 == null || !rule.Dungeons.Contains(checked((int)questAdventure2.Profile.Id)))
						{
							throw new InvalidDataException("Consumable cannot be used in this dungeon");
						}
					}
					if (townPotion)
					{
						Cn115TownMovePotion.Enforce(connection, character, script);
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
					EquipmentSharedConsumption[] materialCosts = Array.Empty<EquipmentSharedConsumption>();
					if (materialPotion)
					{
						inventory.SharedMaterials(character).TryGetValue(3037u, out uint available);
						if (available < 20u) throw new InvalidDataException("Insufficient consumable material");
						materialCosts = new[] { new EquipmentSharedConsumption(3037u, available, 20u) };
					}
					long num2 = clock.GetUtcNow().ToUnixTimeMilliseconds();
					object obj;
					if ((object)unlimited == null)
					{
						int? cooldownGroup = rule.CooldownGroup;
						object key2;
						if (cooldownGroup.HasValue)
						{
							int valueOrDefault3 = cooldownGroup.GetValueOrDefault();
							key2 = $"group:{valueOrDefault3}";
						}
						else
						{
							key2 = $"item:{inventoryItemRecord.Item}";
						}
						obj = new InventoryUseCooldown((string)key2, num2, checked(num2 + rule.CooldownMilliseconds)) { CurrentUnixMilliseconds = () => clock.GetUtcNow().ToUnixTimeMilliseconds() };
					}
					else
					{
						obj = null;
					}
					InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
					array2 = StackableUseCn115.BuildSuccess(request);
					SpecialDungeonCheckpoint specialDungeon = (((object)unlimited == null) ? PreparePotion(connection, inventoryItemRecord.Item, rule, statPotion || selfBuffPotion) : null);
					inventory.BuildBags(connection, character);
					void BeforeOrdinaryCommit()
					{
						BeforeCommit();
						DateTimeOffset useNow = clock.GetUtcNow();
						if (itemDates?.MayUse(useNow) == false)
							throw new InvalidDataException("Consumable not yet usable at commit");
						if (Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, useNow, inventory.ItemsNeverExpire)
							|| (helper && Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, useNow, permanent: false)))
							throw new InvalidDataException("Consumable expired before commit");
						BeforeCommit();
					}
					BeforeOrdinaryCommit();
					InventoryUseResult inventoryUseResult2 = store.UseOnce(valueOrDefault, valueOrDefault2, key, array, inventoryItemRecord, array4, Array.Empty<InventoryGrant>(), array2, null, cooldown, null, 0L, null, null, null, materialCosts, null, specialDungeon, null, null, null, null, null, null, ((object)unlimited != null) ? null : connection.GmUsage?.Prepare(connection, revive: false, inventoryItemRecord.Item), null, null, null, 0, successfulUse: TitleUse?.Marker(Cn115TitleUseRuntime.OrdinaryAdapter, 1, inventoryItemRecord.Item, script), ensureCurrentSelection: BeforeOrdinaryCommit) ?? throw new InvalidDataException("Consumable cooldown or inventory conflict");
					titleUseReplayed = inventoryUseResult2.Replayed;
					array2 = inventoryUseResult2.Response;
					if ((object)disguise != null && !inventoryUseResult2.Replayed)
					{
						inventory.Disguises.Arm(connection, character, inventoryItemRecord.Item, disguise);
					}
					string consumeNote = (townPotion ? "town move potion consumed; movement buff is a client-side PVF effect (PVF carries no [stat change]/[action type])" : "client PVF effect acknowledged");
					log.Write(ProtocolLogLevel.Info, "SHOP", ((object)unlimited == null) ? $"Consumed item={inventoryItemRecord.Item} remaining={num - 1}; {consumeNote}" : $"Used unlimited item={inventoryItemRecord.Item} count={num} kept; {consumeNote}", connection.ConnectionId);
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
				return value2.EnumerateArray().SelectMany((JsonElement g) => g.EnumerateArray()).Select(delegate(JsonElement v)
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
		catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
		{
			return;
		}
		catch (Exception ex2) when (((ex2 is InvalidDataException || ex2 is OverflowException || ex2 is ArgumentException || ex2 is SqliteException) ? 1 : 0) != 0)
		{
			// A durable successful receipt is the commit authority, including bridged uses.
			// Diagnostic/projection errors after that boundary must not report a failed use.
			// The first lookup must have validated identity; conflicting retries still fail normally.
			if (receiptIdentityValidated && store.FindUse(valueOrDefault, valueOrDefault2, key, array) is not null)
				throw new InvalidOperationException("Consumable committed; post-commit processing failed", ex2);
			log.Write(ProtocolLogLevel.Warn, "SHOP", "Consumable not consumed: " + ex2.Message, connection.ConnectionId);
			array2 = StackableUseCn115.BuildFailure(request);
		}
		if (!Current()) return;
		using var selectionSend = CancellationTokenSource.CreateLinkedTokenSource(ct, titleSelection.Cancellation);
		CancellationToken sendCt = selectionSend.Token;
		try
		{
			TitleUse?.StageCommitted(connection, valueOrDefault, valueOrDefault2, key, array, titleSelection, Current, titleUseReplayed);
			if (consumableFollowUp != null)
			{
				if (!Current()) return;
				await connection.Sink.SendAsync(consumableFollowUp, "CN115 consumable level update", sendCt);
			}
			if (!Current()) return;
			byte[] array5 = new byte[array2.Length];
			Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array2, encrypt: true).CopyTo(array5, 0);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 44, array5), "CN115 consumable result", sendCt);
			if (!Current()) return;
			if (request.Item == Cn115FameBlessing.Item && array2[0] == 1)
                await inventory.RefreshAsync(connection, character, sendCt, Current, includeAncillary: false);
            if (!Current()) return;
            await inventory.SendBagsAsync(connection, character, sendCt, Current);
			if (!Current()) return;
			if (creatureExperienceUse && array2[0] == 1 && inventory.Creatures != null)
			{
				if (!Current()) return;
				await inventory.Creatures.SendGrowthAsync(connection, character, sendCt);
				if (!Current()) return;
			}
			if (TitleUse is not null)
				await TitleUse.PublishCommittedAsync(connection, valueOrDefault, valueOrDefault2, key, array, sendCt, titleSelection, Current, titleUseReplayed).ConfigureAwait(false);
			if (Current() && raids != null)
				await raids.NotifyPotionsAsync(connection, sendCt);
		}
		catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
		{
			// The committed inventory receipt remains valid; no old-character projection follows reset.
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

