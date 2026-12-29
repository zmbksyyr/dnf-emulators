using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// op 558 — expert job table entry (handler 0x14502BBC0).
/// Layout recovered from the client parser:
///   u8 mode(=1) u8 count
///   per entry: u16 id, u32 a, u8 c, u8 n (+n*u32), u8 d, u8 e, u8 kind
///     kind 3: u32 x, u32 level, u32 exp -> helper writes progress slot 3.
/// The kind is the client's parser branch/index, not the expert-job ID. The job
/// itself is projected separately in the N2 profile tail.
/// The object is looked up by the u16 id in the client's world-object map.
/// </summary>
public static class Cn115ExpertJobTableWire
{
	public const ushort OpCode = 558;
	public const byte ExpertProgressKind = 3;

	public static byte[] BuildPlain(ushort id, uint level, uint exp)
	{
		var body = new List<byte>(24);
		body.Add(1); // mode: 1 = per-entry table update
		body.Add(1); // count
		body.Add((byte)(id & 0xFF));
		body.Add((byte)(id >> 8));
		body.AddRange(BitConverter.GetBytes(0u)); // a
		body.Add(0); // c
		body.Add(0); // n
		body.Add(0); // d
		body.Add(0); // e
		body.Add(ExpertProgressKind);
		body.AddRange(BitConverter.GetBytes(0u));  // x
		body.AddRange(BitConverter.GetBytes(level));
		body.AddRange(BitConverter.GetBytes(exp));
		return body.ToArray();
	}
}
