#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 形状缺口 handler：把「客户端会发、服务端没入口」的号接成具名入口
 * ============================================================================
 * 依据：Cn115ShapeGapSpecs（由客户端发送点里的写包序列自动推导：u8/u16/u32）。
 * 只做三件事：解密 → 按形状严格读字段 → 具名日志。
 * 不做：回包、改状态、赋予语义。
 *
 * 目的：927 个未注册号不再落进「未知帧」，客户端一交互就能看到
 *       `SHAPEGAP op=... shape=... fields=[...]`，为后续逐个补业务提供真实数据。
 * ============================================================================
 */
public sealed class Cn115ShapeGapHandler(Cn115ShapeGapSpecs.Spec spec, IProtocolLog log) : IObservationOnlyHandler
{
	private static readonly ConcurrentDictionary<ushort, int> Counts = new();

	public static IReadOnlyDictionary<ushort, int> Snapshot() => Counts;

	public byte Category => 1;

	public ushort OpCode => spec.OpCode;

	public Cn115ShapeGapSpecs.Spec Spec => spec;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		try
		{
			if (frame.Length < 13)
			{
				log.Write(ProtocolLogLevel.Warn, "SHAPEGAP", $"op={OpCode} 帧短于 13B len={frame.Length}", connection.ConnectionId);
				return Task.CompletedTask;
			}
			ReadOnlySpan<byte> wire = frame.Span.Slice(13);
			byte[] body;
			try
			{
				body = connection.Cn115KeyMaterial is { Length: 334 } keys
					? Cn115PacketCipher.Transform(keys, OpCode, wire, encrypt: false)
					: wire.ToArray();
			}
			catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is System.IO.InvalidDataException)
			{
				log.Write(ProtocolLogLevel.Warn, "SHAPEGAP", $"op={OpCode} 解密失败 {ex.GetType().Name}", connection.ConnectionId);
				return Task.CompletedTask;
			}
			int n = Counts.AddOrUpdate(OpCode, 1, static (_, v) => v + 1);
			// 密文填充：解出来的长度会 ≥ 期望（实测 3→16 / 5→8 / 8→16 / 16→16 / 32→32）
			// 只要「不少于期望」且多出来的字节全为 0，就按填充处理。
			if (body.Length < spec.BodyLength || body.Length > spec.BodyLength + 15)
			{
				log.Write(ProtocolLogLevel.Warn, "SHAPEGAP",
					$"op={OpCode} 长度 {body.Length} 不在 [期望{spec.BodyLength}, +15] 内 shape={spec.Shape} n={n} hex={Convert.ToHexString(body)}",
					connection.ConnectionId);
				return Task.CompletedTask;
			}
			for (int i = spec.BodyLength; i < body.Length; i++)
			{
				if (body[i] != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "SHAPEGAP",
						$"op={OpCode} 填充段非零 offset={i} shape={spec.Shape} hex={Convert.ToHexString(body)}",
						connection.ConnectionId);
					return Task.CompletedTask;
				}
			}
			var fields = new List<string>(8);
			int off = 0;
			foreach (string part in spec.Shape.Split('+'))
			{
				if (part == "u8")
				{
					fields.Add(body[off].ToString());
					off += 1;
				}
				else if (part == "u16")
				{
					fields.Add(BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(off)).ToString());
					off += 2;
				}
				else
				{
					fields.Add(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off)).ToString());
					off += 4;
				}
			}
			if (n <= 3 || n % 50 == 0)
			{
				log.Write(ProtocolLogLevel.Info, "SHAPEGAP",
					$"op={OpCode} shape={spec.Shape} fields=[{string.Join(",", fields)}] n={n}",
					connection.ConnectionId);
			}
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "SHAPEGAP", $"op={OpCode} 异常 {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}
		return Task.CompletedTask;
	}

	/// <summary>把形状缺口族接到链尾（只追加，已占用的号跳过）。</summary>
	public static IReadOnlyList<IGameMessageHandler> Install(IProtocolLog? log, IEnumerable<IGameMessageHandler> existing)
	{
		List<IGameMessageHandler> all = existing.ToList();
		if (log == null)
		{
			return all;
		}
		HashSet<(byte, ushort)> used = all.Select(static h => (h.Category, h.OpCode)).ToHashSet();
		int added = 0, skipped = 0;
		foreach (Cn115ShapeGapSpecs.Spec spec in Cn115ShapeGapSpecs.All)
		{
			if (!used.Add((1, spec.OpCode)))
			{
				skipped++;
				continue;
			}
			all.Add(new Cn115ShapeGapHandler(spec, log));
			added++;
		}
		log.Write(ProtocolLogLevel.Info, "SHAPEGAP",
			$"形状缺口族装配完成：added={added} skipped={skipped} specs={Cn115ShapeGapSpecs.All.Length} 回包=无", null);
		return all;
	}
}
