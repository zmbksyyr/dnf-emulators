using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnMapAiCharacter : IEquatable<CnMapAiCharacter>

{

	[CompilerGenerated]

	private int TemplateId__BackingField;



	[CompilerGenerated]

	private int X__BackingField;



	[CompilerGenerated]

	private int Y__BackingField;



	[CompilerGenerated]

	private int Z__BackingField;



	[CompilerGenerated]

	private string TeamToken__BackingField;



	[CompilerGenerated]

	private string TypeToken__BackingField;



	[CompilerGenerated]

	private byte Opaque06__BackingField;



	[CompilerGenerated]

	private byte Opaque07__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private int? ChampionAffixCount__BackingField;



	[CompilerGenerated]

	private ImmutableArray<string> ChampionAffixes__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnMapAiCharacter);

		}

	}



	public int TemplateId

	{

		[CompilerGenerated]

		get

		{

			return TemplateId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			TemplateId__BackingField = value;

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



	public int Z

	{

		[CompilerGenerated]

		get

		{

			return Z__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Z__BackingField = value;

		}

	}



	public string TeamToken

	{

		[CompilerGenerated]

		get

		{

			return TeamToken__BackingField;

		}

		[CompilerGenerated]

		set

		{

			TeamToken__BackingField = value;

		}

	}



	public string TypeToken

	{

		[CompilerGenerated]

		get

		{

			return TypeToken__BackingField;

		}

		[CompilerGenerated]

		set

		{

			TypeToken__BackingField = value;

		}

	}



	public byte Opaque06

	{

		[CompilerGenerated]

		get

		{

			return Opaque06__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Opaque06__BackingField = value;

		}

	}



	public byte Opaque07

	{

		[CompilerGenerated]

		get

		{

			return Opaque07__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Opaque07__BackingField = value;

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



	public int? ChampionAffixCount

	{

		[CompilerGenerated]

		get

		{

			return ChampionAffixCount__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ChampionAffixCount__BackingField = value;

		}

	}



	public ImmutableArray<string> ChampionAffixes

	{

		[CompilerGenerated]

		get

		{

			return ChampionAffixes__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ChampionAffixes__BackingField = value;

		}

	}



	public CnMapAiCharacter(int TemplateId, int X, int Y, int Z, string TeamToken, string TypeToken, byte Opaque06, byte Opaque07, int ByteOffset)

	{

		this.TemplateId__BackingField = TemplateId;

		this.X__BackingField = X;

		this.Y__BackingField = Y;

		this.Z__BackingField = Z;

		this.TeamToken__BackingField = TeamToken;

		this.TypeToken__BackingField = TypeToken;

		this.Opaque06__BackingField = Opaque06;

		this.Opaque07__BackingField = Opaque07;

		this.ByteOffset__BackingField = ByteOffset;

		ChampionAffixes__BackingField = ImmutableArray<string>.Empty;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnMapAiCharacter");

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

		P_0.Append("TemplateId = ");

		P_0.Append(TemplateId.ToString());

		P_0.Append(", X = ");

		P_0.Append(X.ToString());

		P_0.Append(", Y = ");

		P_0.Append(Y.ToString());

		P_0.Append(", Z = ");

		P_0.Append(Z.ToString());

		P_0.Append(", TeamToken = ");

		P_0.Append((object?)TeamToken);

		P_0.Append(", TypeToken = ");

		P_0.Append((object?)TypeToken);

		P_0.Append(", Opaque06 = ");

		P_0.Append(Opaque06.ToString());

		P_0.Append(", Opaque07 = ");

		P_0.Append(Opaque07.ToString());

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		P_0.Append(", ChampionAffixCount = ");

		P_0.Append(ChampionAffixCount.ToString());

		P_0.Append(", ChampionAffixes = ");

		P_0.Append(ChampionAffixes.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnMapAiCharacter? left, CnMapAiCharacter? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnMapAiCharacter? left, CnMapAiCharacter? right)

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

		return ((((((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(TemplateId__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(X__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Y__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Z__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(TeamToken__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(TypeToken__BackingField)) * -1521134295 + EqualityComparer<byte>.Default.GetHashCode(Opaque06__BackingField)) * -1521134295 + EqualityComparer<byte>.Default.GetHashCode(Opaque07__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(ChampionAffixCount__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<string>>.Default.GetHashCode(ChampionAffixes__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnMapAiCharacter);

	}



	[CompilerGenerated]

	public bool Equals(CnMapAiCharacter? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(TemplateId__BackingField, other.TemplateId__BackingField) && EqualityComparer<int>.Default.Equals(X__BackingField, other.X__BackingField) && EqualityComparer<int>.Default.Equals(Y__BackingField, other.Y__BackingField) && EqualityComparer<int>.Default.Equals(Z__BackingField, other.Z__BackingField) && EqualityComparer<string>.Default.Equals(TeamToken__BackingField, other.TeamToken__BackingField) && EqualityComparer<string>.Default.Equals(TypeToken__BackingField, other.TypeToken__BackingField) && EqualityComparer<byte>.Default.Equals(Opaque06__BackingField, other.Opaque06__BackingField) && EqualityComparer<byte>.Default.Equals(Opaque07__BackingField, other.Opaque07__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField) && EqualityComparer<int?>.Default.Equals(ChampionAffixCount__BackingField, other.ChampionAffixCount__BackingField))

			{

				return EqualityComparer<ImmutableArray<string>>.Default.Equals(ChampionAffixes__BackingField, other.ChampionAffixes__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnMapAiCharacter(CnMapAiCharacter original)

	{

		TemplateId__BackingField = original.TemplateId__BackingField;

		X__BackingField = original.X__BackingField;

		Y__BackingField = original.Y__BackingField;

		Z__BackingField = original.Z__BackingField;

		TeamToken__BackingField = original.TeamToken__BackingField;

		TypeToken__BackingField = original.TypeToken__BackingField;

		Opaque06__BackingField = original.Opaque06__BackingField;

		Opaque07__BackingField = original.Opaque07__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		ChampionAffixCount__BackingField = original.ChampionAffixCount__BackingField;

		ChampionAffixes__BackingField = original.ChampionAffixes__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int TemplateId, out int X, out int Y, out int Z, out string TeamToken, out string TypeToken, out byte Opaque06, out byte Opaque07, out int ByteOffset)

	{

		TemplateId = this.TemplateId;

		X = this.X;

		Y = this.Y;

		Z = this.Z;

		TeamToken = this.TeamToken;

		TypeToken = this.TypeToken;

		Opaque06 = this.Opaque06;

		Opaque07 = this.Opaque07;

		ByteOffset = this.ByteOffset;

	}

}

