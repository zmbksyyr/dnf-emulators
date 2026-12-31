using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115PackageOpenHandler(ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, IProtocolLog log, TimeProvider? time = null, ushort opcode = 160, PvfPremiumCatalog? premiumCatalog = null, Cn115Premiums? premiums = null, Cn115BootstrapOptions? options = null, PvfEmblemListCatalog? emblems = null) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	private readonly TimeProvider clock = time ?? TimeProvider.System;

	public byte Category => 1;

	public ushort OpCode => opcode;

	public Cn115RubyCursePackages? RubyPackages { get; set; }

	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; set; }

	public PvfContentRewardPools? CarrierPools { get; set; }

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 21 || frame.Length > 2061 || (frame.Length - 13) % 8 != 0)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		var owner = connection.Session.ReadIdentity();
		if (owner.Account is not long account || owner.Character is not long valueOrDefault || !connection.Session.Owns(owner))
		{
			return;
		}
		CharacterRecord character = characters.Find(account, valueOrDefault);
		if ((object)character == null)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		string text = Cn110RandomWireReplayR133.Package(account, valueOrDefault, OpCode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array);
		ushort value = 0;
		uint value2 = 0u;
		ushort value3 = 0;
		HashSet<byte>? changedSpaces = null;
		checked
		{
			byte[] response;
			try
			{
				InventoryUseResult inventoryUseResult = store.FindUse(account, valueOrDefault, text, array);
				IReadOnlyList<InventoryItemRecord> readOnlyList2;
				InventoryItemRecord source;
				EquipmentSharedConsumption[] sharedMaterials;
				List<(uint, uint)> list2;
				HashSet<uint> ownedOath;
				Dictionary<uint, long> rewardTotals;
				List<uint> rewardOrder;
				PremiumGrant[] array8;
				Cn115StackGrantPlanner.Plan plan2;
				(InventoryConsumption, InventoryConsumption[], InventoryStackUpdate[]) tuple;
				InventoryUseCooldown cooldown;
				object obj4;
				if ((object)inventoryUseResult == null)
				{
					uint num = 1u;
					IReadOnlyList<CeraPackageCn115.Choice> readOnlyList = Array.Empty<CeraPackageCn115.Choice>();
					ushort slot;
					if (opcode == 510)
					{
						CeraPackageCn115.Request request = CeraPackageCn115.Parse(array);
						readOnlyList = request.Choices;
						slot = request.Slot;
					}
					else
					{
						if (opcode != 160)
						{
							throw new InvalidDataException("Unsupported package command");
						}
						slot = BinaryPrimitives.ReadUInt16LittleEndian(array);
					}
					value3 = slot;
					readOnlyList2 = inventory.Items(character);
					source = readOnlyList2.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)slot)) ?? throw new InvalidDataException("Package source missing");
					value2 = source.Item;
					PvfContentRecord script = delivery.Stackable(source.Item) ?? throw new InvalidDataException("Package configuration missing");
					PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
					Cn110ConsumableCompatibility.ValidatePackageLevel(script, character.Level);
					bool flag = RubyPackages?.Contains(source.Item) ?? false;
					PvfSelectionTable.Candidate[] selectedRewards = null;
					if (opcode == 160)
					{
						if (rule.Type == "[booster selection]")
						{
							PvfSelectionTable pvfSelectionTable = new PvfSelectionTable(script, emblems);
							PackageOpenCn115.SelectionRequest selectionRequest = PackageOpenCn115.ParseSelection(array, pvfSelectionTable.RequiredCount(array[6], array[7]));
							num = selectionRequest.Count;
							readOnlyList = selectionRequest.AvatarChoices;
							selectedRewards = pvfSelectionTable.Resolve(selectionRequest.CategoryA, selectionRequest.CategoryB, selectionRequest.Items, num);
						}
						else
						{
							num = PackageOpenCn115.ParseDirect(array).Count;
						}
					}
					Cn110PackageEligibility.ValidateOpening(script, num);
					uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
					Cn110PackageEligibility.ValidateProfession(script, inventory.JobToken(character), character.Growth);
					bool trainingEquipment = selectedRewards != null && PvfBoostUpTrainingSelectionEffects.Applies(script);
					if (trainingEquipment)
					{
						PvfBoostUpTrainingSelectionEffects.Validate(script, selectedRewards);
					}
					PvfPackageResultFlags resultFlags = (((trainingEquipment | flag) || (TrainingRestrictions?.ResultGroup(script)).HasValue) ? null : PvfPackageResultFlags.Read(script));
					PvfContentRewardRecipe.EquipmentContext packageGrowth = ((!trainingEquipment && !flag && selectedRewards != null) ? Cn110PackageRewards.ReadGrowth(script) : null);
					if (!trainingEquipment && selectedRewards != null)
					{
						PvfSelectionTable.Candidate[] array2 = selectedRewards;
						foreach (PvfSelectionTable.Candidate candidate in array2)
						{
							Cn110PackageRewards.Validate(candidate, inventory.Rule(candidate.Item)?.Type, inventory.Rule(candidate.Item) == null && delivery.Stackable(candidate.Item) != null);
						}
					}
					if (!trainingEquipment && selectedRewards == null && script.Sections.TryGetProperty("[booster equipment grade]", out var value4))
					{
						throw new InvalidDataException("Package equipment grade requires a selection table");
					}
					byte? cardUpgrade = null;
					if (script.Sections.TryGetProperty("[card upgrade]", out _))
					{
						if (rule.Type is not ("[booster]" or "[booster random]" or "[booster item crafting]" or "[cera booster]"))
						{
							throw new InvalidDataException("Package card upgrade requires a booster table");
						}
						cardUpgrade = PvfBoosterTable.ReadCardUpgrade(script);
					}
					if (num > num2)
					{
						throw new InvalidDataException("Not enough source packages");
					}
					bool flag2 = opcode == 510;
					string type = rule.Type;
					bool flag3 = ((type == "[usable cera package]" || type == "[cera package]") ? true : false);
					if (flag2 != flag3)
					{
						throw new InvalidDataException("Package command does not match PVF type");
					}
					if (script.Sections.TryGetProperty("[check inven slot]", out var value5) && (value5.GetArrayLength() == 0 || value5.EnumerateArray().Any((JsonElement g) => g.GetArrayLength() != 0)))
					{
						throw new InvalidDataException("Unsupported package inventory-check flag");
					}
					bool singleOnly = script.Sections.TryGetProperty("[disable open at once]", out var value6) && value6.EnumerateArray().All((JsonElement g) => g.GetArrayLength() == 0);
					if (singleOnly && num != 1)
					{
						throw new InvalidDataException("Package permits only one opening at a time");
					}
					bool flag4 = false;
					if (script.Sections.TryGetProperty("[usable expired item]", out var value7))
					{
						if (value7.GetArrayLength() == 0 || value7.EnumerateArray().Any((JsonElement g) => g.GetArrayLength() != 0))
						{
							throw new InvalidDataException("Invalid usable-expired package flag");
						}
						flag4 = true;
					}
					if (character.Level >= rule.MinimumLevel && (flag4 || !Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire)))
					{
						if (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]"))
						{
							Cn115RubyCursePackages rubyPackages = RubyPackages;
							if (rubyPackages == null || !rubyPackages.AccountUsable(source.Item))
							{
								string text2 = inventory.JobToken(character);
								if (text2 == null || !rule.Jobs.Contains(text2))
								{
									goto IL_1513;
								}
							}
						}
						if (!(from s in PvfPackageMetadata.Unhandled(rule)
							where !Cn110PackageEligibility.Handles(s)
							select s).Any((string s) =>
						{
							if (Cn110PackageRewards.Handles(s, !trainingEquipment && selectedRewards != null, packageGrowth != null))
							{
								return false;
							}
							if (!((s == "[disable open at once]") & singleOnly))
							{
								Cn115RubyCursePackages rubyPackages2 = RubyPackages;
								if (rubyPackages2 == null || !rubyPackages2.HandlesMetadata(source.Item, s))
								{
									PvfBoostUpTrainingItemRestrictions trainingRestrictions = TrainingRestrictions;
									if ((trainingRestrictions == null || !trainingRestrictions.Handles(script, s)) && !PvfBoostUpTrainingSelectionEffects.Handles(script, s))
									{
										if ((object)resultFlags != null)
										{
											return !PvfPackageResultFlags.Handles(s);
										}
										return true;
									}
								}
							}
							return false;
						}))
						{
							value4 = script.Sections;
							if (value4.TryGetProperty("[action usable place]", out var value8))
							{
								string place = ((connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent)) ? "[dungeon]" : "[village]");
								if (!value8.EnumerateArray().SelectMany((JsonElement g) => g.EnumerateArray()).Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == place))
								{
									throw new InvalidDataException("Package cannot be used here");
								}
							}
							(uint, uint)[] source2 = PvfPackageCosts.Read(script, num);
							IReadOnlyDictionary<uint, uint> sharedBalance = (source2.Any(((uint Item, uint Count) c) => SqliteAccountMaterialStore.Contains(c.Item)) ? store.SharedMaterials(account) : null);
							sharedMaterials = source2.Where(((uint Item, uint Count) c) => SqliteAccountMaterialStore.Contains(c.Item)).Select(((uint Item, uint Count) c) =>
							{
								uint valueOrDefault3 = sharedBalance.GetValueOrDefault(c.Item);
								if (c.Count > valueOrDefault3)
								{
									throw new InvalidDataException($"Not enough shared package material item={c.Item}");
								}
								return new EquipmentSharedConsumption(c.Item, valueOrDefault3, c.Count);
							}).ToArray();
							InventoryItemRecord source3 = source;
							List<(uint, uint)> list = new List<(uint, uint)>();
							list.Add((source.Item, num));
							list.AddRange(source2.Where(((uint Item, uint Count) c) => !SqliteAccountMaterialStore.Contains(c.Item)));
							Cn115ItemExchange cn115ItemExchange = new Cn115ItemExchange(readOnlyList2, source3, new _003C_003Ez__ReadOnlyList<(uint, uint)>(list));
							InventoryItemRecord[] stored = cn115ItemExchange.AfterCosts();
							list2 = new List<(uint, uint)>();
							List<(uint, uint, uint)> list3 = new List<(uint, uint, uint)>();
							switch (rule.Type)
							{
							case "[booster]":
							case "[booster random]":
							case "[booster item crafting]":
							case "[cera booster]":
								flag3 = true;
								break;
							default:
								flag3 = false;
								break;
							}
							if (flag3)
							{
								PvfBoosterTable.Group[] array3 = PvfBoosterTable.Read(script, new PvfBoosterTable.Character(inventory.JobToken(character) ?? "", character.Level, character.Growth, character.Job), allowEmpty: true, emblems: emblems);
								bool flag5 = script.Sections.TryGetProperty("[oath item booster]", out value4);
								PvfBoosterTable.Candidate[] oathAltPool = (flag5 ? PvfBoosterTable.ReadAlternatives(script) : null);
								ownedOath = null;
								if (flag5)
								{
									ownedOath = new HashSet<uint>();
									foreach (InventoryItemRecord item in readOnlyList2)
									{
										if (inventory.Rule(item.Item)?.Type == "[oath]")
										{
											ownedOath.Add(item.Item);
										}
									}
								}
								if (((IEnumerable<PvfBoosterTable.Group>)array3).Sum((Func<PvfBoosterTable.Group, long>)((PvfBoosterTable.Group g) => g.Draws)) * num > 100000)
								{
									throw new InvalidDataException("Excessive package reward count");
								}
								if (flag && Enumerable.Count(store.Mail(account, valueOrDefault), (StoredMail m) => m.Status == 0 && m.ExpiresAt > clock.GetUtcNow().ToUnixTimeSeconds()) + RubyPackages.MaximumMail(array3, num) > 100)
								{
									throw new InvalidDataException("Not enough space for all possible package outcomes");
								}
								rewardTotals = new Dictionary<uint, long>();
								rewardOrder = new List<uint>();
								if (flag5)
								{
									RollOathGroups(array3, oathAltPool, num, 0);
								}
								else
								{
									PvfBoosterTable.Group[] array4 = array3;
									foreach (PvfBoosterTable.Group obj in array4)
									{
										PvfBoosterTable.Candidate[] array5 = obj.Candidates.ToArray();
										if (array5.Length == 0)
										{
											continue;
										}
										PvfBoosterTable.Group obj2 = new PvfBoosterTable.Group(obj.Draws, array5);
										int toExclusive = array5.Sum((PvfBoosterTable.Candidate c) => c.Weight);
										long num4 = obj.Draws * num;
										for (long num5 = 0L; num5 < num4; num5++)
										{
											PvfBoosterTable.Candidate candidate2 = PvfBoosterTable.Pick(obj2, RandomNumberGenerator.GetInt32(toExclusive));
											if (candidate2.Item != 0)
											{
												AddExpandedReward(candidate2.Item, candidate2.Quantity);
											}
										}
									}
								}
								foreach (uint item2 in rewardOrder)
								{
									list2.Add((item2, (uint)rewardTotals[item2]));
								}
							}
							else if (selectedRewards != null)
							{
								foreach (PvfSelectionTable.Candidate item3 in selectedRewards.Where((PvfSelectionTable.Candidate r) => r.Avatar))
								{
									uint num6 = inventory.CashAvatarExpiry(item3.Item, item3.AvatarType);
									if (num6 != 0)
									{
										list3.Add((item3.Item, item3.Count, num6));
									}
								}
								list2.AddRange(selectedRewards.Select((PvfSelectionTable.Candidate r) => (Item: r.Item, Count: r.Count)));
							}
							else
							{
								type = rule.Type;
								if ((!(type == "[usable cera package]") && !(type == "[cera package]")) || 1 == 0 || rule.Package.Length == 0)
								{
									throw new InvalidDataException("Package requires a different interaction");
								}
								list2.AddRange(rule.Package.Select((PvfConsumableRules.PackageItem r) => (Item: r.Item, Count: r.Count)));
							}
							Dictionary<uint, byte> dictionary = new Dictionary<uint, byte>();
							foreach (PvfSelectionTable.Candidate r in selectedRewards ?? Array.Empty<PvfSelectionTable.Candidate>())
							{
								// Option 0 in PVF [avatar] 4-tuples means "default/unset"; omitting it lets NewAvatarState pick the first valid option (critical for Swordman/DK/Gunner/Priest coats whose valid options start at 1 or 2).
								if (r.Avatar && r.Option != 0)
								{
									dictionary[r.Item] = r.Option;
								}
							}
							HashSet<uint> hashSet = new HashSet<uint>();
							foreach (CeraPackageCn115.Choice choice in readOnlyList)
							{
								if (!hashSet.Add(choice.Item) || !list2.Any(((uint Item, uint Count) r) => r.Item == choice.Item) || inventory.Shape(choice.Item) != TownEquipmentCn115.Shape.Avatar)
								{
									throw new InvalidDataException("Avatar choice is not a delivered avatar");
								}
								dictionary[choice.Item] = choice.Option;
							}
							uint[] array6 = dictionary.Keys.ToArray();
							foreach (uint num7 in array6)
							{
								if (inventory.PackageAvatarHasFixedOption(num7))
								{
									dictionary[num7] = 0;
								}
							}
							(uint, uint)[] array7 = list2.Where(((uint Item, uint Count) r) => (object)premiumCatalog?.Find(r.Item) != null).ToArray();
							if (array7.Length != 0 && premiums == null)
							{
								throw new InvalidDataException("Premium runtime is not configured");
							}
							array8 = (from g in array7.Select(((uint Item, uint Count) r) => premiumCatalog.Find(r.Item) with
								{
									Seconds = premiumCatalog.Find(r.Item).Seconds * r.Count
								})
								group g by g.Type into g
								select new PremiumGrant(g.Key, g.Sum((PremiumGrant v) => v.Seconds))).ToArray();
							Cn115ContentRewards.Delivery delivery2 = (flag ? RubyPackages.Allocate(stored, list2, inventory.AvatarLastSlot(character)) : null);
							if ((object)delivery2 != null && delivery2.Direct.Gold != 0)
							{
								throw new InvalidDataException("Ruby package gold needs an explicit currency transaction");
							}
							Cn115StackGrantPlanner.Plan plan = delivery2?.Direct.Inventory;
							if ((object)plan == null)
							{
								Cn115ShopInventory cn115ShopInventory = delivery;
								(uint, uint)[] rewards = list2.Where(((uint Item, uint Count) r) => (object)premiumCatalog?.Find(r.Item) == null).ToArray();
								Func<uint, byte[], byte[]> func;
								if ((TrainingRestrictions?.ResultGroup(script)).HasValue | trainingEquipment)
								{
									func = (uint item, byte[] state) =>
									{
										if (trainingEquipment)
										{
											state = PvfBoostUpTrainingSelectionEffects.Apply(script, selectedRewards.Single((PvfSelectionTable.Candidate r) => r.Item == item), state, inventory.Rule(item)?.Type);
										}
										return (TrainingRestrictions?.ResultGroup(script)).HasValue ? TrainingRestrictions.ApplyResult(script, item, state, inventory.ItemsNeverExpire, (object)inventory.Rule(item) != null) : state;
									};
								}
								else
								{
									func = (((object)resultFlags != null && resultFlags.Any) ? ((Func<uint, byte[], byte[]>)((uint item, byte[] state) => SqliteAccountMaterialStore.Contains(item) ? state : resultFlags.Apply(state, (object)inventory.Rule(item) != null && inventory.Shape(item) == TownEquipmentCn115.Shape.Ordinary))) : null);
								}
								if (!trainingEquipment && selectedRewards != null)
								{
									Func<uint, byte[], byte[]> afterOptions = func;
									func = (uint item, byte[] state) =>
									{
										if (packageGrowth != null)
										{
											state = Cn110PackageRewards.ApplyGrowth(item, state, inventory.Rule(item), packageGrowth);
										}
										state = Cn110PackageRewards.Apply(selectedRewards.Single((PvfSelectionTable.Candidate r) => r.Item == item), state, inventory.Rule(item)?.Type, inventory.Rule(item) == null && delivery.Stackable(item) != null);
										return (afterOptions != null) ? afterOptions(item, state) : state;
									};
								}
								if (cardUpgrade.HasValue)
								{
									Func<uint, byte[], byte[]> prior = func;
									byte targetLevel = cardUpgrade.Value;
									func = (uint item, byte[] state) =>
									{
										if (prior != null)
										{
											state = prior(item, state);
										}
										PvfContentRecord cardDefinition = delivery.Stackable(item);
										if (cardDefinition != null && state.Length == 212 && PvfStackableInventoryRules.Read(cardDefinition).Type == "[material expert job]")
										{
											PvfEnchantmentRules.Card card = PvfEnchantmentRules.ReadCard(cardDefinition);
											if (card.Tiers.Count > 0)
											{
												byte maxTier = card.Tiers.Max((PvfEnchantmentRules.Tier t) => t.Index);
												byte[] upgraded = state.ToArray();
												upgraded[18] = Math.Min(targetLevel, maxTier);
												state = upgraded;
											}
										}
										return state;
									};
								}
								plan = cn115ShopInventory.Plan(stored, rewards, dictionary, null, null, allowQuestItems: false, func, inventory.AvatarLastSlot(character));
							}
							plan2 = plan;
							if ((object)plan2 == null)
							{
								value = 4;
								throw new InvalidDataException("Package inventory full");
							}
							changedSpaces = new HashSet<byte> { source.Address.Space };
							if (plan2.NewItems != null)
							{
								foreach (CashShopDelivery newItem in plan2.NewItems)
								{
									changedSpaces.Add(newItem.Address.Space);
								}
							}
							if (plan2.Updates != null)
							{
								foreach (InventoryStackUpdate update in plan2.Updates)
								{
									changedSpaces.Add(update.Before.Address.Space);
								}
							}
							if (sharedMaterials != null && sharedMaterials.Length != 0)
							{
								changedSpaces.Add(36);
							}
							foreach (var item4 in list3)
							{
								Cn115Inventory.StampPurchasedAvatars(plan2.NewItems, item4.Item1, item4.Item2, item4.Item3);
							}
							tuple = cn115ItemExchange.Resolve(source, plan2);
							response = PackageOpenCn115.BuildSuccess(source.Item, slot, num, 0u, list2.Select(((uint Item, uint Count) r) => new PackageOpenCn115.Reward(r.Item, r.Count, 0, 0, 0u, 0)).ToArray(), new byte[5]);
							inventory.BuildBags(connection, character);
							long num8 = clock.GetUtcNow().ToUnixTimeMilliseconds();
							object obj3;
							if (rule.CooldownMilliseconds != 0)
							{
								int? cooldownGroup = rule.CooldownGroup;
								string key;
								if (cooldownGroup.HasValue)
								{
									int valueOrDefault2 = cooldownGroup.GetValueOrDefault();
									key = $"group:{valueOrDefault2}";
								}
								else
								{
									key = $"item:{source.Item}";
								}
								obj3 = new InventoryUseCooldown(key, num8, num8 + rule.CooldownMilliseconds);
							}
							else
							{
								obj3 = null;
							}
							cooldown = (InventoryUseCooldown)obj3;
							long num9 = clock.GetUtcNow().ToUnixTimeSeconds();
							if ((object)delivery2 != null)
							{
								MailAttachment[] mail = delivery2.Mail;
								if (mail != null && mail.Length != 0)
								{
									obj4 = new SpecialDungeonMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16)), "红玉宝箱奖励", num9, num9 + 2592000, delivery2.Mail);
									goto IL_151e;
								}
							}
							obj4 = null;
							goto IL_151e;
						}
					}
					goto IL_1513;
				}
				response = inventoryUseResult.Response;
				goto end_IL_0189;
				IL_1513:
				throw new InvalidDataException("Package eligibility or additional rule not satisfied");
				IL_151e:
				SpecialDungeonMail mail2 = (SpecialDungeonMail)obj4;
				long grantTime = clock.GetUtcNow().ToUnixTimeSeconds();
				if (!connection.Session.Owns(owner)) return;
				response = (store.UseOnce(account, valueOrDefault, text, array, source, tuple.Item1.Remaining, Array.Empty<InventoryGrant>(), response, tuple.Item3, cooldown, array8, grantTime, tuple.Item2, null, null, sharedMaterials, null, null, mail2, plan2.NewItems, null, null, null, null, null, null, null, null, 0, null, null, null, 0) ?? throw new InvalidDataException("Package source or inventory changed")).Response;
				log.Write(ProtocolLogLevel.Info, "SHOP", $"Opened item={source.Item} rewards={list2.Count} persisted={true}", connection.ConnectionId);
				end_IL_0189:
				void AddExpandedReward(uint item, uint count, int depth = 0)
				{
					if (item != 0 && count != 0)
					{
						if (depth > 16)
						{
							throw new InvalidDataException("Excessive nested instant package depth");
						}
						PvfContentRecord pvfContentRecord = delivery.Stackable(item);
						if (pvfContentRecord != null)
						{
							if (Cn110VirtualItemRemediation.IsVirtualSmartDrop(pvfContentRecord))
							{
								PvfContentRewardPools pvfContentRewardPools = CarrierPools ?? throw new InvalidDataException($"Virtual package reward item={item} requires carrier pools");
								uint num10 = count;
								while (num10 != 0)
								{
									uint num11 = Math.Min(num10, 1024u);
									PvfContentRewardRecipe.Selection[] array9 = pvfContentRewardPools.Expand(new PvfContentRewardRecipe.Selection(item, num11, null), Random.Shared, character);
									foreach (PvfContentRewardRecipe.Selection selection in array9)
									{
										AddExpandedReward(selection.Item, selection.Count, depth + 1);
									}
									num10 -= num11;
								}
								return;
							}
							bool flag6;
							switch (PvfStackableInventoryRules.Read(pvfContentRecord).Type)
							{
							case "[booster]":
							case "[booster random]":
							case "[cera booster]":
								flag6 = true;
								break;
							default:
								flag6 = false;
								break;
							}
							if (flag6 && pvfContentRecord.Sections.TryGetProperty("[instantly open]", out var value9))
							{
								PvfBoosterTable.Group[] array10 = PvfBoosterTable.Read(pvfContentRecord, new PvfBoosterTable.Character(inventory.JobToken(character) ?? "", character.Level, character.Growth, character.Job), allowEmpty: true, emblems: emblems);
								if (pvfContentRecord.Sections.TryGetProperty("[oath item booster]", out value9))
								{
									PvfBoosterTable.Candidate[] oathAltPool2 = PvfBoosterTable.ReadAlternatives(pvfContentRecord);
									RollOathGroups(array10, oathAltPool2, count, depth + 1);
								}
								else
								{
									PvfBoosterTable.Group[] array11 = array10;
									foreach (PvfBoosterTable.Group obj5 in array11)
									{
										PvfBoosterTable.Candidate[] array12 = obj5.Candidates.ToArray();
										if (array12.Length != 0)
										{
											PvfBoosterTable.Group obj6 = new PvfBoosterTable.Group(obj5.Draws, array12);
											int toExclusive2 = array12.Sum((PvfBoosterTable.Candidate c) => c.Weight);
											long num12 = obj5.Draws * count;
											for (long num13 = 0L; num13 < num12; num13++)
											{
												PvfBoosterTable.Candidate candidate3 = PvfBoosterTable.Pick(obj6, RandomNumberGenerator.GetInt32(toExclusive2));
												if (candidate3.Item != 0)
												{
													AddExpandedReward(candidate3.Item, candidate3.Quantity, depth + 1);
												}
											}
										}
									}
								}
								return;
							}
						}
						AddReward(item, count);
					}
				}
				void AddReward(uint item, uint count)
				{
					if (!rewardTotals.TryGetValue(item, out var value9))
					{
						value9 = 0L;
						rewardOrder.Add(item);
					}
					rewardTotals[item] = value9 + count;
				}
				HashSet<uint> EnsureOwnedOath()
				{
					if (ownedOath == null)
					{
						ownedOath = new HashSet<uint>();
						foreach (InventoryItemRecord item5 in readOnlyList2)
						{
							if (inventory.Rule(item5.Item)?.Type == "[oath]")
							{
								ownedOath.Add(item5.Item);
							}
						}
					}
					return ownedOath;
				}
				void RollOathGroups(PvfBoosterTable.Group[] oathGroups, PvfBoosterTable.Candidate[] source4, long multiplier, int depth)
				{
					HashSet<uint> owned = EnsureOwnedOath();
					List<PvfBoosterTable.Candidate>[] array9 = oathGroups.Select((PvfBoosterTable.Group g) => g.Candidates.Where((PvfBoosterTable.Candidate c) => c.Item != 0 && !owned.Contains(c.Item)).ToList()).ToArray();
					for (int num10 = 0; num10 < oathGroups.Length; num10++)
					{
						long num11 = oathGroups[num10].Draws * multiplier;
						for (long num12 = 0L; num12 < num11; num12++)
						{
							PvfBoosterTable.Candidate[] array10 = array9[num10].Where((PvfBoosterTable.Candidate c) => !owned.Contains(c.Item)).ToArray();
							PvfBoosterTable.Candidate candidate3;
							if (array10.Length != 0)
							{
								candidate3 = PvfBoosterTable.Pick(new PvfBoosterTable.Group(1, array10), RandomNumberGenerator.GetInt32(array10.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
								owned.Add(candidate3.Item);
							}
							else
							{
								PvfBoosterTable.Candidate[] array11 = source4.Where((PvfBoosterTable.Candidate c) => c.Item != 0).ToArray();
								if (array11.Length == 0)
								{
									throw new InvalidDataException("Empty oath alternative pool");
								}
								candidate3 = PvfBoosterTable.Pick(new PvfBoosterTable.Group(1, array11), RandomNumberGenerator.GetInt32(array11.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
							}
							AddExpandedReward(candidate3.Item, candidate3.Quantity, depth);
						}
					}
				}
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is OverflowException || ex is ArgumentException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "SHOP", $"Package C{opcode} item={value2} slot={value3} not consumed: {ex.Message}", connection.ConnectionId);
				response = new byte[8];
				BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(1), value);
			}
			if (!connection.Session.Owns(owner)) return;
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 160, Cn115PacketCipher.Transform(cn115KeyMaterial, 160, response, encrypt: true)), "CN115 package result", ct);
			if (!connection.Session.Owns(owner)) return;
			if (changedSpaces != null && changedSpaces.Count != 0)
			{
				await inventory.SendSpacesSnapshotAsync(connection, character, changedSpaces, ct);
			}
			else
			{
				await inventory.SendBagsAsync(connection, character, ct);
			}
			if (premiums != null && connection.Session.Owns(owner))
			{
				await premiums.SendAsync(connection, account, ct);
			}
		}
	}
}
