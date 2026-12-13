using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public sealed class CnWorldSource : IEquatable<CnWorldSource>

{

	[CompilerGenerated]

	private PvfArchiveProfile Profile__BackingField;



	[CompilerGenerated]

	private string IndexPath__BackingField;



	[CompilerGenerated]

	private string IndexSha256__BackingField;



	[CompilerGenerated]

	private int? ResourceId__BackingField;



	[CompilerGenerated]

	private string Path__BackingField;



	[CompilerGenerated]

	private int PayloadBytes__BackingField;



	[CompilerGenerated]

	private string PayloadSha256__BackingField;



	[CompilerGenerated]

	private Type EqualityContract

	{

		[CompilerGenerated]

		get

		{

			return typeof(CnWorldSource);

		}

	}



	public PvfArchiveProfile Profile

	{

		[CompilerGenerated]

		get

		{

			return Profile__BackingField;

		}

		[CompilerGenerated]

		set

		{

			Profile__BackingField = value;

		}

	}



	public string IndexPath

	{

		[CompilerGenerated]

		get

		{

			return IndexPath__BackingField;

		}

		[CompilerGenerated]

		set

		{

			IndexPath__BackingField = value;

		}

	}



	public string IndexSha256

	{

		[CompilerGenerated]

		get

		{

			return IndexSha256__BackingField;

		}

		[CompilerGenerated]

		set

		{

			IndexSha256__BackingField = value;

		}

	}



	public int? ResourceId

	{

		[CompilerGenerated]

		get

		{

			return ResourceId__BackingField;

		}

		[CompilerGenerated]

		set

		{

			ResourceId__BackingField = value;

		}

	}



	public string Path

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



	public int PayloadBytes

	{

		[CompilerGenerated]

		get

		{

			return PayloadBytes__BackingField;

		}

		[CompilerGenerated]

		set

		{

			PayloadBytes__BackingField = value;

		}

	}



	public string PayloadSha256

	{

		[CompilerGenerated]

		get

		{

			return PayloadSha256__BackingField;

		}

		[CompilerGenerated]

		set

		{

			PayloadSha256__BackingField = value;

		}

	}



	public CnWorldSource(PvfArchiveProfile Profile, string IndexPath, string IndexSha256, int? ResourceId, string Path, int PayloadBytes, string PayloadSha256)

	{

		this.Profile__BackingField = Profile;

		this.IndexPath__BackingField = IndexPath;

		this.IndexSha256__BackingField = IndexSha256;

		this.ResourceId__BackingField = ResourceId;

		this.Path__BackingField = Path;

		this.PayloadBytes__BackingField = PayloadBytes;

		this.PayloadSha256__BackingField = PayloadSha256;

	}



	[CompilerGenerated]

	public override string ToString()

	{

		StringBuilder stringBuilder = new StringBuilder();

		stringBuilder.Append("CnWorldSource");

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

		P_0.Append("Profile = ");

		P_0.Append(Profile.ToString());

		P_0.Append(", IndexPath = ");

		P_0.Append((object?)IndexPath);

		P_0.Append(", IndexSha256 = ");

		P_0.Append((object?)IndexSha256);

		P_0.Append(", ResourceId = ");

		P_0.Append(ResourceId.ToString());

		P_0.Append(", Path = ");

		P_0.Append((object?)Path);

		P_0.Append(", PayloadBytes = ");

		P_0.Append(PayloadBytes.ToString());

		P_0.Append(", PayloadSha256 = ");

		P_0.Append((object?)PayloadSha256);

		return true;

	}



	[CompilerGenerated]

	public static bool operator !=(CnWorldSource? left, CnWorldSource? right)

	{

		return !(left == right);

	}



	[CompilerGenerated]

	public static bool operator ==(CnWorldSource? left, CnWorldSource? right)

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

		return ((((((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<PvfArchiveProfile>.Default.GetHashCode(Profile__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(IndexPath__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(IndexSha256__BackingField)) * -1521134295 + EqualityComparer<int?>.Default.GetHashCode(ResourceId__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Path__BackingField)) * -1521134295 + EqualityComparer<int>.Default.GetHashCode(PayloadBytes__BackingField)) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(PayloadSha256__BackingField);

	}



	[CompilerGenerated]

	public override bool Equals(object? obj)

	{

		return Equals(obj as CnWorldSource);

	}



	[CompilerGenerated]

	public bool Equals(CnWorldSource? other)

	{

		if ((object)this != other)

		{

			if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<PvfArchiveProfile>.Default.Equals(Profile__BackingField, other.Profile__BackingField) && EqualityComparer<string>.Default.Equals(IndexPath__BackingField, other.IndexPath__BackingField) && EqualityComparer<string>.Default.Equals(IndexSha256__BackingField, other.IndexSha256__BackingField) && EqualityComparer<int?>.Default.Equals(ResourceId__BackingField, other.ResourceId__BackingField) && EqualityComparer<string>.Default.Equals(Path__BackingField, other.Path__BackingField) && EqualityComparer<int>.Default.Equals(PayloadBytes__BackingField, other.PayloadBytes__BackingField))

			{

				return EqualityComparer<string>.Default.Equals(PayloadSha256__BackingField, other.PayloadSha256__BackingField);

			}

			return false;

		}

		return true;

	}



	[CompilerGenerated]

	private CnWorldSource(CnWorldSource original)

	{

		Profile__BackingField = original.Profile__BackingField;

		IndexPath__BackingField = original.IndexPath__BackingField;

		IndexSha256__BackingField = original.IndexSha256__BackingField;

		ResourceId__BackingField = original.ResourceId__BackingField;

		Path__BackingField = original.Path__BackingField;

		PayloadBytes__BackingField = original.PayloadBytes__BackingField;

		PayloadSha256__BackingField = original.PayloadSha256__BackingField;

	}



	[CompilerGenerated]

	public void Deconstruct(out PvfArchiveProfile Profile, out string IndexPath, out string IndexSha256, out int? ResourceId, out string Path, out int PayloadBytes, out string PayloadSha256)

	{

		Profile = this.Profile;

		IndexPath = this.IndexPath;

		IndexSha256 = this.IndexSha256;

		ResourceId = this.ResourceId;

		Path = this.Path;

		PayloadBytes = this.PayloadBytes;

		PayloadSha256 = this.PayloadSha256;

	}

}

