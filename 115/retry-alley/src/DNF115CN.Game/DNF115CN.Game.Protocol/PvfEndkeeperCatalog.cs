using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only, CN-pinned reader for the Endkeeper dungeon tables.
///
/// This class deliberately records authored structure without assigning business
/// meaning to the dense integer/float vectors.  Opcode, request body and rewards
/// remain outside this catalog until client/server evidence locks them.
/// </summary>
public sealed class PvfEndkeeperCatalog
{
	public const string NormalPath = "contents/2026/endkeeperoforder/dungeon/table/normal.tbl";
	public const string NormalDiffPath = "contents/2026/endkeeperoforder/dungeon/table/normal_diff.tbl";
	public const string EventNormalPath = "contents/2026/endkeeperoforder_0922_event/dungeon/table/normal.tbl";
	public const string EventNormalDiffPath = "contents/2026/endkeeperoforder_0922_event/dungeon/table/normal_diff.tbl";

	public static IReadOnlyList<string> RequiredPaths { get; } = new[]
	{
		NormalPath,
		NormalDiffPath,
		EventNormalPath,
		EventNormalDiffPath
	};

	public sealed record TableEvidence(
		string Path,
		string Fingerprint,
		int RawBytes,
		string RawSha256,
		int TokenCount,
		int TokenBytes,
		string TokenSha256);

	public sealed record NormalProfile(string Type, IReadOnlyList<int> Values);

	public sealed record NormalTable(
		TableEvidence Evidence,
		IReadOnlyList<NormalProfile> Profiles);

	public sealed record DiffTable(
		TableEvidence Evidence,
		IReadOnlyList<PvfToken> PrefixUnknown,
		IReadOnlyList<PvfToken> DungeonPartyBalanceUnknown,
		IReadOnlyDictionary<string, IReadOnlyList<int>> DifficultyValues,
		IReadOnlyList<int> NamedValues,
		IReadOnlyList<int> BossValues,
		IReadOnlyDictionary<string, PvfToken> AdjustHpGaugeUnknown,
		int DamageCuttingDigit);

	public string Fingerprint { get; }

	public IReadOnlyDictionary<string, TableEvidence> EvidenceByPath { get; }

	public IReadOnlyDictionary<string, NormalTable> NormalTables { get; }

	public IReadOnlyDictionary<string, DiffTable> NormalDiffTables { get; }

	/// <summary>Current CN event copy is byte/token equivalent to the base copy.</summary>
	public bool EventVariantEquivalent { get; }

	public PvfEndkeeperCatalog(PvfContentSource source, string? expectedFingerprint = null)
	{
		ArgumentNullException.ThrowIfNull(source);
		Fingerprint = source.Fingerprint;
		if (expectedFingerprint is not null &&
			!string.Equals(Fingerprint, expectedFingerprint, StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidDataException($"Endkeeper PVF fingerprint mismatch: expected {expectedFingerprint}, got {Fingerprint}");
		}

		var evidence = new Dictionary<string, TableEvidence>(StringComparer.Ordinal);
		var normal = new Dictionary<string, NormalTable>(StringComparer.Ordinal);
		var normalDiff = new Dictionary<string, DiffTable>(StringComparer.Ordinal);
		foreach (string path in RequiredPaths)
		{
			PvfToken[] tokens = source.Read(path).ToArray();
			byte[] raw = source.ReadRaw(path);
			TableEvidence item = BuildEvidence(source.Fingerprint, path, raw, tokens);
			evidence.Add(path, item);
			if (path == NormalPath || path == EventNormalPath)
			{
				normal.Add(path, new NormalTable(item, ParseNormal(path, tokens)));
			}
			else
			{
				var parsed = ParseNormalDiff(path, tokens);
				normalDiff.Add(path, new DiffTable(item, parsed.Prefix, parsed.Party, parsed.Difficulty, parsed.Named, parsed.Boss, parsed.Adjust, parsed.Damage));
			}
		}

		EvidenceByPath = evidence;
		NormalTables = normal;
		NormalDiffTables = normalDiff;
		EventVariantEquivalent =
			string.Equals(evidence[NormalPath].TokenSha256, evidence[EventNormalPath].TokenSha256, StringComparison.Ordinal) &&
			string.Equals(evidence[NormalDiffPath].TokenSha256, evidence[EventNormalDiffPath].TokenSha256, StringComparison.Ordinal);
	}

	private static TableEvidence BuildEvidence(string fingerprint, string path, byte[] raw, IReadOnlyList<PvfToken> tokens)
	{
		byte[] serialized = SerializeTokens(tokens);
		return new TableEvidence(
			path,
			fingerprint,
			raw.Length,
			Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant(),
			tokens.Count,
			serialized.Length,
			Convert.ToHexString(SHA256.HashData(serialized)).ToLowerInvariant());
	}

	private static IReadOnlyList<NormalProfile> ParseNormal(string path, IReadOnlyList<PvfToken> tokens)
	{
		var profiles = new List<NormalProfile>();
		int at = 0;
		while (at < tokens.Count)
		{
			ExpectLabel(tokens, at, "[Revision Table]", path);
			int end = FindLabel(tokens, at + 1, "[/Revision Table]", path);
			int type = FindLabel(tokens, at + 1, "[type]", path);
			if (type != at + 1 || type + 2 >= end || tokens[type + 1].Kind != (byte)PvfTokenType.QuotedString ||
				!IsLabel(tokens[type + 2], "[/type]"))
			{
				throw Bad(path, "invalid [type] block");
			}
			string profile = tokens[type + 1].Text ?? string.Empty;
			var values = new List<int>(end - type - 3);
			for (int i = type + 3; i < end; i++)
			{
				if (!tokens[i].IsInteger) throw Bad(path, "normal profile contains non-integer token");
				values.Add(tokens[i].Bits);
			}
			if (values.Count != 2800) throw Bad(path, $"normal profile {profile} has {values.Count} values, expected 2800");
			profiles.Add(new NormalProfile(profile, values.ToArray()));
			at = end + 1;
		}
		if (profiles.Count != 2 || profiles.Select(p => p.Type).Distinct(StringComparer.Ordinal).Count() != 2)
			throw Bad(path, $"expected two distinct revision profiles, got {profiles.Count}");
		return profiles;
	}

	private static (IReadOnlyList<PvfToken> Prefix, IReadOnlyList<PvfToken> Party, IReadOnlyDictionary<string, IReadOnlyList<int>> Difficulty,
		IReadOnlyList<int> Named, IReadOnlyList<int> Boss, IReadOnlyDictionary<string, PvfToken> Adjust, int Damage) ParseNormalDiff(string path, IReadOnlyList<PvfToken> tokens)
	{
		int party = FindLabel(tokens, 0, "[dungeon party balance]", path);
		if (tokens.Take(party).Any(t => t.Kind == (byte)PvfTokenType.Label || t.Kind == (byte)PvfTokenType.QuotedString))
			throw Bad(path, "unexpected labeled token in prefix");
		int partyEnd = FindLabel(tokens, party + 1, "[/dungeon party balance]", path);
		IReadOnlyList<PvfToken> partyValues = tokens.Skip(party + 1).Take(partyEnd - party - 1).ToArray();
		if (partyValues.Count != 54) throw Bad(path, $"party balance has {partyValues.Count} values, expected 54");

		var difficulty = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
		int at = partyEnd + 1;
		foreach (string name in new[] { "normal", "expert", "master", "king", "slayer" })
		{
			ExpectLabel(tokens, at, "[" + name + "]", path);
			int end = FindLabel(tokens, at + 1, "[/" + name + "]", path);
			var values = Integers(tokens, at + 1, end, path, name, 2800);
			difficulty.Add(name, values);
			at = end + 1;
		}

		ExpectLabel(tokens, at, "[limit slowdown]", path);
		int limitEnd = FindLabel(tokens, at + 1, "[/limit slowdown]", path);
		int named = at + 1;
		ExpectLabel(tokens, named, "[named]", path);
		int namedEnd = FindLabel(tokens, named + 1, "[/named]", path);
		IReadOnlyList<int> namedValues = Integers(tokens, named + 1, namedEnd, path, "named", 600);
		int boss = namedEnd + 1;
		ExpectLabel(tokens, boss, "[boss]", path);
		int bossEnd = FindLabel(tokens, boss + 1, "[/boss]", path);
		IReadOnlyList<int> bossValues = Integers(tokens, boss + 1, bossEnd, path, "boss", 600);
		if (limitEnd != bossEnd + 1) throw Bad(path, "limit slowdown contains unexpected blocks");
		at = limitEnd + 1;
		int adjust = at;
		ExpectLabel(tokens, adjust, "[adjust hp gauge]", path);
		int adjustEnd = FindLabel(tokens, adjust + 1, "[/adjust hp gauge]", path);
		var adjustValues = new Dictionary<string, PvfToken>(StringComparer.Ordinal);
		int cursor = adjust + 1;
		foreach (string name in new[] { "boss", "named", "normal" })
		{
			ExpectLabel(tokens, cursor, "[" + name + "]", path);
			// The current CN table uses open child labels here: each child is
			// exactly one unknown single followed immediately by the next child
			// (there are no [/boss], [/named] or [/normal] tokens).
			if (cursor + 1 >= adjustEnd || tokens[cursor + 1].Kind != (byte)PvfTokenType.Single)
				throw Bad(path, "adjust hp gauge " + name + " is not one unknown single");
			adjustValues.Add(name, tokens[cursor + 1]);
			cursor += 2;
		}
		if (cursor != adjustEnd) throw Bad(path, "adjust hp gauge has trailing tokens");
		at = adjustEnd + 1;
		ExpectLabel(tokens, at, "[damage cutting digit]", path);
		int damageEnd = FindLabel(tokens, at + 1, "[/damage cutting digit]", path, allowMissing: true);
		if (damageEnd != -1) throw Bad(path, "damage cutting digit unexpectedly closed");
		if (at + 2 != tokens.Count || !tokens[at + 1].IsInteger) throw Bad(path, "damage cutting digit shape mismatch");
		return (tokens.Take(party).ToArray(), partyValues, difficulty, namedValues, bossValues, adjustValues, tokens[at + 1].Bits);
	}

	private static IReadOnlyList<int> Integers(IReadOnlyList<PvfToken> tokens, int start, int end, string path, string name, int expected)
	{
		var values = new List<int>(end - start);
		for (int i = start; i < end; i++)
		{
			if (!tokens[i].IsInteger) throw Bad(path, name + " contains non-integer token");
			values.Add(tokens[i].Bits);
		}
		if (values.Count != expected) throw Bad(path, $"{name} has {values.Count} values, expected {expected}");
		return values.ToArray();
	}

	private static int FindLabel(IReadOnlyList<PvfToken> tokens, int start, string label, string path, bool allowMissing = false)
	{
		for (int i = start; i < tokens.Count; i++)
			if (IsLabel(tokens[i], label)) return i;
		if (allowMissing) return -1;
		throw Bad(path, "missing " + label);
	}

	private static void ExpectLabel(IReadOnlyList<PvfToken> tokens, int index, string label, string path)
	{
		if (index < 0 || index >= tokens.Count || !IsLabel(tokens[index], label)) throw Bad(path, $"expected {label} at {index}");
	}

	private static bool IsLabel(PvfToken token, string label) => token.Kind == (byte)PvfTokenType.Label && token.Text == label;

	private static InvalidDataException Bad(string path, string message) => new($"Invalid Endkeeper PVF table {path}: {message}");

	private static byte[] SerializeTokens(IReadOnlyList<PvfToken> tokens)
	{
		using var stream = new MemoryStream();
		using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
		writer.Write(tokens.Count);
		foreach (PvfToken token in tokens)
		{
			writer.Write(token.Kind);
			writer.Write(token.Bits);
			if (token.Kind is (byte)PvfTokenType.Label or (byte)PvfTokenType.QuotedString or (byte)PvfTokenType.PoolReference8 or (byte)PvfTokenType.PoolReference10)
				writer.Write(token.Text ?? string.Empty);
		}
		writer.Flush();
		return stream.ToArray();
	}
}
