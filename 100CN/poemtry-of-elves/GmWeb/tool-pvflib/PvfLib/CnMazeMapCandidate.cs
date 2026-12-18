using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnMazeMapCandidate : IEquatable<CnMazeMapCandidate>

{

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

			return typeof(CnMazeMapCandidate);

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



	public CnMazeMapCandidate(int MapId, int ByteOffset)

	{

		this.MapId__BackingField = MapId;

		this.ByteOffset__BackingField = ByteOffset;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnMazeMapCandidate");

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

		P_0.Append("MapId = ");

		P_0.Append(MapId.ToString());

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnMazeMapCandidate? left, CnMazeMapCandidate? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnMazeMapCandidate? left, CnMazeMapCandidate? right)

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

		return (EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(MapId__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnMazeMapCandidate);

	}



	[CompilerGenerated]

	public bool Equals(CnMazeMapCandidate? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(MapId__BackingField, other.MapId__BackingField))

			{

				return EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnMazeMapCandidate(CnMazeMapCandidate original)

	{

		MapId__BackingField = original.MapId__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int MapId, out int ByteOffset)

	{

		MapId = this.MapId;

		ByteOffset = this.ByteOffset;

	}

}

