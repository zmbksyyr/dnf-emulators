using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnChannelCatalogDefinition : IEquatable<CnChannelCatalogDefinition>

{

	[CompilerGenerated]

	private CnWorldDocument Document__BackingField;



	[CompilerGenerated]

	private CnWorldSource NamesSource__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnChannelDungeonCategory> OrderedDungeonCategories__BackingField;



	[CompilerGenerated]

	private ImmutableArray<CnChannelGroup> OrderedGroups__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnChannelCatalogDefinition);

		}

	}



	public CnWorldDocument Document

	{

		[CompilerGenerated]

		get

		{

			return Document__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Document__BackingField = value;

		}

	}



	public CnWorldSource NamesSource

	{

		[CompilerGenerated]

		get

		{

			return NamesSource__BackingField;

		}

		[CompilerGenerated]

		set

		{

			NamesSource__BackingField = value;

		}

	}



	public ImmutableArray<CnChannelDungeonCategory> OrderedDungeonCategories

	{

		[CompilerGenerated]

		get

		{

			return OrderedDungeonCategories__BackingField;

		}

		[CompilerGenerated]

		set

		{

			OrderedDungeonCategories__BackingField = value;

		}

	}



	public ImmutableArray<CnChannelGroup> OrderedGroups

	{

		[CompilerGenerated]

		get

		{

			return OrderedGroups__BackingField;

		}

		[CompilerGenerated]

		set

		{

			OrderedGroups__BackingField = value;

		}

	}



	public CnChannelCatalogDefinition(CnWorldDocument Document, CnWorldSource NamesSource, ImmutableArray<CnChannelDungeonCategory> OrderedDungeonCategories, ImmutableArray<CnChannelGroup> OrderedGroups)

	{

		this.Document__BackingField = Document;

		this.NamesSource__BackingField = NamesSource;

		this.OrderedDungeonCategories__BackingField = OrderedDungeonCategories;

		this.OrderedGroups__BackingField = OrderedGroups;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnChannelCatalogDefinition");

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

		P_0.Append("Document = ");

		P_0.Append(Document);

		P_0.Append(", NamesSource = ");

		P_0.Append(NamesSource);

		P_0.Append(", OrderedDungeonCategories = ");

		P_0.Append(OrderedDungeonCategories.ToString());

		P_0.Append(", OrderedGroups = ");

		P_0.Append(OrderedGroups.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnChannelCatalogDefinition? left, CnChannelCatalogDefinition? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnChannelCatalogDefinition? left, CnChannelCatalogDefinition? right)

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

		return (((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<CnWorldDocument>.Default.GetHashCode(Document__BackingField)) * -1521134295 + EqualityComparer<CnWorldSource>.Default.GetHashCode(NamesSource__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnChannelDungeonCategory>>.Default.GetHashCode(OrderedDungeonCategories__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnChannelGroup>>.Default.GetHashCode(OrderedGroups__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnChannelCatalogDefinition);

	}



	[CompilerGenerated]

	public bool Equals(CnChannelCatalogDefinition? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<CnWorldDocument>.Default.Equals(Document__BackingField, other.Document__BackingField) && EqualityComparer<CnWorldSource>.Default.Equals(NamesSource__BackingField, other.NamesSource__BackingField) && EqualityComparer<ImmutableArray<CnChannelDungeonCategory>>.Default.Equals(OrderedDungeonCategories__BackingField, other.OrderedDungeonCategories__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnChannelGroup>>.Default.Equals(OrderedGroups__BackingField, other.OrderedGroups__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnChannelCatalogDefinition(CnChannelCatalogDefinition original)

	{

		Document__BackingField = original.Document__BackingField;

		NamesSource__BackingField = original.NamesSource__BackingField;

		OrderedDungeonCategories__BackingField = original.OrderedDungeonCategories__BackingField;

		OrderedGroups__BackingField = original.OrderedGroups__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out CnWorldDocument Document, out CnWorldSource NamesSource, out ImmutableArray<CnChannelDungeonCategory> OrderedDungeonCategories, out ImmutableArray<CnChannelGroup> OrderedGroups)

	{

		Document = this.Document;

		NamesSource = this.NamesSource;

		OrderedDungeonCategories = this.OrderedDungeonCategories;

		OrderedGroups = this.OrderedGroups;

	}

}

