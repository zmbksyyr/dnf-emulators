using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnTutorialReturnTown : IEquatable<CnTutorialReturnTown>

{

	[CompilerGenerated]

	private int? TownId__BackingField;



	[CompilerGenerated]

	private int? AreaId__BackingField;



	[CompilerGenerated]

	private int? X__BackingField;



	[CompilerGenerated]

	private int? Y__BackingField;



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

			return typeof(CnTutorialReturnTown);

		}

	}



	public int? TownId

	{

		[CompilerGenerated]

		get

		{

			return TownId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			TownId__BackingField = value;

		}

	}



	public int? AreaId

	{

		[CompilerGenerated]

		get

		{

			return AreaId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			AreaId__BackingField = value;

		}

	}



	public int? X

	{

		[CompilerGenerated]

		get

		{

			return X__BackingField;

		}

		[CompilerGenerated]

		set

		{

			X__BackingField = value;

		}

	}



	public int? Y

	{

		[CompilerGenerated]

		get

		{

			return Y__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Y__BackingField = value;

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



	public CnTutorialReturnTown(int? TownId, int? AreaId, int? X, int? Y, ImmutableArray<CnWorldToken> Raw, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.TownId__BackingField = TownId;

		this.AreaId__BackingField = AreaId;

		this.X__BackingField = X;

		this.Y__BackingField = Y;

		this.Raw__BackingField = Raw;

		this.Unsupported__BackingField = Unsupported;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnTutorialReturnTown");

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

		P_0.Append("TownId = ");

		P_0.Append(TownId.ToString());

		P_0.Append(", AreaId = ");

		P_0.Append(AreaId.ToString());

		P_0.Append(", X = ");

		P_0.Append(X.ToString());

		P_0.Append(", Y = ");

		P_0.Append(Y.ToString());

		P_0.Append(", Raw = ");

		P_0.Append(Raw.ToString());

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnTutorialReturnTown? left, CnTutorialReturnTown? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnTutorialReturnTown? left, CnTutorialReturnTown? right)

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

		return (((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(TownId__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(AreaId__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(X__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(Y__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Raw__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnTutorialReturnTown);

	}



	[CompilerGenerated]

	public bool Equals(CnTutorialReturnTown? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int?>.Default.Equals(TownId__BackingField, other.TownId__BackingField) && EqualityComparer<int?>.Default.Equals(AreaId__BackingField, other.AreaId__BackingField) && EqualityComparer<int?>.Default.Equals(X__BackingField, other.X__BackingField) && EqualityComparer<int?>.Default.Equals(Y__BackingField, other.Y__BackingField) && EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Raw__BackingField, other.Raw__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnTutorialReturnTown(CnTutorialReturnTown original)

	{

		TownId__BackingField = original.TownId__BackingField;

		AreaId__BackingField = original.AreaId__BackingField;

		X__BackingField = original.X__BackingField;

		Y__BackingField = original.Y__BackingField;

		Raw__BackingField = original.Raw__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int? TownId, out int? AreaId, out int? X, out int? Y, out ImmutableArray<CnWorldToken> Raw, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		TownId = this.TownId;

		AreaId = this.AreaId;

		X = this.X;

		Y = this.Y;

		Raw = this.Raw;

		Unsupported = this.Unsupported;

	}

}

