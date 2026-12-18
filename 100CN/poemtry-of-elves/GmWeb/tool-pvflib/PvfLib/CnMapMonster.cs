using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnMapMonster : IEquatable<CnMapMonster>

{

	[CompilerGenerated]

	private int MonsterId__BackingField;



	[CompilerGenerated]

	private int AutoLevelOperand__BackingField;



	[CompilerGenerated]

	private int LevelOperand__BackingField;



	[CompilerGenerated]

	private int X__BackingField;



	[CompilerGenerated]

	private int Y__BackingField;



	[CompilerGenerated]

	private int Z__BackingField;



	[CompilerGenerated]

	private int RandomDropOperand__BackingField;



	[CompilerGenerated]

	private int SpecifiedDropOperand__BackingField;



	[CompilerGenerated]

	private string FixedToken__BackingField;



	[CompilerGenerated]

	private string TypeToken__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private bool Dummy__BackingField;



	[CompilerGenerated]

	private int? NpcOperand__BackingField;



	[CompilerGenerated]

	private bool DisplayHuntDummy__BackingField;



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

			return typeof(CnMapMonster);

		}

	}



	public int MonsterId

	{

		[CompilerGenerated]

		get

		{

			return MonsterId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			MonsterId__BackingField = value;

		}

	}



	public int AutoLevelOperand

	{

		[CompilerGenerated]

		get

		{

			return AutoLevelOperand__BackingField;

		}

		[CompilerGenerated]

		set

		{

			AutoLevelOperand__BackingField = value;

		}

	}



	public int LevelOperand

	{

		[CompilerGenerated]

		get

		{

			return LevelOperand__BackingField;

		}

		[CompilerGenerated]

		set

		{

			LevelOperand__BackingField = value;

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



	public int RandomDropOperand

	{

		[CompilerGenerated]

		get

		{

			return RandomDropOperand__BackingField;

		}

		[CompilerGenerated]

		set

		{

			RandomDropOperand__BackingField = value;

		}

	}



	public int SpecifiedDropOperand

	{

		[CompilerGenerated]

		get

		{

			return SpecifiedDropOperand__BackingField;

		}

		[CompilerGenerated]

		set

		{

			SpecifiedDropOperand__BackingField = value;

		}

	}



	public string FixedToken

	{

		[CompilerGenerated]

		get

		{

			return FixedToken__BackingField;

		}

		[CompilerGenerated]

		set

		{

			FixedToken__BackingField = value;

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



	public bool Dummy

	{

		[CompilerGenerated]

		get

		{

			return Dummy__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Dummy__BackingField = value;

		}

	}



	public int? NpcOperand

	{

		[CompilerGenerated]

		get

		{

			return NpcOperand__BackingField;

		}

		[CompilerGenerated]

		set

		{

			NpcOperand__BackingField = value;

		}

	}



	public bool DisplayHuntDummy

	{

		[CompilerGenerated]

		get

		{

			return DisplayHuntDummy__BackingField;

		}

		[CompilerGenerated]

		set

		{

			DisplayHuntDummy__BackingField = value;

		}

	}



	public bool PresenceExcluded

	{

		get

		{

			if (!Dummy)

			{

				return DisplayHuntDummy;

			}

			return true;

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



	public CnMapMonster(int MonsterId, int AutoLevelOperand, int LevelOperand, int X, int Y, int Z, int RandomDropOperand, int SpecifiedDropOperand, string FixedToken, string TypeToken, int ByteOffset, bool Dummy = false)

	{

		this.MonsterId__BackingField = MonsterId;

		this.AutoLevelOperand__BackingField = AutoLevelOperand;

		this.LevelOperand__BackingField = LevelOperand;

		this.X__BackingField = X;

		this.Y__BackingField = Y;

		this.Z__BackingField = Z;

		this.RandomDropOperand__BackingField = RandomDropOperand;

		this.SpecifiedDropOperand__BackingField = SpecifiedDropOperand;

		this.FixedToken__BackingField = FixedToken;

		this.TypeToken__BackingField = TypeToken;

		this.ByteOffset__BackingField = ByteOffset;

		this.Dummy__BackingField = Dummy;

		ChampionAffixes__BackingField = ImmutableArray<string>.Empty;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnMapMonster");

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

		P_0.Append("MonsterId = ");

		P_0.Append(MonsterId.ToString());

		P_0.Append(", AutoLevelOperand = ");

		P_0.Append(AutoLevelOperand.ToString());

		P_0.Append(", LevelOperand = ");

		P_0.Append(LevelOperand.ToString());

		P_0.Append(", X = ");

		P_0.Append(X.ToString());

		P_0.Append(", Y = ");

		P_0.Append(Y.ToString());

		P_0.Append(", Z = ");

		P_0.Append(Z.ToString());

		P_0.Append(", RandomDropOperand = ");

		P_0.Append(RandomDropOperand.ToString());

		P_0.Append(", SpecifiedDropOperand = ");

		P_0.Append(SpecifiedDropOperand.ToString());

		P_0.Append(", FixedToken = ");

		P_0.Append((object?)FixedToken);

		P_0.Append(", TypeToken = ");

		P_0.Append((object?)TypeToken);

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		P_0.Append(", Dummy = ");

		P_0.Append(Dummy.ToString());

		P_0.Append(", NpcOperand = ");

		P_0.Append(NpcOperand.ToString());

		P_0.Append(", DisplayHuntDummy = ");

		P_0.Append(DisplayHuntDummy.ToString());

		P_0.Append(", PresenceExcluded = ");

		P_0.Append(PresenceExcluded.ToString());

		P_0.Append(", ChampionAffixCount = ");

		P_0.Append(ChampionAffixCount.ToString());

		P_0.Append(", ChampionAffixes = ");

		P_0.Append(ChampionAffixes.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnMapMonster? left, CnMapMonster? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnMapMonster? left, CnMapMonster? right)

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

		return (((((((((((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(MonsterId__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(AutoLevelOperand__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(LevelOperand__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(X__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Y__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Z__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(RandomDropOperand__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(SpecifiedDropOperand__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(FixedToken__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(TypeToken__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<bool>.Default.GetHashCode(Dummy__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(NpcOperand__BackingField)) * -1521134295 + EqualityComparer<bool>.Default.GetHashCode(DisplayHuntDummy__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(ChampionAffixCount__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<string>>.Default.GetHashCode(ChampionAffixes__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnMapMonster);

	}



	[CompilerGenerated]

	public bool Equals(CnMapMonster? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(MonsterId__BackingField, other.MonsterId__BackingField) && EqualityComparer<int>.Default.Equals(AutoLevelOperand__BackingField, other.AutoLevelOperand__BackingField) && EqualityComparer<int>.Default.Equals(LevelOperand__BackingField, other.LevelOperand__BackingField) && EqualityComparer<int>.Default.Equals(X__BackingField, other.X__BackingField) && EqualityComparer<int>.Default.Equals(Y__BackingField, other.Y__BackingField) && EqualityComparer<int>.Default.Equals(Z__BackingField, other.Z__BackingField) && EqualityComparer<int>.Default.Equals(RandomDropOperand__BackingField, other.RandomDropOperand__BackingField) && EqualityComparer<int>.Default.Equals(SpecifiedDropOperand__BackingField, other.SpecifiedDropOperand__BackingField) && EqualityComparer<string>.Default.Equals(FixedToken__BackingField, other.FixedToken__BackingField) && EqualityComparer<string>.Default.Equals(TypeToken__BackingField, other.TypeToken__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField) && EqualityComparer<bool>.Default.Equals(Dummy__BackingField, other.Dummy__BackingField) && EqualityComparer<int?>.Default.Equals(NpcOperand__BackingField, other.NpcOperand__BackingField) && EqualityComparer<bool>.Default.Equals(DisplayHuntDummy__BackingField, other.DisplayHuntDummy__BackingField) && EqualityComparer<int?>.Default.Equals(ChampionAffixCount__BackingField, other.ChampionAffixCount__BackingField))

			{

				return EqualityComparer<ImmutableArray<string>>.Default.Equals(ChampionAffixes__BackingField, other.ChampionAffixes__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnMapMonster(CnMapMonster original)

	{

		MonsterId__BackingField = original.MonsterId__BackingField;

		AutoLevelOperand__BackingField = original.AutoLevelOperand__BackingField;

		LevelOperand__BackingField = original.LevelOperand__BackingField;

		X__BackingField = original.X__BackingField;

		Y__BackingField = original.Y__BackingField;

		Z__BackingField = original.Z__BackingField;

		RandomDropOperand__BackingField = original.RandomDropOperand__BackingField;

		SpecifiedDropOperand__BackingField = original.SpecifiedDropOperand__BackingField;

		FixedToken__BackingField = original.FixedToken__BackingField;

		TypeToken__BackingField = original.TypeToken__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		Dummy__BackingField = original.Dummy__BackingField;

		NpcOperand__BackingField = original.NpcOperand__BackingField;

		DisplayHuntDummy__BackingField = original.DisplayHuntDummy__BackingField;

		ChampionAffixCount__BackingField = original.ChampionAffixCount__BackingField;

		ChampionAffixes__BackingField = original.ChampionAffixes__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int MonsterId, out int AutoLevelOperand, out int LevelOperand, out int X, out int Y, out int Z, out int RandomDropOperand, out int SpecifiedDropOperand, out string FixedToken, out string TypeToken, out int ByteOffset, out bool Dummy)

	{

		MonsterId = this.MonsterId;

		AutoLevelOperand = this.AutoLevelOperand;

		LevelOperand = this.LevelOperand;

		X = this.X;

		Y = this.Y;

		Z = this.Z;

		RandomDropOperand = this.RandomDropOperand;

		SpecifiedDropOperand = this.SpecifiedDropOperand;

		FixedToken = this.FixedToken;

		TypeToken = this.TypeToken;

		ByteOffset = this.ByteOffset;

		Dummy = this.Dummy;

	}

}

