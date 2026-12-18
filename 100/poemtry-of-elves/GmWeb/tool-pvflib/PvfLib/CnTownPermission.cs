using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnTownPermission : IEquatable<CnTownPermission>

{

	[CompilerGenerated]

	private int? NeedLevel__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> NeedQuests__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldToken> Raw__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnWorldIssue> Unsupported__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> NeedQuestsOr__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> ExceptQuests__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> OffQuests__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> InProgressQuests__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnTownPermission);

		}

	}



	public int? NeedLevel

	{

		[CompilerGenerated]

		get

		{

			return NeedLevel__BackingField;

		}

		[CompilerGenerated]

		set

		{

			NeedLevel__BackingField = value;

		}

	}



	public ImmutableArray<int> NeedQuests

	{

		[CompilerGenerated]

		get

		{

			return NeedQuests__BackingField;

		}

		[CompilerGenerated]

		set

		{

			NeedQuests__BackingField = value;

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



	public ImmutableArray<int> NeedQuestsOr

	{

		[CompilerGenerated]

		get

		{

			return NeedQuestsOr__BackingField;

		}

		[CompilerGenerated]

		set

		{

			NeedQuestsOr__BackingField = value;

		}

	}



	public ImmutableArray<int> ExceptQuests

	{

		[CompilerGenerated]

		get

		{

			return ExceptQuests__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ExceptQuests__BackingField = value;

		}

	}



	public ImmutableArray<int> OffQuests

	{

		[CompilerGenerated]

		get

		{

			return OffQuests__BackingField;

		}

		[CompilerGenerated]

		set

		{

			OffQuests__BackingField = value;

		}

	}



	public ImmutableArray<int> InProgressQuests

	{

		[CompilerGenerated]

		get

		{

			return InProgressQuests__BackingField;

		}

		[CompilerGenerated]

		set

		{

			InProgressQuests__BackingField = value;

		}

	}



	public CnTownPermission(int? NeedLevel, ImmutableArray<int> NeedQuests, ImmutableArray<CnWorldToken> Raw, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.NeedLevel__BackingField = NeedLevel;

		this.NeedQuests__BackingField = NeedQuests;

		this.Raw__BackingField = Raw;

		this.Unsupported__BackingField = Unsupported;

		NeedQuestsOr__BackingField = ImmutableArray<int>.Empty;

		ExceptQuests__BackingField = ImmutableArray<int>.Empty;

		OffQuests__BackingField = ImmutableArray<int>.Empty;

		InProgressQuests__BackingField = ImmutableArray<int>.Empty;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnTownPermission");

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

		P_0.Append("NeedLevel = ");

		P_0.Append(NeedLevel.ToString());

		P_0.Append(", NeedQuests = ");

		P_0.Append(NeedQuests.ToString());

		P_0.Append(", Raw = ");

		P_0.Append(Raw.ToString());

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		P_0.Append(", NeedQuestsOr = ");

		P_0.Append(NeedQuestsOr.ToString());

		P_0.Append(", ExceptQuests = ");

		P_0.Append(ExceptQuests.ToString());

		P_0.Append(", OffQuests = ");

		P_0.Append(OffQuests.ToString());

		P_0.Append(", InProgressQuests = ");

		P_0.Append(InProgressQuests.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnTownPermission? left, CnTownPermission? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnTownPermission? left, CnTownPermission? right)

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

		return (((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(NeedLevel__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(NeedQuests__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Raw__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(NeedQuestsOr__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(ExceptQuests__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(OffQuests__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(InProgressQuests__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnTownPermission);

	}



	[CompilerGenerated]

	public bool Equals(CnTownPermission? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int?>.Default.Equals(NeedLevel__BackingField, other.NeedLevel__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(NeedQuests__BackingField, other.NeedQuests__BackingField) && EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Raw__BackingField, other.Raw__BackingField) && EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(NeedQuestsOr__BackingField, other.NeedQuestsOr__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(ExceptQuests__BackingField, other.ExceptQuests__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(OffQuests__BackingField, other.OffQuests__BackingField))

			{

				return EqualityComparer<ImmutableArray<int>>.Default.Equals(InProgressQuests__BackingField, other.InProgressQuests__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnTownPermission(CnTownPermission original)

	{

		NeedLevel__BackingField = original.NeedLevel__BackingField;

		NeedQuests__BackingField = original.NeedQuests__BackingField;

		Raw__BackingField = original.Raw__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

		NeedQuestsOr__BackingField = original.NeedQuestsOr__BackingField;

		ExceptQuests__BackingField = original.ExceptQuests__BackingField;

		OffQuests__BackingField = original.OffQuests__BackingField;

		InProgressQuests__BackingField = original.InProgressQuests__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int? NeedLevel, out ImmutableArray<int> NeedQuests, out ImmutableArray<CnWorldToken> Raw, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		NeedLevel = this.NeedLevel;

		NeedQuests = this.NeedQuests;

		Raw = this.Raw;

		Unsupported = this.Unsupported;

	}

}

