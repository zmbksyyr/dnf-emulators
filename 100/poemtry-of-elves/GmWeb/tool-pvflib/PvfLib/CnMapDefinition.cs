using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnMapDefinition : IEquatable<CnMapDefinition>

{

	[CompilerGenerated]

	private CnWorldDocument Document__BackingField;



	[CompilerGenerated]

	private string? MapType__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> DungeonStartArea__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> PathgatePositions__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> VirtualMovableArea__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnTownTransition> TownTransitions__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnMapMonster> Monsters__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldIssue> Unsupported__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnMapAiCharacter> AiCharacters__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnMapDefinition);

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



	public string? MapType

	{

		[CompilerGenerated]

		get

		{

			return MapType__BackingField;

		}

		[CompilerGenerated]

		set

		{

			MapType__BackingField = value;

		}

	}



	public ImmutableArray<int> DungeonStartArea

	{

		[CompilerGenerated]

		get

		{

			return DungeonStartArea__BackingField;

		}

		[CompilerGenerated]

		set

		{

			DungeonStartArea__BackingField = value;

		}

	}



	public ImmutableArray<int> PathgatePositions

	{

		[CompilerGenerated]

		get

		{

			return PathgatePositions__BackingField;

		}

		[CompilerGenerated]

		set

		{

			PathgatePositions__BackingField = value;

		}

	}



	public ImmutableArray<int> VirtualMovableArea

	{

		[CompilerGenerated]

		get

		{

			return VirtualMovableArea__BackingField;

		}

		[CompilerGenerated]

		set

		{

			VirtualMovableArea__BackingField = value;

		}

	}



	public ImmutableArray<CnTownTransition> TownTransitions

	{

		[CompilerGenerated]

		get

		{

			return TownTransitions__BackingField;

		}

		[CompilerGenerated]

		set

		{

			TownTransitions__BackingField = value;

		}

	}



	public ImmutableArray<CnMapMonster> Monsters

	{

		[CompilerGenerated]

		get

		{

			return Monsters__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Monsters__BackingField = value;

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



	public ImmutableArray<CnMapAiCharacter> AiCharacters

	{

		[CompilerGenerated]

		get

		{

			return AiCharacters__BackingField;

		}

		[CompilerGenerated]

		set

		{

			AiCharacters__BackingField = value;

		}

	}



	public CnMapDefinition(CnWorldDocument Document, string? MapType, ImmutableArray<int> DungeonStartArea, ImmutableArray<int> PathgatePositions, ImmutableArray<int> VirtualMovableArea, ImmutableArray<CnTownTransition> TownTransitions, ImmutableArray<CnMapMonster> Monsters, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.Document__BackingField = Document;

		this.MapType__BackingField = MapType;

		this.DungeonStartArea__BackingField = DungeonStartArea;

		this.PathgatePositions__BackingField = PathgatePositions;

		this.VirtualMovableArea__BackingField = VirtualMovableArea;

		this.TownTransitions__BackingField = TownTransitions;

		this.Monsters__BackingField = Monsters;

		this.Unsupported__BackingField = Unsupported;

		AiCharacters__BackingField = ImmutableArray<CnMapAiCharacter>.Empty;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnMapDefinition");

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

		P_0.Append(", MapType = ");

		P_0.Append((object?)MapType);

		P_0.Append(", DungeonStartArea = ");

		P_0.Append(DungeonStartArea.ToString());

		P_0.Append(", PathgatePositions = ");

		P_0.Append(PathgatePositions.ToString());

		P_0.Append(", VirtualMovableArea = ");

		P_0.Append(VirtualMovableArea.ToString());

		P_0.Append(", TownTransitions = ");

		P_0.Append(TownTransitions.ToString());

		P_0.Append(", Monsters = ");

		P_0.Append(Monsters.ToString());

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		P_0.Append(", AiCharacters = ");

		P_0.Append(AiCharacters.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnMapDefinition? left, CnMapDefinition? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnMapDefinition? left, CnMapDefinition? right)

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

		return ((((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<CnWorldDocument>.Default.GetHashCode(Document__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(MapType__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(DungeonStartArea__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(PathgatePositions__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(VirtualMovableArea__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnTownTransition>>.Default.GetHashCode(TownTransitions__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnMapMonster>>.Default.GetHashCode(Monsters__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnMapAiCharacter>>.Default.GetHashCode(AiCharacters__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnMapDefinition);

	}



	[CompilerGenerated]

	public bool Equals(CnMapDefinition? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<CnWorldDocument>.Default.Equals(Document__BackingField, other.Document__BackingField) && EqualityComparer<string>.Default.Equals(MapType__BackingField, other.MapType__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(DungeonStartArea__BackingField, other.DungeonStartArea__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(PathgatePositions__BackingField, other.PathgatePositions__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(VirtualMovableArea__BackingField, other.VirtualMovableArea__BackingField) && EqualityComparer<ImmutableArray<CnTownTransition>>.Default.Equals(TownTransitions__BackingField, other.TownTransitions__BackingField) && EqualityComparer<ImmutableArray<CnMapMonster>>.Default.Equals(Monsters__BackingField, other.Monsters__BackingField) && EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnMapAiCharacter>>.Default.Equals(AiCharacters__BackingField, other.AiCharacters__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnMapDefinition(CnMapDefinition original)

	{

		Document__BackingField = original.Document__BackingField;

		MapType__BackingField = original.MapType__BackingField;

		DungeonStartArea__BackingField = original.DungeonStartArea__BackingField;

		PathgatePositions__BackingField = original.PathgatePositions__BackingField;

		VirtualMovableArea__BackingField = original.VirtualMovableArea__BackingField;

		TownTransitions__BackingField = original.TownTransitions__BackingField;

		Monsters__BackingField = original.Monsters__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

		AiCharacters__BackingField = original.AiCharacters__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out CnWorldDocument Document, out string? MapType, out ImmutableArray<int> DungeonStartArea, out ImmutableArray<int> PathgatePositions, out ImmutableArray<int> VirtualMovableArea, out ImmutableArray<CnTownTransition> TownTransitions, out ImmutableArray<CnMapMonster> Monsters, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		Document = this.Document;

		MapType = this.MapType;

		DungeonStartArea = this.DungeonStartArea;

		PathgatePositions = this.PathgatePositions;

		VirtualMovableArea = this.VirtualMovableArea;

		TownTransitions = this.TownTransitions;

		Monsters = this.Monsters;

		Unsupported = this.Unsupported;

	}

}

