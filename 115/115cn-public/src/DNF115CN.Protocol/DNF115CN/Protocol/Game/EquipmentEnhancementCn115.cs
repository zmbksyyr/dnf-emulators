using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class EquipmentEnhancementCn115
{
	public sealed record State(byte Reinforcement, uint Card, byte CardLevel, byte AmplifyType, ushort AmplifyValue);

	public sealed record EnchantRequest(byte SourceSpace, short SourceSlot, byte TargetSpace, short TargetSlot);

	public sealed record InvestRequest(int TargetSpace, byte Action, short TargetSlot, uint TargetItem, short SourceSlot, uint SourceItem, byte Option);

	public const byte RandomAction = 2;

	public static State Read(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Invalid equipment core");
		}
		return new State((byte)(core[10] & 0x1F), BinaryPrimitives.ReadUInt32LittleEndian(core.Slice(14)), core[18], core[19], BinaryPrimitives.ReadUInt16LittleEndian(core.Slice(20)));
	}

	public static byte[] Apply(ReadOnlySpan<byte> core, State state)
	{
		Read(core);
		if (state.Reinforcement > 31 || state.Card == uint.MaxValue)
		{
			throw new InvalidDataException("Invalid equipment enhancement");
		}
		byte[] array = core.ToArray();
		array[10] = (byte)((array[10] & 0xE0) | state.Reinforcement);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(14), state.Card);
		array[18] = state.CardLevel;
		array[19] = state.AmplifyType;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(20), state.AmplifyValue);
		return array;
	}

	public static void ProjectWorn(ReadOnlySpan<byte> core, Span<byte> prefix)
	{
		State state = Read(core);
		if (prefix.Length != 40)
		{
			throw new ArgumentException("Expected mode1 equipment prefix");
		}
		BinaryPrimitives.WriteUInt32LittleEndian(prefix.Slice(32), state.Card);
		prefix[36] = state.CardLevel;
		prefix[37] = state.AmplifyType;
		BinaryPrimitives.WriteUInt16LittleEndian(prefix.Slice(38), state.AmplifyValue);
	}

	public static EnchantRequest ParseEnchant(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body.Slice(6).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported enchant request extension");
		}
		EnchantRequest enchantRequest = new EnchantRequest(body[0], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(1)), body[3], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(4)));
		bool flag = enchantRequest.SourceSpace != 0 || enchantRequest.SourceSlot <= 0;
		if (!flag)
		{
			byte targetSpace = enchantRequest.TargetSpace;
			bool flag2 = ((targetSpace == 0 || targetSpace == 3 || targetSpace == 7) ? true : false);
			flag = !flag2;
		}
		if (flag || enchantRequest.TargetSlot < 0 || (enchantRequest.SourceSpace == enchantRequest.TargetSpace && enchantRequest.SourceSlot == enchantRequest.TargetSlot))
		{
			throw new InvalidDataException("Invalid enchant positions");
		}
		return enchantRequest;
	}

	public static InvestRequest ParseInvest(ReadOnlySpan<byte> body)
	{
		if (body.Length != 32)
		{
			throw new InvalidDataException($"Unsupported invest request length {body.Length}");
		}
		if (body.Slice(18).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported invest request extension: trailing bytes are not zero " + Convert.ToHexString(body.Slice(18)));
		}
		InvestRequest investRequest = new InvestRequest(BinaryPrimitives.ReadInt32LittleEndian(body), body[4], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(5)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7)), BinaryPrimitives.ReadInt16LittleEndian(body.Slice(11)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(13)), body[17]);
		int targetSpace = investRequest.TargetSpace;
		string text;
		if ((targetSpace != 0 && targetSpace != 3) || 1 == 0)
		{
			text = $"target space {investRequest.TargetSpace}";
		}
		else
		{
			string text2;
			if (investRequest.TargetSlot < 0)
			{
				text2 = $"target slot {investRequest.TargetSlot}";
			}
			else
			{
				string text3;
				if (investRequest.SourceSlot <= 0)
				{
					text3 = $"source slot {investRequest.SourceSlot}";
				}
				else
				{
					uint targetItem = investRequest.TargetItem;
					string text4;
					if ((targetItem == 0 || targetItem == uint.MaxValue) ? true : false)
					{
						text4 = $"target item {investRequest.TargetItem}";
					}
					else
					{
						uint sourceItem = investRequest.SourceItem;
						string text5;
						if ((sourceItem == 0 || sourceItem == uint.MaxValue) ? true : false)
						{
							text5 = $"source item {investRequest.SourceItem}";
						}
						else
						{
							byte option = investRequest.Option;
							bool flag = ((option < 1 || option > 4) ? true : false);
							if (flag)
							{
								text5 = $"option {investRequest.Option} (mapping table has 0 none, 5 all, 6 random)";
							}
							else
							{
								text5 = ((investRequest.TargetSpace == 0 && investRequest.TargetSlot == investRequest.SourceSlot) ? "target and source are the same bag slot" : null);
							}
						}
						text4 = text5;
					}
					text3 = text4;
				}
				text2 = text3;
			}
			text = text2;
		}
		string text6 = text;
		if (text6 != null)
		{
			throw new InvalidDataException("Unsupported invest operation: " + text6);
		}
		return investRequest;
	}

	public static byte[] EnchantSuccess(EnchantRequest request, ReadOnlySpan<byte> trailer)
	{
		if (trailer.Length != 5)
		{
			throw new ArgumentException("Expected packet trailer");
		}
		byte[] array = new byte[16]
		{
			1, request.TargetSpace, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(2), request.TargetSlot);
		trailer.CopyTo(array.AsSpan(4));
		return array;
	}

	public static byte[] InvestSuccess(InvestRequest request, uint remaining, State state, ReadOnlySpan<byte> trailer)
	{
		if (trailer.Length != 5)
		{
			throw new ArgumentException("Unsupported invest result");
		}
		if (state.Reinforcement > 31)
		{
			throw new ArgumentException("Invalid amplification level");
		}
		byte[] array = new byte[32];
		array[0] = 1;
		array[1] = request.Action;
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(2), request.SourceSlot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), remaining);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), request.TargetSpace);
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(12), request.TargetSlot);
		array[14] = state.AmplifyType;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(15), state.AmplifyValue);
		int start = 17;
		if (request.Action == 2)
		{
			array[start++] = state.Reinforcement;
		}
		trailer.CopyTo(array.AsSpan(start));
		return array;
	}
}
