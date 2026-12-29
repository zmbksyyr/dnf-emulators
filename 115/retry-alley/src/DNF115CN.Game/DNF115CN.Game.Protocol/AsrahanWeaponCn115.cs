using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;



























public static class AsrahanWeaponCn115
{
	/// <summary>亚斯兰武器的四系，编号与 PVF 目录前缀 <c>1_fire</c>/<c>2_water</c>/<c>3_wood</c>/<c>4_metal</c> 一一对应。</summary>
	public enum Element : byte
	{
		Fire = 1,
		Water = 2,
		Wood = 3,
		Metal = 4,
	}

	/// <summary>操作种类。</summary>
	public enum Kind : byte
	{
		Inspect = 0,
		Acquire = 1,
		Upgrade = 2,
	}

	/// <summary>一件亚斯兰武器的当前形态：物品号 + 系 + 阶 + 品级。</summary>
	public sealed record Weapon(uint Item, Element Element, byte Stage, byte Grade);

	/// <summary>一次操作请求。</summary>
	public sealed record Action(Kind Kind, ushort Slot, Element Element, byte ExpectedStage);

	/// <summary>属性投影结果（每一项都由表给出，本类只做加总与缩放，不发明数值）。</summary>
	public sealed record Attribute(int Attack, int MagicAttack, int Independent, int ElementDamage, int ElementReinforce)
	{
		public static Attribute Zero { get; } = new Attribute(0, 0, 0, 0, 0);

		public Attribute Add(Attribute other)
		{
			ArgumentNullException.ThrowIfNull(other);
			return new Attribute(
				checked(Attack + other.Attack),
				checked(MagicAttack + other.MagicAttack),
				checked(Independent + other.Independent),
				checked(ElementDamage + other.ElementDamage),
				checked(ElementReinforce + other.ElementReinforce));
		}

		/// <summary>按百分比放大（<paramref name="percent"/> = 100 表示原值），四舍五入。</summary>
		public Attribute Scale(int percent)
		{
			if (percent < 0)
			{
				throw new ArgumentOutOfRangeException(nameof(percent));
			}
			int Mul(int value) => checked((int)Math.Round(value * percent / 100.0));
			return new Attribute(Mul(Attack), Mul(MagicAttack), Mul(Independent), Mul(ElementDamage), Mul(ElementReinforce));
		}
	}

	/// <summary>候选 opcode：未证，0 表示不注册。</summary>
	public const ushort UnverifiedOpCandidate = 0;

	/// <summary>武器阶上限（PVF 侧未给出统一上限，本常量只做线格式位宽保护：stage 是 u8）。</summary>
	public const byte MaxStage = 15;

	/// <summary>请求帧定长：u8 kind | u16 slot | u8 element | u8 stage | 3 字节保留(0)。</summary>
	public const int ActionSize = 8;

	/// <summary>回执帧定长：u16 slot | u8 stage | u8 grade | 5 × i32 属性区 | u32 item = 28 字节。</summary>
	public const int ViewSize = 28;

	/// <summary>是否为合法的四系编号。</summary>
	public static bool IsElement(byte value)
	{
		return value >= (byte)Element.Fire && value <= (byte)Element.Metal;
	}

	public static Element ParseElement(byte value)
	{
		if (!IsElement(value))
		{
			throw new InvalidDataException("亚斯兰武器系别非法");
		}
		return (Element)value;
	}

	/// <summary>
	/// 解析操作请求（8 字节定长）。<b>待逆</b>：字段顺序来自本仓对「操作种类 + 槽位 + 系 + 期望阶」
	/// 这一最小信息集的建模，尚无抓包证据；只用于自测，不接线上路由。
	/// </summary>
	public static Action ParseAction(ReadOnlySpan<byte> body)
	{
		if (body.Length != ActionSize)
		{
			throw new InvalidDataException("亚斯兰武器请求长度非法");
		}
		byte kind = body[0];
		if (kind > (byte)Kind.Upgrade)
		{
			throw new InvalidDataException("亚斯兰武器操作种类未知");
		}
		ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
		if (slot == 0 || slot == ushort.MaxValue)
		{
			throw new InvalidDataException("亚斯兰武器槽位非法");
		}
		if (!IsElement(body[3]))
		{
			throw new InvalidDataException("亚斯兰武器系别非法");
		}
		if (body[4] > MaxStage)
		{
			throw new InvalidDataException("亚斯兰武器阶数越界");
		}
		if (body.Slice(5).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("亚斯兰武器请求保留位非零");
		}
		return new Action((Kind)kind, slot, (Element)body[3], body[4]);
	}

	/// <summary>编码操作请求（与 <see cref="ParseAction"/> 配对，自测用）。</summary>
	public static byte[] BuildAction(Action action)
	{
		ArgumentNullException.ThrowIfNull(action);
		if (action.Slot == 0 || action.Slot == ushort.MaxValue || !IsElement((byte)action.Element)
			|| action.ExpectedStage > MaxStage)
		{
			throw new ArgumentException("亚斯兰武器请求字段非法", nameof(action));
		}
		byte[] body = new byte[ActionSize];
		body[0] = (byte)action.Kind;
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), action.Slot);
		body[3] = (byte)action.Element;
		body[4] = action.ExpectedStage;
		ParseAction(body);
		return body;
	}

	/// <summary>编码武器回执/展示帧（本仓本地格式，<b>非</b>已证客户端帧）。</summary>
	public static byte[] EncodeView(ushort slot, Weapon weapon, Attribute attribute)
	{
		ArgumentNullException.ThrowIfNull(weapon);
		ArgumentNullException.ThrowIfNull(attribute);
		if (slot == 0 || slot == ushort.MaxValue || !IsElement((byte)weapon.Element) || weapon.Stage > MaxStage)
		{
			throw new ArgumentException("亚斯兰武器展示字段非法", nameof(weapon));
		}
		byte[] body = new byte[ViewSize];
		BinaryPrimitives.WriteUInt16LittleEndian(body, slot);
		body[2] = weapon.Stage;
		body[3] = weapon.Grade;
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), attribute.Attack);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), attribute.MagicAttack);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12), attribute.Independent);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16), attribute.ElementDamage);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(20), attribute.ElementReinforce);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(24), weapon.Item);
		return body;
	}

	/// <summary>校验一件武器形态自洽（阶/品级/物品号），供服务层在写库前统一调用。</summary>
	public static void Validate(Weapon weapon)
	{
		ArgumentNullException.ThrowIfNull(weapon);
		if (weapon.Item == 0 || !IsElement((byte)weapon.Element) || weapon.Stage > MaxStage)
		{
			throw new InvalidDataException("亚斯兰武器形态非法");
		}
	}
}
