using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnChannelGroup : IEquatable<CnChannelGroup>

{

	[CompilerGenerated]

	private int Ordinal__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private int EndByteOffset__BackingField;



	[CompilerGenerated]

	private int GroupId__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnChannelDefinition> Channels__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldToken> Raw__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnChannelGroup);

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



	public int GroupId

	{

		[CompilerGenerated]

		get

		{

			return GroupId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			GroupId__BackingField = value;

		}

	}



	public ImmutableArray<CnChannelDefinition> Channels

	{

		[CompilerGenerated]

		get

		{

			return Channels__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Channels__BackingField = value;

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



	public CnChannelGroup(int Ordinal, int ByteOffset, int EndByteOffset, int GroupId, ImmutableArray<CnChannelDefinition> Channels, ImmutableArray<CnWorldToken> Raw)

	{

		this.Ordinal__BackingField = Ordinal;

		this.ByteOffset__BackingField = ByteOffset;

		this.EndByteOffset__BackingField = EndByteOffset;

		this.GroupId__BackingField = GroupId;

		this.Channels__BackingField = Channels;

		this.Raw__BackingField = Raw;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnChannelGroup");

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

		P_0.Append(", GroupId = ");

		P_0.Append(GroupId.ToString());

		P_0.Append(", Channels = ");

		P_0.Append(Channels.ToString());

		P_0.Append(", Raw = ");

		P_0.Append(Raw.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnChannelGroup? left, CnChannelGroup? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnChannelGroup? left, CnChannelGroup? right)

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

		return (((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Ordinal__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(EndByteOffset__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(GroupId__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnChannelDefinition>>.Default.GetHashCode(Channels__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Raw__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnChannelGroup);

	}



	[CompilerGenerated]

	public bool Equals(CnChannelGroup? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(Ordinal__BackingField, other.Ordinal__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField) && EqualityComparer<int>.Default.Equals(EndByteOffset__BackingField, other.EndByteOffset__BackingField) && EqualityComparer<int>.Default.Equals(GroupId__BackingField, other.GroupId__BackingField) && EqualityComparer<ImmutableArray<CnChannelDefinition>>.Default.Equals(Channels__BackingField, other.Channels__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Raw__BackingField, other.Raw__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnChannelGroup(CnChannelGroup original)

	{

		Ordinal__BackingField = original.Ordinal__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		EndByteOffset__BackingField = original.EndByteOffset__BackingField;

		GroupId__BackingField = original.GroupId__BackingField;

		Channels__BackingField = original.Channels__BackingField;

		Raw__BackingField = original.Raw__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int Ordinal, out int ByteOffset, out int EndByteOffset, out int GroupId, out ImmutableArray<CnChannelDefinition> Channels, out ImmutableArray<CnWorldToken> Raw)

	{

		Ordinal = this.Ordinal;

		ByteOffset = this.ByteOffset;

		EndByteOffset = this.EndByteOffset;

		GroupId = this.GroupId;

		Channels = this.Channels;

		Raw = this.Raw;

	}

}

