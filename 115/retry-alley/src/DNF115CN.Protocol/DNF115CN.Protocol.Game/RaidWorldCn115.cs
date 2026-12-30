using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RaidWorldCn115
{
	public sealed record Symbol(int Id, int Value);

	public sealed record TimerValue(int Kind, int Key, int Deadline, int Remaining);

	public const ushort Symbols = 570;

	public const ushort Timer = 583;

	public static byte[] EncodeTimer(TimerValue timer)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(timer.Kind);
		binaryWriter.Write(timer.Key);
		binaryWriter.Write(timer.Deadline);
		binaryWriter.Write(timer.Remaining);
		return memoryStream.ToArray();
	}

	public static byte[] EncodeSymbols(IReadOnlyList<Symbol> symbols, bool reset = false)
	{
		int num = checked(symbols.Count + (reset ? 1 : 0));
		if ((reset && symbols.Count != 0) || num > 255 || symbols.Any((Symbol s) => s.Id <= 0) || symbols.Select((Symbol s) => s.Id).Distinct().Count() != symbols.Count)
		{
			throw new ArgumentException("Invalid raid symbol update");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)num);
		if (reset)
		{
			binaryWriter.Write(0);
			binaryWriter.Write(0);
		}
		foreach (Symbol symbol in symbols)
		{
			binaryWriter.Write(symbol.Id);
			binaryWriter.Write(symbol.Value);
		}
		return memoryStream.ToArray();
	}
}
