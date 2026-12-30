using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the exact current-CN notice-live-content CTP.
/// The two authored strings are retained as raw period text; no event id,
/// handler, request/reply, or durable state semantics are assigned here.
/// </summary>
public sealed class PvfNoticeLiveContentEventCatalog
{
	public const string Path = "live/event/chn/2026/0528_noticelivecontentevent/chn_noticelivecontentevent.ctp";
	public const int ExpectedBytes = 205;
	public const string ExpectedSha256 = "f398fd98b59b9753b96443c7ec1a9639b98198e12e5bbeb3866d3774f721f7ad";

	public PvfCompiledTable Table { get; }

	public PvfCompiledRecord EventPeriod { get; }

	public string[] Values { get; }

	public string Fingerprint { get; }

	public PvfNoticeLiveContentEventCatalog(Func<string, PvfCompiledTable> read)
	{
		ArgumentNullException.ThrowIfNull(read);
		Table = read(Path);
		if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) || Table.Bytes != ExpectedBytes ||
			!string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
			Table.Header.Length != 9 || Table.Header[0] != 1 || Table.Header[1] != Table.Records.Length ||
			Table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
		{
			throw Bad("Current-CN notice-live-content path/size/hash/record shape mismatch");
		}
		PvfCompiledRecord[] roots = Table.Records.Where(r => r.Parent == -1 && r.Name == "[event period]").ToArray();
		if (roots.Length != 1 || Table.Records.Count(r => r.Parent == -1) != 1)
		{
			throw Bad("Expected one authored event period root");
		}
		EventPeriod = roots[0];
		if (EventPeriod.Cells.Length != 2 || EventPeriod.Cells.Any(c => c.Tag != 1 || string.IsNullOrWhiteSpace(c.Text)))
		{
			throw Bad("Expected two non-empty text period cells");
		}
		Values = EventPeriod.Cells.Select(c => c.Text!).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
	}

	private static InvalidDataException Bad(string reason) => new InvalidDataException("CN notice-live-content CTP: " + reason);
}
