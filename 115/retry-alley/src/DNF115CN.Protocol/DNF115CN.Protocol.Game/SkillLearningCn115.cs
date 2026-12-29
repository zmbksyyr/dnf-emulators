using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class SkillLearningCn115
{
	public sealed record Change(ushort Id, int Delta);

	public sealed record Learn(byte Page, Change[] Changes, byte Automatic, byte Mode, byte[]? Enhancement, byte[]? Evolution)
	{
		public int? EvolutionRows { get; init; }
	}

	public sealed record Learned(byte Slot, ushort Id, byte Level);

	public sealed record BatchMove(byte Page, SkillSlotCn115.Move[] Moves);

	public const int MaximumEvolutions = 204;

	public const int StockEvolutionRows = 5;

	public static Learn ParseLearn(byte[] body)
	{
		using MemoryStream memoryStream = new MemoryStream(body, writable: false);
		BinaryReader reader = new BinaryReader(memoryStream);
		try
		{
			byte b = reader.ReadByte();
			byte b2 = reader.ReadByte();
			if (b > 1)
			{
				throw new InvalidDataException("Invalid skill page");
			}
			Change[] array = new Change[b2];
			for (int i = 0; i < b2; i++)
			{
				ushort num = reader.ReadUInt16();
				byte b3 = reader.ReadByte();
				byte b4 = reader.ReadByte();
				if (num == 0 || b3 > 1 || b4 == 0)
				{
					throw new InvalidDataException("Invalid skill level change");
				}
				array[i] = new Change(num, (b3 == 0) ? b4 : (-b4));
			}
			if (array.Select((Change c) => c.Id).Distinct().Count() != b2)
			{
				throw new InvalidDataException("Duplicate skill level change");
			}
			byte b5 = reader.ReadByte();
			byte b6 = reader.ReadByte();
			if (b5 > 1 || b6 > 3)
			{
				throw new InvalidDataException("Invalid learning mode");
			}
			byte[] enhancement = Optional(21);
			byte num2 = reader.ReadByte();
			if (num2 > 1)
			{
				throw new InvalidDataException("Invalid skill option flag");
			}
			byte[] array2 = null;
			int? evolutionRows = null;
			if (num2 == 1)
			{
				int num3 = (body.Length - (int)memoryStream.Position - 5) / 8;
				evolutionRows = num3;
				if ((num3 < 1 || num3 > 204) ? true : false)
				{
					throw new InvalidDataException("Invalid skill evolution count");
				}
				array2 = reader.ReadBytes(num3 * 8);
				if (num3 < 5)
				{
					Array.Resize(ref array2, 40);
					for (int num4 = num3; num4 < 5; num4++)
					{
						array2[num4 * 8 + 2] = 3;
						array2[num4 * 8 + 7] = 1;
					}
				}
			}
			int num5 = checked((int)memoryStream.Position);
			if (body.Length < num5 + 5 || body.Length > num5 + 20 || ((ReadOnlySpan<byte>)body.AsSpan(num5 + 5)).IndexOfAnyExcept((byte)0) >= 0)
			{
				throw new InvalidDataException("Invalid skill request trailer");
			}
			return new Learn(b, array, b5, b6, enhancement, array2)
			{
				EvolutionRows = evolutionRows
			};
		}
		catch (EndOfStreamException innerException)
		{
			throw new InvalidDataException("Truncated skill learning request", innerException);
		}
		finally
		{
			if (reader != null)
			{
				((IDisposable)reader).Dispose();
			}
		}
		byte[]? Optional(int length)
		{
			byte num6 = reader.ReadByte();
			if (num6 > 1)
			{
				throw new InvalidDataException("Invalid skill option flag");
			}
			if (num6 != 0)
			{
				byte[] array3 = reader.ReadBytes(length);
				if (array3.Length != length)
				{
					throw new EndOfStreamException();
				}
				return array3;
			}
			return null;
		}
	}

	public static byte[] Success(Learn request, ushort sp, ushort tp, IReadOnlyList<Learned> rows, uint points, ReadOnlySpan<byte> trailer)
	{
		if (rows.Count > 255 || trailer.Length != 5)
		{
			throw new ArgumentException("Invalid learning response");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((request.Page == 0) ? byte.MaxValue : request.Page);
		binaryWriter.Write(sp);
		binaryWriter.Write(tp);
		binaryWriter.Write((byte)rows.Count);
		foreach (Learned row in rows)
		{
			binaryWriter.Write(row.Slot);
			binaryWriter.Write(row.Id);
			binaryWriter.Write(row.Level);
			binaryWriter.Write((byte)0);
		}
		binaryWriter.Write(request.Automatic);
		binaryWriter.Write((request.Enhancement != null) ? ((byte)1) : ((byte)0));
		byte[] enhancement = request.Enhancement;
		if (enhancement != null)
		{
			binaryWriter.Write(enhancement);
		}
		binaryWriter.Write((request.Evolution != null) ? ((byte)1) : ((byte)0));
		byte[] evolution = request.Evolution;
		if (evolution != null)
		{
			binaryWriter.Write(points);
			binaryWriter.Write(evolution.AsSpan(0, 40));
		}
		binaryWriter.Write(trailer);
		return Pad(memoryStream.ToArray(), 8);
	}

	public static (byte Page, byte Mode) ParseReset(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 || body[0] > 1 || body[1] > 1 || body[2] != 7 || body.Slice(3).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported skill reset request");
		}
		return (Page: body[0], Mode: body[1]);
	}

	public static BatchMove ParseBatch(ReadOnlySpan<byte> body)
	{
		if (body.Length < 6 || body[0] > 1 || body[1] == 0)
		{
			throw new InvalidDataException("Invalid batch slot request");
		}
		int num = 2 + body[1] * 2;
		if (body.Length < num + 4 || body.Length > num + 19 || BinaryPrimitives.ReadInt32LittleEndian(body.Slice(num)) != -1 || body.Slice(num + 4).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported batch slot suffix");
		}
		SkillSlotCn115.Move[] array = new SkillSlotCn115.Move[body[1]];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = new SkillSlotCn115.Move(body[0], body[2 + i * 2], body[3 + i * 2]);
		}
		return new BatchMove(body[0], array);
	}

	public static byte[] BatchSuccess(BatchMove request, ReadOnlySpan<byte> trailer)
	{
		if (trailer.Length != 5)
		{
			throw new ArgumentException("Invalid batch trailer");
		}
		byte[] array = new byte[3 + request.Moves.Length * 2 + 5];
		array[0] = 1;
		array[1] = ((request.Page == 0) ? byte.MaxValue : request.Page);
		array[2] = checked((byte)request.Moves.Length);
		for (int i = 0; i < request.Moves.Length; i++)
		{
			array[3 + i * 2] = request.Moves[i].Source;
			array[4 + i * 2] = request.Moves[i].Destination;
		}
		trailer.CopyTo(array.AsSpan(array.Length - 5));
		return Pad(array, 16);
	}

	public static byte[] Pad(byte[] body, int block)
	{
		byte[] array = new byte[(body.Length + block - 1) / block * block];
		body.CopyTo(array, 0);
		return array;
	}
}
