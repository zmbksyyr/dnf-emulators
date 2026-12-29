using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for one pinned current-CN gold-game effect CTP.
/// It retains compiled rows verbatim and does not interpret opaque chance/effect
/// cells or assign a runtime owner, transaction, eligibility, or wire contract.
/// </summary>
public sealed class PvfGoldGameEffectCatalog
{
	public const string Path = "contents/2026/goldgamesystem/effect/06/00_effect.ctp";
	public const int ExpectedBytes = 810;
	public const string ExpectedSha256 = "ecc1e284a077a3d12e288976050e3141c4363c1b426bf0fd3485e54a9d1d6564";

	public PvfCompiledTable Table { get; }
	public PvfCompiledRecord Chance { get; }
	public PvfCompiledRecord Effect { get; }
	public PvfCompiledRecord Explain { get; }
	public PvfCompiledRecord Title { get; }
	public PvfCompiledRecord[] EffectChildren { get; }
	public string Fingerprint { get; }

	public PvfGoldGameEffectCatalog(Func<string, PvfCompiledTable> read)
	{
		ArgumentNullException.ThrowIfNull(read);
		Table = read(Path);
		if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) || Table.Bytes != ExpectedBytes ||
			!string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
			Table.Header.Length != 9 || Table.Header[0] != 1 || Table.Header[1] != Table.Records.Length ||
			Table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
		{
			throw Bad("Current-CN gold-game effect path/size/hash/record shape mismatch");
		}

		PvfCompiledRecord[] roots = Table.Records.Where(r => r.Parent == -1).ToArray();
		string[] expectedRoots = { "[chance]", "[effect]", "[explain]", "[title]" };
		if (roots.Length != expectedRoots.Length || expectedRoots.Except(roots.Select(r => r.Name), StringComparer.Ordinal).Any() ||
			roots.Select(r => r.Name).Distinct(StringComparer.Ordinal).Count() != expectedRoots.Length)
		{
			throw Bad("Root set does not match the pinned table structure");
		}
		Chance = Root("[chance]");
		Effect = Root("[effect]");
		Explain = Root("[explain]");
		Title = Root("[title]");
		if (Chance.Cells.Length == 0 || Effect.Cells.Length != 0 || Explain.Cells.Length != 1 || Title.Cells.Length != 1 ||
			Explain.Cells[0].Tag != 2 || Title.Cells[0].Tag != 2 ||
			string.IsNullOrWhiteSpace(Explain.Cells[0].Text) || string.IsNullOrWhiteSpace(Title.Cells[0].Text))
		{
			throw Bad("Root cell structure does not match the pinned table shape");
		}
		string[] childNames = { "[prob]", "[point]", "[reroll]" };
		if (Effect.References.Length != childNames.Length || childNames.Except(Effect.References.Select(r => r.Name), StringComparer.Ordinal).Any())
		{
			throw Bad("Effect reference names do not match the pinned table shape");
		}
		EffectChildren = childNames.Select(name =>
		{
			PvfCompiledReference reference = Effect.References.Single(r => r.Name == name);
			if (reference.Records.Length != 1)
			{
				throw Bad("Effect reference cardinality mismatch: " + name);
			}
			PvfCompiledRecord child = Table.Records[checked((int)reference.Records[0])];
			if (child.Parent != Effect.Index || child.Name != name)
			{
				throw Bad("Effect reference ownership mismatch: " + name);
			}
			return child;
		}).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
	}

	private PvfCompiledRecord Root(string name) => Table.Records.Single(r => r.Parent == -1 && r.Name == name);

	private static InvalidDataException Bad(string reason) => new InvalidDataException("CN gold-game effect CTP: " + reason);
}
