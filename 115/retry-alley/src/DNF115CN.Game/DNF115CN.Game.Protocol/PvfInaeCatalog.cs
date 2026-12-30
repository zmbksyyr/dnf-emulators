using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfInaeCatalog
{
	public sealed record MapVote(int Id, int Dungeon, int[] Source, int[] Target, int Seconds, bool DefaultAgree);

	public sealed record ObjectRule(string Id, int Type, int StaticHp, int[] Monsters, int[] Locations, bool Reserved, bool Unassigned, int Count, int[] Position, string? SharedHp, int PenaltySeconds);

	public sealed record Group(int Id, string[] Members, int[] PenaltyGroups, int IntervalSeconds, int PenaltySeconds, int Intrusions, int EnhancedIntrusions, bool OccupyPenalty, bool ExcludeKillCount);

	public sealed record Callback(string? Object, int Symbol, string Operation, int? Value, bool MemberSeat)
	{
		public bool RestoresHp { get; init; }

		public bool RestoresRigidity { get; init; }
	}

	public const string ObjectPath = "contents/2025/inaeduskwar/etc/inaeduskwarobject.cos";

	public const string VotePath = "etc/vote/dungeonvotelist.cos";

	public static readonly DateTime RotationAnchorWeek = new DateTime(2026, 10, 3);

	public const string RotationAnchorBoss = "sponger";

	public IReadOnlyDictionary<int, MapVote> MapVotes { get; }

	public IReadOnlyDictionary<string, ObjectRule> Objects { get; }

	public IReadOnlyDictionary<int, Group> Groups { get; }

	public string Fingerprint { get; }

	public PvfSingleDungeonCatalog.Group? AccountQuota { get; }

	public int? MinimumLevel { get; }

	public int? MinimumFame { get; }

	public int? IntrusionCooldownMilliseconds { get; }

	public IReadOnlyList<Callback> Callbacks { get; }

	public PvfInaeCatalog(Func<string, IReadOnlyList<PvfToken>> read, int[]? dungeons = null, Func<string, PvfCompiledTable>? compiled = null, IEnumerable<string>? actionPaths = null)
	{
		IReadOnlyList<PvfToken> tokens = read("contents/2025/inaeduskwar/etc/inaeduskwarobject.cos");
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(tokens, "objects").Single();
		Dictionary<string, ObjectRule> objects = new Dictionary<string, ObjectRule>(StringComparer.Ordinal);
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens2, "object"))
		{
			string text = Text(item, "id").Single();
			IReadOnlyList<PvfToken>[] source = PvfSpecialFields.Blocks(item, "on create location").SelectMany((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Blocks(b, "placing rule")).ToArray();
			int[] locations = source.SelectMany((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integers(b, "ldx")).ToArray();
			bool reserved = source.Any((IReadOnlyList<PvfToken> b) => Text(b, "op").Contains("reserve"));
			ObjectRule objectRule = new ObjectRule(text, PvfRaidObjectTypes.TypeOf(text), Number(item, "static hp"), PvfSpecialFields.Integers(item, "monster index"), locations, reserved, Has(item, "unassign monster"), PvfSpecialFields.OptionalInteger(item, "monster count") ?? 1, PvfSpecialFields.Integers(item, "monster position"), Text(item, "sync object hp").SingleOrDefault(), Number(item, "penalty time"));
			if (objectRule.StaticHp <= 0 || objectRule.Count < 1 || objectRule.Monsters.Any((int i) => i <= 0) || objectRule.Locations.Any((int i) => i <= 0) || !objects.TryAdd(text, objectRule))
			{
				throw new InvalidDataException("Invalid Inae object definition");
			}
		}
		Dictionary<int, Group> dictionary = new Dictionary<int, Group>();
		foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(tokens2, "object group"))
		{
			Group obj = new Group(Number(item2, "id"), Text(item2, "member list"), PvfSpecialFields.Integers(item2, "penalty group"), Number(item2, "penalty interval"), Number(item2, "penalty time"), Number(item2, "intrusion"), Number(item2, "enchanced boss intrusion"), Has(item2, "occupy penalty"), Has(item2, "exclude kill count"));
			if (obj.Members.Any((string m) => !objects.ContainsKey(m)) || (obj.PenaltyGroups.Length != 0 && obj.IntervalSeconds <= 0) || !dictionary.TryAdd(obj.Id, obj))
			{
				throw new InvalidDataException("Invalid Inae object group");
			}
		}
		foreach (ObjectRule value3 in objects.Values)
		{
			string sharedHp = value3.SharedHp;
			if (sharedHp != null && (!objects.TryGetValue(sharedHp, out ObjectRule value) || value.SharedHp != value3.Id || value.StaticHp != value3.StaticHp))
			{
				throw new InvalidDataException("Asymmetric Inae shared HP definition");
			}
		}
		Objects = objects;
		Groups = dictionary;
		MapVotes = (from row in PvfSpecialFields.Blocks(read("etc/vote/dungeonvotelist.cos"), "vote")
			where Text(row, "vote type").SingleOrDefault() == "inae dusk war move map"
			select row).Select(delegate(IReadOnlyList<PvfToken> row)
		{
			MapVote mapVote = new MapVote(Number(row, "index"), Number(row, "dungeon index"), PvfSpecialFields.Integers(row, "vote map position"), PvfSpecialFields.Integers(row, "move map position"), Number(row, "time limit"), Text(row, "default").Single() == "agree");
			if (mapVote.Id <= 0 || mapVote.Dungeon <= 0 || mapVote.Source.Length != 2 || mapVote.Target.Length != 2 || mapVote.Seconds <= 0 || Text(row, "method").Single() != "partial unanimous")
			{
				throw new InvalidDataException("Invalid Inae map vote rule");
			}
			return mapVote;
		}).ToDictionary((MapVote v) => v.Id);
		List<Callback> list = new List<Callback>();
		int valueOrDefault = default(int);
		foreach (string path in actionPaths ?? Array.Empty<string>())
		{
			string text2 = objects.Keys.FirstOrDefault((string id) => path.Contains("/monster/" + id + "/", StringComparison.OrdinalIgnoreCase));
			IReadOnlyList<PvfToken> action = read(path);
			for (int num = 0; num + 3 < action.Count; num++)
			{
				if (action[num].Kind != 3 || action[num].Label != "raid set symbol")
				{
					continue;
				}
				int? num2 = Literal(action[num + 1]);
				int num3;
				if (num2.HasValue)
				{
					valueOrDefault = num2.GetValueOrDefault();
					num3 = 1;
				}
				else
				{
					num3 = 0;
				}
				bool flag = num3 == 0;
				if (!flag)
				{
					bool flag2;
					switch (action[num + 2].Label)
					{
					case "=":
					case "+":
					case "-":
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					flag = !flag2;
				}
				if (flag)
				{
					throw new InvalidDataException("Unsupported Inae symbol callback syntax");
				}
				bool flag3 = action[num + 3].Text == "o:Vigor_Player_SeatIndex";
				int? value2 = Literal(action[num + 3]);
				if (!value2.HasValue && !flag3)
				{
					throw new InvalidDataException("Unmapped Inae symbol expression");
				}
				bool restoresHp = Enumerable.Range(0, Math.Max(0, action.Count - 3)).Any(delegate(int n)
				{
					if (action[n].Label == "restore" && Name(action[n + 1]) == "hp")
					{
						int? num4 = Literal(action[n + 2]);
						if (num4.HasValue && num4.GetValueOrDefault() >= 100)
						{
							return Name(action[n + 3]) == "%";
						}
					}
					return false;
				});
				bool restoresRigidity = Enumerable.Range(0, Math.Max(0, action.Count - 2)).Any(delegate(int n)
				{
					if (action[n].Label == "neutralize shield gauge change" && Name(action[n + 1]) == "%")
					{
						int? num4 = Literal(action[n + 2]);
						if (num4.HasValue)
						{
							return num4.GetValueOrDefault() >= 100;
						}
						return false;
					}
					return false;
				});
				list.Add(new Callback(text2, valueOrDefault, action[num + 2].Label, value2, flag3)
				{
					RestoresHp = restoresHp,
					RestoresRigidity = restoresRigidity
				});
				static int? Literal(PvfToken t)
				{
					if (!t.IsInteger)
					{
						if (t.Kind != 10 || !int.TryParse(t.Text, out var result))
						{
							return null;
						}
						return result;
					}
					return t.Bits;
				}
				static string? Name(PvfToken t)
				{
					string text3 = t.Label;
					if (text3 == null)
					{
						string? text4 = t.Text;
						if (text4 == null)
						{
							return null;
						}
						text3 = text4.Trim().ToLowerInvariant();
					}
					return text3;
				}
			}
		}
		Callbacks = list.Distinct().ToArray();
		if (dungeons != null)
		{
			PvfSingleDungeonCatalog pvfSingleDungeonCatalog = new PvfSingleDungeonCatalog(read("etc/dungeonetc/dungeonincountinfo.etc"));
			AccountQuota = pvfSingleDungeonCatalog.Groups.Values.Single((PvfSingleDungeonCatalog.Group g) => dungeons.All(((IEnumerable<int>)g.Dungeons).Contains<int>));
		}
		PvfCompiledTable admission;
		PvfCompiledRecord condition;
		if (compiled != null)
		{
			PvfCompiledTable pvfCompiledTable = compiled("contents/2025/inaeduskwar/etc/inaeduskwarclient.ctp");
			IntrusionCooldownMilliseconds = checked((int)pvfCompiledTable.Named("[INSTRUSION COOL TIME]").Single().Cells.Single().Number.Value);
			admission = compiled("etc/contentsopencondition.ctp");
			PvfCompiledRecord name = admission.Named("[name]").Single(delegate(PvfCompiledRecord r)
			{
				string text3 = r.Cells.SingleOrDefault()?.Text;
				int result;
				return text3 != null && int.TryParse(text3, out result) && dungeons.Contains(result);
			});
			condition = admission.Records.Single((PvfCompiledRecord r) => r.Parent == name.Parent && r.Name == "[open condition]");
			MinimumLevel = NumberOf("[level]");
			MinimumFame = NumberOf("[fame]");
		}
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			tokens = tokens,
			AccountQuota = AccountQuota,
			MinimumLevel = MinimumLevel,
			MinimumFame = MinimumFame,
			IntrusionCooldownMilliseconds = IntrusionCooldownMilliseconds,
			Callbacks = Callbacks,
			MapVotes = MapVotes,
			RotationAnchorWeek = RotationAnchorWeek,
			RotationAnchorBoss = "sponger"
		}))).ToLowerInvariant();
		int NumberOf(string label)
		{
			return checked((int)admission.Records.Single((PvfCompiledRecord r) => r.Parent == condition.Index && r.Name == label).Cells.Single().Number.Value);
		}
	}

	public Group? GroupFor(string id)
	{
		return Groups.Values.SingleOrDefault((Group g) => g.Members.Contains(id));
	}

	private static bool Has(IReadOnlyList<PvfToken> row, string name)
	{
		return row.Any((PvfToken t) => t.Kind == 3 && t.Label == name);
	}

	private static int Number(IReadOnlyList<PvfToken> row, string name)
	{
		return PvfSpecialFields.OptionalInteger(row, name).GetValueOrDefault();
	}

	private static string[] Text(IReadOnlyList<PvfToken> row, string name)
	{
		return (from t in PvfSpecialFields.Field(row, name)
			where t.Text != null
			select t.Text).ToArray();
	}
}
