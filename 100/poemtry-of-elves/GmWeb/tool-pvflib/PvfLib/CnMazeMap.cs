using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnMazeMap : IEquatable<CnMazeMap>

{

	[CompilerGenerated]

	private string Kind__BackingField;



	[CompilerGenerated]

	private int X__BackingField;



	[CompilerGenerated]

	private int Y__BackingField;



	[CompilerGenerated]

	private int MapId__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnMazeMap);

		}

	}



	public string Kind

	{

		[CompilerGenerated]

		get

		{

			return Kind__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Kind__BackingField = value;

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



	public int MapId

	{

		[CompilerGenerated]

		get

		{

			return MapId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			MapId__BackingField = value;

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



	public CnMazeMap(string Kind, int X, int Y, int MapId, int ByteOffset)

	{

		this.Kind__BackingField = Kind;

		this.X__BackingField = X;

		this.Y__BackingField = Y;

		this.MapId__BackingField = MapId;

		this.ByteOffset__BackingField = ByteOffset;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnMazeMap");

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

		P_0.Append("Kind = ");

		P_0.Append((object?)Kind);

		P_0.Append(", X = ");

		P_0.Append(X.ToString());

		P_0.Append(", Y = ");

		P_0.Append(Y.ToString());

		P_0.Append(", MapId = ");

		P_0.Append(MapId.ToString());

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnMazeMap? left, CnMazeMap? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnMazeMap? left, CnMazeMap? right)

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

		return ((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Kind__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(X__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Y__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(MapId__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnMazeMap);

	}



	[CompilerGenerated]

	public bool Equals(CnMazeMap? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<string>.Default.Equals(Kind__BackingField, other.Kind__BackingField) && EqualityComparer<int>.Default.Equals(X__BackingField, other.X__BackingField) && EqualityComparer<int>.Default.Equals(Y__BackingField, other.Y__BackingField) && EqualityComparer<int>.Default.Equals(MapId__BackingField, other.MapId__BackingField))

			{

				return EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnMazeMap(CnMazeMap original)

	{

		Kind__BackingField = original.Kind__BackingField;

		X__BackingField = original.X__BackingField;

		Y__BackingField = original.Y__BackingField;

		MapId__BackingField = original.MapId__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out string Kind, out int X, out int Y, out int MapId, out int ByteOffset)

	{

		Kind = this.Kind;

		X = this.X;

		Y = this.Y;

		MapId = this.MapId;

		ByteOffset = this.ByteOffset;

	}

}

