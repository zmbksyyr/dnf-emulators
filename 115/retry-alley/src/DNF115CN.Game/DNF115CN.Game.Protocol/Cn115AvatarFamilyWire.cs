using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;






















public static class Cn115AvatarFamilyWire
{
	/// <summary>opcode 未取证时的哨兵值。注意：0 不是合法 opcode，也不得注册。</summary>
	public const ushort PendingOpCode = 0;

	
	public const ushort RenameRefusalOpCode = 179;

	public static bool IsPending(ushort opcode)
	{
		return opcode == PendingOpCode;
	}

	/// <summary>与本族所有现有处理器一致的失败包约定：{0, status_lo, status_hi}（同 CompoundItemCn115.Failure 的 3 字节形态）。</summary>
	public static byte[] Failure(ushort status)
	{
		return new byte[3]
		{
			0,
			(byte)status,
			(byte)(status >> 8)
		};
	}

	/// <summary>解出请求体。frame 必须是含 13 字节头的整帧；body 用会话密钥按 opcode 解。</summary>
	public static byte[] OpenBody(GameConnectionState connection, ushort opcode, ReadOnlySpan<byte> frame)
	{
		if (frame.Length < 13)
		{
			throw new InvalidDataException("Frame shorter than the CN115 header");
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			throw new InvalidDataException("Session key material is not the CN115 334-byte form");
		}
		return Cn115PacketCipher.Transform(keys, opcode, frame.Slice(13), encrypt: false);
	}

	
	public static async Task SendAsync(GameConnectionState connection, ushort opcode, byte[] payload, string label, CancellationToken ct)
	{
		if (IsPending(opcode))
		{
			throw new InvalidOperationException("Refusing to send on an unassigned opcode");
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			throw new InvalidDataException("Session key material is not the CN115 334-byte form");
		}
		byte[] sealedPayload = GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(keys, opcode, payload, encrypt: true));
		await connection.Sink.SendAsync(sealedPayload, label, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	/// <summary>帧内序号（11..13），实例去重键用，与现有处理器同源。</summary>
	public static ushort Sequence(ReadOnlySpan<byte> frame)
	{
		if (frame.Length < 13)
		{
			throw new InvalidDataException("Frame shorter than the CN115 header");
		}
		return BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(11));
	}
}
