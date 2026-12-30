#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Pvf;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Read-only current-CN catalog for event 2718 authored mission rows.</summary>
public sealed class PvfBuliangrenMissionCatalog
{
	public const int EventId = 2718;
	public const string ScriptPath = "live/event/chn/2024/0912_buliangrenminigame/eventbuliangrenminigame.cos";
	public const string RequiredFingerprint = "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";
	public const string RequiredRawSha256 = "8d12a0f9b17db878a5ff8085b410b683cf68eadb65d07ed99de823c1baa7bfa5";
	public sealed record Mission(int Group, int Id, string Type, int Goal, uint RewardItem, uint RewardCount, string TitleKey, IReadOnlyList<PvfToken> RawTokens);
	public string Fingerprint { get; }
	public string RawSha256 { get; }
	public int RawBytes { get; }
	public IReadOnlyList<Mission> Missions { get; }
    public IReadOnlyList<PvfToken> RawTokens { get; }

	public PvfBuliangrenMissionCatalog(PvfContentSource source)
	{
		ArgumentNullException.ThrowIfNull(source);
		Fingerprint = source.Fingerprint;
		if (!string.Equals(Fingerprint, RequiredFingerprint, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Buliangren PVF fingerprint mismatch");
		byte[] raw = source.ReadRaw(ScriptPath);
		RawBytes = raw.Length;
		RawSha256 = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
		if (!string.Equals(RawSha256, RequiredRawSha256, StringComparison.Ordinal)) throw new InvalidDataException("Buliangren PVF raw hash mismatch");
		RawTokens = Array.AsReadOnly(source.Read(ScriptPath).ToArray());
		Missions = Parse(RawTokens).AsReadOnly();
	}

    public bool TryResolve(ushort opcode, ActivityEventCn115.Command? command, out Mission? mission)
    {
        mission = null;
        if (!BuliangrenMissionRequestCn115.TryDecodeKnown(opcode, command, out var key))
            return false;
        int group = (int)key.Group - 1;
        mission = Missions.FirstOrDefault(row => row.Group == group && row.Id == key.Id);
        return mission is not null;
    }
	public static List<Mission> Parse(IReadOnlyList<PvfToken> tokens)
	{
		ArgumentNullException.ThrowIfNull(tokens);
		var rows = new List<Mission>(); int group = -1, at = 0;
		while (at < tokens.Count)
		{
			string? label = tokens[at].Label;
			if (label is "daily mission" or "weekly mission" or "accum mission") { group = label == "daily mission" ? 0 : label == "weekly mission" ? 1 : 2; at++; continue; }
			if (label is "/daily mission" or "/weekly mission" or "/accum mission") { group = -1; at++; continue; }
			if (label != "mission info") { at++; continue; }
			if (group < 0) throw Bad("mission outside group");
			int end = FindClose(tokens, at + 1, "/mission info");
			int id = Integer(tokens, Find(tokens, at + 1, end, "id"));
			string type = Text(tokens, Find(tokens, at + 1, end, "type"));
			int goal = Integer(tokens, Find(tokens, at + 1, end, "goal"));
			int reward = Find(tokens, at + 1, end, "reward");
			uint item = checked((uint)Integer(tokens, reward)); uint count = checked((uint)Integer(tokens, reward + 1));
			string title = Text(tokens, Find(tokens, at + 1, end, "mission title"));
			if (id < 0 || goal <= 0 || item == 0 || count == 0 || string.IsNullOrWhiteSpace(type) || title.Length == 0) throw Bad("invalid mission row");
			PvfToken[] rawTokens = tokens.Skip(at + 1).Take(end - at - 1).ToArray();
			rows.Add(new Mission(group, id, type, goal, item, count, title, Array.AsReadOnly(rawTokens)));
			at = end + 1;
		}
		if (rows.Count != 14 || rows.GroupBy(x => (x.Group, x.Id)).Any(g => g.Count() != 1) || rows.Count(x => x.Group == 0) != 2 || rows.Count(x => x.Group == 1) != 2 || rows.Count(x => x.Group == 2) != 10 || rows.Any(x => x.Group is < 0 or > 2)) throw Bad("expected 2 daily, 2 weekly and 10 accum unique mission rows");
		return rows;
	}
	private static int Find(IReadOnlyList<PvfToken> t, int start, int end, string label) { for (int i = start; i < end; i++) if (t[i].Label == label) return i + 1; throw Bad("missing [" + label + "]"); }
	private static int FindClose(IReadOnlyList<PvfToken> t, int start, string close) { for (int i = start; i < t.Count; i++) if (t[i].Label == close) return i; throw Bad("missing " + close); }
	private static int Integer(IReadOnlyList<PvfToken> t, int index) { if (index >= t.Count || !t[index].IsInteger) throw Bad("expected integer"); return t[index].Bits; }
	private static string Text(IReadOnlyList<PvfToken> t, int index) { if (index >= t.Count || t[index].Label != null) throw Bad("expected text"); return t[index].Text?.Trim() ?? ""; }
	private static InvalidDataException Bad(string message) => new("Buliangren mission PVF: " + message);
}

