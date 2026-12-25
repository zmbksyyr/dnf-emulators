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

	public Cn115RubyCursePackages? RubyPackages { get; init; }

	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; init; }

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
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(account, valueOrDefault);
		if ((object)character == null)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		string text = $"box:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		ushort value = 0;
		checked
		{
			byte[] response;
			try
			{
				InventoryUseResult inventoryUseResult = store.FindUse(account, valueOrDefault, text, array);
				InventoryItemRecord source;
				EquipmentSharedConsumption[] sharedMaterials;
				List<(uint, uint)> list2;
				PremiumGrant[] array6;
				Cn115StackGrantPlanner.Plan plan2;
				(InventoryConsumption, InventoryConsumption[], InventoryStackUpdate[]) tuple;
				InventoryUseCooldown cooldown;
				object obj3;
				if ((object)inventoryUseResult == null)
				{
					uint amount = 1u;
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
					IReadOnlyList<InventoryItemRecord> readOnlyList2 = inventory.Items(character);
					source = readOnlyList2.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)slot)) ?? throw new InvalidDataException("Package source missing");
					PvfContentRecord script = delivery.Stackable(source.Item) ?? throw new InvalidDataException("Package configuration missing");
					PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
					bool flag = RubyPackages?.Contains(source.Item) ?? false;
					PvfSelectionTable.Candidate[] selectedRewards = null;
					if (opcode == 160)
					{
						if (rule.Type == "[booster selection]")
						{
							PvfSelectionTable pvfSelectionTable = new PvfSelectionTable(script, emblems);
							PackageOpenCn115.SelectionRequest selectionRequest = PackageOpenCn115.ParseSelection(array, pvfSelectionTable.RequiredCount(array[6], array[7]));
							amount = selectionRequest.Count;
							readOnlyList = selectionRequest.AvatarChoices;
							selectedRewards = pvfSelectionTable.Resolve(selectionRequest.CategoryA, selectionRequest.CategoryB, selectionRequest.Items, amount);
						}
						else
						{
							amount = PackageOpenCn115.ParseDirect(array).Count;
						}
					}
					uint num = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
					bool trainingEquipment = selectedRewards != null && PvfBoostUpTrainingSelectionEffects.Applies(script);
					if (trainingEquipment)
					{
						PvfBoostUpTrainingSelectionEffects.Validate(script, selectedRewards);
					}
					PvfPackageResultFlags resultFlags = (((trainingEquipment | flag) || (TrainingRestrictions?.ResultGroup(script)).HasValue) ? null : PvfPackageResultFlags.Read(script));
					if (!trainingEquipment && (selectedRewards?.Any((PvfSelectionTable.Candidate r) => r.Reinforcement.HasValue || r.Refinement.HasValue) ?? false))
					{
						throw new InvalidDataException("Package equipment enhancements require a verified effect implementation");
					}
					if (!trainingEquipment && script.Sections.TryGetProperty("[booster equipment grade]", out var _) && (selectedRewards == null || selectedRewards.Any((PvfSelectionTable.Candidate r) =>
					{
						byte? equipmentGrade = r.EquipmentGrade;
						if (equipmentGrade.HasValue)
						{
							byte valueOrDefault3 = equipmentGrade.GetValueOrDefault();
							return valueOrDefault3 != 4;
						}
						return false;
					})))
					{
						throw new InvalidDataException("Unsupported package equipment grade");
					}
					if (amount > num)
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
					if (script.Sections.TryGetProperty("[check inven slot]", out var value3) && (value3.GetArrayLength() == 0 || value3.EnumerateArray().Any((JsonElement g) => g.GetArrayLength() != 0)))
					{
						throw new InvalidDataException("Unsupported package inventory-check flag");
					}
					bool singleOnly = script.Sections.TryGetProperty("[disable open at once]", out var value4) && value4.EnumerateArray().All((JsonElement g) => g.GetArrayLength() == 0);
					if (singleOnly && amount != 1)
					{
						throw new InvalidDataException("Package permits only one opening at a time");
					}
					bool flag4 = false;
					if (script.Sections.TryGetProperty("[usable expired item]", out var value5))
					{
						if (value5.GetArrayLength() == 0 || value5.EnumerateArray().Any((JsonElement g) => g.GetArrayLength() != 0))
						{
							throw new InvalidDataException("Invalid usable-expired package flag");
						}
						flag4 = true;
					}
					if (character.Level >= rule.MinimumLevel && (flag4 || !Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire)))
					{
						if (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]"))
						{
							Cn115RubyCursePackages? rubyPackages = RubyPackages;
							if (rubyPackages == null || !rubyPackages.AccountUsable(source.Item))
							{
								string text2 = inventory.JobToken(character);
								if (text2 == null || !rule.Jobs.Contains(text2))
								{
									goto IL_077b;
								}
							}
						}
						if (!PvfPackageMetadata.Unhandled(rule).Any((string s) =>
						{
							if (!((s == "[disable open at once]") & singleOnly))
							{
								Cn115RubyCursePackages? rubyPackages2 = RubyPackages;
								if (rubyPackages2 == null || !rubyPackages2.HandlesMetadata(source.Item, s))
								{
									PvfBoostUpTrainingItemRestrictions? trainingRestrictions = TrainingRestrictions;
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
							if (script.Sections.TryGetProperty("[action usable place]", out var value6))
							{
								string place = ((connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent)) ? "[dungeon]" : "[village]");
								if (!value6.EnumerateArray().SelectMany((JsonElement g) => g.EnumerateArray()).Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == place))
								{
									throw new InvalidDataException("Package cannot be used here");
								}
							}
							(uint, uint)[] source2 = PvfPackageCosts.Read(script, amount);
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
							list.Add((source.Item, amount));
							list.AddRange(source2.Where(((uint Item, uint Count) c) => !SqliteAccountMaterialStore.Contains(c.Item)));
							Cn115ItemExchange cn115ItemExchange = new Cn115ItemExchange(readOnlyList2, source3, new _003C_003Ez__ReadOnlyList<(uint, uint)>(list));
							InventoryItemRecord[] stored = cn115ItemExchange.AfterCosts();
							list2 = new List<(uint, uint)>();
							switch (rule.Type)
							{
							case "[booster]":
							case "[booster random]":
							case "[cera booster]":
								flag3 = true;
								break;
							default:
								flag3 = false;
								break;
							}
							if (flag3)
							{
								PvfBoosterTable.Group[] array2 = PvfBoosterTable.Read(script, new PvfBoosterTable.Character(inventory.JobToken(character) ?? "", character.Level, character.Growth));
								if (array2.Sum((PvfBoosterTable.Group g) => g.Draws) * amount > 1024)
								{
									throw new InvalidDataException("Excessive package reward count");
								}
								(uint, uint)[] array3 = array2.SelectMany((PvfBoosterTable.Group g) => g.Candidates.Select((PvfBoosterTable.Candidate c) => (Item: c.Item, c.Quantity * (uint)g.Draws * amount))).ToArray();
								PvfBoosterTable.Candidate[][] ordinary = array2.Select((PvfBoosterTable.Group g) => g.Candidates.Where((PvfBoosterTable.Candidate c) => (object)premiumCatalog?.Find(c.Item) == null).ToArray()).ToArray();
								unchecked
								{
									if (!(array2.All((PvfBoosterTable.Group g) => g.Draws * amount <= 100) ? Cn115SealedItemCapacity.Fits(delivery, stored, array2.Select((PvfBoosterTable.Group g, int i) => new PvfBoosterTable.Group(checked(g.Draws * (int)amount), ordinary[i])).ToArray()) : (array3.Length <= 1024 && (object)delivery.Plan(stored, array3.Where(((uint Item, uint) r) => (object)premiumCatalog?.Find(r.Item) == null).ToArray()) != null)) && (!flag || Enumerable.Count(store.Mail(account, valueOrDefault), (StoredMail m) => m.Status == 0 && m.ExpiresAt > clock.GetUtcNow().ToUnixTimeSeconds()) + RubyPackages.MaximumMail(array2, amount) > 100))
									{
										throw new InvalidDataException("Not enough space for all possible package outcomes");
									}
									PvfBoosterTable.Group[] array4 = array2;
									foreach (PvfBoosterTable.Group obj in array4)
									{
										for (int num3 = 0; num3 < obj.Draws * amount; num3++)
										{
											PvfBoosterTable.Candidate candidate = PvfBoosterTable.Pick(obj, RandomNumberGenerator.GetInt32(obj.Candidates.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
											list2.Add((candidate.Item, candidate.Quantity));
										}
									}
								}
							}
							else if (selectedRewards != null)
							{
								foreach (PvfSelectionTable.Candidate item in selectedRewards.Where((PvfSelectionTable.Candidate r) => r.Avatar))
								{
									inventory.RequirePermanentAvatar(item.Item, item.AvatarType);
								}
								list2.AddRange(selectedRewards.Select((PvfSelectionTable.Candidate r) => (Item: r.Item, Count: r.Count)));
							}
							else
							{
								type = rule.Type;
								flag3 = ((type == "[usable cera package]" || type == "[cera package]") ? true : false);
								if (!flag3 || rule.Package.Length == 0)
								{
									throw new InvalidDataException("Package requires a different interaction");
								}
								list2.AddRange(rule.Package.Select((PvfConsumableRules.PackageItem r) => (Item: r.Item, Count: r.Count)));
							}
							Dictionary<uint, byte> dictionary = (selectedRewards ?? Array.Empty<PvfSelectionTable.Candidate>()).Where((PvfSelectionTable.Candidate r) => r.Avatar).ToDictionary((PvfSelectionTable.Candidate r) => r.Item, (PvfSelectionTable.Candidate r) => r.Option);
							HashSet<uint> hashSet = new HashSet<uint>();
							foreach (CeraPackageCn115.Choice choice in readOnlyList)
							{
								if (!hashSet.Add(choice.Item) || !list2.Any(((uint Item, uint Count) r) => r.Item == choice.Item) || inventory.Shape(choice.Item) != TownEquipmentCn115.Shape.Avatar)
								{
									throw new InvalidDataException("Avatar choice is not a delivered avatar");
								}
								dictionary[choice.Item] = choice.Option;
							}
							(uint, uint)[] array5 = list2.Where(((uint Item, uint Count) r) => (object)premiumCatalog?.Find(r.Item) != null).ToArray();
							if (array5.Length != 0 && premiums == null)
							{
								throw new InvalidDataException("Premium runtime is not configured");
							}
							array6 = (from g in array5.Select(((uint Item, uint Count) r) => premiumCatalog.Find(r.Item) with
								{
									Seconds = premiumCatalog.Find(r.Item).Seconds * r.Count
								})
								group g by g.Type into g
								select new PremiumGrant(g.Key, g.Sum((PremiumGrant v) => v.Seconds))).ToArray();
							Cn115ContentRewards.Delivery delivery2 = (flag ? RubyPackages.Allocate(stored, list2) : null);
							if ((object)delivery2 != null && delivery2.Direct.Gold != 0)
							{
								throw new InvalidDataException("Ruby package gold needs an explicit currency transaction");
							}
							Cn115StackGrantPlanner.Plan? plan = delivery2?.Direct.Inventory;
							if ((object)plan == null)
							{
								Cn115ShopInventory cn115ShopInventory = delivery;
								(uint, uint)[] rewards = list2.Where(((uint Item, uint Count) r) => (object)premiumCatalog?.Find(r.Item) == null).ToArray();
								Func<uint, byte[], byte[]> initializeState;
								if ((TrainingRestrictions?.ResultGroup(script)).HasValue | trainingEquipment)
								{
									initializeState = (uint item, byte[] state) =>
									{
										if (trainingEquipment)
										{
											state = PvfBoostUpTrainingSelectionEffects.Apply(script, selectedRewards.Single((PvfSelectionTable.Candidate r) => r.Item == item), state, inventory.Rule(item)?.Type);
										}
										return (!(TrainingRestrictions?.ResultGroup(script)).HasValue) ? state : TrainingRestrictions.ApplyResult(script, item, state, inventory.ItemsNeverExpire, (object)inventory.Rule(item) != null);
									};
								}
								else
								{
									initializeState = (((object)resultFlags != null && resultFlags.Any) ? ((Func<uint, byte[], byte[]>)((uint item, byte[] state) => (!SqliteAccountMaterialStore.Contains(item)) ? resultFlags.Apply(state, (object)inventory.Rule(item) != null && inventory.Shape(item) == TownEquipmentCn115.Shape.Ordinary) : state)) : null);
								}
								plan = cn115ShopInventory.Plan(stored, rewards, dictionary, null, null, allowQuestItems: false, initializeState);
							}
							plan2 = plan;
							if ((object)plan2 == null)
							{
								value = 4;
								throw new InvalidDataException("Package inventory full");
							}
							tuple = cn115ItemExchange.Resolve(source, plan2);
							response = PackageOpenCn115.BuildSuccess(source.Item, slot, amount, 0u, list2.Select(((uint Item, uint Count) r) => new PackageOpenCn115.Reward(r.Item, r.Count, 0, 0, 0u, 0)).ToArray(), new byte[5]);
							inventory.BuildBags(connection, character);
							long num4 = clock.GetUtcNow().ToUnixTimeMilliseconds();
							object obj2;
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
								obj2 = new InventoryUseCooldown(key, num4, num4 + rule.CooldownMilliseconds);
							}
							else
							{
								obj2 = null;
							}
							cooldown = (InventoryUseCooldown)obj2;
							long num5 = clock.GetUtcNow().ToUnixTimeSeconds();
							if ((object)delivery2 != null)
							{
								MailAttachment[] mail = delivery2.Mail;
								if (mail != null && mail.Length > 0)
								{
									obj3 = new SpecialDungeonMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16)), "红玉宝箱奖励", num5, num5 + 2592000, delivery2.Mail);
									goto IL_118c;
								}
							}
							obj3 = null;
							goto IL_118c;
						}
					}
					goto IL_077b;
				}
				response = inventoryUseResult.Response;
				goto end_IL_019a;
				IL_077b:
				throw new InvalidDataException("Package eligibility or additional rule not satisfied");
				IL_118c:
				SpecialDungeonMail mail2 = (SpecialDungeonMail)obj3;
				response = (store.UseOnce(account, valueOrDefault, text, array, source, tuple.Item1.Remaining, Array.Empty<InventoryGrant>(), response, tuple.Item3, cooldown, array6, clock.GetUtcNow().ToUnixTimeSeconds(), tuple.Item2, null, null, sharedMaterials, null, null, mail2, plan2.NewItems, null, null, null, null, null, null, null, null, 0) ?? throw new InvalidDataException("Package source or inventory changed")).Response;
				log.Write(ProtocolLogLevel.Info, "SHOP", $"Opened item={source.Item} rewards={list2.Count} persisted={true}", connection.ConnectionId);
				end_IL_019a:;
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is OverflowException || ex is ArgumentException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "SHOP", "Package not consumed: " + ex.Message, connection.ConnectionId);
				response = new byte[8];
				BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(1), value);
			}
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 160, Cn115PacketCipher.Transform(cn115KeyMaterial, 160, response, encrypt: true)), "CN115 package result", ct);
			await inventory.SendBagsAsync(connection, character, ct);
			if (premiums != null)
			{
				await premiums.SendAsync(connection, account, ct);
			}
		}
	}
}
