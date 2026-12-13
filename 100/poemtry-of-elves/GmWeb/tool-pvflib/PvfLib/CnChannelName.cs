using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnChannelName : IEquatable<CnChannelName>

{

	[CompilerGenerated]

	private string Reference__BackingField;



	[CompilerGenerated]

	private string Key__BackingField;



	[CompilerGenerated]

	private string DisplayName__BackingField;



	[CompilerGenerated]

	private int SourceLine__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnChannelName);

		}

	}



	public string Reference

	{

		[CompilerGenerated]

		get

		{

			return Reference__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Reference__BackingField = value;

		}

	}



	public string Key

	{

		[CompilerGenerated]

		get

		{

			return Key__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Key__BackingField = value;

		}

	}



	public string DisplayName

	{

		[CompilerGenerated]

		get

		{

			return DisplayName__BackingField;

		}

		[CompilerGenerated]

		set

		{

			DisplayName__BackingField = value;

		}

	}



	public int SourceLine

	{

		[CompilerGenerated]

		get

		{

			return SourceLine__BackingField;

		}

		[CompilerGenerated]

		set

		{

			SourceLine__BackingField = value;

		}

	}



	public CnChannelName(string Reference, string Key, string DisplayName, int SourceLine)

	{

		this.Reference__BackingField = Reference;

		this.Key__BackingField = Key;

		this.DisplayName__BackingField = DisplayName;

		this.SourceLine__BackingField = SourceLine;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnChannelName");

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

		P_0.Append("Reference = ");

		P_0.Append((object?)Reference);

		P_0.Append(", Key = ");

		P_0.Append((object?)Key);

		P_0.Append(", DisplayName = ");

		P_0.Append((object?)DisplayName);

		P_0.Append(", SourceLine = ");

		P_0.Append(SourceLine.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnChannelName? left, CnChannelName? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnChannelName? left, CnChannelName? right)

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

		return (((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Reference__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Key__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(DisplayName__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(SourceLine__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnChannelName);

	}



	[CompilerGenerated]

	public bool Equals(CnChannelName? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<string>.Default.Equals(Reference__BackingField, other.Reference__BackingField) && EqualityComparer<string>.Default.Equals(Key__BackingField, other.Key__BackingField) && EqualityComparer<string>.Default.Equals(DisplayName__BackingField, other.DisplayName__BackingField))

			{

				return EqualityComparer<int>.Default.Equals(SourceLine__BackingField, other.SourceLine__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnChannelName(CnChannelName original)

	{

		Reference__BackingField = original.Reference__BackingField;

		Key__BackingField = original.Key__BackingField;

		DisplayName__BackingField = original.DisplayName__BackingField;

		SourceLine__BackingField = original.SourceLine__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out string Reference, out string Key, out string DisplayName, out int SourceLine)

	{

		Reference = this.Reference;

		Key = this.Key;

		DisplayName = this.DisplayName;

		SourceLine = this.SourceLine;

	}

}

