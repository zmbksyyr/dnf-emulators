using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfPremiumCatalog
{
	private readonly Dictionary<uint, PremiumGrant> items = new Dictionary<uint, PremiumGrant>();

	public PremiumGrant? Find(uint item)
	{
		return items.GetValueOrDefault(item);
	}

	public PvfPremiumCatalog(JsonElement tokens)
	{
		byte type = 0;
		uint target = 0u;
		uint item = 0u;
		long term = 0L;
		long targetTerm = 0L;
		bool minute = false;
		bool restricted = false;
		string text = null;
		foreach (JsonElement item2 in tokens.EnumerateArray())
		{
			if (item2[0].GetInt32() == 3)
			{
				string text2 = item2[1].GetString();
				if ((text2 == "[type]" || text2 == "[/type]") ? true : false)
				{
					FlushItem();
					FlushTarget();
					type = 0;
					target = 0u;
					targetTerm = 0L;
				}
				else if ((text2 == "[item]" || text2 == "[/item]") ? true : false)
				{
					FlushItem();
				}
				text = text2;
				continue;
			}
			if (item2[0].GetInt32() != 0)
			{
				text = null;
				continue;
			}
			long @int = item2[1].GetInt64();
			switch (text)
			{
			case "[type]":
				type = (byte)((@int > 0 && @int <= 255) ? ((byte)@int) : 0);
				break;
			case "[target item]":
				target = checked((uint)@int);
				break;
			case "[item]":
				item = checked((uint)@int);
				break;
			case "[term]":
				if (item != 0)
				{
					term = @int;
				}
				else
				{
					targetTerm = @int;
				}
				break;
			case "[is term unit minute]":
				minute = @int != 0;
				break;
			case "[restrict]":
				restricted = @int != 0;
				break;
			}
			text = null;
		}
		FlushItem();
		FlushTarget();
		void Add(uint id, long duration)
		{
			if (type != 0 && id != 0 && duration > 0)
			{
				PremiumGrant premiumGrant = new PremiumGrant(type, duration);
				if (items.TryGetValue(id, out PremiumGrant value) && value != premiumGrant)
				{
					throw new InvalidDataException($"Conflicting premium definition {id}");
				}
				items[id] = premiumGrant;
			}
		}
		void FlushItem()
		{
			if (!restricted)
			{
				Add(item, checked(term * (minute ? 60 : 86400)));
			}
			item = 0u;
			term = 0L;
			minute = (restricted = false);
		}
		void FlushTarget()
		{
			Add(target, checked(targetTerm * 86400));
		}
	}
}
