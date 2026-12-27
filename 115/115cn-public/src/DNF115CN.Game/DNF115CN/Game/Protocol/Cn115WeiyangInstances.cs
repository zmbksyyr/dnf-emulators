using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangInstances(Cn115Inventory inventory, PvfWeiyangOddCatalog odds)
{
	public CashShopDelivery Odd(PvfWeiyangCompoundOutcomeCatalog.Odd result, short slot, IReadOnlyList<WeiyangOddCn115.Option> options, uint quality)
	{
		bool flag = result.Mounts.Length == 1 && result.Mounts[0] == PvfWeiyangOddCatalog.Mount.Real;
		PvfWeiyangOddCatalog.Mount[] source = inventory.OddMounts(result.Item);
		(short, short)? tuple = inventory.OddBagRange(result.Item);
		if (tuple.HasValue)
		{
			(short, short) valueOrDefault = tuple.GetValueOrDefault();
			if (slot >= valueOrDefault.Item1 && slot <= valueOrDefault.Item2 && source.Order().SequenceEqual(result.Mounts.Distinct().Order()) && options.Count == result.Options)
			{
				JsonElement[] array = PvfUpgradeTicket.Values(inventory.Equipment(result.Item), "[attach type]");
				if (array.Length != 1 || array[0].GetString() != ((result.Trade == "trade") ? "[trade]" : "[sealing]"))
				{
					throw new InvalidDataException("Generated odd trade kind differs from current PVF");
				}
				for (int i = 0; i < options.Count; i++)
				{
					WeiyangOddCn115.Option option = options[i];
					if (!(flag ? odds.Real : odds.Virtual).TryGetValue(option.Id, out PvfWeiyangOddCatalog.Rule value) || option.Id == 0 || option.Value < value.Minimum || option.Value > value.Maximum || (flag && value.Minimum < 0 && option.Value == 0) || (!flag && value.Color != result.Mounts[i]))
					{
						throw new InvalidDataException("Generated odd option/value/color is outside current PVF");
					}
				}
				byte[] array2 = inventory.NewItemState(result.Item, quality, (byte[] c) => c);
				BinaryPrimitives.WriteInt16LittleEndian(array2, slot);
				array2[13] = ((result.Trade == "seal") ? ((byte)1) : ((byte)0));
				array2 = WeiyangOddCn115.WithOptions(array2, options, flag);
				return new CashShopDelivery(result.Item, new ItemAddress(47, slot), array2, Array.Empty<byte>(), Array.Empty<byte>());
			}
		}
		throw new InvalidDataException("Generated odd item/count/mount/destination is not a PVF output");
	}

	public static byte[] Compass(InventoryItemRecord source, IReadOnlyList<byte> options, IReadOnlySet<byte> allowed)
	{
		if (source.Address.Space != 48 || source.State.Length != 212 || options.Count != 8 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item || options.Any((byte o) => o != 0 && !allowed.Contains(o)))
		{
			throw new InvalidDataException("Generated compass option/core is outside current PVF");
		}
		byte[] array = source.State.ToArray();
		for (int num = 0; num < 8; num++)
		{
			array[128 + num] = options[num];
		}
		return array;
	}
}
