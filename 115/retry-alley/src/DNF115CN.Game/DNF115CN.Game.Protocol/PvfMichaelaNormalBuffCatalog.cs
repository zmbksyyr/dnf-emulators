using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the exact current-CN Michaela normal raid-buff CTP.
/// It preserves authored records without assigning effect, stack, eligibility,
/// persistence, state-transition, or network semantics.
/// </summary>
public sealed class PvfMichaelaNormalBuffCatalog
{
	public const string Path = "contents/2026/fallensaintmichaela/etc/michaelaraid.normal.buff.ctp";
	public const int ExpectedBytes = 6999;
	public const int ExpectedRecords = 72;
	public const string ExpectedSha256 = "e5cb0da4b2c19a844ecb3f8f42a0286ec15d148f8143ddc4a80a1ca1d02996e5";

	public PvfCompiledTable Table { get; }
	public PvfCompiledRecord Root { get; }
	public PvfCompiledRecord[] BuffInfo { get; }
	public string Fingerprint { get; }

	public PvfMichaelaNormalBuffCatalog(Func<string, PvfCompiledTable> read)
	{
		ArgumentNullException.ThrowIfNull(read);
		Table = read(Path);
		if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) ||
			Table.Bytes != ExpectedBytes ||
			!string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
			Table.Header.Length != 9 || Table.Header[0] != 1 || Table.Header[1] != ExpectedRecords ||
			Table.Records.Length != ExpectedRecords ||
			Table.Records.Where((PvfCompiledRecord record, int index) => record.Index != index || record.Parent < -1 || record.Parent >= index).Any())
		{
			throw Bad("Current-CN path/size/hash/header/record identity mismatch");
		}

		PvfCompiledRecord[] roots = Table.Records.Where(record => record.Parent == -1).ToArray();
		if (roots.Length != 1 || roots[0].Name != "[RAID BUFF]" || roots[0].References.Length != 1 ||
			roots[0].References[0].Name != "[BUFF INFO]")
		{
			throw Bad("Expected one RAID BUFF root and one BUFF INFO reference");
		}

		Root = roots[0];
		ulong[] indices = Root.References[0].Records;
		if (indices.Length != 11 || indices.Distinct().Count() != indices.Length ||
			indices.Any(index => index >= (ulong)Table.Records.Length ||
				Table.Records[checked((int)index)].Parent != Root.Index ||
				Table.Records[checked((int)index)].Name != "[BUFF INFO]"))
		{
			throw Bad("BUFF INFO references do not match the current table children");
		}

		BuffInfo = indices.Select(index => Table.Records[checked((int)index)]).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
	}

	private static InvalidDataException Bad(string reason) => new InvalidDataException("CN Michaela normal-buff CTP: " + reason);
}