using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnChannelNumber : IEquatable<CnChannelNumber>

{

	[CompilerGenerated]

	private byte Type__BackingField;



	[CompilerGenerated]

	private int RawValue__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnChannelNumber);

		}

	}



	public byte Type

	{

		[CompilerGenerated]

		get

		{

			return Type__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Type__BackingField = value;

		}

	}



	public int RawValue

	{

		[CompilerGenerated]

		get

		{

			return RawValue__BackingField;

		}

		[CompilerGenerated]

		set

		{

			RawValue__BackingField = value;

		}

	}



	public int ByteOffset

	{

		[CompilerGenerated]

		get

		{

			return ByteOffset__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ByteOffset__BackingField = value;

		}

	}



	public int? IntegerValue

	{

		get

		{

			if (Type != 0)

			{

				return null;

			}

			return RawValue;

		}

	}



	public float? FloatValue

	{

		get

		{

			if (Type != 2)

			{

				return null;

			}

			return BitConverter.Int32BitsToSingle(RawValue);

		}

	}



	public CnChannelNumber(byte Type, int RawValue, int ByteOffset)

	{

		this.Type__BackingField = Type;

		this.RawValue__BackingField = RawValue;

		this.ByteOffset__BackingField = ByteOffset;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnChannelNumber");

		stringBuilder.Append(" { ");

		if (A(stringBuilder))

		{

			stringBuilder.Append(' ');

		}

		stringBuilder.Append('}');

		return stringBuilder.ToString();

	}



	[CompilerGenerated]

	private bool A(StringBuilder P_0)

	{

		RuntimeHelpers.EnsureSufficientExecutionStack();

		P_0.Append("Type = ");

		P_0.Append(Type.ToString());

		P_0.Append(", RawValue = ");

		P_0.Append(RawValue.ToString());

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		P_0.Append(", IntegerValue = ");

		P_0.Append(IntegerValue.ToString());

		P_0.Append(", FloatValue = ");

		P_0.Append(FloatValue.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnChannelNumber? left, CnChannelNumber? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnChannelNumber? left, CnChannelNumber? right)

	{

		if ((object)left != right)

		{

			return left?.Equals(right) ?? false;

		}

		return true;

	}



	[CompilerGenerated]

	public override int GetHashCode()

	{

		return ((EqualityComparer<System.Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<byte>.Default.GetHashCode(Type__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(RawValue__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnChannelNumber);

	}



	[CompilerGenerated]

	public bool Equals(CnChannelNumber? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<byte>.Default.Equals(Type__BackingField, other.Type__BackingField) && EqualityComparer<int>.Default.Equals(RawValue__BackingField, other.RawValue__BackingField))

			{

				return EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnChannelNumber(CnChannelNumber original)

	{

		Type__BackingField = original.Type__BackingField;

		RawValue__BackingField = original.RawValue__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out byte Type, out int RawValue, out int ByteOffset)

	{

		Type = this.Type;

		RawValue = this.RawValue;

		ByteOffset = this.ByteOffset;

	}

}

