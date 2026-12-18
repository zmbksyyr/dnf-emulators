using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnDungeonDefinition : IEquatable<CnDungeonDefinition>

{

	[CompilerGenerated]

	private CnWorldDocument Document__BackingField;



	[CompilerGenerated]

	private int? MinimumRequiredLevel__BackingField;



	[CompilerGenerated]

	private int? BasisLevel__BackingField;



	[CompilerGenerated]

	private int? DesignatedDifficulty__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnDungeonMaze> Mazes__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldIssue> Unsupported__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnDungeonDefinition);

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



	public int? MinimumRequiredLevel

	{

		[CompilerGenerated]

		get

		{

			return MinimumRequiredLevel__BackingField;

		}

		[CompilerGenerated]

		set

		{

			MinimumRequiredLevel__BackingField = value;

		}

	}



	public int? BasisLevel

	{

		[CompilerGenerated]

		get

		{

			return BasisLevel__BackingField;

		}

		[CompilerGenerated]

		set

		{

			BasisLevel__BackingField = value;

		}

	}



	public int? DesignatedDifficulty

	{

		[CompilerGenerated]

		get

		{

			return DesignatedDifficulty__BackingField;

		}

		[CompilerGenerated]

		set

		{

			DesignatedDifficulty__BackingField = value;

		}

	}



	public ImmutableArray<CnDungeonMaze> Mazes

	{

		[CompilerGenerated]

		get

		{

			return Mazes__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Mazes__BackingField = value;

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



	public CnDungeonDefinition(CnWorldDocument Document, int? MinimumRequiredLevel, int? BasisLevel, int? DesignatedDifficulty, ImmutableArray<CnDungeonMaze> Mazes, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.Document__BackingField = Document;

		this.MinimumRequiredLevel__BackingField = MinimumRequiredLevel;

		this.BasisLevel__BackingField = BasisLevel;

		this.DesignatedDifficulty__BackingField = DesignatedDifficulty;

		this.Mazes__BackingField = Mazes;

		this.Unsupported__BackingField = Unsupported;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnDungeonDefinition");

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

		P_0.Append(", MinimumRequiredLevel = ");

		P_0.Append(MinimumRequiredLevel.ToString());

		P_0.Append(", BasisLevel = ");

		P_0.Append(BasisLevel.ToString());

		P_0.Append(", DesignatedDifficulty = ");

		P_0.Append(DesignatedDifficulty.ToString());

		P_0.Append(", Mazes = ");

		P_0.Append(Mazes.ToString());

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnDungeonDefinition? left, CnDungeonDefinition? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnDungeonDefinition? left, CnDungeonDefinition? right)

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

		return (((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<CnWorldDocument>.Default.GetHashCode(Document__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(MinimumRequiredLevel__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(BasisLevel__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(DesignatedDifficulty__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnDungeonMaze>>.Default.GetHashCode(Mazes__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnDungeonDefinition);

	}



	[CompilerGenerated]

	public bool Equals(CnDungeonDefinition? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<CnWorldDocument>.Default.Equals(Document__BackingField, other.Document__BackingField) && EqualityComparer<int?>.Default.Equals(MinimumRequiredLevel__BackingField, other.MinimumRequiredLevel__BackingField) && EqualityComparer<int?>.Default.Equals(BasisLevel__BackingField, other.BasisLevel__BackingField) && EqualityComparer<int?>.Default.Equals(DesignatedDifficulty__BackingField, other.DesignatedDifficulty__BackingField) && EqualityComparer<ImmutableArray<CnDungeonMaze>>.Default.Equals(Mazes__BackingField, other.Mazes__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnDungeonDefinition(CnDungeonDefinition original)

	{

		Document__BackingField = original.Document__BackingField;

		MinimumRequiredLevel__BackingField = original.MinimumRequiredLevel__BackingField;

		BasisLevel__BackingField = original.BasisLevel__BackingField;

		DesignatedDifficulty__BackingField = original.DesignatedDifficulty__BackingField;

		Mazes__BackingField = original.Mazes__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out CnWorldDocument Document, out int? MinimumRequiredLevel, out int? BasisLevel, out int? DesignatedDifficulty, out ImmutableArray<CnDungeonMaze> Mazes, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		Document = this.Document;

		MinimumRequiredLevel = this.MinimumRequiredLevel;

		BasisLevel = this.BasisLevel;

		DesignatedDifficulty = this.DesignatedDifficulty;

		Mazes = this.Mazes;

		Unsupported = this.Unsupported;

	}

}

