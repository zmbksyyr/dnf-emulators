using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnTutorialIntro : IEquatable<CnTutorialIntro>

{

	[CompilerGenerated]

	private int? AfterTutorial__BackingField;



	[CompilerGenerated]

	private string? Path__BackingField;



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

			return typeof(CnTutorialIntro);

		}

	}



	public int? AfterTutorial

	{

		[CompilerGenerated]

		get

		{

			return AfterTutorial__BackingField;

		}

		[CompilerGenerated]

		set

		{

			AfterTutorial__BackingField = value;

		}

	}



	public string? Path

	{

		[CompilerGenerated]

		get

		{

			return Path__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Path__BackingField = value;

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



	public CnTutorialIntro(int? AfterTutorial, string? Path, ImmutableArray<CnWorldToken> Raw, ImmutableArray<CnWorldIssue> Unsupported)

	{

		this.AfterTutorial__BackingField = AfterTutorial;

		this.Path__BackingField = Path;

		this.Raw__BackingField = Raw;

		this.Unsupported__BackingField = Unsupported;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnTutorialIntro");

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

		P_0.Append("AfterTutorial = ");

		P_0.Append(AfterTutorial.ToString());

		P_0.Append(", Path = ");

		P_0.Append((object?)Path);

		P_0.Append(", Raw = ");

		P_0.Append(Raw.ToString());

		P_0.Append(", Unsupported = ");

		P_0.Append(Unsupported.ToString());

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnTutorialIntro? left, CnTutorialIntro? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnTutorialIntro? left, CnTutorialIntro? right)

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

		return (((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(AfterTutorial__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Path__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldToken>>.Default.GetHashCode(Raw__BackingField)) * -1521134295 + EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.GetHashCode(Unsupported__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnTutorialIntro);

	}



	[CompilerGenerated]

	public bool Equals(CnTutorialIntro? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<int?>.Default.Equals(AfterTutorial__BackingField, other.AfterTutorial__BackingField) && EqualityComparer<string>.Default.Equals(Path__BackingField, other.Path__BackingField) && EqualityComparer<ImmutableArray<CnWorldToken>>.Default.Equals(Raw__BackingField, other.Raw__BackingField))

			{

				return EqualityComparer<ImmutableArray<CnWorldIssue>>.Default.Equals(Unsupported__BackingField, other.Unsupported__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnTutorialIntro(CnTutorialIntro original)

	{

		AfterTutorial__BackingField = original.AfterTutorial__BackingField;

		Path__BackingField = original.Path__BackingField;

		Raw__BackingField = original.Raw__BackingField;

		Unsupported__BackingField = original.Unsupported__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out int? AfterTutorial, out string? Path, out ImmutableArray<CnWorldToken> Raw, out ImmutableArray<CnWorldIssue> Unsupported)

	{

		AfterTutorial = this.AfterTutorial;

		Path = this.Path;

		Raw = this.Raw;

		Unsupported = this.Unsupported;

	}

}

