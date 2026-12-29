using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSpecialChannelRooms
{
	public sealed record Room(int Type, int Town, int Area, int X, int Y);

	public const string Path = "etc/clientchannelinfo.etc";

	public IReadOnlyDictionary<int, Room> Rooms { get; }

	public IReadOnlyList<int> Unplaced { get; }

	public PvfSpecialChannelRooms(IReadOnlyList<PvfToken> tokens, PvfSpecialChannelCatalog channels, Func<int, int, (int X, int Y)?> gate)
	{
		Dictionary<int, (int, int)> dictionary = new Dictionary<int, (int, int)>();
		Dictionary<int, int> dictionary2 = new Dictionary<int, int>();
		HashSet<int> hashSet = new HashSet<int>();
		int key;
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens, "client channel info"))
		{
			int num = PvfSpecialFields.Integer(item, "channeltype");
			bool flag = ((num <= 0 || num > 255) ? true : false);
			if (flag || !hashSet.Add(num))
			{
				throw new InvalidDataException("Invalid or repeated client channel type");
			}
			int? num2 = PvfSpecialFields.OptionalInteger(item, "seriaroomtown");
			if (!num2.HasValue)
			{
				continue;
			}
			int valueOrDefault = num2.GetValueOrDefault();
			int valueOrDefault2 = PvfSpecialFields.OptionalInteger(item, "seriaroomarea").GetValueOrDefault();
			if (valueOrDefault <= 0 || valueOrDefault2 < 0)
			{
				throw new InvalidDataException($"Invalid channel room for type {num}");
			}
			dictionary[num] = (valueOrDefault, valueOrDefault2);
			num2 = PvfSpecialFields.OptionalInteger(item, "subchanneltype");
			if (!num2.HasValue)
			{
				continue;
			}
			int valueOrDefault3 = num2.GetValueOrDefault();
			if (valueOrDefault3 != num)
			{
				key = valueOrDefault3;
				flag = ((valueOrDefault3 <= 0 || valueOrDefault3 > 255) ? true : false);
				int key2 = key;
				if (flag || dictionary2.ContainsKey(valueOrDefault3))
				{
					throw new InvalidDataException($"Invalid sub channel of type {num}");
				}
				dictionary2[key2] = num;
			}
		}
		int key3;
		foreach (KeyValuePair<int, int> item2 in dictionary2)
		{
			item2.Deconstruct(out key, out key3);
			int num3 = key;
			int key4 = key3;
			if (!hashSet.Contains(num3))
			{
				dictionary.Add(num3, dictionary[key4]);
			}
		}
		Dictionary<int, Room> dictionary3 = new Dictionary<int, Room>();
		List<int> list = new List<int>();
		foreach (KeyValuePair<int, (int, int)> item3 in dictionary.OrderBy<KeyValuePair<int, (int, int)>, int>((KeyValuePair<int, (int Town, int Area)> p) => p.Key))
		{
			item3.Deconstruct(out key3, out var value);
			(int, int) tuple = value;
			int num4 = key3;
			var (num5, num6) = tuple;
			if (channels.Towns.TryGetValue(num4, out var value2) && value2 != num5)
			{
				throw new InvalidDataException($"Channel type {num4} names town {num5}, channeltownlist names {value2}");
			}
			(int, int)? tuple3 = gate(num5, num6);
			if (tuple3.HasValue)
			{
				(int, int) valueOrDefault4 = tuple3.GetValueOrDefault();
				dictionary3[num4] = new Room(num4, num5, num6, valueOrDefault4.Item1, valueOrDefault4.Item2);
			}
			else
			{
				list.Add(num4);
			}
		}
		Rooms = dictionary3.ToFrozenDictionary();
		Unplaced = list;
	}
}
