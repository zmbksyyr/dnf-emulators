using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 时装染色 / 外观预设 / 时装选项 / 角色改名 —— S2C 回包的**纯字节层**
 * ============================================================================
 * 本文件不碰连接、不碰数据库、不碰日志：只做「字段表 → 字节」和「字节 → 断言」，
 * 因此可以被离线自测程序单独编译（work\avreply\selftest）逐字节对拍。
 * 证据、每个字段的 RVA 见 work\evidence\reply_shapes.md。
 *
 * 帧层（56.2.17 客户端，双向证过，见 dnf115cn-103-mainline\references\s2c-frame-layout.md）：
 *     body = 01 | payload | fold[4] | sentinel(!=0) | 00×pad
 *     fold(b) b = 01||payload, d = MD5(b)
 *     fold[0]=d[13]^d[8]^d[10]^d[0]^0x81   fold[1]=d[12]^d[5]^d[9]^d[1]^0x78
 *     fold[2]=d[14]^d[4]^d[6]^d[2]^0x1a    fold[3]=d[15]^d[7]^d[11]^d[3]^0xbf
 * 首字节 01 = 分派层的成功标志（alt 处理器形参 dl 就是从这一字节来：四个处理器开局
 * 都是 test dl,dl / je <失败支>），因此**任何成功回包都必须带它**；补零由加密层的
 * 块对齐完成，本文件不补。
 * ============================================================================
 */

/// <summary>四个功能各自的 S2C 号与其客户端解析器通道（cat 见 <see cref="Cn115AvatarReplyShapes.Category"/>）。</summary>
public enum Cn115AvatarReplyKind
{
	/// <summary>时装染色：S2C 490，**只有 cat0（通知表）**，解析器 0x341f910。</summary>
	Dye = 0,

	/// <summary>外观预设：S2C 1586，应答走 cat1，解析器 0x8b1f10（ReadBytes(6)）。</summary>
	Preset = 1,

	/// <summary>时装选项：S2C 1450，**只有 cat1（应答表）**，解析器 0x8bee90。</summary>
	Option = 2,

	/// <summary>角色改名：S2C 135，成功应答走 cat1，解析器 0x4f659c0（0 读取）。</summary>
	Rename = 3
}

/// <summary>染色列表的一行（形状已证实，字段语义见 reply_shapes.md §2.1）。</summary>
public readonly record struct Cn115DyeRow(ushort Item, byte DyeType, uint Color, byte Flag);

/// <summary>
/// C2S 1586 的规范形状：客户端前三处发送点写 3 字节，第 4 处发送点
/// （RVA 0x0CBCA40 / VA 0x140CBCA40）经 0x1DAB70 写 6 字节。
/// <para>3 B 形态：<c>[0]=Action</c>、<c>[1]=PresetIndex</c>、<c>[2]=Flag</c>（前三处 sender 的
/// <c>mov r8d,3</c> 已由 IDA 逐条确认）。</para>
/// <para>6 B 形态：<c>[0..3]=00 00 00 00</c>、<c>[4]=PresetIndex</c>、<c>[5]=skipApply</c>
/// （第 4 处 sender 在 0x140CBCA40 内先用 4 个零初始化 dword，再写当前槽号，最后写 0；
/// 与 S2C 6 B 的 <c>[4]=preset / [5]=applyFlag</c> 布局对应）。</para>
/// <para>规范化为同一 record：6 B 的 <c>[5]=0</c> 表示客户端要走「应用」分支，因此映射为
/// <c>Flag=1</c>；<c>[5]≠0</c> 映射为 <c>Flag=0</c>。服务端不因 6 B 形态写任何部位表。</para>
/// <para>线上 AES 块会把上述 3 B / 6 B 补零到 16 B；处理器见到的 <see cref="Cn115AvatarReplyShapes.PresetRequestCipherBodyLength"/>
/// 形态按同一个字段表解析，尾部 10 B 必须全零。</para>
/// </summary>
public readonly record struct Cn115PresetRequest(byte Action, byte PresetIndex, byte Flag)
{
	/// <summary>客户端这条请求是否表达「应用第 PresetIndex 号预设」。仅 Flag≠0 时成立。</summary>
	public bool WantsApply => Flag != 0;

	public string Describe()
	{
		return $"action=0x{Action:X2} slot={PresetIndex} flag={Flag} apply={(WantsApply ? 1 : 0)}";
	}
}

/// <summary>时装选项回显的一对（对应客户端 8bee90 的两次 ReadU32）。</summary>
public readonly record struct Cn115OptionPair(uint First, uint Second);

/// <summary>body = 01 | payload | fold4 | sentinel。折叠算法与客户端抓包逐帧一致。</summary>
public static class Cn115AvatarReplyFrame
{
	public const byte Marker = 0x01;

	/// <summary>非零边界哨兵。真服取 0x33..0x45，客户端只要求非零。</summary>
	public const byte DefaultSentinel = 0x40;

	public const int TrailerBytes = 5;

	/// <summary>这批小回包的业务体上限（护栏，不是协议常量）。</summary>
	public const int MaxBusinessBytes = 400;

	private static readonly byte[] Mix = { 0x81, 0x78, 0x1A, 0xBF };

	private static readonly int[][] DigestIndex =
	{
		new[] { 13, 8, 10, 0 },
		new[] { 12, 5, 9, 1 },
		new[] { 14, 4, 6, 2 },
		new[] { 15, 7, 11, 3 }
	};

	/// <summary>4 字节折叠，输入 = marker + payload（不含自身与哨兵）。</summary>
	public static byte[] Fold(ReadOnlySpan<byte> business)
	{
		Span<byte> digest = stackalloc byte[16];
		MD5.HashData(business, digest);
		byte[] fold = new byte[4];
		for (int i = 0; i < 4; i++)
		{
			int[] index = DigestIndex[i];
			fold[i] = (byte)(digest[index[0]] ^ digest[index[1]] ^ digest[index[2]] ^ digest[index[3]] ^ Mix[i]);
		}
		return fold;
	}

	/// <summary>组 body：marker + payload + fold + sentinel。不补零（加密层按块补）。</summary>
	public static byte[] Wrap(ReadOnlySpan<byte> payload, byte sentinel = DefaultSentinel)
	{
		if (sentinel == 0)
		{
			throw new ArgumentOutOfRangeException(nameof(sentinel), "boundary sentinel must be non-zero");
		}
		int businessLength = payload.Length + 1;
		if (businessLength > MaxBusinessBytes)
		{
			throw new ArgumentOutOfRangeException(nameof(payload), $"payload {payload.Length}B exceeds {MaxBusinessBytes - 1}B");
		}
		byte[] business = new byte[businessLength];
		business[0] = Marker;
		payload.CopyTo(business.AsSpan(1));
		byte[] body = new byte[businessLength + TrailerBytes];
		business.CopyTo(body.AsSpan(0));
		Fold(business).CopyTo(body.AsSpan(businessLength));
		body[businessLength + 4] = sentinel;
		return body;
	}

	/// <summary>反向校验：找回业务体长度并验折叠（自测用；运行期只做发送前断言）。</summary>
	public static bool TryVerify(ReadOnlySpan<byte> body, out int businessLength, out string? error)
	{
		businessLength = 0;
		if (body.Length < 1 + TrailerBytes)
		{
			error = $"body {body.Length}B shorter than marker+trailer";
			return false;
		}
		if (body[0] != Marker)
		{
			error = $"marker 0x{body[0]:X2} != 0x01";
			return false;
		}
		for (int length = 1; length + TrailerBytes <= body.Length; length++)
		{
			if (body[length + 4] == 0)
			{
				continue;
			}
			byte[] expected = Fold(body[..length]);
			if (expected.AsSpan().SequenceEqual(body.Slice(length, 4)))
			{
				businessLength = length;
				error = null;
				return true;
			}
		}
		error = "no fold match";
		return false;
	}
}

/// <summary>
/// 四条 S2C 的字段表（RVA 证据见 reply_shapes.md）。每个构造器都会先做长度/上界断言，
/// 断言不过直接抛，调用方据此不发包（宁可不刷新，也不发形状不符的帧）。
/// </summary>
public static class Cn115AvatarReplyShapes
{
	public const ushort DyeOpCode = 490;

	public const ushort PresetOpCode = 1586;

	public const ushort OptionOpCode = 1450;

	public const ushort RenameOpCode = 135;

	/// <summary>染色列表行数上限（u8 计数，且护栏避免超大帧）。</summary>
	public const int MaxDyeRows = 64;

	/// <summary>选项回显行数上限。</summary>
	public const int MaxOptionRows = 64;

	/// <summary>
	/// C2S 1586 的 3 B 定长体：前三处发送点（0x089C68E / 0x089C886 / 0x08B5642）都是
	/// `mov r8d,3` + `call 0x1dab70(stream, buf, 3)`，buf = [action, slot, flag]。
	/// </summary>
	public const int PresetRequestBodyLength = 3;

	/// <summary>
	/// C2S 1586 的 6 B 定长体：第 4 处发送点 VA 0x140CBCA40 / RVA 0x0CBCA40，
	/// `sub_1401DAB70(builder, &amp;zero4, 6)`；零 4 字节 + 当前槽号 + 0。
	/// </summary>
	public const int PresetRequestBodyLengthLong = 6;

	/// <summary>
	/// C2S 1586 在 AES 槽（<c>1586 % 14 = 4</c>）解密后的块长：3 B / 6 B 明文都会被
	/// <see cref="Cn115CipherDispatch"/> 补零到 16 B。处理器拿到的是这 16 B，不是 3/6。
	/// </summary>
	public const int PresetRequestCipherBodyLength = 16;

	/// <summary>
	/// 客户端解析器所在的表：cat0 = 通知表 0x10431530，cat1 = 应答表 0x10431528。
	/// 490 只在 cat0 注册（0x341ac8c → 0x341f910）；1450 只在 cat1 注册（0x8becaa → 0x8bee90）；
	/// 1586/135 两表都有，成功回包走 cat1（0x8b3f45 → 0x8b1f10 / 0x4f773c7 → 0x4f659c0）。
	/// 喂错表 = 落到另一个函数 = 读序不同 = 0xC0000005@0x75a45e0。
	/// </summary>
	public static byte Category(Cn115AvatarReplyKind kind)
	{
		return kind == Cn115AvatarReplyKind.Dye ? (byte)0 : (byte)1;
	}

	public static ushort OpCode(Cn115AvatarReplyKind kind)
	{
		return kind switch
		{
			Cn115AvatarReplyKind.Dye => DyeOpCode,
			Cn115AvatarReplyKind.Preset => PresetOpCode,
			Cn115AvatarReplyKind.Option => OptionOpCode,
			Cn115AvatarReplyKind.Rename => RenameOpCode,
			_ => throw new ArgumentOutOfRangeException(nameof(kind))
		};
	}

	/// <summary>
	/// 490 / cat0：u8 保留 | u32 通知数 | u8 N | N×{u16, u8, u32, u8}。
	/// 读序：0x341f953 ReadU8 / 0x341f95d ReadU32 / 0x341f96c ReadU8，
	///       每行 0x341fb17 ReadU16 / 0x341fb25 ReadU8 / 0x341fb2e ReadU32 / 0x341fb42 ReadU8。
	/// </summary>
	public static byte[] DyeList(byte reserved, uint notificationValue, IReadOnlyList<Cn115DyeRow> rows)
	{
		ArgumentNullException.ThrowIfNull(rows);
		if (rows.Count > MaxDyeRows)
		{
			throw new ArgumentOutOfRangeException(nameof(rows), $"{rows.Count} dye rows exceeds {MaxDyeRows}");
		}
		byte[] payload = new byte[6 + rows.Count * 8];
		payload[0] = reserved;
		BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(1), notificationValue);
		payload[5] = (byte)rows.Count;
		int offset = 6;
		foreach (Cn115DyeRow row in rows)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset), row.Item);
			payload[offset + 2] = row.DyeType;
			BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(offset + 3), row.Color);
			payload[offset + 7] = row.Flag;
			offset += 8;
		}
		return payload;
	}

	/// <summary>
	/// 1586 / cat1：**固定 6 字节**，[0..3] 处理器读了不用，[4]=预设号，[5]=非零则跳过「应用」。
	/// 读序：0x8b1f1c mov edx,6 → 0x8b1f3a call 0x75a4590 (ReadBytes(6))；
	///       0x8b1f4b movzx ebx,byte[rsp+0x34]（=第 5 字节）；0x8b1f5a cmp byte[rsp+0x35],0（=第 6 字节）。
	/// 注意：体短于 6 字节会走到 0x75a45e0（mov [0],0）= 客户端必崩，所以这里是硬长度断言。
	/// </summary>
	public static byte[] PresetResult(byte presetIndex, bool apply)
	{
		byte[] payload = new byte[6];
		payload[4] = presetIndex;
		payload[5] = apply ? (byte)0 : (byte)1;
		return payload;
	}

	/// <summary>
	/// 1450 / cat1：u8 | u8 N | N×{u32, u32}（与 C2S 同形，客户端用它重建列表）。
	/// 读序：0x8beedd ReadU8 / 0x8beeea ReadU8(count) / 循环 0x8bef15 ReadU32 + 0x8bef1e ReadU32。
	/// </summary>
	public static byte[] OptionEcho(byte kind, IReadOnlyList<Cn115OptionPair> rows)
	{
		ArgumentNullException.ThrowIfNull(rows);
		if (rows.Count > MaxOptionRows)
		{
			throw new ArgumentOutOfRangeException(nameof(rows), $"{rows.Count} option rows exceeds {MaxOptionRows}");
		}
		byte[] payload = new byte[2 + rows.Count * 8];
		payload[0] = kind;
		payload[1] = (byte)rows.Count;
		int offset = 2;
		foreach (Cn115OptionPair row in rows)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(offset), row.First);
			BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(offset + 4), row.Second);
			offset += 8;
		}
		return payload;
	}

	/// <summary>
	/// 135 / cat1：成功回包**恰好 0 字节**。解析器 0x4f659c0 两条支路（dl≠0 与 dl=0）
	/// 都没有任何 reader 调用，成功支尾调用 0x3afe520 = `mov byte [rcx+0x1858],1 ; ret`。
	/// ⇒ 空 payload，body 只有 marker + fold + 哨兵。
	/// </summary>
	public static byte[] RenameAccepted()
	{
		return Array.Empty<byte>();
	}

	/// <summary>
	/// 从 C2S 1450 体里取出「回显形状」。证据（0x8bc260）：u8 kind → 0x1dacd0；
	/// u8 count（= 8 字节元素数，(end-begin)>>3）→ 0x1dacd0；每条 mov edx,[rbx] / mov edx,[rbx+4] → 0x1dacf0。
	/// 长度 ≠ 2+8n 就返回 false，调用方据此不发。
	/// </summary>
	public static bool TryReadOptionEcho(ReadOnlySpan<byte> request, out byte kind, out Cn115OptionPair[] rows)
	{
		kind = 0;
		rows = Array.Empty<Cn115OptionPair>();
		if (request.Length < 2)
		{
			return false;
		}
		int count = request[1];
		if (request.Length != 2 + count * 8)
		{
			return false;
		}
		Cn115OptionPair[] parsed = new Cn115OptionPair[count];
		for (int i = 0; i < count; i++)
		{
			ReadOnlySpan<byte> slice = request.Slice(2 + i * 8, 8);
			parsed[i] = new Cn115OptionPair(BinaryPrimitives.ReadUInt32LittleEndian(slice), BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(4)));
		}
		kind = request[0];
		rows = parsed;
		return true;
	}

	/// <summary>
	/// 从 C2S 1586 体里解析 IDA 已确认的定长形状：
	/// <list type="bullet">
	/// <item>3 B：<c>[action][slot][flag]</c>（0x1DAB70 的 r8d=3，三处 sender 一致）。</item>
	/// <item>6 B：<c>[0..3]=0</c>、<c>[4]=slot</c>、<c>[5]=skipApply</c>（VA 0x140CBCA40 的第 4 处 sender）。
	/// 将 <c>[5]==0</c> 规范化为 <c>Flag=1</c>（应用），<c>[5]!=0</c> 规范化为 <c>Flag=0</c>。</item>
	/// <item>16 B：上面的 3 B / 6 B 经 AES 槽加密前的零填充块（<see cref="PresetRequestCipherBodyLength"/>）。
	/// 这是处理器真正拿到的长度；不认它 = 线上仍全部拒绝。</item>
	/// </list>
	/// 其他长度一律拒绝。旧实现按「3 + 5n」读，把真实请求的 [2] 当条数，于是 {action,slot,0}
	/// 被读成「0 条」，Save→Replace 先 DELETE 该槽 = 把预设清空（本次要修的 bug）。
	/// </summary>
	public static bool TryReadPresetRequest(ReadOnlySpan<byte> request, out Cn115PresetRequest parsed, out string? error)
	{
		parsed = default;
		error = null;
		if (request.Length == PresetRequestBodyLength)
		{
			parsed = new Cn115PresetRequest(request[0], request[1], request[2]);
			return true;
		}
		if (request.Length == PresetRequestBodyLengthLong
			&& request[0] == 0 && request[1] == 0 && request[2] == 0 && request[3] == 0)
		{
			byte flag = request[5] == 0 ? (byte)1 : (byte)0;
			parsed = new Cn115PresetRequest(0, request[4], flag);
			return true;
		}
		if (request.Length == PresetRequestCipherBodyLength)
		{
			bool prefix4Zero = request[0] == 0 && request[1] == 0 && request[2] == 0 && request[3] == 0;
			bool tail10Zero = AllZero(request.Slice(6));
			if (prefix4Zero && tail10Zero && (request[4] != 0 || request[5] != 0))
			{
				byte flag = request[5] == 0 ? (byte)1 : (byte)0;
				parsed = new Cn115PresetRequest(0, request[4], flag);
				return true;
			}
			if (AllZero(request.Slice(3)))
			{
				parsed = new Cn115PresetRequest(request[0], request[1], request[2]);
				return true;
			}
		}
		error = $"preset request {request.Length}B is neither 3B [action,slot,flag], 6B [0000,slot,skipApply], nor 16B zero-padded form";
		return false;
	}

	private static bool AllZero(ReadOnlySpan<byte> bytes)
	{
		foreach (byte value in bytes)
		{
			if (value != 0)
			{
				return false;
			}
		}
		return true;
	}

	/// <summary>
	/// 从 1586 请求体重建「部位 → 实例」表。<b>恒 false</b>，这是由请求本身不含实例表决定的：
	/// 3 字节和 6 字节形状里都没有任何一字节是条目数或部位表（见 <see cref="Cn115PresetRequest"/>）。
	/// 预设记录活在客户端（0x38 字节/条，含各部位外观），请求只带槽号 ⇒ 服务端无从得知要写哪几件。
	/// 调用方拿到 false 就**绝不能**调 Save（旧路径正是靠这条把槽写空的）。
	/// </summary>
	public static bool TryReadPresetParts(ReadOnlySpan<byte> request, out (int Part, long Instance)[] parts)
	{
		parts = Array.Empty<(int, long)>();
		return false;
	}

	/// <summary>发送前断言。返回 null = 形状合格；否则返回人类可读的原因（调用方据此不发）。</summary>
	public static string? Validate(Cn115AvatarReplyKind kind, ReadOnlySpan<byte> payload)
	{
		switch (kind)
		{
		case Cn115AvatarReplyKind.Dye:
			if (payload.Length < 6)
			{
				return $"dye payload {payload.Length}B < 6B prefix";
			}
			if (payload[5] > MaxDyeRows)
			{
				return $"dye row count {payload[5]} > {MaxDyeRows}";
			}
			if (payload.Length != 6 + payload[5] * 8)
			{
				return $"dye payload {payload.Length}B != 6 + 8*{payload[5]}";
			}
			return null;
		case Cn115AvatarReplyKind.Preset:
			return payload.Length == 6 ? null : $"preset payload {payload.Length}B != 6B (ReadBytes(6) client-side)";
		case Cn115AvatarReplyKind.Option:
			if (payload.Length < 2)
			{
				return $"option payload {payload.Length}B < 2B prefix";
			}
			if (payload[1] > MaxOptionRows)
			{
				return $"option row count {payload[1]} > {MaxOptionRows}";
			}
			if (payload.Length != 2 + payload[1] * 8)
			{
				return $"option payload {payload.Length}B != 2 + 8*{payload[1]}";
			}
			return null;
		case Cn115AvatarReplyKind.Rename:
			return payload.Length == 0 ? null : $"rename payload {payload.Length}B != 0 (client reads nothing)";
		default:
			return "unknown reply kind";
		}
	}
}
