using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the exact current-CN normal Delezie raid-buff CTP.
/// Authored cell payloads are preserved without assigning native type behavior,
/// stacking rules, eligibility, state mutation, or network semantics.
/// </summary>
public sealed class PvfDiregieNormalBuffCatalog
{
	public const string Path = "contents/2025/delezie_of_plague/etc/delezieraid.normal.buff.ctp";
	public const int ExpectedBytes = 27794;
	public const string ExpectedSha256 = "fee79ad0461414dd5d3a0c23f5df2c336f82a68d3fa6679730b207c121051ba7";

	public PvfCompiledTable Table { get; }
	public PvfCompiledRecord Root { get; }
	public PvfCompiledRecord[] BuffInfo { get; }
	public string Fingerprint { get; }

	public PvfDiregieNormalBuffCatalog(Func<string, PvfCompiledTable> read)
	{
		ArgumentNullException.ThrowIfNull(read);
		Table = read(Path);
		if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) || Table.Bytes != ExpectedBytes ||
			!string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
			Table.Header.Length != 9 || Table.Header[0] != 1 || Table.Header[1] != Table.Records.Length ||
			Table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
		{
			throw Bad("Current-CN normal-buff path/size/hash/record shape mismatch");
		}
		PvfCompiledRecord[] roots = Table.Records.Where(r => r.Parent == -1).ToArray();
		if (roots.Length != 1 || roots[0].Name != "[RAID BUFF]" || roots[0].References.Length != 1 || roots[0].References[0].Name != "[BUFF INFO]")
		{
			throw Bad("Expected one RAID BUFF root with one BUFF INFO reference");
		}
		Root = roots[0];
		ulong[] indices = Root.References[0].Records;
		if (indices.Length != 31 || indices.Distinct().Count() != indices.Length ||
			indices.Any(i => i >= (ulong)Table.Records.Length || Table.Records[i].Parent != Root.Index || Table.Records[i].Name != "[BUFF INFO]"))
		{
			throw Bad("BUFF INFO references do not match the current root children");
		}
		BuffInfo = indices.Select(i => Table.Records[checked((int)i)]).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
	}

	private static InvalidDataException Bad(string reason) => new InvalidDataException("CN Delezie normal-buff CTP: " + reason);
}
