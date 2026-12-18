using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnTownArea : IEquatable<CnTownArea>

{

	[CompilerGenerated]

	private int Id__BackingField;



	[CompilerGenerated]

	private string MapPath__BackingField;



	[CompilerGenerated]

	private string? AreaType__BackingField;



	[CompilerGenerated]

	private ImmutableArray<int> TypeArguments__BackingField;



	[CompilerGenerated]

	private CnTownPermission? Permission__BackingField;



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

			return typeof(CnTownArea);

		}

	}



	public int Id

	{

		[CompilerGenerated]

		get

		{

			return Id__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Id__BackingField = value;

		}

	}



	public string MapPath

	{

		[CompilerGenerated]

		get

		{

			return MapPath__BackingField;

		}

		[CompilerGenerated]

		set

		{

			MapPath__BackingField = value;

		}

	}



	public string? AreaType

	{

		[CompilerGenerated]

		get

		{

			return AreaType__BackingField;

		}

		[CompilerGenerated]

		set

		{

			AreaType__BackingField = value;

		}

	}



	public ImmutableArray<int> TypeArguments

	{

		[CompilerGenerated]

		get

		{

			return TypeArguments__BackingField;

		}

		[CompilerGenerated]

		set

		{

			TypeArguments__BackingField = value;

		}

	}



	public CnTownPermission? Permission

	{

		[CompilerGenerated]

		get

		{

			return Permission__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Permission__BackingField = value;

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



	public CnTownArea(int Id, string MapPath, string? AreaType, ImmutableArray<int> TypeArguments, CnTownPermission? Permission, ImmutableArray<CnWorldToken> Raw, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.Id__BackingField = Id;

		this.MapPath__BackingField = MapPath;

		this.AreaType__BackingField = AreaType;

		this.TypeArguments__BackingField = TypeArguments;

		this.Permission__BackingField = Permission;

		this.Raw__BackingField = Raw;

		this.Unsupported__BackingField = Unsupported;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnTownArea");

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

		P_0.Append("Id = ");

		P_0.Append(Id.ToString());

		P_0.Append(", MapPath = ");

		P_0.Append((object?)MapPath);

		P_0.Append(", AreaType = ");

		P_0.Append((object?)AreaType);

		P_0.Append(", TypeArguments = ");

		P_0.Append(TypeArguments.ToString());

		P_0.Append(", Permission = ");

		P_0.Append(Permission);

		P_0.Append(", Raw = ");

		P_0.Append(Raw.ToString());

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnTownArea? left, CnTownArea? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnTownArea? left, CnTownArea? right)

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

		return ((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Id__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(MapPath__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(AreaType__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<int>>.Default.GetHashCode(TypeArguments__BackingField)) * -1521134295 + EqualityComparer<CnTownPermission>.Default.GetHashCode(Permission__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Raw__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnTownArea);

	}



	[CompilerGenerated]

	public bool Equals(CnTownArea? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(Id__BackingField, other.Id__BackingField) && EqualityComparer<string>.Default.Equals(MapPath__BackingField, other.MapPath__BackingField) && EqualityComparer<string>.Default.Equals(AreaType__BackingField, other.AreaType__BackingField) && EqualityComparer<ImmutableArray<int>>.Default.Equals(TypeArguments__BackingField, other.TypeArguments__BackingField) && EqualityComparer<CnTownPermission>.Default.Equals(Permission__BackingField, other.Permission__BackingField) && EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Raw__BackingField, other.Raw__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnTownArea(CnTownArea original)

	{

		Id__BackingField = original.Id__BackingField;

		MapPath__BackingField = original.MapPath__BackingField;

		AreaType__BackingField = original.AreaType__BackingField;

		TypeArguments__BackingField = original.TypeArguments__BackingField;

		Permission__BackingField = original.Permission__BackingField;

		Raw__BackingField = original.Raw__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int Id, out string MapPath, out string? AreaType, out ImmutableArray<int> TypeArguments, out CnTownPermission? Permission, out ImmutableArray<CnWorldToken> Raw, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		Id = this.Id;

		MapPath = this.MapPath;

		AreaType = this.AreaType;

		TypeArguments = this.TypeArguments;

		Permission = this.Permission;

		Raw = this.Raw;

		Unsupported = this.Unsupported;

	}

}

