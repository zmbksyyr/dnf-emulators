using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnMonsterDefinition : IEquatable<CnMonsterDefinition>

{

	[CompilerGenerated]

	private CnWorldDocument Document__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldIssue> Unsupported__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnMonsterDefinition);

		}

	}



	public CnWorldDocument Document

	{

		[CompilerGenerated]

		get

		{

			return Document__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Document__BackingField = value;

		}

	}



	public ImmutableArray<CnWorldIssue> Unsupported

	{

		[CompilerGenerated]

		get

		{

			return Unsupported__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Unsupported__BackingField = value;

		}

	}



	public CnMonsterDefinition(CnWorldDocument Document, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.Document__BackingField = Document;

		this.Unsupported__BackingField = Unsupported;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnMonsterDefinition");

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

		P_0.Append("Document = ");

		P_0.Append(Document);

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnMonsterDefinition? left, CnMonsterDefinition? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnMonsterDefinition? left, CnMonsterDefinition? right)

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

		return (EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<CnWorldDocument>.Default.GetHashCode(Document__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnMonsterDefinition);

	}



	[CompilerGenerated]

	public bool Equals(CnMonsterDefinition? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<CnWorldDocument>.Default.Equals(Document__BackingField, other.Document__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnMonsterDefinition(CnMonsterDefinition original)

	{

		Document__BackingField = original.Document__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out CnWorldDocument Document, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		Document = this.Document;

		Unsupported = this.Unsupported;

	}

}

