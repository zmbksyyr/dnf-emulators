using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for Michaela's current-CN Hard raid-buff CTP.
/// It retains the authored table records without assigning runtime effect,
/// stacking, eligibility, persistence, or network semantics.
/// </summary>
public sealed class PvfMichaelaHardBuffCatalog
{
	public const string Path = "contents/2026/fallensaintmichaela/etc/michaelaraid.hard.buff.ctp";
	public const int ExpectedBytes = 6999;
	public const string ExpectedSha256 = "430f058da2af6496af22d1a94858f66a8ca819246f26cb4e3cb5d288bbd529bc";

	public PvfCompiledTable Table { get; }

	public PvfCompiledRecord Root { get; }

	public PvfCompiledRecord[] BuffInfo { get; }

	public string Fingerprint { get; }

	public PvfMichaelaHardBuffCatalog(Func<string, PvfCompiledTable> read)
	{
		ArgumentNullException.ThrowIfNull(read);
		Table = read(Path);
		if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) ||
			Table.Bytes != ExpectedBytes ||
			!string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
			Table.Header.Length != 9 || Table.Header[0] != 1 ||
			Table.Header[1] != Table.Records.Length ||
			Table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
		{
			throw Bad("Current-CN hard-buff path/size/hash/record shape mismatch");
		}

		PvfCompiledRecord[] roots = Table.Records.Where(r => r.Parent == -1 && r.Name == "[RAID BUFF]").ToArray();
		if (roots.Length != 1 || Table.Records.Count(r => r.Parent == -1) != 1)
		{
			throw Bad("Expected one authored RAID BUFF root");
		}
		Root = roots[0];
		PvfCompiledReference[] references = Root.References.Where(r => r.Name == "[BUFF INFO]").ToArray();
		if (references.Length != 1 || Root.References.Length != 1)
		{
			throw Bad("Expected one explicit BUFF INFO reference");
		}
		ulong[] indices = references[0].Records;
		if (indices.Length != 11 || indices.Distinct().Count() != indices.Length ||
			indices.Any(i => i >= (ulong)Table.Records.Length || Table.Records[i].Parent != Root.Index || Table.Records[i].Name != "[BUFF INFO]"))
		{
			throw Bad("BUFF INFO reference does not match current table children");
		}
		BuffInfo = indices.Select(i => Table.Records[checked((int)i)]).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("CN Michaela hard-buff CTP: " + reason);
	}
}
