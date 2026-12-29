using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RandomBoxes
{
	private sealed record LotteryOpening(InventoryUseResult Result, uint Reward, uint Count);

	private readonly ICharacterStore characters;

	private readonly SqliteInventoryStore store;

	private readonly Cn115Inventory inventory;

	private readonly Cn115ShopInventory delivery;

	private readonly Cn115BootstrapOptions options;

	private readonly PvfDanjinCatalog? danjin;

	private readonly IProtocolLog log;

	private readonly Func<int, int> random;

	private readonly PvfPremiumCatalog? premiumCatalog;

	private readonly Cn115Premiums? premiums;

	private readonly string instance = Guid.NewGuid().ToString("N");

	public IReadOnlyList<ushort> DefaultEvents { get; }

	public Cn115Activities? Activities { get; set; }

	public Cn115ContentRewards? LotteryRewards { get; set; }

	public IReadOnlyList<ushort> Events => Activities?.ActiveIds() ?? DefaultEvents;

	public Cn115RandomBoxes(ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, PvfDanjinCatalog? danjin, IProtocolLog log, Func<int, int>? random = null, PvfPremiumCatalog? premiumCatalog = null, Cn115Premiums? premiums = null)
	{
		this.characters = characters;
		this.store = store;
		this.inventory = inventory;
		this.delivery = delivery;
		this.options = options;
		this.danjin = danjin;
		this.log = log;
		this.random = random ?? new Func<int, int>(RandomNumberGenerator.GetInt32);
		this.premiumCatalog = premiumCatalog;
		this.premiums = premiums;
		IEnumerable<uint> first = ((IEnumerable<uint>)options.RandomBoxEventItems).Select((Func<uint, uint>)((uint item) => PvfRandomBoxTable.Read(delivery.Stackable(item) ?? throw new InvalidDataException($"Missing registered event item {item}")).Event ?? throw new InvalidDataException($"Registered event item {item} has no usable event")));
		DefaultEvents = (from id in first.Concat(((IEnumerable<ushort>)options.ActivityEventIds).Select((Func<ushort, uint>)((ushort id) => id))).Distinct()
			where id != 0 && id <= 10999
			select checked((ushort)id)).Order().ToArray();
		ActiveEventsCn115.Build(DefaultEvents, options.RandomBoxEventColor);
	}

	public Task SendEventsAsync(GameConnectionState connection, CancellationToken ct)
	{
		if (Activities != null)
		{
			return Activities.SendAsync(connection, ct);
		}
		if (Events.Count != 0)
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 108, Cn115PacketCipher.Transform(cn115KeyMaterial, 108, ActiveEventsCn115.Build(Events, options.RandomBoxEventColor), encrypt: true)), "CN115 PVF registered item activities", ct);
			}
		}
		return Task.CompletedTask;
	}

	public async Task HandleAsync(ushort opcode, GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		bool flag = connection.Session.State != SessionState.CharacterSelected;
		ushort num;
		if (flag) // Authenticated malformed opens receive an opcode-specific S reply below.
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		var owner = connection.Session.ReadIdentity();
		if (owner.Account is not long account || owner.Character is not long valueOrDefault || !connection.Session.Owns(owner))
		{
			return;
		}
		CharacterRecord character = characters.Find(account, valueOrDefault);
		if ((object)character == null || !connection.Session.Owns(owner))
		{
			return;
		}
		switch (opcode)
		{
		case 27:
		case 208:
		case 1122:
		case 2040:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw new ArgumentOutOfRangeException("opcode");
		}
		if (frame.Length != (opcode is 208 or 1122 ? 29 : 21))
		{
			await SendFailure();
			return;
		}
		byte[] array = Transform(frame.Span.Slice(13), decrypt: true);
		if (opcode == 2040)
		{
			array[0] = 0;
		}
		num = opcode;
		if ((num == 208 || num == 1122) ? true : false)
		{
			array.AsSpan((opcode == 208) ? 5 : 15).Clear();
		}
		string key = Cn110RandomWireReplayR133.Sealed(account,valueOrDefault,opcode,BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),array);
		byte[] array2;
		Cn110SealedItemUse.Snapshot? before = null;
		Cn110SealedItemUse.Snapshot Snapshot() => new(inventory.Items(character), store.Gold(account, valueOrDefault), inventory.SharedMaterials(character));
		Task SendFailure() => connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
			Transform(Cn110SealedItemUse.Failure(opcode, options.RandomBoxFailureCode), decrypt: false)), "CN115 rejected sealed item", ct);
		try
		{
			InventoryUseResult inventoryUseResult = store.FindUse(account, valueOrDefault, key, array);
			RandomBoxCn115.Request request;
			DanjinJarCn115.Request request2;
			SealingRemovalCn115.Request notebook;
			ushort slot;
			int count;
			IReadOnlyList<InventoryItemRecord> readOnlyList;
			InventoryItemRecord source;
			PvfConsumableRules.Rule rule;
			PvfRandomBoxTable pvfRandomBoxTable;
			PvfDanjinCatalog.Box box;
			InventoryItemRecord material;
			IReadOnlyList<(uint, uint)> readOnlyList2;
			checked
			{
				if ((object)inventoryUseResult != null)
				{
					array2 = inventoryUseResult.Response;
				}
				else
				{
					request = ((opcode == 27) ? RandomBoxCn115.Parse(array) : null);
					request2 = ((opcode == 2040) ? DanjinJarCn115.Parse(array) : null);
					num = opcode;
					flag = ((num == 208 || num == 1122) ? true : false);
					notebook = (flag ? SealingRemovalCn115.Parse(opcode, array) : null);
					slot = request?.Slot ?? notebook?.Slot ?? request2.Slot;
					count = (int)(notebook?.Count ?? request2?.Count ?? 1);
					before = Snapshot();
					readOnlyList = before.Items;
					source = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)slot)) ?? throw new InvalidDataException("Sealed item is not in the owned bag slot");
					if ((object)request2 != null && source.Item != request2.Item)
					{
						throw new InvalidDataException("Lucky jar item/slot mismatch");
					}
					PvfContentRecord pvfContentRecord = delivery.Stackable(source.Item) ?? throw new InvalidDataException("Sealed item PVF is missing");
					rule = PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire);
					if ((object)request == null || !(rule.Type == "[upgradable legacy]"))
					{
						ValidateUse(connection, character, pvfContentRecord, rule);
						pvfRandomBoxTable = null;
						box = null;
						material = null;
						if ((object)request != null || (object)notebook != null)
						{
							pvfRandomBoxTable = PvfRandomBoxTable.Read(pvfContentRecord);
							readOnlyList2 = pvfRandomBoxTable.Costs.Select(((uint Item, uint Count) c) => (Item: c.Item, c.Count * (uint)count)).ToArray();
							ushort? num2 = pvfRandomBoxTable.Event;
							if (num2.HasValue)
							{
								ushort valueOrDefault2 = num2.GetValueOrDefault();
								if (!Events.Contains(valueOrDefault2))
								{
									throw new InvalidDataException("Item activity is not enabled");
								}
							}
							if (pvfRandomBoxTable.Reward.Candidates.Any((PvfBoosterTable.Candidate c) => (object)delivery.Stackable(c.Item) == null))
							{
								throw new InvalidDataException("C27 reward requires a different item projection");
							}
							if ((object)notebook != null)
							{
								if (Cn110SealedItemUse.WithoutKey(notebook, source, readOnlyList2)) goto IL_0743;
								material = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)notebook.MaterialSlot));
								if ((object)material != null && material.Instance != source.Instance && readOnlyList2.Count == 2)
								{
									uint? item = notebook.Item;
									if (item.HasValue)
									{
										uint valueOrDefault3 = item.GetValueOrDefault();
										if (valueOrDefault3 != source.Item)
										{
											goto IL_06cd;
										}
									}
									item = notebook.Material;
									if (item.HasValue)
									{
										uint valueOrDefault4 = item.GetValueOrDefault();
										if (valueOrDefault4 != material.Item)
										{
											goto IL_06cd;
										}
									}
									if (readOnlyList2.Any(((uint Item, uint Count) c) => c.Item == material.Item) && !readOnlyList2.Any(((uint Item, uint Count) c) => BinaryPrimitives.ReadUInt32LittleEndian(((c.Item == source.Item) ? source : material).State.AsSpan(6)) < c.Count))
									{
										goto IL_0743;
									}
								}
								goto IL_06cd;
							}
						}
						else
						{
							if (rule.Type != "[new lucky box]" || danjin == null || !Events.Contains<ushort>(2636))
							{
								throw new InvalidDataException("Danjin jar activity/catalog unavailable");
							}
							box = danjin.Require(rule.Type);
							readOnlyList2 = new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((source.Item, request2.Count));
						}
						goto IL_0743;
					}
					LotteryOpening lotteryOpening = OpenLottery(connection, owner, character, key, array, request, source, pvfContentRecord, rule, readOnlyList);
					array2 = lotteryOpening.Result.Response;
					log.Write(ProtocolLogLevel.Info, "ITEM", $"Lottery opened item={source.Item} reward={lotteryOpening.Reward}x{lotteryOpening.Count} replay={lotteryOpening.Result.Replayed}", connection.ConnectionId);
				}
				goto end_IL_028f;
			}
			IL_0743:
			Cn115ItemExchange cn115ItemExchange = new Cn115ItemExchange(readOnlyList, source, readOnlyList2, material?.Instance);
			InventoryItemRecord[] stored = cn115ItemExchange.AfterCosts();
			PvfBoosterTable.Candidate[][] source2 = (((object)pvfRandomBoxTable == null) ? new PvfBoosterTable.Candidate[2][]
			{
				box.Goods.Candidates,
				box.Grades.SelectMany((PvfDanjinCatalog.Grade g) => g.Items.Candidates).ToArray()
			} : new PvfBoosterTable.Candidate[1][] { pvfRandomBoxTable.Reward.Candidates });
			if (opcode != 2040 && !Cn115SealedItemCapacity.Fits(delivery, options, stored, source2.Select((PvfBoosterTable.Candidate[] g) => g.Where((PvfBoosterTable.Candidate c) => (object)premiumCatalog?.Find(c.Item) == null).ToArray()).ToArray(), count, inventory.AvatarLastSlot(character)))
			{
				throw new InvalidDataException("No room for possible sealed-item rewards");
			}
			List<(uint, uint)> list = new List<(uint, uint)>();
			List<DanjinJarCn115.Outcome> list2 = new List<DanjinJarCn115.Outcome>();
			if ((object)pvfRandomBoxTable != null)
			{
				for (int num3 = 0; num3 < count; num3++)
				{
					PvfBoosterTable.Candidate candidate = PvfBoosterTable.Pick(pvfRandomBoxTable.Reward, random(pvfRandomBoxTable.Reward.Candidates.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
					list.Add((candidate.Item, candidate.Quantity));
				}
			}
			else
			{
				for (int num4 = 0; num4 < count; num4++)
				{
					DanjinJarCn115.Outcome outcome = box.Draw(random);
					list2.Add(outcome);
					list.Add((outcome.ItemA, outcome.QuantityA));
					list.Add((outcome.ItemB, outcome.QuantityB));
				}
			}
			PremiumGrant[] array3 = (from g in list.Where(((uint Item, uint Count) r) => (object)premiumCatalog?.Find(r.Item) != null).Select(((uint Item, uint Count) r) => premiumCatalog.Find(r.Item) with
				{
					Seconds = checked(premiumCatalog.Find(r.Item).Seconds * r.Count)
				})
				group g by g.Type into g
				select new PremiumGrant(g.Key, g.Sum((PremiumGrant v) => v.Seconds))).ToArray();
			if (array3.Length != 0 && premiums == null)
			{
				throw new InvalidDataException("Missing premium runtime");
			}
			var rolledItems = list.Where(((uint Item, uint Count) r) => premiumCatalog?.Find(r.Item) == null).ToArray();
			int avatarLastSlot = inventory.AvatarLastSlot(character);
			SpecialDungeonMail? overflow = null;
			Cn115StackGrantPlanner.Plan plan = delivery.Plan(stored, rolledItems, avatarLastSlot: avatarLastSlot)
				?? (opcode == 2040 && LotteryRewards != null
					? Cn110SealedItemUse.AllocateJar(LotteryRewards, stored, rolledItems, character, avatarLastSlot, key, out overflow)
					: throw new InvalidDataException("Sealed-item reward inventory full"));
			(InventoryConsumption, InventoryConsumption[], InventoryStackUpdate[]) tuple = cn115ItemExchange.Resolve(source, plan);
			if ((object)request != null)
			{
				(uint Item, uint Count) reward = list.Single();
				byte[][] array4 = (from i in plan.NewItems
					where i.Item == reward.Item
					select i.State).Concat(from u in plan.Updates
					where u.Before.Item == reward.Item
					select u.After).ToArray();
				if (array4.Length != 1)
				{
					throw new InvalidDataException("C27 requires one reward slot");
				}
				array2 = RandomBoxCn115.Success(slot, array4[0], reward.Count);
			}
			else if ((object)notebook != null)
			{
				byte[][] rewardCores = plan.NewItems.Select((CashShopDelivery i) => i.State).Concat(plan.Updates.Select((InventoryStackUpdate u) =>
				{
					byte[] array6 = u.After.ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(array6.AsSpan(6), BinaryPrimitives.ReadUInt32LittleEndian(u.After.AsSpan(6)) - BinaryPrimitives.ReadUInt32LittleEndian(u.Before.State.AsSpan(6)));
					return array6;
				})).ToArray();
				array2 = SealingRemovalCn115.Success(opcode, notebook, rewardCores, options.NotebookResultFlag, options.NotebookBatchTail);
			}
			else
			{
				array2 = DanjinJarCn115.Success(request2.Mode, list2, options.DanjinResultTail);
			}
			inventory.BuildBags(connection, character);
			long num5 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
			object obj;
			if (rule.CooldownMilliseconds != 0)
			{
				int? cooldownGroup = rule.CooldownGroup;
				string key2;
				if (cooldownGroup.HasValue)
				{
					int valueOrDefault5 = cooldownGroup.GetValueOrDefault();
					key2 = $"group:{valueOrDefault5}";
				}
				else
				{
					key2 = $"item:{source.Item}";
				}
				obj = new InventoryUseCooldown(key2, num5, checked(num5 + rule.CooldownMilliseconds));
			}
			else
			{
				obj = null;
			}
			InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
			if (!connection.Session.Owns(owner)) return;
			InventoryUseResult inventoryUseResult2 = store.UseOnce(account, valueOrDefault, key, array, source, tuple.Item1.Remaining, Array.Empty<InventoryGrant>(), array2, tuple.Item3, cooldown, array3, num5 / 1000, tuple.Item2, mail: overflow, fullDeliveries: plan.NewItems) ?? throw new InvalidDataException("Sealed-item inventory or cooldown changed before commit");
			array2 = inventoryUseResult2.Response;
			log.Write(ProtocolLogLevel.Info, "ITEM", $"Sealed item opened opcode={opcode} item={source.Item} count={count} rewards={list.Count} replay={inventoryUseResult2.Replayed}", connection.ConnectionId);
			goto end_IL_028f;
			IL_06cd:
			throw new InvalidDataException("Notebook source/material slot or count mismatch");
			end_IL_028f:;
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is OverflowException || ex is ArgumentException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM", "Sealed item not consumed: " + ex.Message, connection.ConnectionId);
			byte[] array5;
			if (opcode == 27)
			{
				array5 = RandomBoxCn115.Failure(options.RandomBoxFailureCode);
			}
			else
			{
				num = opcode;
				bool flag2 = ((num == 208 || num == 1122) ? true : false);
				array5 = (flag2 ? SealingRemovalCn115.Failure(options.RandomBoxFailureCode) : DanjinJarCn115.Failure(options.RandomBoxFailureCode));
			}
			array2 = array5;
		}
		if (!connection.Session.Owns(owner)) return;
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Transform(array2, decrypt: false)), "CN115 sealed-item result", ct);
		if (!connection.Session.Owns(owner)) return;
		if (before == null || !await Cn110SealedItemUse.SendChangesAsync(connection, owner, before, Snapshot(), ct))
		{
			if (!connection.Session.Owns(owner)) return;
			await inventory.SendBagsAsync(connection, character, ct);
		}
		if (premiums != null && connection.Session.Owns(owner))
		{
			await premiums.SendAsync(connection, account, ct);
		}
		byte[] Transform(ReadOnlySpan<byte> bytes, bool decrypt)
		{
			return Cn115PacketCipher.Transform(keys, opcode, bytes, !decrypt);
		}
	}

	public void ActivateStoredContracts(CharacterRecord character)
	{
		if (danjin == null || premiumCatalog == null || premiums == null)
		{
			return;
		}
		PvfDanjinCatalog.Box box = danjin.Require("[new lucky box]");
		HashSet<uint> ids = (from c in box.Goods.Candidates.Concat(box.Grades.SelectMany((PvfDanjinCatalog.Grade g) => g.Items.Candidates))
			select c.Item into i
			where (object)premiumCatalog.Find(i) != null
			select i).ToHashSet();
		foreach (InventoryItemRecord item in from i in inventory.Items(character)
			where i.Address.Space == 0 && ids.Contains(i.Item)
			select i)
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
			if (num != 0)
			{
				PremiumGrant premiumGrant = premiumCatalog.Find(item.Item);
				byte[] requestIdentity = item.State.ToArray();
				if ((object)store.UseOnce(character.AccountId, character.Id, $"jar-contract-v1:{item.Instance}", requestIdentity, item, null, Array.Empty<InventoryGrant>(), new byte[1] { 1 }, null, null, new _003C_003Ez__ReadOnlySingleElementList<PremiumGrant>(premiumGrant with
				{
					Seconds = checked(premiumGrant.Seconds * num)
				}), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, 0) == null)
				{
					throw new InvalidOperationException("Stored contract changed during activation");
				}
				log.Write(ProtocolLogLevel.Info, "ITEM", $"Activated stored jar contract item={item.Item} count={num}");
			}
		}
	}

	private LotteryOpening OpenLottery(GameConnectionState connection, LogicalSession.IdentityStamp owner, CharacterRecord character, string key, byte[] request, RandomBoxCn115.Request classic, InventoryItemRecord source, PvfContentRecord script, PvfConsumableRules.Rule rules, IReadOnlyList<InventoryItemRecord> stored)
	{
		if (classic.Mode != 0 || classic.Context != 0)
		{
			throw new InvalidDataException("Lottery choice request is not modelled");
		}
		string text = rules.UnhandledSections.FirstOrDefault((string s) => !PvfLotteryTable.Presentation.Contains(s));
		if (text != null)
		{
			throw new InvalidDataException("Lottery item has an unsupported PVF rule " + text);
		}
		ValidateRequirements(connection, character, script, rules);
		PvfLotteryTable table = PvfLotteryTable.Read(script);
		if (table.MinimumFame != 0 && inventory.Fame(character) < table.MinimumFame)
		{
			throw new InvalidDataException("Lottery fame requirement failed");
		}
		PvfContentRewardRecipe.Candidate[] candidates = table.Candidates;
		foreach (PvfContentRewardRecipe.Candidate candidate in candidates)
		{
			if (candidate.Item == 0)
			{
				throw new InvalidDataException("Gold lottery rewards are not modelled");
			}
			uint item = (uint)candidate.Item;
			string text2 = delivery.Reject(item);
			if (text2 != null)
			{
				throw new InvalidDataException("Undeliverable lottery reward: " + text2);
			}
			if (inventory.Rule(item) != null && candidate.Count != 1)
				throw new InvalidDataException("C27 cannot display multiple equipment instances");
			if (IsVirtual(item))
				Cn110VirtualLottery.Validate(script, delivery.Stackable(item)!);
			if (IsVirtual(item) && (candidate.Count != 1 || LotteryRewards?.CarrierPools == null))
				throw new InvalidDataException("C27 virtual lottery needs a verified pool and a single draw");
		}
		Cn115DevilContracts cn115DevilContracts = premiums?.DevilContracts;
		DevilContractUse devilContractUse = ((cn115DevilContracts != null && cn115DevilContracts.Catalog.DoubleJarItems.Contains(source.Item)) ? cn115DevilContracts.PlanUse(character.AccountId, character.Id, 1) : null);
		PvfContentRewardRecipe.Candidate[] array = (from _ in Enumerable.Range(0, ((object)devilContractUse == null) ? 1 : 2)
			select table.Pick(random(table.Candidates.Sum((PvfContentRewardRecipe.Candidate c) => c.Weight)))).ToArray();
		PvfContentRewardRecipe.Candidate candidate2 = array[0];
		uint reward = (uint)candidate2.Item;
		bool IsVirtual(uint id) => delivery.Stackable(id) is { } definition &&
			PvfStackableInventoryRules.Read(definition).Type == "[virtual]";
		PvfContentRewardRecipe.Selection[] array2 = array.Select((PvfContentRewardRecipe.Candidate p) => new PvfContentRewardRecipe.Selection((uint)p.Item, p.Count, (inventory.Rule((uint)p.Item) != null || IsVirtual((uint)p.Item)) ? table.Equipment : null)).ToArray();
		object obj = Cn110VirtualLottery.Resolve(LotteryRewards, array2, character, array2.Any(s => IsVirtual(s.Item)));
		if (obj == null)
		{
			if (!array2.All((PvfContentRewardRecipe.Selection s) => (object)s.Equipment == null))
			{
				throw new InvalidDataException("Lottery growth needs the PVF reward runtime");
			}
			obj = null;
		}
		Cn115ContentRewards.Draw[] array3 = (Cn115ContentRewards.Draw[])obj;
		// S27 contains one physical item core. A selected carrier must expand to one
		// actual item per draw; never serialize the carrier ID or grant it to the bag.
		uint displayCount = candidate2.Count;
		if (array2.Any(s => IsVirtual(s.Item)))
		{
			if (array3 == null || array3.Length != array2.Length)
				throw new InvalidDataException("Unsupported virtual lottery quantity");
			for (int i = 0; i < array2.Length; i++)
				if (IsVirtual(array2[i].Item) && (array3[i].Item.Item == 1 || IsVirtual(array3[i].Item.Item)))
					throw new InvalidDataException("Unsupported virtual lottery projection");
			reward = array3[0].Item.Item;
			displayCount = array3[0].Item.Quantity;
		}
		Dictionary<uint, long> dictionary = new Dictionary<uint, long>();
		if (table.GoldCost != 0)
		{
			dictionary[0u] = table.GoldCost;
		}
		foreach (var material in table.Materials)
		{
			uint item2 = material.Item;
			uint item3 = material.Count;
			dictionary[item2] = checked(dictionary.GetValueOrDefault(item2) + item3);
		}
		Cn115EquipmentCosts.Plan plan = new Cn115EquipmentCosts(store, delivery, options).Quote(character, stored.Where((InventoryItemRecord i) => i.Instance != source.Instance).ToArray(), dictionary);
		EquipmentMaterialConsumption equipmentMaterialConsumption = new EquipmentMaterialConsumption(source, 1u);
		EquipmentMaterialConsumption[] materials = plan.Materials;
		int num = 0;
		EquipmentMaterialConsumption[] array4 = new EquipmentMaterialConsumption[1 + materials.Length];
		array4[num] = equipmentMaterialConsumption;
		num++;
		ReadOnlySpan<EquipmentMaterialConsumption> readOnlySpan = new ReadOnlySpan<EquipmentMaterialConsumption>(materials);
		readOnlySpan.CopyTo(new Span<EquipmentMaterialConsumption>(array4).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		EquipmentMaterialConsumption[] array5 = array4;
		Dictionary<long, uint> spent = array5.ToDictionary((EquipmentMaterialConsumption m) => m.Item.Instance, (EquipmentMaterialConsumption m) => m.Count);
		InventoryItemRecord[] stored2 = stored.Where((InventoryItemRecord i) => !spent.TryGetValue(i.Instance, out var value) || value < BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6))).ToArray();
		Cn115StackGrantPlanner.Plan plan2 = ((array3 == null) ? delivery.Plan(stored2, array.Select((PvfContentRewardRecipe.Candidate p) => ((uint)p.Item, Count: p.Count)).ToArray(), avatarLastSlot: inventory.AvatarLastSlot(character)) : delivery.Plan(stored2, array3.Select((Cn115ContentRewards.Draw d) => (Item: d.Item.Item, Quantity: d.Item.Quantity)).ToArray(), null, array3.Select((Cn115ContentRewards.Draw d) => d.Item).ToArray(), avatarLastSlot: inventory.AvatarLastSlot(character))) ?? throw new InvalidDataException("Lottery reward inventory full");
		if (plan2.Updates.Any((InventoryStackUpdate u) => spent.ContainsKey(u.Before.Instance)))
		{
			throw new InvalidDataException("Lottery reward overlaps its cost");
		}
		byte[][] array6 = (from i in plan2.NewItems
			where i.Item == reward
			select i.State).Concat(from u in plan2.Updates
			where u.Before.Item == reward
			select u.After).ToArray();
		if (array6.Length == 0 || ((object)devilContractUse == null && array6.Length != 1))
		{
			throw new InvalidDataException("C27 requires a reward slot");
		}
		byte[] response = RandomBoxCn115.Success(classic.Slot, array6[0], displayCount, (object)inventory.Rule(reward) != null && inventory.Shape(reward) == TownEquipmentCn115.Shape.Avatar);
		inventory.BuildBags(connection, character);
		long num2 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		object obj2;
		if (rules.CooldownMilliseconds != 0)
		{
			int? cooldownGroup = rules.CooldownGroup;
			string key2;
			if (cooldownGroup.HasValue)
			{
				int valueOrDefault = cooldownGroup.GetValueOrDefault();
				key2 = $"group:{valueOrDefault}";
			}
			else
			{
				key2 = $"item:{source.Item}";
			}
			obj2 = new InventoryUseCooldown(key2, num2, checked(num2 + rules.CooldownMilliseconds));
		}
		else
		{
			obj2 = null;
		}
		InventoryUseCooldown inventoryUseCooldown = (InventoryUseCooldown)obj2;
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		uint gold = plan.Gold;
		uint goldCost = plan.GoldCost;
		EquipmentSharedConsumption[] shared = plan.Shared;
		InventoryUseCooldown cooldown = inventoryUseCooldown;
		IReadOnlyList<CashShopDelivery> newItems = plan2.NewItems;
		IReadOnlyList<EquipmentReplacement> replacements = plan2.Updates.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After)).ToArray();
		DevilContractUse devilUse = devilContractUse;
		if (!connection.Session.Owns(owner)) throw new InvalidDataException("Lottery selection changed before commit");
		return new LotteryOpening(sqliteInventoryStore.EnhanceOnce(accountId, id, key, request, null, null, array5, gold, goldCost, shared, response, null, cooldown, newItems, replacements, null, null, null, null, null, null, null, returnDestroyedFusion: false, devilUse,
			titleLotterySource: connection.QuestAdventure?.Profile.IsPractice != true && inventory.TitleUseItems?.Contains(source.Item) == true ? source.Instance : null) ?? throw new InvalidDataException("Lottery inventory, gold or cooldown changed before commit"), reward, displayCount);
	}

	private void ValidateUse(GameConnectionState connection, CharacterRecord character, PvfContentRecord script, PvfConsumableRules.Rule rules)
	{
		if (rules.UnhandledSections.Any((string s) =>
		{
			bool flag;
			switch (s)
			{
			case "[action type]":
			case "[lucky item list]":
			case "[RANDOMBOX]":
			case "[int data]":
			case "[sealing removal item]":
			case "[action usable place]":
			case "[usable event]":
			case "[icon marks]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			return !flag;
		}))
		{
			throw new InvalidDataException("Sealed item has an additional unsupported PVF rule");
		}
		ValidateRequirements(connection, character, script, rules);
	}

	private void ValidateRequirements(GameConnectionState connection, CharacterRecord character, PvfContentRecord script, PvfConsumableRules.Rule rules)
	{
		if (character.Level >= rules.MinimumLevel)
		{
			if (!inventory.ItemsNeverExpire)
			{
				DateTime? expirationLocal = rules.ExpirationLocal;
				if (expirationLocal.HasValue)
				{
					DateTime valueOrDefault = expirationLocal.GetValueOrDefault();
					if (DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime >= valueOrDefault)
					{
						goto IL_009c;
					}
				}
			}
			if (rules.Jobs.Length == 0 || rules.Jobs.Contains("[all]") || rules.Jobs.Contains(inventory.JobToken(character)))
			{
				if (script.Sections.TryGetProperty("[action usable place]", out var value))
				{
					string place = ((connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent)) ? "[dungeon]" : "[village]");
					if (!value.EnumerateArray().SelectMany((JsonElement g) => g.EnumerateArray()).Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == place))
					{
						throw new InvalidDataException("Sealed item cannot be opened here");
					}
				}
				return;
			}
		}
		goto IL_009c;
		IL_009c:
		throw new InvalidDataException("Sealed-item level, job or expiry condition failed");
	}
}
