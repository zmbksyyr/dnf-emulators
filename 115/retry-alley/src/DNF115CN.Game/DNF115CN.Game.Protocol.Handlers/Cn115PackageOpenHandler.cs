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

	public PvfBoosterMultiOpenCatalog? BatchLimits { get; init; }

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 21 || frame.Length > 2061 || (frame.Length - 13) % 8 != 0
			|| frame.Span[0] != Category
			|| BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != OpCode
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
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		var selection = Cn115TitleSync.CaptureSelection(connection);
		string? operationToken = connection.Session.Token;
		CancellationToken requestCancellation = ct;
		using var operationLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
		ct = operationLifetime.Token;
		bool Current() => !ct.IsCancellationRequested
			&& connection.Session.State == SessionState.CharacterSelected
			&& Cn115TitleSync.IsCurrentSelection(connection, account, valueOrDefault, selection)
			&& ReferenceEquals(connection.Session.Token, operationToken)
			&& ReferenceEquals(connection.Cn115KeyMaterial, cn115KeyMaterial);

		Action? verifySourceExpiration = null;
		void BeforeCommit()
		{
			ct.ThrowIfCancellationRequested();
			if (!Current()) throw new OperationCanceledException("Package selection changed inside transaction");
			verifySourceExpiration?.Invoke();
			ct.ThrowIfCancellationRequested();
			if (!Current()) throw new OperationCanceledException("Package selection changed after expiration clock");
		}
		CharacterRecord character = characters.Find(account, valueOrDefault);
		if ((object)character == null || !Current())
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		long sequence = GameDispatcher.ObserveRequestSequence(connection, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
		string text = $"box:{instance}:{connection.ConnectionId}:{selection.Epoch}:{sequence}";
		ushort value = 0;
		checked
		{
			byte[] response;
            bool committed = false;
			try
			{
				InventoryUseOptIn? titleMarker = null;
				InventoryUseResult inventoryUseResult = store.FindUse(account, valueOrDefault, text, array);
				InventoryItemRecord source;
				EquipmentSharedConsumption[] sharedMaterials;
				List<(uint, uint)> list2;
                Func<Microsoft.Data.Sqlite.SqliteConnection, Microsoft.Data.Sqlite.SqliteTransaction, bool> verifyOaths = null;
				PremiumGrant[] array6;
				Cn115StackGrantPlanner.Plan plan;
				(InventoryConsumption, InventoryConsumption[], InventoryStackUpdate[]) tuple;
				InventoryUseCooldown cooldown;
				object obj4;
				if ((object)inventoryUseResult == null)
				{
					uint amount = 1u;
					IReadOnlyList<CeraPackageCn115.Choice> readOnlyList = Array.Empty<CeraPackageCn115.Choice>();
					ushort slot;
					IReadOnlyList<InventoryItemRecord> readOnlyList2 = inventory.Items(character);
					Cn115CeraChoice.Choice? ceraChoice = null;
					if (opcode == 1850)
					{
					    if (!RawTransfer1850Cn115.IsValidRequestFrame(frame.Span) || !RawTransfer1850Cn115.TryRead(array, out var request)
					        || request is null || !character.TutorialCompleted || !connection.QuestTownId.HasValue || connection.QuestAdventure != null
					        || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
					        throw new InvalidDataException("Invalid Cera choice or location");
					    ceraChoice = Cn115CeraChoice.Resolve(request.Raw0, readOnlyList2, delivery, emblems);
					    slot = ceraChoice.Slot;
					}
					else if (opcode == 510)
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
					
					source = readOnlyList2.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)slot)) ?? throw new InvalidDataException("Package source missing");
					PvfContentRecord script = delivery.Stackable(source.Item) ?? throw new InvalidDataException("Package configuration missing");
					PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
					int? maximumLevel = PvfConsumableRules.MaximumLevel(script);
					bool flag = RubyPackages?.Contains(source.Item) ?? false;
					PvfSelectionTable.Candidate[] selectedRewards = ceraChoice == null ? null : [ceraChoice.Reward];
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
					if (opcode is 160 or 1850)
					{
						BatchLimits?.Validate(source.Item, amount);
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
					if (!trainingEquipment && script.Sections.TryGetProperty("[booster equipment grade]", out var _) && (selectedRewards == null || selectedRewards.Any(delegate(PvfSelectionTable.Candidate r)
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
					var calendar = inventory.LocalCalendar;
					var dates = calendar?.ReadItemDates(script);
					var auxiliary = Cn115AuxiliaryBoxSchedule.Read(calendar, script);
					var plannedAt = auxiliary == null ? default : clock.GetUtcNow();
					bool dailyIllusion = calendar != null && !inventory.ItemsNeverExpire && source.Item == 490003665;
					if (dailyIllusion) Cn115Inventory.CheckIllusionDay(script);
					DateTimeOffset? dailyReset = null;
                    DateTimeOffset? commissionAt = null;
                    DateTimeOffset CommissionNow() => inventory.IsolatedFixtureUtc?.Invoke(account,valueOrDefault) ?? clock.GetUtcNow();
					if (calendar != null && source.Item == 490003933)
					{
						if (rule.Type != "[booster selection]" || rule.CooldownMilliseconds != 0 || rule.CooldownGroup.HasValue)
							throw new InvalidDataException("Unexpected daily commission package shape");
						commissionAt = inventory.IsolatedFixtureUtc?.Invoke(account,valueOrDefault);
                        dailyReset = calendar.CommissionBoxReset(script, commissionAt ?? clock.GetUtcNow(), amount);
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
					// UseOnce invokes this after acquiring its write lock and again immediately
					// before commit. Planning-time validity is not commit-time authority.
					verifySourceExpiration = () =>
					{
						var now = dailyReset.HasValue ? CommissionNow() : clock.GetUtcNow();
						auxiliary?.CheckTime(plannedAt, now);
						if (dailyIllusion)
						{
							uint expiry = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(Cn115ItemExpiration.Offset));
							if (expiry <= now.ToUnixTimeSeconds() || expiry > Cn115LocalActivityCalendar.NextDailyReset(now).ToUnixTimeSeconds())
								throw new InvalidDataException("Illusion bag outside its stamped game day");
						}
						if (dates?.MayUse(now) == false)
							throw new InvalidDataException("Package opening date has not arrived");
						if (dailyReset.HasValue && calendar.CommissionBoxReset(script, now, amount) != dailyReset)
							throw new InvalidDataException("Commission day changed; retry");
						if (!flag4 && Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire))
							throw new InvalidDataException("Package source expired before commit");
					};
					verifySourceExpiration();
					if (character.Level >= rule.MinimumLevel && (!maximumLevel.HasValue || character.Level <= maximumLevel.Value))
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
						if (!PvfPackageMetadata.Unhandled(rule, script).Any(delegate(string s)
						{
                            // The selector and empty flag are validated by InventoryType; the actual
                            // restriction is enforced for its rental rewards by the disjoint handler.
                            if (s == Cn115EventJewelry.DisjointFlag && source.Item == Cn115EventJewelry.Box
                                && opcode == 160 && amount == 1 && selectedRewards is { Length: 1 }
                                && Cn115EventJewelry.IsRental(selectedRewards[0].Item)) return false;
							// Admit this authored use bound only after strict parsing and enforcement above.
							if (s == "[maximum level]" || dates?.Handles(s) == true || auxiliary?.Handles(s) == true
								|| (dailyIllusion && s == "[daily delete item]")
								|| (dailyReset.HasValue && s == "[total usable count]")) return false;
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
							sharedMaterials = source2.Where(((uint Item, uint Count) c) => SqliteAccountMaterialStore.Contains(c.Item)).Select(delegate((uint Item, uint Count) c)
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
							Cn115ItemExchange cn115ItemExchange = new Cn115ItemExchange(readOnlyList2, source3, new global::_003C_003Ez__ReadOnlyList<(uint, uint)>(list));
							InventoryItemRecord[] stored = cn115ItemExchange.AfterCosts();
							list2 = new List<(uint, uint)>();
							switch (rule.Type)
							{
							case "[booster]":
							case "[booster random]":
							case "[cera booster]":
							case "[etc]" when calendar != null && source.Item == 490026353 && dates?.UsableFrom != null:
								flag3 = true;
								break;
							default:
								flag3 = false;
								break;
							}
							if (flag3)
							{
								var actor = new PvfBoosterTable.Character(inventory.JobToken(character) ?? "", character.Level, character.Growth);
								PvfBoosterTable.Group[] array2 = rule.Type == "[etc]"
									? PvfBoosterTable.ReadCrystalBox(script, actor)
									: PvfBoosterTable.Read(auxiliary?.RewardTable(script, plannedAt, id => delivery.Stackable(id)) ?? script, actor);
                                bool compactDeterministic = ValidateBoosterRewardCount(array2, amount, opcode == 160 && BatchLimits != null);
                                if (source.Item == Cn115PrimevalOathBox.Id)
                                {
                                    if (opcode != 160 || compactDeterministic) throw new InvalidDataException("Unsupported primeval oath request");
                                    var gifts = Cn115PrimevalOathBox.Draw(array2,amount,stored,store.Armory(account,valueOrDefault),
                                        delivery, RandomNumberGenerator.GetInt32,out var expectedOaths);
                                    var newOaths=gifts.Where(g=>expectedOaths.Contains(g.Item)).Select(g=>g.Item).ToHashSet();
                                    verifyOaths=(db,tx)=>Cn115PrimevalOathBox.Matches(db,tx,valueOrDefault,expectedOaths,newOaths);
                                    list2.AddRange(gifts);
                                }
                                else
                                {
								(uint, uint)[] array3 = array2.SelectMany((PvfBoosterTable.Group g) => g.Candidates.Select((PvfBoosterTable.Candidate c) => (Item: c.Item, c.Quantity * (uint)g.Draws * amount))).ToArray();
								PvfBoosterTable.Candidate[][] ordinary = array2.Select((PvfBoosterTable.Group g) => g.Candidates.Where((PvfBoosterTable.Candidate c) => (object)premiumCatalog?.Find(c.Item) == null).ToArray()).ToArray();
								unchecked
								{
									if (!(array2.All((PvfBoosterTable.Group g) => g.Draws * amount <= 100) ? Cn115SealedItemCapacity.Fits(delivery, stored, array2.Select((PvfBoosterTable.Group g, int i) => new PvfBoosterTable.Group(checked(g.Draws * (int)amount), ordinary[i])).ToArray(), allowQuestItems: true) : (array3.Length <= 1024 && (object)delivery.Plan(stored, array3.Where(((uint Item, uint) r) => (object)premiumCatalog?.Find(r.Item) == null).ToArray(), allowQuestItems: true) != null)) && (!flag || store.Mail(account, valueOrDefault).Count((StoredMail m) => m.Status == 0 && m.ExpiresAt > clock.GetUtcNow().ToUnixTimeSeconds()) + RubyPackages.MaximumMail(array2, amount) > 100))
									{
										throw new InvalidDataException("Not enough space for all possible package outcomes");
									}
									list2.AddRange(BuildBoosterRewards(array2, amount, compactDeterministic));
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
								if (!hashSet.Add(choice.Item) || !list2.Any<(uint, uint)>(((uint Item, uint Count) r) => r.Item == choice.Item) || inventory.Shape(choice.Item) != TownEquipmentCn115.Shape.Avatar)
								{
									throw new InvalidDataException("Avatar choice is not a delivered avatar");
								}
								dictionary[choice.Item] = choice.Option;
							}
							(uint Item, uint Count)[] array5 = list2.Where<(uint Item, uint Count)>(((uint Item, uint Count) r) => (object)premiumCatalog?.Find(r.Item) != null).ToArray();
							if (array5.Length != 0 && premiums == null)
							{
								throw new InvalidDataException("Premium runtime is not configured");
							}
							array6 = (from r in array5
								select premiumCatalog.Find(r.Item)with
								{
									Seconds = premiumCatalog.Find(r.Item).Seconds * r.Count
								} into g
								group g by g.Type into g
								select new PremiumGrant(g.Key, g.Sum((PremiumGrant v) => v.Seconds))).ToArray();
							Cn115ContentRewards.Delivery delivery2 = (flag ? RubyPackages.Allocate(stored, list2) : null);
							if ((object)delivery2 != null && delivery2.Direct.Gold != 0)
							{
								throw new InvalidDataException("Ruby package gold needs an explicit currency transaction");
							}
							object obj2 = delivery2?.Direct.Inventory;
							if (obj2 == null)
							{
								Cn115ShopInventory cn115ShopInventory = delivery;
								(uint, uint)[] rewards = list2.Where<(uint Item, uint Count)>(((uint Item, uint Count) r) => (object)premiumCatalog?.Find(r.Item) == null).ToArray();
								Func<uint, byte[], byte[]> initializeState = (((TrainingRestrictions?.ResultGroup(script)).HasValue | trainingEquipment) ? ((Func<uint, byte[], byte[]>)delegate(uint item, byte[] state)
								{
									if (trainingEquipment)
									{
										state = PvfBoostUpTrainingSelectionEffects.Apply(script, selectedRewards.Single((PvfSelectionTable.Candidate r) => r.Item == item), state, inventory.Rule(item)?.Type);
									}
									return (!(TrainingRestrictions?.ResultGroup(script)).HasValue) ? state : TrainingRestrictions.ApplyResult(script, item, state, inventory.ItemsNeverExpire, (object)inventory.Rule(item) != null);
								}) : (((object)resultFlags != null && resultFlags.Any) ? ((Func<uint, byte[], byte[]>)((uint item, byte[] state) => (!SqliteAccountMaterialStore.Contains(item)) ? resultFlags.Apply(state, (object)inventory.Rule(item) != null && inventory.Shape(item) == TownEquipmentCn115.Shape.Ordinary) : state)) : null));
								obj2 = commissionAt.HasValue && dailyReset is {} edge
                                ? cn115ShopInventory.CommissionLetter(stored, rewards, dictionary, initializeState, edge)
                                : cn115ShopInventory.Plan(stored, rewards, dictionary, null, null, allowQuestItems: true, initializeState);
							}
							plan = (Cn115StackGrantPlanner.Plan)obj2;
							if ((object)plan == null)
							{
								value = 4;
								throw new InvalidDataException("Package inventory full");
							}
							tuple = cn115ItemExchange.Resolve(source, plan);
                            // [SERVER_POLICY] A committed direct opening counts once per operation.
                            // Receipt replay returns above and never creates a second title fact.
                            if (opcode == 160 && source.Item == 2600021u)
                                titleMarker = inventory.TitleUse?.Marker(Cn115TitleUseRuntime.ExtraBoosterAdapter, 1, source.Item, script);
							response = ceraChoice != null ? Cn115CeraChoice.Success(ceraChoice) : PackageOpenCn115.BuildSuccess(source.Item, slot, amount, 0u, list2.Select<(uint, uint), PackageOpenCn115.Reward>(((uint Item, uint Count) r) => new PackageOpenCn115.Reward(r.Item, r.Count, 0, 0, 0u, 0)).ToArray(), new byte[5]);
							inventory.BuildBags(connection, character);
							long num4 = (dailyReset.HasValue ? CommissionNow() : clock.GetUtcNow()).ToUnixTimeMilliseconds();
							object obj3;
							if (dailyReset.HasValue)
							{
								long until = dailyReset.Value.ToUnixTimeMilliseconds();
								if (until <= num4) throw new InvalidDataException("Commission day changed; retry");
								obj3 = new InventoryUseCooldown("daily:490003933", num4, until);
							}
							else if (rule.CooldownMilliseconds != 0)
							{
								int? cooldownGroup = rule.CooldownGroup;
								object key;
								if (cooldownGroup.HasValue)
								{
									int valueOrDefault2 = cooldownGroup.GetValueOrDefault();
									key = $"group:{valueOrDefault2}";
								}
								else
								{
									key = $"item:{source.Item}";
								}
								obj3 = new InventoryUseCooldown((string)key, num4, checked(num4 + rule.CooldownMilliseconds)) { CurrentUnixMilliseconds = () => clock.GetUtcNow().ToUnixTimeMilliseconds() };
							}
							else
							{
								obj3 = null;
							}
							cooldown = (InventoryUseCooldown)obj3;
							long num5 = clock.GetUtcNow().ToUnixTimeSeconds();
							if ((object)delivery2 != null)
							{
								MailAttachment[] mail = delivery2.Mail;
								if (mail != null && mail.Length > 0)
								{
									obj4 = new SpecialDungeonMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16)), "红玉宝箱奖励", num5, num5 + 2592000, delivery2.Mail);
									goto IL_118c;
								}
							}
							obj4 = null;
							goto IL_118c;
						}
					}
					goto IL_077b;
				}
				response = inventoryUseResult.Response;
                committed = true;
				goto end_IL_019a;
				IL_077b:
				throw new InvalidDataException("Package eligibility or additional rule not satisfied");
				IL_118c:
				SpecialDungeonMail mail2 = (SpecialDungeonMail)obj4;
				long committedAt = clock.GetUtcNow().ToUnixTimeSeconds();
				ct.ThrowIfCancellationRequested();
				if (!Current()) return;
				response = (store.UseOnceValidated(null, account, valueOrDefault, text, array, source, tuple.Item1.Remaining, Array.Empty<InventoryGrant>(), response, tuple.Item3, cooldown, array6, committedAt, tuple.Item2, null, null, sharedMaterials, null, null, mail2, plan.NewItems, null, null, null, null, null, null, null, null, 0, successfulUse: titleMarker, ensureCurrentSelection: BeforeCommit, commitDomain: verifyOaths) ?? throw new InvalidDataException("Package source or inventory changed")).Response;
                committed = true;
				log.Write(ProtocolLogLevel.Info, "SHOP", $"{(opcode == 1850 ? "[SERVER_POLICY] C1850 " : "")}Opened item={source.Item} rewards={list2.Count} persisted={true}", connection.ConnectionId);
				end_IL_019a:;
			}

			catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
			{
				return;
			}
			catch (Microsoft.Data.Sqlite.SqliteException ex) when (!committed && ex.SqliteErrorCode == 19)
            {
                // A rejected write rolls back the entire operation. Send an explicit failure so
                // the client does not wait for a receipt that cannot exist.
                log.Write(ProtocolLogLevel.Warn, "SHOP", $"Package transaction rejected, SQLite constraint {ex.SqliteExtendedErrorCode}", connection.ConnectionId);
                response = new byte[8];
                BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(1), value);
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentException)
			{
				log.Write(ProtocolLogLevel.Warn, "SHOP", "Package not consumed: " + ex.Message, connection.ConnectionId);
				response = new byte[8];
				BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(1), value);
			}
			if (!Current()) return;
            // Authority has already committed (including receipt replay). Reconcile persistent
            // inventory before the first transport, so ACK/bag failures do not lose new notices.
            TitleGrantReportCn115 packageTitles = new(0, 0, 0, 0, 0, 0);
            if (committed)
            {
                try
                {
                    packageTitles = Cn115TitleCollectWiring.Achievements()?.ReportAfterInventoryChange(
                        account, valueOrDefault, connection.ConnectionId) ?? packageTitles;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A failed projection must not turn a committed package into a false failure.
                    log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT",
                        $"origin=package-open character={valueOrDefault} committed=1 reconciliation failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
                }
                Cn115TitleCollectWiring.StageCommittedEntries(connection, account, valueOrDefault,
                    packageTitles, selection, Current, log);
            }
			using var selectedSend = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation);
			CancellationToken sendCt = selectedSend.Token;
			try
			{
				
				ushort responseOp = opcode == 1850 ? (ushort)1850 : (ushort)160;
				byte[] packet = GamePacketCn115.Seal(1, responseOp, Cn115PacketCipher.Transform(cn115KeyMaterial, responseOp, response, encrypt: true));
				if (connection.Sink is IGuardedPacketSink guarded)
				{
					if (!await guarded.SendGuardedAsync(packet, "CN115 package result", Current, sendCt).ConfigureAwait(false)) return;
				}
				else
				{
					await connection.Sink.SendAsync(packet, "CN115 package result", sendCt).ConfigureAwait(false);
				}
				if (!Current()) return;
				await inventory.SendBagsAsync(connection, character, sendCt, Current);
				if (premiums != null && Current())
				{
					await premiums.SendAsync(connection, account, sendCt, Current);
				}
                if (committed && Current())
                    await Cn115TitleCollectWiring.SyncQuestFinishedForSelectionAsync(
                        connection, account, valueOrDefault, packageTitles, log, sendCt, selection, Current);
			}
			catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
			{
				// The committed authority remains durable; retries belong to the captured selection.
			}
		}
	}
    internal static bool ValidateBoosterRewardCount(PvfBoosterTable.Group[] groups, uint amount, bool allowCompact)
    {
        if (amount == 0 || groups.Length is 0 or > 1024 ||
            groups.Any(g => g.Draws < 1 || g.Candidates.Length == 0))
            throw new InvalidDataException("Invalid package reward shape");
        long draws = checked(groups.Sum(g => (long)g.Draws) * amount);
        bool compact = draws > 1024;
        if (compact && (!allowCompact || groups.Any(g => g.Candidates.Length != 1)))
            throw new InvalidDataException("Excessive package reward count");
        return compact;
    }

    internal static IReadOnlyList<(uint Item, uint Count)> BuildBoosterRewards(PvfBoosterTable.Group[] groups, uint amount, bool compact)
    {
        bool required = ValidateBoosterRewardCount(groups, amount, compact);
        if (required != compact) throw new InvalidDataException("Invalid package compaction mode");
        var rewards = new List<(uint Item, uint Count)>();
        foreach (PvfBoosterTable.Group group in groups)
        {
            if (compact)
            {
                PvfBoosterTable.Candidate reward = group.Candidates[0];
                rewards.Add((reward.Item, checked(reward.Quantity * (uint)group.Draws * amount)));
                continue;
            }
            for (long draw = 0; draw < (long)group.Draws * amount; draw++)
            {
                PvfBoosterTable.Candidate reward = PvfBoosterTable.Pick(group,
                    RandomNumberGenerator.GetInt32(group.Candidates.Sum(c => c.Weight)));
                rewards.Add((reward.Item, reward.Quantity));
            }
        }
        return rewards;
    }

}
