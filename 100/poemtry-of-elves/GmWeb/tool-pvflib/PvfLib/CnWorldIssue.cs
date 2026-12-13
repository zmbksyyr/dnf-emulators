using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnWorldIssue : IEquatable<CnWorldIssue>

{

	[CompilerGenerated]

	private string Code__BackingField;



	[CompilerGenerated]

	private int ByteOffset__BackingField;



	[CompilerGenerated]

	private string Detail__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnWorldIssue);

		}

	}



	public string Code

	{

		[CompilerGenerated]

		get

		{

			return Code__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Code__BackingField = value;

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



	public string Detail

	{

		[CompilerGenerated]

		get

		{

			return Detail__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Detail__BackingField = value;

		}

	}



	public CnWorldIssue(string Code, int ByteOffset, string Detail)

	{

		this.Code__BackingField = Code;

		this.ByteOffset__BackingField = ByteOffset;

		this.Detail__BackingField = Detail;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnWorldIssue");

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

		P_0.Append("Code = ");

		P_0.Append((object?)Code);

		P_0.Append(", ByteOffset = ");

		P_0.Append(ByteOffset.ToString());

		P_0.Append(", Detail = ");

		P_0.Append((object?)Detail);

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnWorldIssue? left, CnWorldIssue? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnWorldIssue? left, CnWorldIssue? right)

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

		return ((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Code__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(ByteOffset__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Detail__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnWorldIssue);

	}



	[CompilerGenerated]

	public bool Equals(CnWorldIssue? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<string>.Default.Equals(Code__BackingField, other.Code__BackingField) && EqualityComparer<int>.Default.Equals(ByteOffset__BackingField, other.ByteOffset__BackingField))

			{

				return EqualityComparer<string>.Default.Equals(Detail__BackingField, other.Detail__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnWorldIssue(CnWorldIssue original)

	{

		Code__BackingField = original.Code__BackingField;

		ByteOffset__BackingField = original.ByteOffset__BackingField;

		Detail__BackingField = original.Detail__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out string Code, out int ByteOffset, out string Detail)

	{

		Code = this.Code;

		ByteOffset = this.ByteOffset;

		Detail = this.Detail;

	}

}

