using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Mail(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, PvfContentStore? equipmentContent = null, PvfContentStore? stackableContent = null, PvfAmplificationCatalog? amplification = null, PvfForgingCatalog? forging = null)
{
	public const int DeliveryLifetimeSeconds = 2592000;

	public Lazy<Cn115GmWeiyang>? Weiyang { get; init; }

	public bool HasAmplification => amplification != null;

	public int AmplificationMinimumLevel => amplification?.MinimumEquipmentLevel ?? 0;

	public IReadOnlyList<(byte Option, string Name)> AmplificationOptions => amplification?.SelectableOptions ?? Array.Empty<(byte, string)>();

	public bool HasForging => forging != null;

	public int ForgingMaximum => forging?.Maximum ?? 0;

	public object CustomOptions(uint item)
	{
		ushort[][] array = PvfEquipmentOptions.Default.Choices(item);
		return new
		{
			Required = (array.Length == 4),
			Slots = array.Select((ushort[] pool) => pool.Select((ushort id) => new
			{
				Id = id,
				Label = PvfCustomOptionDescriptions.Label(id)
			}).ToArray()).ToArray()
		};
	}

	public object Search(string query)
	{
		return Enumerable.Select((equipmentContent?.SearchItems(query) ?? Array.Empty<(long, string)>()).Concat(stackableContent?.SearchItems(query) ?? Array.Empty<(long, string)>()).Take(80), ((long Id, string Name) i) => new { i.Id, i.Name }).ToArray();
	}

	public IReadOnlyList<GmCharacter> Characters()
	{
		return store.GmCharacters();
	}

	public IReadOnlyList<StoredMail> List(long account, long character)
	{
		return store.Mail(account, character);
	}

	public bool Cancel(long account, long character, long id)
	{
		return store.CancelMail(account, character, id);
	}

	public async Task NotifyAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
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
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		if (frame.Length >= 13 && frame.Span[0] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) == 120)
		{
			connection.MailReady = true;
		}
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		if (!connection.MailReady || now < connection.MailPollAt)
		{
			return;
		}
		connection.MailPollAt = now + 2;
		long[] array = (from m in List(valueOrDefault, valueOrDefault2)
			where m.Status == 0 && m.ExpiresAt > now
			select m.Id).ToArray();
		string signature = string.Join(',', array);
		if (!(connection.MailSnapshot == signature))
		{
			if (array.Length == 0 && connection.MailSnapshot == null)
			{
				connection.MailSnapshot = signature;
				return;
			}
			byte[] array2 = new byte[8];
			BinaryPrimitives.WriteUInt16LittleEndian(array2, checked((ushort)array.Length));
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 99, Cn115PacketCipher.Transform(cn115KeyMaterial, 99, array2, encrypt: true)), "CN115 mail alarm", ct);
			connection.MailSnapshot = signature;
		}
	}

	public bool Send(long account, long character, Guid requestId, IReadOnlyList<GmMailItem> items)
	{
		int count = items.Count;
		bool flag = ((count < 1 || count > 100) ? true : false);
		if (flag || items.Any(delegate(GmMailItem i)
		{
			uint count2 = i.Count;
			return ((count2 < 1 || count2 > 1000000) ? true : false) || i.Item == 1;
		}))
		{
			throw new InvalidDataException("Use 1-100 inventory items; gold is not an inventory attachment");
		}
		List<MailAttachment> list = new List<MailAttachment>();
		foreach (GmMailItem item2 in items)
		{
			bool flag2 = (object)inventory.Rule(item2.Item) != null;
			if (item2.CustomOptionIds != null && (!flag2 || !PvfEquipmentOptions.Default.IsCustom(item2.Item)))
			{
				throw new InvalidDataException("Only current-PVF custom equipment accepts selected options");
			}
			(byte, byte, ushort)? tuple = Enhancement(item2, flag2);
			if (item2.Forging != 0)
			{
				if (flag2 && forging != null)
				{
					PvfContentRecord pvfContentRecord = equipmentContent?.FindEquipment(item2.Item);
					if ((object)pvfContentRecord != null)
					{
						forging.RequireWeapon(pvfContentRecord, item2.Forging);
						goto IL_010f;
					}
				}
				throw new InvalidDataException("Forging granting requires equipment and the current PVF forging catalog");
			}
			goto IL_010f;
			IL_010f:
			Cn115ShopInventory cn115ShopInventory = delivery;
			InventoryItemRecord[] stored = Array.Empty<InventoryItemRecord>();
			global::_003C_003Ez__ReadOnlySingleElementList<(uint, uint)> rewards = new global::_003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((item2.Item, item2.Count));
			byte? avatarOption = item2.AvatarOption;
			object avatarOptions;
			if (avatarOption.HasValue)
			{
				byte valueOrDefault = avatarOption.GetValueOrDefault();
				avatarOptions = new Dictionary<uint, byte> { [item2.Item] = valueOrDefault };
			}
			else
			{
				avatarOptions = null;
			}
			CashShopDelivery[] newItems = (cn115ShopInventory.Plan(stored, rewards, (IReadOnlyDictionary<uint, byte>?)avatarOptions) ?? throw new InvalidDataException("Delivery exceeds per-item capacity")).NewItems;
			foreach (CashShopDelivery cashShopDelivery in newItems)
			{
				byte[] array;
				if (tuple.HasValue)
				{
					(byte, byte, ushort) valueOrDefault2 = tuple.GetValueOrDefault();
					array = EquipmentEnhancementCn115.Apply(cashShopDelivery.State, EquipmentEnhancementCn115.Read(cashShopDelivery.State)with
					{
						Reinforcement = valueOrDefault2.Item1,
						AmplifyType = valueOrDefault2.Item2,
						AmplifyValue = valueOrDefault2.Item3
					});
				}
				else
				{
					array = cashShopDelivery.State;
				}
				byte[] array2 = array;
				if (item2.Forging != 0)
				{
					array2 = EquipmentForgingCn115.Apply(array2, item2.Forging);
				}
				ushort[] customOptionIds = item2.CustomOptionIds;
				if (customOptionIds != null)
				{
					array2 = PvfEquipmentOptions.Default.Select(item2.Item, array2, customOptionIds);
				}
				list.Add(new MailAttachment(cashShopDelivery.Item, flag2 ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(6)), array2, cashShopDelivery.Sockets, cashShopDelivery.Auxiliary));
			}
		}
		long num = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		return store.QueueMail(account, character, requestId, "GM", list, num, num + 2592000);
	}

	private (byte Reinforce, byte AmplifyType, ushort AmplifyValue)? Enhancement(GmMailItem item, bool equipment)
	{
		if (item.Reinforce == 0 && item.AmplifyType == 0)
		{
			return null;
		}
		if (!equipment)
		{
			throw new InvalidDataException($"Item {item.Item} is not equipment; reinforcement and amplification do not apply");
		}
		if (item.Reinforce > 31)
		{
			throw new InvalidDataException("Reinforcement and amplification levels are 0-31");
		}
		if (item.AmplifyType == 0)
		{
			return (item.Reinforce, 0, 0);
		}
		if (amplification == null)
		{
			throw new InvalidDataException("Amplification granting needs the amplification catalog (amplificationCatalogPath)");
		}
		PvfContentRecord script = equipmentContent?.FindEquipment(item.Item) ?? throw new InvalidDataException($"Missing equipment script for {item.Item}; cannot check amplification rules");
		string rarity = amplification.RequireAmplifiable(script, item.AmplifyType);
		return (item.Reinforce, item.AmplifyType, amplification.InitialValue(item.AmplifyType, rarity));
	}

	public bool Claim(long account, long character, IReadOnlyList<long> ids, Action? ensureCurrentSelection = null)
	{
		return store.ClaimMail(account, character, ids, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), delegate(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<MailAttachment> attachments)
		{
			Cn115StackGrantPlanner.Plan plan = delivery.Plan(stored, attachments.Select((MailAttachment a) => (Item: a.Item, Quantity: a.Quantity)).ToArray(), null, attachments);
			return ((object)plan != null) ? new MailDeliveryPlan(plan.NewItems, plan.Updates) : null;
		}, ensureCurrentSelection);
	}

	public byte[] BuildList(long account, long character)
	{
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		StoredMail[] pending = List(account, character).Where(m => m.Status == 0 && m.ExpiresAt > now).ToArray();
		return Cn115MailListWire.Build(Enumerable.Select(pending, checked(delegate(StoredMail m)
		{
			if (m.Attachment.TokenAmount != 0)
			{
				if (!MailAttachment.IsValidToken(m.Attachment))
					throw new InvalidDataException("Invalid stored token mail");
				const uint regularTokenItem = 2681762;
				PvfContentRecord definition = stackableContent?.FindStackable(regularTokenItem)
					?? inventory.Stackable(regularTokenItem)
					?? throw new InvalidDataException("Current PVF is missing the regular-token mail item");
				if (PvfStackableInventoryRules.Read(definition).Type != "[material]")
					throw new InvalidDataException("Current PVF regular-token mail item has an unexpected type");
				byte[] state = new byte[212];
				BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), regularTokenItem);
				BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), 1);
				// N97 first amount -> model+8 -> C95 token hint. Quantity stays
				// one so native item capacity is independent of the face value.
				// This display item is never persisted or granted to a bag.
				return new WireMailCn115(m.Id, regularTokenItem, 1, state, m.Sender, (uint)(m.ExpiresAt - now))
				{
					TokenAmount = m.Attachment.TokenAmount
				};
			}
			if (m.Attachment.Item == 1)
			{
				return new WireMailCn115(m.Id, 0u, 0u, new byte[212], m.Sender, (uint)(m.ExpiresAt - now), Avatar: false, Creature: false, m.Attachment.Quantity);
			}
			TownEquipmentCn115.Shape shape = (((object)inventory.Rule(m.Attachment.Item) != null) ? inventory.Shape(m.Attachment.Item) : TownEquipmentCn115.Shape.Ordinary);
			return new WireMailCn115(m.Id, m.Attachment.Item, m.Attachment.Quantity, m.Attachment.State, m.Sender, (uint)(m.ExpiresAt - now), shape == TownEquipmentCn115.Shape.Avatar, shape == TownEquipmentCn115.Shape.Creature)
			{
				Sockets = m.Attachment.Sockets,
				Auxiliary = m.Attachment.Auxiliary,
				AvatarSuffix = m.Attachment.AvatarSuffix
			};
		})).ToArray(), pending.Select(m => m.Body).ToArray());
	}
}
