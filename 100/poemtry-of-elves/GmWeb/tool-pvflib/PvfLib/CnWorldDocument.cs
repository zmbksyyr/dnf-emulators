using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnWorldDocument : IEquatable<CnWorldDocument>

{

	[CompilerGenerated]

	private CnWorldSource Source__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldToken> Tokens__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldField> Fields__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnWorldDocument);

		}

	}



	public CnWorldSource Source

	{

		[CompilerGenerated]

		get

		{

			return Source__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Source__BackingField = value;

		}

	}



	public ImmutableArray<CnWorldToken> Tokens

	{

		[CompilerGenerated]

		get

		{

			return Tokens__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Tokens__BackingField = value;

		}

	}



	public ImmutableArray<CnWorldField> Fields

	{

		[CompilerGenerated]

		get

		{

			return Fields__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Fields__BackingField = value;

		}

	}



	public CnWorldDocument(CnWorldSource Source, ImmutableArray<CnWorldToken> Tokens, ImmutableArray<CnWorldField> Fields)

	{

		this.Source__BackingField = Source;

		this.Tokens__BackingField = Tokens;

		this.Fields__BackingField = Fields;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnWorldDocument");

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

		P_0.Append("Source = ");

		P_0.Append(Source);

		P_0.Append(", Tokens = ");

		P_0.Append(Tokens.ToString());

		P_0.Append(", Fields = ");

		P_0.Append(Fields.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnWorldDocument? left, CnWorldDocument? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnWorldDocument? left, CnWorldDocument? right)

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

		return ((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<CnWorldSource>.Default.GetHashCode(Source__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Tokens__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldField>>.Default.GetHashCode(Fields__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnWorldDocument);

	}



	[CompilerGenerated]

	public bool Equals(CnWorldDocument? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<CnWorldSource>.Default.Equals(Source__BackingField, other.Source__BackingField) && EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Tokens__BackingField, other.Tokens__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldField>>.Default.Equals(Fields__BackingField, other.Fields__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnWorldDocument(CnWorldDocument original)

	{

		Source__BackingField = original.Source__BackingField;

		Tokens__BackingField = original.Tokens__BackingField;

		Fields__BackingField = original.Fields__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out CnWorldSource Source, out ImmutableArray<CnWorldToken> Tokens, out ImmutableArray<CnWorldField> Fields)

	{

		Source = this.Source;

		Tokens = this.Tokens;

		Fields = this.Fields;

	}

}

