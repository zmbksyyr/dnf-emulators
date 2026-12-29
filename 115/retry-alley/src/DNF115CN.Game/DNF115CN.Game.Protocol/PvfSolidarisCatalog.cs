using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSolidarisCatalog
{
	public sealed record Ship(PvfSeonDungeon.Cell Cell, int Type, string Kind);

	public sealed record Layout(int Candidate, bool Yujin, int Minimum, int Maximum);

	public sealed record Buff(int ShipType, int Level, int State, int ClientMilliseconds, int ServerMilliseconds);

	public const string Path = "contents/2023/seon/solidaris/etc/solidaris.cos";

	public PvfSeonDungeon Common { get; }

	public IReadOnlyDictionary<PvfSeonDungeon.Cell, Ship> Ships { get; }

	public IReadOnlyDictionary<int, PvfSeonDungeon.Cell[]> Candidates { get; }

	public IReadOnlyDictionary<int, Layout[]> Layouts { get; }

	public IReadOnlyList<Buff> Buffs { get; }

	public int YujinMonster { get; }

	public int BuffObject { get; }

	public int NormalBuffIncrement { get; }

	public int YujinBuffIncrement { get; }

	public int StartBuffIncrement { get; }

	public int MaximumBuffLevel { get; }

	public int RewardSeconds { get; }

	public int[] JumpInfo { get; }

	public string Fingerprint { get; }

	public PvfSolidarisCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, PvfHigherDungeonAdmission admission)
	{
		Common = new PvfSeonDungeon("contents/2023/seon/solidaris/etc/solidaris.cos", "solidaris", "SOLIDARIS", read, resolve, admission);
		Ships = PvfSpecialFields.Blocks(Common.Main, "ship config").SelectMany((IReadOnlyList<PvfToken> b) => from r in PvfWhiteCloudCatalog.Rows(b, "grid", 3)
			select new Ship(new PvfSeonDungeon.Cell(PvfWhiteCloudCatalog.Int(r[0]), PvfWhiteCloudCatalog.Int(r[1])), PvfSpecialFields.Integer(b, "type"), PvfWhiteCloudCatalog.Text(r[2]))).ToDictionary((Ship s) => s.Cell);
		Candidates = PvfSpecialFields.Blocks(Common.Main, "candidate grid").ToDictionary((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integer(b, "id"), (IReadOnlyList<PvfToken> b) => (from r in PvfWhiteCloudCatalog.Rows(b, "grid", 2)
			select new PvfSeonDungeon.Cell(PvfWhiteCloudCatalog.Int(r[0]), PvfWhiteCloudCatalog.Int(r[1]))).ToArray());
		Layouts = PvfSpecialFields.Blocks(Common.Main, "layout gen").ToDictionary((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integer(b, "diff"), (IReadOnlyList<PvfToken> b) => PvfWhiteCloudCatalog.Rows(b, "layout", 4).Select(delegate(PvfToken[] r)
		{
			int candidate = PvfWhiteCloudCatalog.Int(r[0]);
			string text = PvfWhiteCloudCatalog.Text(r[1]);
			bool yujin;
			if (!(text == "y"))
			{
				if (!(text == "_"))
				{
					throw Bad("layout flag");
				}
				yujin = false;
			}
			else
			{
				yujin = true;
			}
			return new Layout(candidate, yujin, PvfWhiteCloudCatalog.Int(r[2]), PvfWhiteCloudCatalog.Int(r[3]));
		}).ToArray());
		Buffs = (from b in PvfSpecialFields.Blocks(Common.Main, "buff data")
			select new Buff(PvfSpecialFields.Integer(b, "ship type"), PvfSpecialFields.Integer(b, "level"), PvfSpecialFields.Integer(b, "state index"), PvfSpecialFields.Integer(b, "cooltime"), PvfSpecialFields.Integer(b, "server cooltime"))).ToArray();
		YujinMonster = Common.Number("yujin monster index");
		BuffObject = Common.Number("buff object index");
		NormalBuffIncrement = Common.Number("default buff levelup");
		YujinBuffIncrement = Common.Number("yujin buff levelup");
		StartBuffIncrement = Common.Number("start grid random buff levelup");
		MaximumBuffLevel = Common.Number("max buff level");
		RewardSeconds = Common.Number("reward time");
		JumpInfo = PvfSpecialFields.Integers(Common.Main, "jump info");
		if (!Layouts.Keys.Order().SequenceEqual(Common.Difficulties.Order()) || Ships.Values.Any(delegate(Ship s)
		{
			int type = s.Type;
			bool flag = ((type < 1 || type > 4) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				bool flag3;
				switch (s.Kind)
				{
				case "_":
				case "N":
				case "B":
					flag3 = true;
					break;
				default:
					flag3 = false;
					break;
				}
				flag2 = !flag3;
			}
			return flag2 || !Common.Maps.Any((PvfSeonDungeon.Map m) => m.Cell == s.Cell);
		}) || Candidates.Values.Any((PvfSeonDungeon.Cell[] c) => c.Length == 0 || c.Distinct().Count() != c.Length || c.Any((PvfSeonDungeon.Cell p) => !Ships.ContainsKey(p))) || Layouts.Values.Any((Layout[] rows) => rows.Length < 2 || rows.Any(delegate(Layout r)
		{
			int minimum = r.Minimum;
			bool flag = ((minimum < 1 || minimum > 3) ? true : false);
			PvfSeonDungeon.Cell[] value;
			return flag || r.Maximum < r.Minimum || r.Maximum > 3 || !Candidates.TryGetValue(r.Candidate, out value) || value.Length < r.Maximum;
		}) || !Candidates[rows[0].Candidate].SequenceEqual(new ReadOnlySpan<PvfSeonDungeon.Cell>(Common.Start)) || !Candidates[rows[^1].Candidate].SequenceEqual(new ReadOnlySpan<PvfSeonDungeon.Cell>(Common.Boss))) || MaximumBuffLevel <= 0 || Buffs.Select((Buff b) => (ShipType: b.ShipType, Level: b.Level)).Distinct().Count() != Buffs.Count || Enumerable.Range(1, 4).Any((int t) => Enumerable.Range(1, MaximumBuffLevel).Any((int l) => !Buffs.Any((Buff b) => b.ShipType == t && b.Level == l))) || Buffs.Any((Buff b) => b.State < 0 || b.ClientMilliseconds <= 0 || b.ServerMilliseconds <= 0) || YujinMonster <= 0 || BuffObject <= 0 || JumpInfo.Length != 3)
		{
			throw Bad("linked ships, layout or buffs");
		}
		Fingerprint = Common.Fingerprint();
	}

	private static InvalidDataException Bad(string name)
	{
		return new InvalidDataException("Invalid Solidaris: " + name);
	}
}
