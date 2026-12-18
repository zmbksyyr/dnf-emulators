using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnTownDefinition : IEquatable<CnTownDefinition>

{

	[CompilerGenerated]

	private CnWorldDocument Document__BackingField;



	[CompilerGenerated]

	private int? DungeonWhatMustBeCleared__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnTownArea> Areas__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldIssue> Unsupported__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnTownDefinition);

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



	public int? DungeonWhatMustBeCleared

	{

		[CompilerGenerated]

		get

		{

			return DungeonWhatMustBeCleared__BackingField;

		}

		[CompilerGenerated]

		set

		{

			DungeonWhatMustBeCleared__BackingField = value;

		}

	}



	public ImmutableArray<CnTownArea> Areas

	{

		[CompilerGenerated]

		get

		{

			return Areas__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Areas__BackingField = value;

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



	public CnTownDefinition(CnWorldDocument Document, int? DungeonWhatMustBeCleared, ImmutableArray<CnTownArea> Areas, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.Document__BackingField = Document;

		this.DungeonWhatMustBeCleared__BackingField = DungeonWhatMustBeCleared;

		this.Areas__BackingField = Areas;

		this.Unsupported__BackingField = Unsupported;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnTownDefinition");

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

		P_0.Append(", DungeonWhatMustBeCleared = ");

		P_0.Append(DungeonWhatMustBeCleared.ToString());

		P_0.Append(", Areas = ");

		P_0.Append(Areas.ToString());

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnTownDefinition? left, CnTownDefinition? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnTownDefinition? left, CnTownDefinition? right)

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

		return (((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<CnWorldDocument>.Default.GetHashCode(Document__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(DungeonWhatMustBeCleared__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnTownArea>>.Default.GetHashCode(Areas__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnTownDefinition);

	}



	[CompilerGenerated]

	public bool Equals(CnTownDefinition? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<CnWorldDocument>.Default.Equals(Document__BackingField, other.Document__BackingField) && EqualityComparer<int?>.Default.Equals(DungeonWhatMustBeCleared__BackingField, other.DungeonWhatMustBeCleared__BackingField) && EqualityComparer<ImmutableArray<CnTownArea>>.Default.Equals(Areas__BackingField, other.Areas__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnTownDefinition(CnTownDefinition original)

	{

		Document__BackingField = original.Document__BackingField;

		DungeonWhatMustBeCleared__BackingField = original.DungeonWhatMustBeCleared__BackingField;

		Areas__BackingField = original.Areas__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out CnWorldDocument Document, out int? DungeonWhatMustBeCleared, out ImmutableArray<CnTownArea> Areas, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		Document = this.Document;

		DungeonWhatMustBeCleared = this.DungeonWhatMustBeCleared;

		Areas = this.Areas;

		Unsupported = this.Unsupported;

	}

}

