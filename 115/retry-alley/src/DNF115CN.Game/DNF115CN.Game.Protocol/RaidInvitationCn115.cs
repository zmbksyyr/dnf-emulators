using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Game.Protocol;






























public static class RaidInvitationCn115
{
	/// <summary>邀请状态。</summary>
	public enum State
	{
		Pending = 0,
		Accepted = 1,
		Rejected = 2,
		Expired = 3,
		Cancelled = 4,
	}

	/// <summary>结构化拒绝原因。</summary>
	public enum Refusal
	{
		None = 0,
		AlreadyAnswered = 1,
		ExpiredInvitation = 2,
		SelfInvite = 3,
		UnknownTarget = 4,
		NotPending = 5,
		RaidFull = 6,
		WrongRecipient = 7,
		MalformedFrame = 8,
	}

	/// <summary>邀请帧：邀请人 + 目标 + 团本键 + 模式 + 期限。</summary>
	public sealed record Invite(ushort Inviter, ushort Target, uint RaidKey, byte Mode, byte TtlSeconds);

	/// <summary>应答帧：应答人 + 团本键 + 是否接受。</summary>
	public sealed record Answer(ushort Actor, uint RaidKey, bool Accepted);

	
	public const ushort UnverifiedOpCandidate = 0;

	/// <summary>邀请帧定长（u16 + u16 + u32 + u8 + u8）。</summary>
	public const int InviteSize = 10;

	/// <summary>应答帧定长（u16 + u32 + u8）。</summary>
	public const int AnswerSize = 7;

	private const byte AnswerAccept = 1;

	private const byte AnswerReject = 0;

	/// <summary>编码邀请帧（S2C）。</summary>
	public static byte[] EncodeInvite(Invite invite)
	{
		ArgumentNullException.ThrowIfNull(invite);
		if (!Valid(invite.Inviter) || !Valid(invite.Target) || invite.Inviter == invite.Target || invite.RaidKey == 0)
		{
			throw new ArgumentException("团本邀请帧字段非法", nameof(invite));
		}
		if (invite.TtlSeconds == 0)
		{
			throw new ArgumentException("团本邀请必须有有效期", nameof(invite));
		}
		byte[] body = new byte[InviteSize];
		BinaryPrimitives.WriteUInt16LittleEndian(body, invite.Inviter);
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), invite.Target);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), invite.RaidKey);
		body[8] = invite.Mode;
		body[9] = invite.TtlSeconds;
		return body;
	}

	/// <summary>解析邀请帧（自测/回读用）。</summary>
	public static Invite ParseInvite(ReadOnlySpan<byte> body)
	{
		if (body.Length != InviteSize)
		{
			throw new InvalidDataException("团本邀请帧长度非法");
		}
		Invite invite = new Invite(
			BinaryPrimitives.ReadUInt16LittleEndian(body),
			BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)),
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)),
			body[8],
			body[9]);
		if (!Valid(invite.Inviter) || !Valid(invite.Target) || invite.Inviter == invite.Target
			|| invite.RaidKey == 0 || invite.TtlSeconds == 0)
		{
			throw new InvalidDataException("团本邀请帧字段非法");
		}
		return invite;
	}

	/// <summary>编码应答帧（C2S / 回显）。</summary>
	public static byte[] EncodeAnswer(Answer answer)
	{
		ArgumentNullException.ThrowIfNull(answer);
		if (!Valid(answer.Actor) || answer.RaidKey == 0)
		{
			throw new ArgumentException("团本邀请应答字段非法", nameof(answer));
		}
		byte[] body = new byte[AnswerSize];
		BinaryPrimitives.WriteUInt16LittleEndian(body, answer.Actor);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), answer.RaidKey);
		body[6] = answer.Accepted ? AnswerAccept : AnswerReject;
		return body;
	}

	/// <summary>解析应答帧（C2S）。应答位只接受 0/1，其它值一律 <see cref="InvalidDataException"/>。</summary>
	public static Answer ParseAnswer(ReadOnlySpan<byte> body)
	{
		if (body.Length != AnswerSize)
		{
			throw new InvalidDataException("团本邀请应答帧长度非法");
		}
		byte flag = body[6];
		if (flag != AnswerAccept && flag != AnswerReject)
		{
			throw new InvalidDataException("团本邀请应答位非法");
		}
		ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(body);
		if (!Valid(actor))
		{
			throw new InvalidDataException("团本邀请应答人非法");
		}
		return new Answer(actor, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2)), flag == AnswerAccept);
	}

	private static bool Valid(ushort actor)
	{
		return actor != 0 && actor != ushort.MaxValue;
	}

	/// <summary>
	/// 一条待应答的邀请。不可变：每次迁移返回新实例 + 结构化结果，宿主据此决定回帧。
	/// </summary>
	public sealed class Pending
	{
		private Pending(Invite invite, uint raidKey, DateTimeOffset expires, State status, ushort? answeredBy)
		{
			Invite = invite;
			RaidKey = raidKey;
			Expires = expires;
			Status = status;
			AnsweredBy = answeredBy;
		}

		public Invite Invite { get; }

		public uint RaidKey { get; }

		public DateTimeOffset Expires { get; }

		/// <summary>当前状态（属性名避开同名枚举 <see cref="State"/>，否则 C# 名称查找会先命中本属性）。</summary>
		public State Status { get; }

		public ushort? AnsweredBy { get; }

		public bool IsOpen => Status == State.Pending;

		/// <summary>建一条待应答邀请。<paramref name="now"/> 由调用方给，便于测试定时语义。</summary>
		public static Pending Create(Invite invite, DateTimeOffset now)
		{
			ArgumentNullException.ThrowIfNull(invite);
			if (!Valid(invite.Inviter) || !Valid(invite.Target) || invite.Inviter == invite.Target
				|| invite.RaidKey == 0 || invite.TtlSeconds == 0)
			{
				throw new ArgumentException("团本邀请帧字段非法", nameof(invite));
			}
			return new Pending(invite, invite.RaidKey, now.AddSeconds(invite.TtlSeconds), State.Pending, null);
		}

		/// <summary>按当前时间推进过期。返回推进后的实例（未过期则原样返回自身状态）。</summary>
		public Pending Tick(DateTimeOffset now)
		{
			if (Status == State.Pending && now >= Expires)
			{
				return new Pending(Invite, RaidKey, Expires, State.Expired, AnsweredBy);
			}
			return this;
		}

		/// <summary>应答。全部失败路径返回 <see cref="Refusal"/>，不抛异常。</summary>
		public Pending TryAnswer(ushort actor, bool accepted, DateTimeOffset now, out RaidInvitationCn115.Refusal refusal)
		{
			Pending current = Tick(now);
			if (current.Status == State.Expired)
			{
				refusal = RaidInvitationCn115.Refusal.ExpiredInvitation;
				return current;
			}
			if (current.Status != State.Pending)
			{
				refusal = RaidInvitationCn115.Refusal.AlreadyAnswered;
				return current;
			}
			if (actor != Invite.Target)
			{
				refusal = RaidInvitationCn115.Refusal.WrongRecipient;
				return current;
			}
			refusal = RaidInvitationCn115.Refusal.None;
			return new Pending(Invite, RaidKey, Expires, accepted ? State.Accepted : State.Rejected, actor);
		}

		/// <summary>邀请人撤票。</summary>
		public Pending Cancel(ushort byActor, out RaidInvitationCn115.Refusal refusal)
		{
			if (Invite.Inviter != byActor)
			{
				refusal = RaidInvitationCn115.Refusal.WrongRecipient;
				return this;
			}
			if (Status != State.Pending)
			{
				refusal = RaidInvitationCn115.Refusal.NotPending;
				return this;
			}
			refusal = RaidInvitationCn115.Refusal.None;
			return new Pending(Invite, RaidKey, Expires, State.Cancelled, AnsweredBy);
		}
	}
}
