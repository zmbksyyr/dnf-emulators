using System;
using DNF115CN.Protocol.Game;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;























public sealed class RaidCombatReportCn115
{
	/// <summary>一名成员的战果：累计伤害 + 命中次数 + 主要目标。</summary>
	public sealed record Entry(int Character, int Object, int Monster, long Total, int Hits)
	{
		/// <summary>占比（千分比，四舍五入）。总伤害为 0 时返回 0。</summary>
		public int Share(long total)
		{
			return total <= 0 ? 0 : checked((int)Math.Round(Total * 1000.0 / total));
		}
	}

	/// <summary>一份战报：团本键 + 阶段 + 全团伤害 + 逐成员 + 结果。</summary>
	public sealed record Report(uint RaidKey, byte Phase, long Total, Entry[] Entries, sbyte Result, bool WireVerified)
	{
		/// <summary>按伤害降序的排行（并列时按角色号升序，保证可复现）。</summary>
		public Entry[] Ranking()
		{
			return Entries.OrderByDescending(e => e.Total).ThenBy(e => e.Character).ToArray();
		}
	}

	/// <summary>拒收原因（结构化，宿主据此回错误码，不抛异常给连接层）。</summary>
	public enum Refusal
	{
		None = 0,
		UnknownCharacter = 1,
		NegativeDamage = 2,
		StageMismatch = 3,
		Finalized = 4,
		EmptyReport = 5,
	}

	/// <summary>聚合结果：成功则带回已接受的条目，失败带 <see cref="Refusal"/> 与说明。</summary>
	public sealed record Outcome(bool Accepted, Refusal Refusal, Entry? Entry)
	{
		public static Outcome Ok(Entry entry) => new Outcome(true, Refusal.None, entry);

		public static Outcome Reject(Refusal refusal) => new Outcome(false, refusal, null);
	}

	/// <summary>候选 opcode：同一客户端函数里与 2305 成对出现，语义未证，**不注册**。</summary>
	public const ushort UnverifiedOpCandidate = 2307;

	/// <summary>本类编码的帧是否为已证实的客户端格式。恒为 false —— 见类型注释第 3 条。</summary>
	public const bool WireVerified = false;

	/// <summary>战报里最多保留的成员条数（与名册上限 64 一致）。</summary>
	public const int MaxEntries = 64;

	private readonly Dictionary<(int Character, int Object), Entry> entries = new Dictionary<(int, int), Entry>();

	private readonly HashSet<int> owners;

	private bool finalized;

	/// <summary>建一份战报。<paramref name="owners"/> 是本次团本允许上报的成员角色号集合。</summary>
	public RaidCombatReportCn115(uint raidKey, byte phase, IEnumerable<int> owners)
	{
		ArgumentNullException.ThrowIfNull(owners);
		RaidKey = raidKey;
		Phase = phase;
		this.owners = owners.ToHashSet();
	}

	public uint RaidKey { get; }

	public byte Phase { get; }

	public bool Finalized => finalized;

	public long Total => entries.Values.Sum(e => e.Total);

	/// <summary>
	/// 收下一条伤害记录。以 (角色, 物件) 为聚合键；物件不同则分别记账，
	/// <c>Hits</c> 累加次数，<c>Total</c> 累加伤害。
	/// </summary>
	public Outcome Accept(int character, RaidObjectDamageCn115.Damage damage)
	{
		ArgumentNullException.ThrowIfNull(damage);
		if (finalized)
		{
			return Outcome.Reject(Refusal.Finalized);
		}
		if (!owners.Contains(character))
		{
			return Outcome.Reject(Refusal.UnknownCharacter);
		}
		if (damage.Total < 0)
		{
			return Outcome.Reject(Refusal.NegativeDamage);
		}
		(int Character, int Object) key = (character, damage.Object);
		Entry? existing = entries.GetValueOrDefault(key);
		Entry merged = existing is null
			? new Entry(character, damage.Object, damage.Monster, damage.Total, 1)
			: existing with
			{
				Monster = damage.Monster,
				Total = checked(existing.Total + damage.Total),
				Hits = checked(existing.Hits + 1),
			};
		entries[key] = merged;
		return Outcome.Ok(merged);
	}

	/// <summary>冻结战报并产出 <see cref="Report"/>；空战报按 <see cref="Refusal.EmptyReport"/> 拒绝。</summary>
	public Report? Finish(sbyte result, out Refusal refusal)
	{
		refusal = Refusal.None;
		if (entries.Count == 0)
		{
			refusal = Refusal.EmptyReport;
			return null;
		}
		if (entries.Count > MaxEntries)
		{
			refusal = Refusal.StageMismatch;
			return null;
		}
		finalized = true;
		return new Report(RaidKey, Phase, Total, entries.Values.OrderBy(e => e.Character).ToArray(), result, WireVerified);
	}

	/// <summary>
	/// 本仓本地编码（**非**客户端格式，<see cref="WireVerified"/> = false）：
	/// <c>u32 raidKey | u8 phase | i64 total | u8 count | count × (i32 character, i32 object, i32 monster, i64 total, i32 hits) | i8 result</c>。
	/// </summary>
	public static byte[] Encode(Report report)
	{
		ArgumentNullException.ThrowIfNull(report);
		if (report.Entries.Length == 0 || report.Entries.Length > MaxEntries)
		{
			throw new ArgumentException("战报成员条数非法", nameof(report));
		}
		using MemoryStream stream = new MemoryStream();
		using BinaryWriter writer = new BinaryWriter(stream);
		writer.Write(report.RaidKey);
		writer.Write(report.Phase);
		writer.Write(report.Total);
		writer.Write(checked((byte)report.Entries.Length));
		foreach (Entry entry in report.Entries)
		{
			writer.Write(entry.Character);
			writer.Write(entry.Object);
			writer.Write(entry.Monster);
			writer.Write(entry.Total);
			writer.Write(entry.Hits);
		}
		writer.Write(report.Result);
		writer.Flush();
		return stream.ToArray();
	}

	/// <summary>本仓本地解码，仅与 <see cref="Encode"/> 配对，用于自测往返。</summary>
	public static Report Decode(ReadOnlySpan<byte> body)
	{
		if (body.Length < 15)
		{
			throw new InvalidDataException("战报帧过短");
		}
		uint key = BinaryPrimitives.ReadUInt32LittleEndian(body);
		byte phase = body[4];
		long total = BinaryPrimitives.ReadInt64LittleEndian(body.Slice(5));
		int count = body[13];
		int expected = 14 + count * 24 + 1;
		if (count == 0 || count > MaxEntries || body.Length != expected)
		{
			throw new InvalidDataException("战报帧长度非法");
		}
		Entry[] entries = new Entry[count];
		for (int i = 0; i < count; i++)
		{
			int at = 14 + i * 24;
			entries[i] = new Entry(
				BinaryPrimitives.ReadInt32LittleEndian(body.Slice(at)),
				BinaryPrimitives.ReadInt32LittleEndian(body.Slice(at + 4)),
				BinaryPrimitives.ReadInt32LittleEndian(body.Slice(at + 8)),
				BinaryPrimitives.ReadInt64LittleEndian(body.Slice(at + 12)),
				BinaryPrimitives.ReadInt32LittleEndian(body.Slice(at + 20)));
		}
		return new Report(key, phase, total, entries, (sbyte)body[expected - 1], WireVerified);
	}
}
