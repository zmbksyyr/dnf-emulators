using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EmblemUpgrade(SqliteInventoryStore store, SqliteEmblemUpgradeStore progress, Cn115ShopInventory delivery, PvfEmblemUpgradeCatalog catalog, Cn115BootstrapOptions options, Func<int, int, int>? random = null)
{
	public Func<long, int>? GuildEmblemBonusPercent { get; set; }
	private int Roll(int min, int max)
	{
		int num = (random ?? new Func<int, int, int>(RandomNumberGenerator.GetInt32))(min, max);
		if (num < min || num >= max)
		{
			throw new InvalidDataException("Invalid emblem upgrade roll");
		}
		return num;
	}

	public InventoryUseResult Execute(CharacterRecord character, string key, byte[] identity)
	{
		EmblemUpgradeCn115.Request request = EmblemUpgradeCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		IReadOnlyList<InventoryItemRecord> rows = store.ListWithAccountCommonItems(character.AccountId, character.Id);
		InventoryItemRecord first = Emblem(request.Slot, request.Item);
		(PvfEmblemUpgradeCatalog.Group Group, int Grade) group = catalog.Find(first.Item) ?? throw new InvalidDataException("Emblem absent from current upgrade groups");
		PvfEmblemUpgradeCatalog.Upgrade upgrade = ((request.Mode == 0) ? catalog.Normal : catalog.Special).SingleOrDefault((PvfEmblemUpgradeCatalog.Upgrade r) => r.Grade == group.Grade) ?? throw new InvalidDataException("Unsupported emblem upgrade grade");
		InventoryItemRecord inventoryItemRecord = ((request.Mode == 1) ? Emblem(request.SecondSlot, request.SecondItem) : null);
		if ((object)inventoryItemRecord != null)
		{
			(PvfEmblemUpgradeCatalog.Group, int)? tuple = catalog.Find(inventoryItemRecord.Item);
			if (tuple.HasValue)
			{
				(PvfEmblemUpgradeCatalog.Group, int) valueOrDefault = tuple.GetValueOrDefault();
				if (valueOrDefault.Item1.Index == group.Group.Index && valueOrDefault.Item2 == group.Grade)
				{
					goto IL_016e;
				}
			}
			throw new InvalidDataException("Special upgrade requires two emblems in the same current PVF group and grade");
		}
		goto IL_016e;
		IL_016e:
		PvfEmblemUpgradeCatalog.Material material;
		if (request.Material != upgrade.Cost.Item)
		{
			PvfEmblemUpgradeCatalog.Material replacement = upgrade.Replacement;
			if ((object)replacement == null || request.Material != replacement.Item)
			{
				throw new InvalidDataException("Material is not a current upgrade payment option");
			}
			material = replacement;
		}
		else
		{
			material = upgrade.Cost;
		}
		PvfEmblemUpgradeCatalog.Material material2 = material;
		PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(delivery.Stackable(material2.Item) ?? throw new InvalidDataException("Missing upgrade material"));
		InventoryItemRecord inventoryItemRecord2 = Owned((byte)(rule.AccountInventory ? 44 : (rule.AccountCommon ? 45 : 0)), request.MaterialSlot, material2.Item);
		if (!Cn115MaterialInventory.CanConsume(inventoryItemRecord2, rule) || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(6)) < material2.Count)
		{
			throw new InvalidDataException("Insufficient selected emblem upgrade material");
		}
		Dictionary<long, (InventoryItemRecord, uint)> dictionary = new Dictionary<long, (InventoryItemRecord, uint)> { 
		{
			first.Instance,
			(first, 1u)
		} };
		if ((object)inventoryItemRecord != null)
		{
			dictionary[inventoryItemRecord.Instance] = (inventoryItemRecord, dictionary.GetValueOrDefault(inventoryItemRecord.Instance).Item2 + 1);
		}
		if (dictionary.Values.Any(((InventoryItemRecord Item, uint Count) c) => BinaryPrimitives.ReadUInt32LittleEndian(c.Item.State.AsSpan(6)) < c.Count))
		{
			throw new InvalidDataException("Insufficient emblem units");
		}
		PvfEmblemUpgradeCatalog.Guarantee? guarantee = catalog.Guarantees.SingleOrDefault((PvfEmblemUpgradeCatalog.Guarantee g) => g.Grade == group.Grade);
		if (request.Mode == 0 && guarantee == null)
		{
			throw new InvalidDataException("Missing current guarantee rule");
		}
		int valueOrDefault2 = progress.Read(character.AccountId, character.Id).GetValueOrDefault(group.Grade);
		int num = group.Grade;
		if (request.Mode == 0 && valueOrDefault2 >= 100)
		{
			num = guarantee.NextGrade;
		}
		else
		{
			int num2 = Roll(0, 10000);
			int guildBonusWeight = Math.Clamp((GuildEmblemBonusPercent?.Invoke(character.Id) ?? 0) * 100, 0, 5000);
			PvfEmblemUpgradeCatalog.Chance[] results = upgrade.Results;
			if (guildBonusWeight > 0 && results.Any(c => c.Grade > group.Grade) && results.Any(c => c.Grade <= group.Grade))
			{
				int nonUpTotal = results.Where(c => c.Grade <= group.Grade).Sum(c => c.Weight);
				int shift = Math.Min(guildBonusWeight, nonUpTotal);
				int remainTake = shift;
				int remainGive = shift;
				foreach (PvfEmblemUpgradeCatalog.Chance chance in results)
				{
					int w = chance.Weight;
					if (chance.Grade <= group.Grade && remainTake > 0)
					{
						int take = Math.Min(w, remainTake);
						w -= take;
						remainTake -= take;
					}
					else if (chance.Grade > group.Grade && remainGive > 0)
					{
						w += remainGive;
						remainGive = 0;
					}
					if (num2 < w)
					{
						num = chance.Grade;
						break;
					}
					num2 -= w;
				}
			}
			else
			{
				foreach (PvfEmblemUpgradeCatalog.Chance chance in results)
				{
					if (num2 < chance.Weight)
					{
						num = chance.Grade;
						break;
					}
					num2 -= chance.Weight;
				}
			}
		}
		bool flag = num > group.Grade;
		if (request.Mode == 1 && !flag)
		{
			throw new InvalidDataException("Unsupported special non-upgrade outcome");
		}
		if (num < group.Grade)
		{
			throw new InvalidDataException("Unsupported downgrade table");
		}
		uint num4 = first.Item;
		if (flag)
		{
			if (!group.Group.Grades.TryGetValue(num, out uint[] value) || value.Length == 0)
			{
				throw new InvalidDataException("Missing current result pool");
			}
			num4 = value[0];
		}
		EmblemUpgradeProgressChange emblemUpgradeProgressChange = ((request.Mode == 0) ? new EmblemUpgradeProgressChange(group.Grade, valueOrDefault2, (!flag) ? Math.Min(100, checked(valueOrDefault2 + Roll(guarantee.Points[0], guarantee.Points[1] + 1))) : 0) : null);
		List<EquipmentReplacement> list = new List<EquipmentReplacement>();
		foreach (var value2 in dictionary.Values)
		{
			uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(value2.Item1.State.AsSpan(6));
			byte[] array = value2.Item1.State.ToArray();
			if (flag || request.Mode == 1)
			{
				if (num5 == value2.Item2)
				{
					array = null;
				}
				else
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num5 - value2.Item2);
				}
			}
			list.Add(new EquipmentReplacement(value2.Item1, array));
		}
		Dictionary<long, EquipmentReplacement> consumed = list.ToDictionary((EquipmentReplacement r) => r.Before.Instance);
		InventoryItemRecord[] stored = rows.Where((InventoryItemRecord i) => !consumed.ContainsKey(i.Instance)).Concat(from r in list
			where r.After != null
			select r.Before with
			{
				State = r.After
			}).ToArray();
		Cn115StackGrantPlanner.Plan plan = (flag ? (delivery.Plan(stored, new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num4, 1u))) ?? throw new InvalidDataException("Upgrade reward inventory full")) : new Cn115StackGrantPlanner.Plan(Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>()));
		list.AddRange(plan.Updates.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After)));
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		InventoryItemRecord target = first;
		byte[]? after = list.Single((EquipmentReplacement r) => r.Before.Instance == first.Instance).After;
		_003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption> materials = new _003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(inventoryItemRecord2, material2.Count));
		uint expectedGold = checked((uint)store.Gold(character.AccountId, character.Id));
		EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
		byte[] response = EmblemUpgradeCn115.Success(flag, num4);
		IReadOnlyList<CashShopDelivery> newItems = plan.NewItems;
		IReadOnlyList<EquipmentReplacement> replacements = list.Where((EquipmentReplacement r) => r.Before.Instance != first.Instance).ToArray();
		EmblemUpgradeProgressChange emblemProgress = emblemUpgradeProgressChange;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, target, after, materials, expectedGold, 0u, shared, response, null, null, newItems, replacements, null, null, null, null, null, emblemProgress) ?? throw new InvalidDataException("Upgrade inventory or guarantee changed before commit");
		InventoryItemRecord Emblem(uint slot, uint item)
		{
			if ((long)slot < 289L || slot > options.ShopEmblemLastSlot)
			{
				throw new InvalidDataException("Invalid emblem compartment");
			}
			InventoryItemRecord result = Owned(0, slot, item);
			if (PvfStackableInventoryRules.Read(delivery.Stackable(item)).Type != "[avatar emblem]")
			{
				throw new InvalidDataException("Not an emblem");
			}
			return result;
		}
		InventoryItemRecord Owned(byte space, uint slot, uint item)
		{
			InventoryItemRecord inventoryItemRecord3 = rows.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(space, checked((short)slot)) && i.Item == item) ?? throw new InvalidDataException("Emblem upgrade item is not owned at the requested address");
			int num6;
			if (inventoryItemRecord3.State.Length == 212 && inventoryItemRecord3.Sockets.Length == 0 && inventoryItemRecord3.Auxiliary.Length == 0)
			{
				byte[] fusion = inventoryItemRecord3.Fusion;
				if (fusion == null || fusion.Length <= 0)
				{
					num6 = ((BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord3.State.AsSpan(2)) != item) ? 1 : 0);
					goto IL_009a;
				}
			}
			num6 = 1;
			goto IL_009a;
			IL_009a:
			bool flag2 = (byte)num6 != 0;
			if (!flag2)
			{
				uint num7 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord3.State.AsSpan(6));
				bool flag3 = ((num7 > int.MaxValue || num7 == 0) ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				throw new InvalidDataException("Invalid emblem upgrade instance");
			}
			PvfStackableInventoryRules.Rule rule2 = PvfStackableInventoryRules.Read(delivery.Stackable(item) ?? throw new InvalidDataException("Missing emblem upgrade PVF"));
			if (Cn115ItemExpiration.IsExpired(inventoryItemRecord3.State, rule2.ExpirationLocal, DateTimeOffset.UtcNow, options.LocalPermanentItems))
			{
				throw new InvalidDataException("Expired emblem upgrade instance");
			}
			return inventoryItemRecord3;
		}
	}

	public Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		IReadOnlyDictionary<int, int> values = progress.Read(character.AccountId, character.Id);
		byte[] array = EmblemUpgradeCn115.Progress(catalog.Guarantees.Select((PvfEmblemUpgradeCatalog.Guarantee g) => ((uint)g.Grade, (uint)values.GetValueOrDefault(g.Grade))).ToArray());
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2909, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 2909, array, encrypt: true)), "CN115 emblem upgrade guarantee snapshot", ct);
	}
}
