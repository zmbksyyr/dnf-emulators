using System.Collections.Immutable;

namespace PvfLib;

public sealed class Cn20210930IntegerTable
{
	public PvfArchiveProfile Profile => PvfArchiveProfile.Cn20210930;

	public string Path { get; }

	public int PayloadByteLength { get; }

	public string PayloadSha256 { get; }

	public ImmutableArray<long> Values { get; }

	internal Cn20210930IntegerTable(string path, int length, string hash, ImmutableArray<long> values)
	{
		Path = path;
		PayloadByteLength = length;
		PayloadSha256 = hash;
		Values = values;
	}
}
