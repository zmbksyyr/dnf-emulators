#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class SymbolEmblemResonanceCn115
{
	public sealed record StartRequest(byte Opaque, uint Reserved);

	public sealed record AttemptRequest(byte Opaque, uint CardIndex, int InventorySlot, uint MaterialItemId);

	public sealed record Card(byte SymbolType, uint RateBasisPoints);

	public sealed record Board(uint Result, uint ChainCount, int[] ChainIndices, bool HasBoard, uint CardCount, Card[] Cards);

	public const ushort StartOpCode = 2410;

	public const ushort AttemptOpCode = 2411;

	public const ushort SnapshotNotification = 2911;

	public const int StartRequestSize = 16;

	public const int AttemptRequestSize = 16;

	public const int ResponseSize = 16;

	public const int SymbolsSize = 15;

	public const int SymbolCount = 5;

	public const int BaseSymbolCount = 4;

	public const int CardCount = 10;

	public const int BoardSize = 136;

	public const int SnapshotWireSize = 144;

	public const byte MultiColorSymbolType = 4;

	public const byte EmptyCardSymbolType = 5;

	public const uint ResultIdle = 0;

	public const uint ResultFailure = 1;

	public const uint ResultSuccess = 2;

	public const uint ResultGreatSuccess = 3;

	public const ushort InsufficientMaterialErrorCode = 22;

	public static byte[] DefaultSymbols()
	{
		return new byte[SymbolsSize]
		{
			0, 0, 1,
			1, 0, 1,
			2, 0, 1,
			3, 0, 1,
			4, 0, 1
		};
	}

	public static StartRequest ParseStart(ReadOnlySpan<byte> body)
	{
		if (body.Length != StartRequestSize)
		{
			throw new InvalidDataException("Invalid symbol emblem resonance start frame");
		}
		byte opaque = body[0];
		uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4));
		return new StartRequest(opaque, reserved);
	}

	public static AttemptRequest ParseAttempt(ReadOnlySpan<byte> body)
	{
		if (body.Length != AttemptRequestSize || body.Slice(13).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid symbol emblem resonance attempt frame");
		}
		uint cardIndex = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4));
		int inventorySlot = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5, 4));
		uint materialItemId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(9, 4));
		if (cardIndex >= CardCount || inventorySlot < 0 || inventorySlot >= 0x8000 || materialItemId == 0 || materialItemId > int.MaxValue)
		{
			throw new InvalidDataException("Invalid symbol emblem resonance attempt fields");
		}
		return new AttemptRequest(body[0], cardIndex, inventorySlot, materialItemId);
	}

	public static byte[] BuildStartRequest(byte opaque = 0)
	{
		byte[] body = new byte[StartRequestSize];
		body[0] = opaque;
		return body;
	}

	public static byte[] BuildAttemptRequest(uint cardIndex, int inventorySlot, uint materialItemId, byte opaque = 0)
	{
		if (cardIndex >= CardCount || inventorySlot < 0 || inventorySlot >= 0x8000 || materialItemId == 0 || materialItemId > int.MaxValue)
		{
			throw new ArgumentOutOfRangeException(nameof(cardIndex), "Invalid symbol emblem resonance attempt fields");
		}
		byte[] body = new byte[AttemptRequestSize];
		body[0] = opaque;
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1, 4), cardIndex);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(5, 4), inventorySlot);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9, 4), materialItemId);
		return body;
	}

	public static byte[] Success()
	{
		byte[] body = new byte[ResponseSize];
		body[0] = 1;
		return body;
	}

	public static byte[] Failure(ushort errorCode)
	{
		byte[] body = new byte[ResponseSize];
		body[0] = 0;
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1, 2), errorCode);
		return body;
	}

	public static byte[] IdleBoardBytes()
	{
		return EncodeBoard(null, ResultIdle, null);
	}

	public static byte[] EncodeBoard(IReadOnlyList<Card>? cards, uint result = ResultIdle, IReadOnlyList<int>? chainIndices = null)
	{
		chainIndices ??= Array.Empty<int>();
		if (result > ResultGreatSuccess
			|| chainIndices.Count > CardCount
			|| chainIndices.Distinct().Count() != chainIndices.Count
			|| chainIndices.Any(index => index < 0 || index >= CardCount))
		{
			throw new ArgumentException("Invalid symbol emblem resonance board result or chain indices");
		}
		if (cards != null && (cards.Count != CardCount || cards.Any(c => c.SymbolType >= EmptyCardSymbolType || c.RateBasisPoints > 10000)))
		{
			throw new ArgumentException("Invalid symbol emblem resonance board cards");
		}
		byte[] bytes = new byte[BoardSize];
		BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), result);
		BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), checked((uint)chainIndices.Count));
		for (int i = 0; i < CardCount; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8 + i * 4, 4), i < chainIndices.Count ? chainIndices[i] : -1);
		}
		bool hasBoard = cards != null;
		bytes[0x30] = hasBoard ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x34, 4), hasBoard ? (uint)CardCount : 0u);
		for (int i = 0; i < CardCount; i++)
		{
			int cardOffset = 0x38 + i * 8;
			bytes[cardOffset] = hasBoard ? cards![i].SymbolType : EmptyCardSymbolType;
			BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(cardOffset + 4, 4), hasBoard ? cards![i].RateBasisPoints : 0u);
		}
		return bytes;
	}

	public static Card[] ParseActiveBoardCards(ReadOnlySpan<byte> board)
	{
		if (board.Length != BoardSize || board[0x30] == 0 || BinaryPrimitives.ReadUInt32LittleEndian(board.Slice(0x34, 4)) != CardCount)
		{
			throw new InvalidDataException("Symbol emblem resonance board is not active");
		}
		Card[] cards = new Card[CardCount];
		for (int i = 0; i < CardCount; i++)
		{
			int cardOffset = 0x38 + i * 8;
			byte symbolType = board[cardOffset];
			uint rate = BinaryPrimitives.ReadUInt32LittleEndian(board.Slice(cardOffset + 4, 4));
			if (symbolType >= EmptyCardSymbolType || rate > 10000)
			{
				throw new InvalidDataException("Invalid symbol emblem resonance card entry");
			}
			cards[i] = new Card(symbolType, rate);
		}
		return cards;
	}

	public static Board DecodeBoard(ReadOnlySpan<byte> bytes)
	{
		if (bytes.Length == SnapshotWireSize)
		{
			if (bytes.Slice(BoardSize).IndexOfAnyExcept((byte)0) >= 0)
			{
				throw new InvalidDataException("Non-zero symbol emblem resonance wire padding");
			}
			bytes = bytes.Slice(0, BoardSize);
		}
		else if (bytes.Length != BoardSize)
		{
			throw new InvalidDataException("Invalid symbol emblem resonance board length");
		}
		if (bytes.Slice(0x31, 3).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid symbol emblem resonance board reserved bytes");
		}
		uint result = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(0, 4));
		uint chainCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(4, 4));
		if (result > ResultGreatSuccess || chainCount > CardCount)
		{
			throw new InvalidDataException("Invalid symbol emblem resonance board result/chain");
		}
		int[] chainIndices = new int[CardCount];
		for (int i = 0; i < CardCount; i++)
		{
			int index = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(8 + i * 4, 4));
			if (i < chainCount)
			{
				if (index < 0 || index >= CardCount)
				{
					throw new InvalidDataException("Invalid symbol emblem resonance chain index");
				}
			}
			else if (index != -1)
			{
				throw new InvalidDataException("Unused symbol emblem resonance chain slot must be -1");
			}
			chainIndices[i] = index;
		}
		byte activeFlag = bytes[0x30];
		if (activeFlag > 1)
		{
			throw new InvalidDataException("Invalid symbol emblem resonance active flag");
		}
		bool hasBoard = activeFlag != 0;
		uint cardCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(0x34, 4));
		if ((hasBoard && cardCount != CardCount) || (!hasBoard && cardCount != 0))
		{
			throw new InvalidDataException("Mismatched symbol emblem resonance card count");
		}
		Card[] cards = new Card[CardCount];
		for (int i = 0; i < CardCount; i++)
		{
			int cardOffset = 0x38 + i * 8;
			if (bytes.Slice(cardOffset + 1, 3).IndexOfAnyExcept((byte)0) >= 0)
			{
				throw new InvalidDataException("Invalid symbol emblem resonance card padding");
			}
			byte symbolType = bytes[cardOffset];
			uint rate = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(cardOffset + 4, 4));
			if (symbolType > EmptyCardSymbolType || rate > 10000)
			{
				throw new InvalidDataException("Invalid symbol emblem resonance card value");
			}
			cards[i] = new Card(symbolType, rate);
		}
		return new Board(result, chainCount, chainIndices, hasBoard, cardCount, cards);
	}

	public static byte[] Snapshot(ReadOnlySpan<byte> board136)
	{
		if (board136.Length != BoardSize)
		{
			throw new ArgumentException("Expected 136-byte symbol emblem resonance board", nameof(board136));
		}
		byte[] wire = new byte[SnapshotWireSize];
		board136.CopyTo(wire);
		return wire;
	}

	public static byte[] Snapshot(IReadOnlyList<Card>? cards, uint result = ResultIdle, IReadOnlyList<int>? chainIndices = null)
	{
		return Snapshot(EncodeBoard(cards, result, chainIndices));
	}
}
