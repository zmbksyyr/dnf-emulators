using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBoostUpTrainingItemRestrictions
{
	public sealed record Rule(byte Group, DateTimeOffset Expires, string[] Properties);

	private readonly Dictionary<byte, Rule> rules = new Dictionary<byte, Rule>();

	public PvfBoostUpTrainingItemRestrictions(IReadOnlyList<PvfToken> tokens)
	{
		for (int i = 0; i < tokens.Count; i++)
		{
			if (tokens[i].Text != "[list]")
			{
				continue;
			}
			int j;
			for (j = i + 1; j < tokens.Count && tokens[j].Text != "[/list]"; j++)
			{
			}
			if (j == tokens.Count)
			{
				throw new InvalidDataException("Unclosed item restriction group");
			}
			PvfToken[] array = tokens.Skip(i + 1).Take(j - i - 1).ToArray();
			i = j;
			int num = Array.FindIndex(array, (PvfToken t) => t.Text == "[group]");
			if (num < 0 || !array[num + 1].IsInteger)
			{
				throw new InvalidDataException("Missing item restriction group");
			}
			int bits = array[num + 1].Bits;
			if ((uint)(bits - 207) > 1u)
			{
				continue;
			}
			int num2 = Array.FindIndex(array, (PvfToken t) => t.Text == "[properties]");
			int num3 = Array.FindIndex(array, (PvfToken t) => t.Text == "[/properties]");
			if (num2 < 0 || num3 < num2 || (num3 - num2 - 1) % 3 != 0)
			{
				throw new InvalidDataException("Invalid training restriction properties");
			}
			string[] properties = array.Skip(num2 + 1).Take(num3 - num2 - 1).Chunk(3)
				.Select((PvfToken[] t) =>
				{
					if (t[0].Kind == 6)
					{
						string text = t[0].Text;
						if (text != null && t[1].IsInteger && t[1].Bits == 0 && t[2].IsInteger && t[2].Bits == 0)
						{
							return text;
						}
					}
					throw new InvalidDataException("Unsupported conditional restriction");
				})
				.ToArray();
			int num4 = Array.FindIndex(array, (PvfToken t) => t.Text == "[expire datetime]");
			int num5 = Array.FindIndex(array, (PvfToken t) => t.Text == "[apply event]");
			if (num5 < 0 || !array[num5 + 1].IsInteger || array[num5 + 1].Bits != 662 || num4 < 0 || !DateTime.TryParseExact(array[num4 + 1].Text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) || !rules.TryAdd((byte)bits, new Rule((byte)bits, new DateTimeOffset(result, TimeSpan.FromHours(8)), properties)))
			{
				throw new InvalidDataException("Invalid training restriction source");
			}
		}
		if (rules.Count != 2)
		{
			throw new InvalidDataException("Missing training restriction groups");
		}
	}

	public Rule Find(byte group)
	{
		return rules.GetValueOrDefault(group) ?? throw new InvalidDataException("Unverified training restriction group");
	}

	public Rule? Read(InventoryItemRecord item)
	{
		if (item.State.Length != 212)
		{
			return null;
		}
		return rules.GetValueOrDefault(item.State[148]);
	}

	public bool Restricts(InventoryItemRecord item, string property)
	{
		Rule? rule = Read(item);
		if ((object)rule == null)
		{
			return false;
		}
		return rule.Properties.Contains(property, StringComparer.Ordinal);
	}

	public Func<CharacterRecord, bool>? ActiveTraining { get; set; }

	public bool BlocksAmplification(CharacterRecord owner, InventoryItemRecord item) =>
		Restricts(item, "restrict amplify") && (ActiveTraining?.Invoke(owner) ?? true);

	public void RequireUpgradeAllowed(CharacterRecord owner, InventoryItemRecord item, bool amplification)
	{
		if (!amplification) RequireAllowed(item, "restrict upgrade");
		else if (BlocksAmplification(owner, item)) throw new InvalidDataException("Training item operation is restricted");
	}

	public void RequireAllowed(InventoryItemRecord item, params string[] properties)
	{
		if (properties.Any((string property) => Restricts(item, property)))
		{
			throw new InvalidDataException("Training item operation is restricted");
		}
	}

	public MailAttachment Apply(MailAttachment item, byte group, bool permanent)
	{
		Rule rule = Find(group);
		byte[] array = item.State.ToArray();
		array[148] = group;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(149), (!permanent) ? checked((uint)rule.Expires.ToUnixTimeSeconds()) : 0u);
		return item with
		{
			State = array
		};
	}

	public bool Handles(PvfContentRecord source, string field)
	{
		if (!ResultGroup(source).HasValue)
		{
			return false;
		}
		if (field == "[set disjoint instance type]" && source.Id == 490043262)
		{
			if (!EmptyFlag(source, field) || EmptyFlag(source, "[zero price]") || EmptyFlag(source, "[set disjoint only equipment journal]") || EmptyFlag(source, "[ban tradable soul by disjoint]"))
			{
				throw new InvalidDataException("Current training bead instance flags changed");
			}
			return true;
		}
		bool flag = field == "[booster result period restrict item]";
		if (!flag)
		{
			bool flag2;
			switch (field)
			{
			case "[zero price]":
			case "[set disjoint only equipment journal]":
			case "[set disjoint instance type]":
			case "[ban tradable soul by disjoint]":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = flag2 && HasResultBundle(source);
		}
		return flag;
	}

	private static bool EmptyFlag(PvfContentRecord source, string field)
	{
		if (!source.Sections.TryGetProperty(field, out var value))
		{
			return false;
		}
		if (value.GetArrayLength() != 1 || value[0].GetArrayLength() != 0)
		{
			throw new InvalidDataException("Invalid training result flag: " + field);
		}
		return true;
	}

	public bool HasResultBundle(PvfContentRecord source)
	{
		if (!ResultGroup(source).HasValue)
		{
			return false;
		}
		bool flag = EmptyFlag(source, "[zero price]");
		bool flag2 = EmptyFlag(source, "[set disjoint only equipment journal]");
		bool flag3 = EmptyFlag(source, "[ban tradable soul by disjoint]");
		bool flag4 = EmptyFlag(source, "[set disjoint instance type]");
		if (source.Id == 490043290)
		{
			if ((((ResultGroup(source) != 207 || !flag) | flag2) || !flag3) | flag4)
			{
				throw new InvalidDataException("Legendary training result flags changed");
			}
			return true;
		}
		if (!flag && !flag2 && !flag3 && (!flag4 || source.Id == 490043262))
		{
			return false;
		}
		if (!flag || (ResultGroup(source) == 207 && (!flag2 | flag3)) || (ResultGroup(source) == 208 && (!flag3 | flag2)))
		{
			throw new InvalidDataException("Unverified training result flag combination");
		}
		return true;
	}

	public byte[] ApplyResult(PvfContentRecord source, uint item, byte[] state, bool permanent, bool equipment = true)
	{
		byte? b = ResultGroup(source);
		if (b.HasValue)
		{
			byte valueOrDefault = b.GetValueOrDefault();
			if ((source.Id == 490043262) & equipment)
			{
				throw new InvalidDataException("Training bead result became equipment");
			}
			byte[] state2 = Apply(new MailAttachment(item, 1u, state, Array.Empty<byte>(), Array.Empty<byte>()), valueOrDefault, permanent).State;
			if (HasResultBundle(source))
			{
				state2[187] |= 2;
				if (equipment && EmptyFlag(source, "[set disjoint only equipment journal]"))
				{
					state2[123] |= 16;
				}
				if (equipment && EmptyFlag(source, "[ban tradable soul by disjoint]"))
				{
					state2[123] |= 128;
				}
			}
			return state2;
		}
		return state;
	}

	public static bool ZeroPrice(ReadOnlySpan<byte> state)
	{
		if (state.Length == 212)
		{
			return (state[187] & 2) != 0;
		}
		return false;
	}

	public bool JournalOnly(InventoryItemRecord item)
	{
		if ((object)Read(item) != null)
		{
			return (item.State[123] & 0x10) != 0;
		}
		return false;
	}

	public bool BanTradableSoul(InventoryItemRecord item)
	{
		if ((object)Read(item) != null)
		{
			return (item.State[123] & 0x80) != 0;
		}
		return false;
	}

	public byte? ResultGroup(PvfContentRecord source)
	{
		if (!source.Sections.TryGetProperty("[booster result period restrict item]", out var value))
		{
			return null;
		}
		if (value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1 || !value[0][0].TryGetByte(out var value2))
		{
			throw new InvalidDataException("Invalid training result restriction group");
		}
		return rules.ContainsKey(value2) ? (byte?)value2 : null;
	}
}
