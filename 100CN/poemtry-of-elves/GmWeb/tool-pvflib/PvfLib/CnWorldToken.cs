using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnWorldToken : IEquatable<CnWorldToken>

{

	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private byte Type__BackingField;



	[CompilerGenerated]

	private int Value__BackingField;



	[CompilerGenerated]

	private string? Reference__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnWorldToken);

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



	public int Value

	{

		[CompilerGenerated]

		get

		{

			return Value__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Value__BackingField = value;

		}

	}



	public string? Reference

	{

		[CompilerGenerated]

		get

		{

			return Reference__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Reference__BackingField = value;

		}

	}



	public CnWorldToken(int ByteOffset, byte Type, int Value, string? Reference)

	{

		this.ByteOffset__BackingField = ByteOffset;

		this.Type__BackingField = Type;

		this.Value__BackingField = Value;

		this.Reference__BackingField = Reference;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnWorldToken");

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

		P_0.Append("ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		P_0.Append(", Type = ");

		P_0.Append(Type.ToString());

		P_0.Append(", Value = ");

		P_0.Append(Value.ToString());

		P_0.Append(", Reference = ");

		P_0.Append((object?)Reference);

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnWorldToken? left, CnWorldToken? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnWorldToken? left, CnWorldToken? right)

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

		return (((EqualityComparer<System.Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<byte>.Default.GetHashCode(Type__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Value__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Reference__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnWorldToken);

	}



	[CompilerGenerated]

	public bool Equals(CnWorldToken? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField) && EqualityComparer<byte>.Default.Equals(Type__BackingField, other.Type__BackingField) && EqualityComparer<int>.Default.Equals(Value__BackingField, other.Value__BackingField))

			{

				return EqualityComparer<string>.Default.Equals(Reference__BackingField, other.Reference__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnWorldToken(CnWorldToken original)

	{

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		Type__BackingField = original.Type__BackingField;

		Value__BackingField = original.Value__BackingField;

		Reference__BackingField = original.Reference__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int ByteOffset, out byte Type, out int Value, out string? Reference)

	{

		ByteOffset = this.ByteOffset;

		Type = this.Type;

		Value = this.Value;

		Reference = this.Reference;

	}

}

