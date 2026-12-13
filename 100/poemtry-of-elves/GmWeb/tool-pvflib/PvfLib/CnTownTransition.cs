using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnTownTransition : IEquatable<CnTownTransition>

{

	[CompilerGenerated]

	private int X__BackingField;



	[CompilerGenerated]

	private int Y__BackingField;



	[CompilerGenerated]

	private int Width__BackingField;



	[CompilerGenerated]

	private int Height__BackingField;



	[CompilerGenerated]

	private int TownId__BackingField;



	[CompilerGenerated]

	private int AreaId__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnTownTransition);

		}

	}



	public int X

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



	public int Y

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



	public int Width

	{

		[CompilerGenerated]

		get

		{

			return Width__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Width__BackingField = value;

		}

	}



	public int Height

	{

		[CompilerGenerated]

		get

		{

			return Height__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Height__BackingField = value;

		}

	}



	public int TownId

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



	public int AreaId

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



	public CnTownTransition(int X, int Y, int Width, int Height, int TownId, int AreaId, int ByteOffset)

	{

		this.X__BackingField = X;

		this.Y__BackingField = Y;

		this.Width__BackingField = Width;

		this.Height__BackingField = Height;

		this.TownId__BackingField = TownId;

		this.AreaId__BackingField = AreaId;

		this.ByteOffset__BackingField = ByteOffset;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnTownTransition");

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

		P_0.Append("X = ");

		P_0.Append(X.ToString());

		P_0.Append(", Y = ");

		P_0.Append(Y.ToString());

		P_0.Append(", Width = ");

		P_0.Append(Width.ToString());

		P_0.Append(", Height = ");

		P_0.Append(Height.ToString());

		P_0.Append(", TownId = ");

		P_0.Append(TownId.ToString());

		P_0.Append(", AreaId = ");

		P_0.Append(AreaId.ToString());

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnTownTransition? left, CnTownTransition? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnTownTransition? left, CnTownTransition? right)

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

		return ((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(X__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Y__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Width__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Height__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(TownId__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(AreaId__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnTownTransition);

	}



	[CompilerGenerated]

	public bool Equals(CnTownTransition? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(X__BackingField, other.X__BackingField) && EqualityComparer<int>.Default.Equals(Y__BackingField, other.Y__BackingField) && EqualityComparer<int>.Default.Equals(Width__BackingField, other.Width__BackingField) && EqualityComparer<int>.Default.Equals(Height__BackingField, other.Height__BackingField) && EqualityComparer<int>.Default.Equals(TownId__BackingField, other.TownId__BackingField) && EqualityComparer<int>.Default.Equals(AreaId__BackingField, other.AreaId__BackingField))

			{

				return EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnTownTransition(CnTownTransition original)

	{

		X__BackingField = original.X__BackingField;

		Y__BackingField = original.Y__BackingField;

		Width__BackingField = original.Width__BackingField;

		Height__BackingField = original.Height__BackingField;

		TownId__BackingField = original.TownId__BackingField;

		AreaId__BackingField = original.AreaId__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int X, out int Y, out int Width, out int Height, out int TownId, out int AreaId, out int ByteOffset)

	{

		X = this.X;

		Y = this.Y;

		Width = this.Width;

		Height = this.Height;

		TownId = this.TownId;

		AreaId = this.AreaId;

		ByteOffset = this.ByteOffset;

	}

}

