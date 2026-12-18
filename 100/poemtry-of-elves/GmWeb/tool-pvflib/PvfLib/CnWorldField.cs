using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnWorldField : IEquatable<CnWorldField>

{

	[CompilerGenerated]

	private string Tag__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private int EndByteOffset__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldToken> Values__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnWorldField);

		}

	}



	public string Tag

	{

		[CompilerGenerated]

		get

		{

			return Tag__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Tag__BackingField = value;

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



	public int EndByteOffset

	{

		[CompilerGenerated]

		get

		{

			return EndByteOffset__BackingField;

		}

		[CompilerGenerated]

		set

		{

			EndByteOffset__BackingField = value;

		}

	}



	public ImmutableArray<CnWorldToken> Values

	{

		[CompilerGenerated]

		get

		{

			return Values__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Values__BackingField = value;

		}

	}



	public CnWorldField(string Tag, int ByteOffset, int EndByteOffset, ImmutableArray<CnWorldToken> Values)

	{

		this.Tag__BackingField = Tag;

		this.ByteOffset__BackingField = ByteOffset;

		this.EndByteOffset__BackingField = EndByteOffset;

		this.Values__BackingField = Values;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnWorldField");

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

		P_0.Append("Tag = ");

		P_0.Append((object?)Tag);

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		P_0.Append(", EndByteOffset = ");

		P_0.Append(EndByteOffset.ToString());

		P_0.Append(", Values = ");

		P_0.Append(Values.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnWorldField? left, CnWorldField? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnWorldField? left, CnWorldField? right)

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

		return (((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Tag__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(EndByteOffset__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Values__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnWorldField);

	}



	[CompilerGenerated]

	public bool Equals(CnWorldField? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<string>.Default.Equals(Tag__BackingField, other.Tag__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField) && EqualityComparer<int>.Default.Equals(EndByteOffset__BackingField, other.EndByteOffset__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Values__BackingField, other.Values__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnWorldField(CnWorldField original)

	{

		Tag__BackingField = original.Tag__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		EndByteOffset__BackingField = original.EndByteOffset__BackingField;

		Values__BackingField = original.Values__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out string Tag, out int ByteOffset, out int EndByteOffset, out ImmutableArray<CnWorldToken> Values)

	{

		Tag = this.Tag;

		ByteOffset = this.ByteOffset;

		EndByteOffset = this.EndByteOffset;

		Values = this.Values;

	}

}

