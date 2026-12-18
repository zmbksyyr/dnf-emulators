using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnTutorialFlowEntry : IEquatable<CnTutorialFlowEntry>

{

	[CompilerGenerated]

	private int Ordinal__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private int EndByteOffset__BackingField;



	[CompilerGenerated]

	private string JobTag__BackingField;



	[CompilerGenerated]

	private int? DeclaredGrowType__BackingField;



	[CompilerGenerated]

	private int? DungeonId__BackingField;



	[CompilerGenerated]

	private CnTutorialIntro? Intro__BackingField;



	[CompilerGenerated]

	private CnTutorialReturnTown? ReturnTown__BackingField;



	[CompilerGenerated]

	private bool HasOnlyForEventMarker__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldToken> Raw__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldIssue> Unsupported__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnTutorialFlowEntry);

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



	public string JobTag

	{

		[CompilerGenerated]

		get

		{

			return JobTag__BackingField;

		}

		[CompilerGenerated]

		set

		{

			JobTag__BackingField = value;

		}

	}



	public int? DeclaredGrowType

	{

		[CompilerGenerated]

		get

		{

			return DeclaredGrowType__BackingField;

		}

		[CompilerGenerated]

		set

		{

			DeclaredGrowType__BackingField = value;

		}

	}



	public int? DungeonId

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



	public CnTutorialIntro? Intro

	{

		[CompilerGenerated]

		get

		{

			return Intro__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Intro__BackingField = value;

		}

	}



	public CnTutorialReturnTown? ReturnTown

	{

		[CompilerGenerated]

		get

		{

			return ReturnTown__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ReturnTown__BackingField = value;

		}

	}



	public bool HasOnlyForEventMarker

	{

		[CompilerGenerated]

		get

		{

			return HasOnlyForEventMarker__BackingField;

		}

		[CompilerGenerated]

		set

		{

			HasOnlyForEventMarker__BackingField = value;

		}

	}



	public ImmutableArray<CnWorldToken> Raw

	{

		[CompilerGenerated]

		get

		{

			return Raw__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Raw__BackingField = value;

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



	public CnTutorialFlowEntry(int Ordinal, int ByteOffset, int EndByteOffset, string JobTag, int? DeclaredGrowType, int? DungeonId, CnTutorialIntro? Intro, CnTutorialReturnTown? ReturnTown, bool HasOnlyForEventMarker, ImmutableArray<CnWorldToken> Raw, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.Ordinal__BackingField = Ordinal;

		this.ByteOffset__BackingField = ByteOffset;

		this.EndByteOffset__BackingField = EndByteOffset;

		this.JobTag__BackingField = JobTag;

		this.DeclaredGrowType__BackingField = DeclaredGrowType;

		this.DungeonId__BackingField = DungeonId;

		this.Intro__BackingField = Intro;

		this.ReturnTown__BackingField = ReturnTown;

		this.HasOnlyForEventMarker__BackingField = HasOnlyForEventMarker;

		this.Raw__BackingField = Raw;

		this.Unsupported__BackingField = Unsupported;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnTutorialFlowEntry");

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

		P_0.Append(", JobTag = ");

		P_0.Append((object?)JobTag);

		P_0.Append(", DeclaredGrowType = ");

		P_0.Append(DeclaredGrowType.ToString());

		P_0.Append(", DungeonId = ");

		P_0.Append(DungeonId.ToString());

		P_0.Append(", Intro = ");

		P_0.Append(Intro);

		P_0.Append(", ReturnTown = ");

		P_0.Append(ReturnTown);

		P_0.Append(", HasOnlyForEventMarker = ");

		P_0.Append(HasOnlyForEventMarker.ToString());

		P_0.Append(", Raw = ");

		P_0.Append(Raw.ToString());

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnTutorialFlowEntry? left, CnTutorialFlowEntry? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnTutorialFlowEntry? left, CnTutorialFlowEntry? right)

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

		return ((((((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Ordinal__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(EndByteOffset__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(JobTag__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(DeclaredGrowType__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(DungeonId__BackingField)) * -1521134295 + EqualityComparer<CnTutorialIntro>.Default.GetHashCode(Intro__BackingField)) * -1521134295 + EqualityComparer<CnTutorialReturnTown>.Default.GetHashCode(ReturnTown__BackingField)) * -1521134295 + EqualityComparer<bool>.Default.GetHashCode(HasOnlyForEventMarker__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Raw__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnTutorialFlowEntry);

	}



	[CompilerGenerated]

	public bool Equals(CnTutorialFlowEntry? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(Ordinal__BackingField, other.Ordinal__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField) && EqualityComparer<int>.Default.Equals(EndByteOffset__BackingField, other.EndByteOffset__BackingField) && EqualityComparer<string>.Default.Equals(JobTag__BackingField, other.JobTag__BackingField) && EqualityComparer<int?>.Default.Equals(DeclaredGrowType__BackingField, other.DeclaredGrowType__BackingField) && EqualityComparer<int?>.Default.Equals(DungeonId__BackingField, other.DungeonId__BackingField) && EqualityComparer<CnTutorialIntro>.Default.Equals(Intro__BackingField, other.Intro__BackingField) && EqualityComparer<CnTutorialReturnTown>.Default.Equals(ReturnTown__BackingField, other.ReturnTown__BackingField) && EqualityComparer<bool>.Default.Equals(HasOnlyForEventMarker__BackingField, other.HasOnlyForEventMarker__BackingField) && EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Raw__BackingField, other.Raw__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnTutorialFlowEntry(CnTutorialFlowEntry original)

	{

		Ordinal__BackingField = original.Ordinal__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		EndByteOffset__BackingField = original.EndByteOffset__BackingField;

		JobTag__BackingField = original.JobTag__BackingField;

		DeclaredGrowType__BackingField = original.DeclaredGrowType__BackingField;

		DungeonId__BackingField = original.DungeonId__BackingField;

		Intro__BackingField = original.Intro__BackingField;

		ReturnTown__BackingField = original.ReturnTown__BackingField;

		HasOnlyForEventMarker__BackingField = original.HasOnlyForEventMarker__BackingField;

		Raw__BackingField = original.Raw__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int Ordinal, out int ByteOffset, out int EndByteOffset, out string JobTag, out int? DeclaredGrowType, out int? DungeonId, out CnTutorialIntro? Intro, out CnTutorialReturnTown? ReturnTown, out bool HasOnlyForEventMarker, out ImmutableArray<CnWorldToken> Raw, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		Ordinal = this.Ordinal;

		ByteOffset = this.ByteOffset;

		EndByteOffset = this.EndByteOffset;

		JobTag = this.JobTag;

		DeclaredGrowType = this.DeclaredGrowType;

		DungeonId = this.DungeonId;

		Intro = this.Intro;

		ReturnTown = this.ReturnTown;

		HasOnlyForEventMarker = this.HasOnlyForEventMarker;

		Raw = this.Raw;

		Unsupported = this.Unsupported;

	}

}

