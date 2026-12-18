using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnMonsterItemPoolEntry : IEquatable<CnMonsterItemPoolEntry>

{

	[CompilerGenerated]

	private int ItemId__BackingField;



	[CompilerGenerated]

	private int Weight__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnMonsterItemPoolEntry);

		}

	}



	public int ItemId

	{

		[CompilerGenerated]

		get

		{

			return ItemId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ItemId__BackingField = value;

		}

	}



	public int Weight

	{

		[CompilerGenerated]

		get

		{

			return Weight__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Weight__BackingField = value;

		}

	}



	public CnMonsterItemPoolEntry(int ItemId, int Weight)

	{

		this.ItemId__BackingField = ItemId;

		this.Weight__BackingField = Weight;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnMonsterItemPoolEntry");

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

		P_0.Append("ItemId = ");

		P_0.Append(ItemId.ToString());

		P_0.Append(", Weight = ");

		P_0.Append(Weight.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnMonsterItemPoolEntry? left, CnMonsterItemPoolEntry? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnMonsterItemPoolEntry? left, CnMonsterItemPoolEntry? right)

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

		return (EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ItemId__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(Weight__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnMonsterItemPoolEntry);

	}



	[CompilerGenerated]

	public bool Equals(CnMonsterItemPoolEntry? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int>.Default.Equals(ItemId__BackingField, other.ItemId__BackingField))

			{

				return EqualityComparer<int>.Default.Equals(Weight__BackingField, other.Weight__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnMonsterItemPoolEntry(CnMonsterItemPoolEntry original)

	{

		ItemId__BackingField = original.ItemId__BackingField;

		Weight__BackingField = original.Weight__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int ItemId, out int Weight)

	{

		ItemId = this.ItemId;

		Weight = this.Weight;

	}

}

