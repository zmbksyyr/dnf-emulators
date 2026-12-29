using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110VirtualItemRemediation
{
	public static bool IsVirtualSmartDrop(PvfContentRecord? record)
	{
		if (record == null)
		{
			return false;
		}
		try
		{
			if (PvfStackableInventoryRules.Read(record).Type != "[virtual]")
			{
				return false;
			}
		}
		catch (InvalidDataException)
		{
			return false;
		}
		JsonElement value;
		return record.Sections.TryGetProperty("[smart drop group id]", out value);
	}

	public static bool IsWorldMapRewardPreview(PvfContentRecord? record)
	{
		if (record == null)
		{
			return false;
		}
		try
		{
			if (PvfStackableInventoryRules.Read(record).Type != "[etc]")
			{
				return false;
			}
		}
		catch (InvalidDataException)
		{
			return false;
		}
		if (!record.Sections.TryGetProperty("[icon]", out var value) || value.ValueKind != JsonValueKind.Array)
		{
			return false;
		}
		foreach (JsonElement item in value.EnumerateArray())
		{
			if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() >= 1 && item[0].ValueKind == JsonValueKind.String)
			{
				string text = item[0].GetString();
				if (text != null && text.Replace('\\', '/').Contains("worldmap/rewardbutton.img", StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
		}
		return false;
	}

	public static void RemediateStoredItems(CharacterRecord character, SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115ContentRewards? rewards, IProtocolLog log, TimeProvider? clock = null)
	{
		TimeProvider timeProvider = clock ?? TimeProvider.System;
		InventoryItemRecord[] array = (from i in inventory.Items(character)
			where i.Address.Space == 0
			select i).ToArray();
		foreach (InventoryItemRecord item in array)
		{
			PvfContentRecord pvfContentRecord = delivery.Stackable(item.Item);
			if (pvfContentRecord == null)
			{
				continue;
			}
			if (IsWorldMapRewardPreview(pvfContentRecord))
			{
				try
				{
					uint value = ((item.State.Length >= 10) ? BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) : 0u);
					string key = $"remediate-ui-preview-v1:{item.Instance}";
					byte[] requestIdentity = item.State.ToArray();
					if (store.UseOnce(character.AccountId, character.Id, key, requestIdentity, item, null, Array.Empty<InventoryGrant>(), new byte[1] { 1 }, null, null, null, 0L, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, 0, null, null, null, 0) != null)
					{
						log.Write(ProtocolLogLevel.Info, "ITEM", $"Remediated worldmap UI preview item={item.Item} qty={value} char={character.Id}");
					}
				}
				catch (Exception ex)
				{
					log.Write(ProtocolLogLevel.Warn, "ITEM", $"Failed to remediate UI preview item={item.Item} inst={item.Instance} char={character.Id}: {ex.Message}");
				}
			}
			else
			{
				if (!IsVirtualSmartDrop(pvfContentRecord) || rewards?.CarrierPools == null)
				{
					continue;
				}
				try
				{
					uint num2 = ((item.State.Length >= 10) ? BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) : 0u);
					if (num2 == 0)
					{
						continue;
					}
					uint num3 = Math.Min(num2, 1024u);
					Cn115ContentRewards.Draw[] frozen = rewards.ResolveSelections(new _003C_003Ez__ReadOnlySingleElementList<PvfContentRewardRecipe.Selection>(new PvfContentRewardRecipe.Selection(item.Item, num3, null)), "remediate-virtual", Random.Shared, character);
					InventoryItemRecord[] stored = (from i in inventory.Items(character)
						where i.Instance != item.Instance
						select i).ToArray();
					Cn115ContentRewards.Delivery delivery2 = rewards.AllocateWithMail(stored, frozen, inventory.AvatarLastSlot(character));
					if (delivery2 == null)
					{
						log.Write(ProtocolLogLevel.Warn, "ITEM", $"Skipped virtual remediation (bag+mail full) item={item.Item} qty={num2} char={character.Id}");
						continue;
					}
					long num4 = timeProvider.GetUtcNow().ToUnixTimeSeconds();
					string text = $"remediate-virtual-v1:{item.Instance}";
					SpecialDungeonMail mail = ((delivery2.Mail.Length != 0) ? new SpecialDungeonMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16)), "虚拟礼盒自动开封补发", num4, num4 + 2592000, delivery2.Mail) : null);
					byte[] array2 = null;
					if (num2 > num3)
					{
						array2 = item.State.ToArray();
						BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), num2 - num3);
					}
					byte[] requestIdentity2 = item.State.ToArray();
					if (store.UseOnce(character.AccountId, character.Id, text, requestIdentity2, item, array2, Array.Empty<InventoryGrant>(), new byte[1] { 1 }, delivery2.Direct.Inventory.Updates, null, null, num4, null, null, null, null, null, null, mail, delivery2.Direct.Inventory.NewItems, null, null, null, null, null, null, null, null, 0, null, null, null, 0) != null)
					{
						log.Write(ProtocolLogLevel.Info, "ITEM", $"Remediated virtual item={item.Item} qty={num3} direct={delivery2.Direct.Inventory.NewItems.Length} mail={delivery2.Mail.Length} char={character.Id}");
					}
				}
				catch (Exception ex2)
				{
					log.Write(ProtocolLogLevel.Warn, "ITEM", $"Failed to remediate virtual item={item.Item} inst={item.Instance} char={character.Id}: {ex2.Message}");
				}
			}
		}
	}
}
