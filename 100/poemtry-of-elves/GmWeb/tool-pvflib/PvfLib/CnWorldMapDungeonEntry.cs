using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnWorldMapDungeonEntry : IEquatable<CnWorldMapDungeonEntry>

{

	[CompilerGenerated]

	private int DungeonId__BackingField;



	[CompilerGenerated]

	private int QuestId__BackingField;



	[CompilerGenerated]

	private int ConditionType__BackingField;



	[CompilerGenerated]

	private int Extra__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private string? ExtraMap__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnWorldMapDungeonEntry);

		}

	}



	public int DungeonId

	{

		[CompilerGenerated]

		get

		{

			return DungeonId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			DungeonId__BackingField = value;

		}

	}



	public int QuestId

	{

		[CompilerGenerated]

		get

		{

			return QuestId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			QuestId__BackingField = value;

		}

	}



	public int ConditionType

	{

		[CompilerGenerated]

		get

		{

			return ConditionType__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ConditionType__BackingField = value;

		}

	}



	public int Extra

	{

		[CompilerGenerated]

		get

		{

			return Extra__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Extra__BackingField = value;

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



	public string? ExtraMap

	{

		[CompilerGenerated]

		get

		{

			return ExtraMap__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ExtraMap__BackingField = value;

		}

	}



	public CnWorldMapDungeonEntry(int DungeonId, int QuestId, int ConditionType, int Extra, int ByteOffset, string? ExtraMap)

	{

		this.DungeonId__BackingField = DungeonId;

		this.QuestId__BackingField = QuestId;

		this.ConditionType__BackingField = ConditionType;

		this.Extra__BackingField = Extra;

		this.ByteOffset__BackingField = ByteOffset;

		this.ExtraMap__BackingField = ExtraMap;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnWorldMapDungeonEntry");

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

		P_0.Append("DungeonId = ");

		P_0.Append(DungeonId.ToString());

		P_0.Append(", QuestId = ");

		P_0.Append(QuestId.ToString());

		P_0.Append(", ConditionType = ");

		P_0.Append(ConditionType.ToString());

		P_0.Append(", Extra = ");

		P_0.Append(Extra.ToString());

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		P_0.Append(", ExtraMap = ");

		P_0.Append((object?)ExtraMap);

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnWorldMapDungeonEntry? left, CnWorldMapDungeonEntry? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnWorldMapDungeonEntry? left, CnWorldMapDungeonEntry? right)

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

		return (((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(DungeonId__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(QuestId__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ConditionType__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Extra__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(ExtraMap__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnWorldMapDungeonEntry);

	}



	[CompilerGenerated]

	public bool Equals(CnWorldMapDungeonEntry? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(DungeonId__BackingField, other.DungeonId__BackingField) && EqualityComparer<int>.Default.Equals(QuestId__BackingField, other.QuestId__BackingField) && EqualityComparer<int>.Default.Equals(ConditionType__BackingField, other.ConditionType__BackingField) && EqualityComparer<int>.Default.Equals(Extra__BackingField, other.Extra__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField))

			{

				return EqualityComparer<string>.Default.Equals(ExtraMap__BackingField, other.ExtraMap__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnWorldMapDungeonEntry(CnWorldMapDungeonEntry original)

	{

		DungeonId__BackingField = original.DungeonId__BackingField;

		QuestId__BackingField = original.QuestId__BackingField;

		ConditionType__BackingField = original.ConditionType__BackingField;

		Extra__BackingField = original.Extra__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		ExtraMap__BackingField = original.ExtraMap__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int DungeonId, out int QuestId, out int ConditionType, out int Extra, out int ByteOffset, out string? ExtraMap)

	{

		DungeonId = this.DungeonId;

		QuestId = this.QuestId;

		ConditionType = this.ConditionType;

		Extra = this.Extra;

		ByteOffset = this.ByteOffset;

		ExtraMap = this.ExtraMap;

	}

}

