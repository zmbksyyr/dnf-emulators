using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnDungeonMaze : IEquatable<CnDungeonMaze>

{

	[CompilerGenerated]

	private int Ordinal__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private int EndByteOffset__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> Size__BackingField;



	[CompilerGenerated]

	private string? Greed__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnMazeMap> Maps__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> StartMap__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> BossMap__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> QuestConnection__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldField> RawFields__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldIssue> Unsupported__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnMazeMapSelection> MapSelections__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnDungeonMaze);

		}

	}



	public int Ordinal

	{

		[CompilerGenerated]

		get

		{

			return Ordinal__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Ordinal__BackingField = value;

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



	public ImmutableArray<int> Size

	{

		[CompilerGenerated]

		get

		{

			return Size__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Size__BackingField = value;

		}

	}



	public string? Greed

	{

		[CompilerGenerated]

		get

		{

			return Greed__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Greed__BackingField = value;

		}

	}



	public ImmutableArray<CnMazeMap> Maps

	{

		[CompilerGenerated]

		get

		{

			return Maps__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Maps__BackingField = value;

		}

	}



	public ImmutableArray<int> StartMap

	{

		[CompilerGenerated]

		get

		{

			return StartMap__BackingField;

		}

		[CompilerGenerated]

		set

		{

			StartMap__BackingField = value;

		}

	}



	public ImmutableArray<int> BossMap

	{

		[CompilerGenerated]

		get

		{

			return BossMap__BackingField;

		}

		[CompilerGenerated]

		set

		{

			BossMap__BackingField = value;

		}

	}



	public ImmutableArray<int> QuestConnection

	{

		[CompilerGenerated]

		get

		{

			return QuestConnection__BackingField;

		}

		[CompilerGenerated]

		set

		{

			QuestConnection__BackingField = value;

		}

	}



	public ImmutableArray<CnWorldField> RawFields

	{

		[CompilerGenerated]

		get

		{

			return RawFields__BackingField;

		}

		[CompilerGenerated]

		set

		{

			RawFields__BackingField = value;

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



	public ImmutableArray<CnMazeMapSelection> MapSelections

	{

		[CompilerGenerated]

		get

		{

			return MapSelections__BackingField;

		}

		[CompilerGenerated]

		set

		{

			MapSelections__BackingField = value;

		}

	}



	public CnDungeonMaze(int Ordinal, int ByteOffset, int EndByteOffset, ImmutableArray<int> Size, string? Greed, ImmutableArray<CnMazeMap> Maps, ImmutableArray<int> StartMap, ImmutableArray<int> BossMap, ImmutableArray<int> QuestConnection, ImmutableArray<CnWorldField> RawFields, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.Ordinal__BackingField = Ordinal;

		this.ByteOffset__BackingField = ByteOffset;

		this.EndByteOffset__BackingField = EndByteOffset;

		this.Size__BackingField = Size;

		this.Greed__BackingField = Greed;

		this.Maps__BackingField = Maps;

		this.StartMap__BackingField = StartMap;

		this.BossMap__BackingField = BossMap;

		this.QuestConnection__BackingField = QuestConnection;

		this.RawFields__BackingField = RawFields;

		this.Unsupported__BackingField = Unsupported;

		MapSelections__BackingField = ImmutableArray<CnMazeMapSelection>.Empty;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnDungeonMaze");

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

		P_0.Append("Ordinal = ");

		P_0.Append(Ordinal.ToString());

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		P_0.Append(", EndByteOffset = ");

		P_0.Append(EndByteOffset.ToString());

		P_0.Append(", Size = ");

		P_0.Append(Size.ToString());

		P_0.Append(", Greed = ");

		P_0.Append((object?)Greed);

		P_0.Append(", Maps = ");

		P_0.Append(Maps.ToString());

		P_0.Append(", StartMap = ");

		P_0.Append(StartMap.ToString());

		P_0.Append(", BossMap = ");

		P_0.Append(BossMap.ToString());

		P_0.Append(", QuestConnection = ");

		P_0.Append(QuestConnection.ToString());

		P_0.Append(", RawFields = ");

		P_0.Append(RawFields.ToString());

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		P_0.Append(", MapSelections = ");

		P_0.Append(MapSelections.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnDungeonMaze? left, CnDungeonMaze? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnDungeonMaze? left, CnDungeonMaze? right)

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

		return (((((((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Ordinal__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(EndByteOffset__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(Size__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Greed__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnMazeMap>>.Default.GetHashCode(Maps__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(StartMap__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(BossMap__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(QuestConnection__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldField>>.Default.GetHashCode(RawFields__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnMazeMapSelection>>.Default.GetHashCode(MapSelections__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnDungeonMaze);

	}



	[CompilerGenerated]

	public bool Equals(CnDungeonMaze? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(Ordinal__BackingField, other.Ordinal__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField) && EqualityComparer<int>.Default.Equals(EndByteOffset__BackingField, other.EndByteOffset__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(Size__BackingField, other.Size__BackingField) && EqualityComparer<string>.Default.Equals(Greed__BackingField, other.Greed__BackingField) && EqualityComparer<ImmutableArray<CnMazeMap>>.Default.Equals(Maps__BackingField, other.Maps__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(StartMap__BackingField, other.StartMap__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(BossMap__BackingField, other.BossMap__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(QuestConnection__BackingField, other.QuestConnection__BackingField) && EqualityComparer<ImmutableArray<CnWorldField>>.Default.Equals(RawFields__BackingField, other.RawFields__BackingField) && EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnMazeMapSelection>>.Default.Equals(MapSelections__BackingField, other.MapSelections__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnDungeonMaze(CnDungeonMaze original)

	{

		Ordinal__BackingField = original.Ordinal__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		EndByteOffset__BackingField = original.EndByteOffset__BackingField;

		Size__BackingField = original.Size__BackingField;

		Greed__BackingField = original.Greed__BackingField;

		Maps__BackingField = original.Maps__BackingField;

		StartMap__BackingField = original.StartMap__BackingField;

		BossMap__BackingField = original.BossMap__BackingField;

		QuestConnection__BackingField = original.QuestConnection__BackingField;

		RawFields__BackingField = original.RawFields__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

		MapSelections__BackingField = original.MapSelections__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int Ordinal, out int ByteOffset, out int EndByteOffset, out ImmutableArray<int> Size, out string? Greed, out ImmutableArray<CnMazeMap> Maps, out ImmutableArray<int> StartMap, out ImmutableArray<int> BossMap, out ImmutableArray<int> QuestConnection, out ImmutableArray<CnWorldField> RawFields, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		Ordinal = this.Ordinal;

		ByteOffset = this.ByteOffset;

		EndByteOffset = this.EndByteOffset;

		Size = this.Size;

		Greed = this.Greed;

		Maps = this.Maps;

		StartMap = this.StartMap;

		BossMap = this.BossMap;

		QuestConnection = this.QuestConnection;

		RawFields = this.RawFields;

		Unsupported = this.Unsupported;

	}

}

