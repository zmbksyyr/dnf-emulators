using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnChannelDungeonCategory : IEquatable<CnChannelDungeonCategory>

{

	[CompilerGenerated]

	private int Ordinal__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private int EndByteOffset__BackingField;



	[CompilerGenerated]

	private string Tag__BackingField;



	[CompilerGenerated]

	private CnChannelName Name__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> DungeonIds__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldToken> Raw__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnChannelDungeonCategory);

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



	public string Tag

	{

		[CompilerGenerated]

		get

		{

			return Tag__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Tag__BackingField = value;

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



	public ImmutableArray<int> DungeonIds

	{

		[CompilerGenerated]

		get

		{

			return DungeonIds__BackingField;

		}

		[CompilerGenerated]

		set

		{

			DungeonIds__BackingField = value;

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



	public CnChannelDungeonCategory(int Ordinal, int ByteOffset, int EndByteOffset, string Tag, CnChannelName Name, ImmutableArray<int> DungeonIds, ImmutableArray<CnWorldToken> Raw)

	{

		this.Ordinal__BackingField = Ordinal;

		this.ByteOffset__BackingField = ByteOffset;

		this.EndByteOffset__BackingField = EndByteOffset;

		this.Tag__BackingField = Tag;

		this.Name__BackingField = Name;

		this.DungeonIds__BackingField = DungeonIds;

		this.Raw__BackingField = Raw;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnChannelDungeonCategory");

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

		P_0.Append(", Tag = ");

		P_0.Append((object?)Tag);

		P_0.Append(", Name = ");

		P_0.Append(Name);

		P_0.Append(", DungeonIds = ");

		P_0.Append(DungeonIds.ToString());

		P_0.Append(", Raw = ");

		P_0.Append(Raw.ToString());

		P_0.Append(", NameReference = ");

		P_0.Append((object?)NameReference);

		P_0.Append(", DisplayName = ");

		P_0.Append((object?)DisplayName);

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnChannelDungeonCategory? left, CnChannelDungeonCategory? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnChannelDungeonCategory? left, CnChannelDungeonCategory? right)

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

		return ((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Ordinal__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(EndByteOffset__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Tag__BackingField)) * -1521134295 + EqualityComparer<CnChannelName>.Default.GetHashCode(Name__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(DungeonIds__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Raw__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnChannelDungeonCategory);

	}



	[CompilerGenerated]

	public bool Equals(CnChannelDungeonCategory? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(Ordinal__BackingField, other.Ordinal__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField) && EqualityComparer<int>.Default.Equals(EndByteOffset__BackingField, other.EndByteOffset__BackingField) && EqualityComparer<string>.Default.Equals(Tag__BackingField, other.Tag__BackingField) && EqualityComparer<CnChannelName>.Default.Equals(Name__BackingField, other.Name__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(DungeonIds__BackingField, other.DungeonIds__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Raw__BackingField, other.Raw__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnChannelDungeonCategory(CnChannelDungeonCategory original)

	{

		Ordinal__BackingField = original.Ordinal__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		EndByteOffset__BackingField = original.EndByteOffset__BackingField;

		Tag__BackingField = original.Tag__BackingField;

		Name__BackingField = original.Name__BackingField;

		DungeonIds__BackingField = original.DungeonIds__BackingField;

		Raw__BackingField = original.Raw__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int Ordinal, out int ByteOffset, out int EndByteOffset, out string Tag, out CnChannelName Name, out ImmutableArray<int> DungeonIds, out ImmutableArray<CnWorldToken> Raw)

	{

		Ordinal = this.Ordinal;

		ByteOffset = this.ByteOffset;

		EndByteOffset = this.EndByteOffset;

		Tag = this.Tag;

		Name = this.Name;

		DungeonIds = this.DungeonIds;

		Raw = this.Raw;

	}

}

