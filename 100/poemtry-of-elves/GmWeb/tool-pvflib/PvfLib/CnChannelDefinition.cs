using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnChannelDefinition : IEquatable<CnChannelDefinition>

{

	[CompilerGenerated]

	private int Ordinal__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private int EndByteOffset__BackingField;



	[CompilerGenerated]

	private int ChannelId__BackingField;



	[CompilerGenerated]

	private CnChannelName Name__BackingField;



	[CompilerGenerated]

	private int ResourceType__BackingField;



	[CompilerGenerated]

	private string DungeonTag__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnChannelNumber> NumericTail__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldToken> Raw__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnChannelDefinition);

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



	public int ChannelId

	{

		[CompilerGenerated]

		get

		{

			return ChannelId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ChannelId__BackingField = value;

		}

	}



	public CnChannelName Name

	{

		[CompilerGenerated]

		get

		{

			return Name__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Name__BackingField = value;

		}

	}



	public int ResourceType

	{

		[CompilerGenerated]

		get

		{

			return ResourceType__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ResourceType__BackingField = value;

		}

	}



	public string DungeonTag

	{

		[CompilerGenerated]

		get

		{

			return DungeonTag__BackingField;

		}

		[CompilerGenerated]

		set

		{

			DungeonTag__BackingField = value;

		}

	}



	public ImmutableArray<CnChannelNumber> NumericTail

	{

		[CompilerGenerated]

		get

		{

			return NumericTail__BackingField;

		}

		[CompilerGenerated]

		set

		{

			NumericTail__BackingField = value;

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



	public string NameReference => Name.Reference;



	public string DisplayName => Name.DisplayName;



	public CnChannelDefinition(int Ordinal, int ByteOffset, int EndByteOffset, int ChannelId, CnChannelName Name, int ResourceType, string DungeonTag, ImmutableArray<CnChannelNumber> NumericTail, ImmutableArray<CnWorldToken> Raw)

	{

		this.Ordinal__BackingField = Ordinal;

		this.ByteOffset__BackingField = ByteOffset;

		this.EndByteOffset__BackingField = EndByteOffset;

		this.ChannelId__BackingField = ChannelId;

		this.Name__BackingField = Name;

		this.ResourceType__BackingField = ResourceType;

		this.DungeonTag__BackingField = DungeonTag;

		this.NumericTail__BackingField = NumericTail;

		this.Raw__BackingField = Raw;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnChannelDefinition");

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

		P_0.Append(", ChannelId = ");

		P_0.Append(ChannelId.ToString());

		P_0.Append(", Name = ");

		P_0.Append(Name);

		P_0.Append(", ResourceType = ");

		P_0.Append(ResourceType.ToString());

		P_0.Append(", DungeonTag = ");

		P_0.Append((object?)DungeonTag);

		P_0.Append(", NumericTail = ");

		P_0.Append(NumericTail.ToString());

		P_0.Append(", Raw = ");

		P_0.Append(Raw.ToString());

		P_0.Append(", NameReference = ");

		P_0.Append((object?)NameReference);

		P_0.Append(", DisplayName = ");

		P_0.Append((object?)DisplayName);

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnChannelDefinition? left, CnChannelDefinition? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnChannelDefinition? left, CnChannelDefinition? right)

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

		return ((((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Ordinal__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(EndByteOffset__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ChannelId__BackingField)) * -1521134295 + EqualityComparer<CnChannelName>.Default.GetHashCode(Name__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ResourceType__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(DungeonTag__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnChannelNumber>>.Default.GetHashCode(NumericTail__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Raw__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnChannelDefinition);

	}



	[CompilerGenerated]

	public bool Equals(CnChannelDefinition? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(Ordinal__BackingField, other.Ordinal__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField) && EqualityComparer<int>.Default.Equals(EndByteOffset__BackingField, other.EndByteOffset__BackingField) && EqualityComparer<int>.Default.Equals(ChannelId__BackingField, other.ChannelId__BackingField) && EqualityComparer<CnChannelName>.Default.Equals(Name__BackingField, other.Name__BackingField) && EqualityComparer<int>.Default.Equals(ResourceType__BackingField, other.ResourceType__BackingField) && EqualityComparer<string>.Default.Equals(DungeonTag__BackingField, other.DungeonTag__BackingField) && EqualityComparer<ImmutableArray<CnChannelNumber>>.Default.Equals(NumericTail__BackingField, other.NumericTail__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Raw__BackingField, other.Raw__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnChannelDefinition(CnChannelDefinition original)

	{

		Ordinal__BackingField = original.Ordinal__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		EndByteOffset__BackingField = original.EndByteOffset__BackingField;

		ChannelId__BackingField = original.ChannelId__BackingField;

		Name__BackingField = original.Name__BackingField;

		ResourceType__BackingField = original.ResourceType__BackingField;

		DungeonTag__BackingField = original.DungeonTag__BackingField;

		NumericTail__BackingField = original.NumericTail__BackingField;

		Raw__BackingField = original.Raw__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int Ordinal, out int ByteOffset, out int EndByteOffset, out int ChannelId, out CnChannelName Name, out int ResourceType, out string DungeonTag, out ImmutableArray<CnChannelNumber> NumericTail, out ImmutableArray<CnWorldToken> Raw)

	{

		Ordinal = this.Ordinal;

		ByteOffset = this.ByteOffset;

		EndByteOffset = this.EndByteOffset;

		ChannelId = this.ChannelId;

		Name = this.Name;

		ResourceType = this.ResourceType;

		DungeonTag = this.DungeonTag;

		NumericTail = this.NumericTail;

		Raw = this.Raw;

	}

}

