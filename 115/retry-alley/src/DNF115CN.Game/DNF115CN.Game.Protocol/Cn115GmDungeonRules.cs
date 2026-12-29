using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GmDungeonRules(string path, PvfGmDungeonCatalog catalog)
{
	public sealed record Dungeon(int Id, string Path, string Category, int? MinLevel, int[] OrdinaryMazeIndexes);

	public sealed record CatalogData(Dungeon[] Dungeons);

	public sealed record Rule(Guid Id, string Name, bool Enabled, string Mode, int MinLevel, int MaxLevel, int[] DungeonIds, int[] ExcludedIds, int Percent, int MaxRows, int BossHpBar = 0, int SmallHpBar = 0, string HpMode = "custom", string RowsMode = "custom", int AttackPercent = 100, int AttackSpeedPercent = 100, int MoveSpeedPercent = 100, int DefensePercent = 100, string AttackMode = "pvf", string AttackSpeedMode = "pvf", string MoveSpeedMode = "pvf", string DefenseMode = "pvf", int AttackWaitPercent = 100, int SightPercent = 100, string AttackWaitMode = "pvf", string SightMode = "pvf", int WarlikePercent = 100, int SkillCooldownPercent = 100, string WarlikeMode = "pvf", string SkillCooldownMode = "pvf", int BossAttackWaitPercent = 100, int BossSightPercent = 100, int BossWarlikePercent = 100, int BossSkillCooldownPercent = 100, string BossAttackWaitMode = "pvf", string BossSightMode = "pvf", string BossWarlikeMode = "pvf", string BossSkillCooldownMode = "pvf", int HitRecoveryPercent = 100, string HitRecoveryMode = "pvf", int HitResistancePercent = 100, string HitResistanceMode = "pvf", int HitResistanceIncreaseTimePercent = 100, string HitResistanceIncreaseTimeMode = "pvf", int HitResistanceDecreaseTimePercent = 100, string HitResistanceDecreaseTimeMode = "pvf", int BossHitRecoveryPercent = 100, string BossHitRecoveryMode = "pvf", int BossHitResistancePercent = 100, string BossHitResistanceMode = "pvf", int BossHitResistanceIncreaseTimePercent = 100, string BossHitResistanceIncreaseTimeMode = "pvf", int BossHitResistanceDecreaseTimePercent = 100, string BossHitResistanceDecreaseTimeMode = "pvf", string ReviveMode = "pvf", int ReviveLimit = 3, string PotionMode = "pvf", int PotionLimit = 5);

	public sealed record State(int SchemaVersion, Guid Revision, string CatalogVersion, Rule[] Rules);

	public sealed record SaveRequest(Guid Revision, string CatalogVersion, Rule[] Rules);

	public sealed record Match(int Id, Guid? RuleId, string Reason, int Percent, int MaxRows, int[] Mazes, int BossHpBar = 0, int SmallHpBar = 0, int AttackPercent = 100, int AttackSpeedPercent = 100, int MoveSpeedPercent = 100, int DefensePercent = 100, int AttackWaitPercent = 100, int SightPercent = 100, int WarlikePercent = 100, int SkillCooldownPercent = 100, int BossAttackWaitPercent = 100, int BossSightPercent = 100, int BossWarlikePercent = 100, int BossSkillCooldownPercent = 100, int HitRecoveryPercent = 100, int HitResistancePercent = 100, int HitResistanceIncreaseTimePercent = 100, int HitResistanceDecreaseTimePercent = 100, int BossHitRecoveryPercent = 100, int BossHitResistancePercent = 100, int BossHitResistanceIncreaseTimePercent = 100, int BossHitResistanceDecreaseTimePercent = 100);

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		WriteIndented = true
	};

	private readonly object gate = new object();

	public string CatalogVersion => catalog.Fingerprint;

	public Dungeon[] Dungeons => catalog.Dungeons;

	



	public string? LastQuarantine { get; private set; }

	public State Read()
	{
		lock (gate)
		{
			return ReadCore();
		}
	}

	private State ReadCore()
	{
		LastQuarantine = null;
		if (!File.Exists(path))
		{
			return new State(1, Guid.Empty, CatalogVersion, Array.Empty<Rule>());
		}
		State state;
		try
		{
			state = JsonSerializer.Deserialize<State>(File.ReadAllText(path), Json) ?? throw new JsonException();
		}
		catch (JsonException)
		{
			throw new InvalidOperationException("规则文件损坏，已停止写入。请检查文件或备份。");
		}
		if (state.SchemaVersion != 1 || state.CatalogVersion != CatalogVersion)
		{
			// 资源失效清理：换/关 MOD 后资源指纹变了，旧规则与当前资源不同源。
			// 不覆盖、不丢弃：把旧文件另存为 <文件>.stale-<旧指纹前12位>-<UTC时间>，
			// 然后按"尚无规则"返回（Revision=Guid.Empty + 当前 CatalogVersion），
			// 这样读取不再抛错，Save 的 ReadCore+Revision 校验也重新可用（不再"存不了"）。
			LastQuarantine = Quarantine(state.SchemaVersion, state.CatalogVersion);
			return new State(1, Guid.Empty, CatalogVersion, Array.Empty<Rule>());
		}
		Validate(state.Rules);
		return state;
	}

	private string Quarantine(int schemaVersion, string? catalogVersion)
	{
		string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'");
		string text = ((catalogVersion == null) ? "none" : ((catalogVersion.Length <= 12) ? catalogVersion : catalogVersion.Substring(0, 12)));
		string text2 = $"{path}.stale-{text}-{stamp}";
		try
		{
			File.Move(path, text2);
		}
		catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			// 另存失败（被占用/无权限）时不假装清理成功，仍旧按原语义拒绝：宁可读不出，也不悄悄覆盖用户的规则。
			throw new InvalidOperationException("规则文件版本或副本目录已变化，请复核旧规则文件后迁移；不会自动覆盖。");
		}
		return $"dungeon rules quarantined: schema={schemaVersion} catalog='{catalogVersion}' -> '{text2}'; GM dungeon difficulty rules start empty until re-saved";
	}


	public void Validate(Rule[]? rules)
	{
		if (rules == null || rules.Length > 32)
		{
			throw new ArgumentException("最多保存32条规则。");
		}
		HashSet<Guid> hashSet = new HashSet<Guid>();
		HashSet<int> known = Dungeons.Select((Dungeon x) => x.Id).ToHashSet();
		foreach (Rule rule in rules)
		{
			bool flag = (object)rule == null;
			if (!flag)
			{
				bool flag2;
				switch (rule.ReviveMode)
				{
				case "pvf":
				case "disabled":
				case "custom":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				bool flag2;
				switch (rule.PotionMode)
				{
				case "pvf":
				case "disabled":
				case "custom":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag3 = !flag2;
			}
			bool flag4 = flag3;
			if (!flag4)
			{
				int reviveLimit = rule.ReviveLimit;
				bool flag2 = ((reviveLimit < 1 || reviveLimit > 9999) ? true : false);
				flag4 = flag2;
			}
			bool flag5 = flag4;
			if (!flag5)
			{
				int reviveLimit = rule.PotionLimit;
				bool flag2 = ((reviveLimit < 1 || reviveLimit > 9999) ? true : false);
				flag5 = flag2;
			}
			bool flag6 = flag5 || rule.Id == Guid.Empty || !hashSet.Add(rule.Id) || string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 60;
			if (!flag6)
			{
				bool flag2;
				switch (rule.Mode)
				{
				case "below115":
				case "levels":
				case "selected":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag6 = !flag2;
			}
			bool flag7 = flag6 || rule.MinLevel < 1 || rule.MaxLevel > 200 || rule.MinLevel > rule.MaxLevel || rule.Percent < 100 || rule.MaxRows < 1;
			if (!flag7)
			{
				int reviveLimit = rule.BossHpBar;
				bool flag2 = ((reviveLimit < 0 || reviveLimit > 2) ? true : false);
				flag7 = flag2;
			}
			bool flag8 = flag7;
			if (!flag8)
			{
				int reviveLimit = rule.SmallHpBar;
				bool flag2 = ((reviveLimit < 0 || reviveLimit > 2) ? true : false);
				flag8 = flag2;
			}
			bool flag9 = flag8;
			if (!flag9)
			{
				string hpMode = rule.HpMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag9 = !flag2;
			}
			bool flag10 = flag9;
			if (!flag10)
			{
				string hpMode = rule.RowsMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag10 = !flag2;
			}
			bool flag11 = flag10 || rule.BossAttackWaitPercent < 100;
			if (!flag11)
			{
				string hpMode = rule.BossAttackWaitMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag11 = !flag2;
			}
			bool flag12 = flag11 || rule.BossSightPercent < 100;
			if (!flag12)
			{
				string hpMode = rule.BossSightMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag12 = !flag2;
			}
			bool flag13 = flag12 || rule.BossWarlikePercent < 100;
			if (!flag13)
			{
				string hpMode = rule.BossWarlikeMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag13 = !flag2;
			}
			bool flag14 = flag13 || rule.BossSkillCooldownPercent < 100;
			if (!flag14)
			{
				string hpMode = rule.BossSkillCooldownMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag14 = !flag2;
			}
			bool flag15 = flag14 || rule.HitRecoveryPercent < 1;
			if (!flag15)
			{
				string hpMode = rule.HitRecoveryMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag15 = !flag2;
			}
			bool flag16 = flag15 || rule.HitResistancePercent < 1;
			if (!flag16)
			{
				string hpMode = rule.HitResistanceMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag16 = !flag2;
			}
			bool flag17 = flag16 || rule.HitResistanceIncreaseTimePercent < 1;
			if (!flag17)
			{
				string hpMode = rule.HitResistanceIncreaseTimeMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag17 = !flag2;
			}
			bool flag18 = flag17 || rule.HitResistanceDecreaseTimePercent < 1;
			if (!flag18)
			{
				string hpMode = rule.HitResistanceDecreaseTimeMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag18 = !flag2;
			}
			bool flag19 = flag18 || rule.BossHitRecoveryPercent < 1;
			if (!flag19)
			{
				string hpMode = rule.BossHitRecoveryMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag19 = !flag2;
			}
			bool flag20 = flag19 || rule.BossHitResistancePercent < 1;
			if (!flag20)
			{
				string hpMode = rule.BossHitResistanceMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag20 = !flag2;
			}
			bool flag21 = flag20 || rule.BossHitResistanceIncreaseTimePercent < 1;
			if (!flag21)
			{
				string hpMode = rule.BossHitResistanceIncreaseTimeMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag21 = !flag2;
			}
			bool flag22 = flag21 || rule.BossHitResistanceDecreaseTimePercent < 1;
			if (!flag22)
			{
				string hpMode = rule.BossHitResistanceDecreaseTimeMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag22 = !flag2;
			}
			bool flag23 = flag22 || rule.WarlikePercent < 100 || rule.SkillCooldownPercent < 100;
			if (!flag23)
			{
				string hpMode = rule.WarlikeMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag23 = !flag2;
			}
			bool flag24 = flag23;
			if (!flag24)
			{
				string hpMode = rule.SkillCooldownMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag24 = !flag2;
			}
			bool flag25 = flag24 || rule.AttackWaitPercent < 100 || rule.SightPercent < 100;
			if (!flag25)
			{
				string hpMode = rule.AttackWaitMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag25 = !flag2;
			}
			bool flag26 = flag25;
			if (!flag26)
			{
				string hpMode = rule.SightMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag26 = !flag2;
			}
			bool flag27 = flag26 || rule.AttackPercent < 100 || rule.AttackSpeedPercent < 100 || rule.MoveSpeedPercent < 100 || rule.DefensePercent < 100;
			if (!flag27)
			{
				string hpMode = rule.AttackMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag27 = !flag2;
			}
			bool flag28 = flag27;
			if (!flag28)
			{
				string hpMode = rule.AttackSpeedMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag28 = !flag2;
			}
			bool flag29 = flag28;
			if (!flag29)
			{
				string hpMode = rule.MoveSpeedMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag29 = !flag2;
			}
			bool flag30 = flag29;
			if (!flag30)
			{
				string hpMode = rule.DefenseMode;
				bool flag2 = ((hpMode == "pvf" || hpMode == "custom") ? true : false);
				flag30 = !flag2;
			}
			if (flag30 || rule.DungeonIds == null || rule.ExcludedIds == null || rule.DungeonIds.Concat(rule.ExcludedIds).Any((int id) => !known.Contains(id)) || rule.DungeonIds.Distinct().Count() != rule.DungeonIds.Length || rule.ExcludedIds.Distinct().Count() != rule.ExcludedIds.Length || (rule.Mode == "selected" && rule.DungeonIds.Length == 0))
			{
				throw new ArgumentException("规则无效：复活币/恢复药次数须为1至9999，模式须为原版/禁止/自定义；名称1至60字，等级1至200，倍率至少1（最多两位小数），血条为正整数；数值需在32位整数存储范围内，绑定/排除项须为有效副本且不能重复；指定副本不能为空。");
			}
		}
	}

	public State Save(SaveRequest request)
	{
		lock (gate)
		{
			Validate(request.Rules);
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
			FileStream fileStream;
			try
			{
				fileStream = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			}
			catch (IOException)
			{
				throw new InvalidOperationException("另一操作正在保存规则，请稍后重试。");
			}
			using (fileStream)
			{
				State state = ReadCore();
				if (request.CatalogVersion != CatalogVersion || state.Revision != request.Revision)
				{
					throw new InvalidOperationException("规则已被其他页面修改或目录已更新。请重新读取，再合并本次修改。");
				}
				State state2 = new State(1, Guid.NewGuid(), CatalogVersion, request.Rules);
				string sourceFileName = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try
				{
					using (FileStream fileStream2 = new FileStream(sourceFileName, FileMode.CreateNew, FileAccess.Write, FileShare.None))
					{
						JsonSerializer.Serialize(fileStream2, state2, Json);
						fileStream2.Flush(flushToDisk: true);
					}
					if (File.Exists(path))
					{
						File.Replace(sourceFileName, path, path + ".bak");
					}
					else
					{
						File.Move(sourceFileName, path);
					}
				}
				finally
				{
					if (File.Exists(sourceFileName))
					{
						File.Delete(sourceFileName);
					}
				}
				return state2;
			}
		}
	}

	public static Match Evaluate(Dungeon d, Rule[] rules)
	{
		foreach (Rule rule in rules)
		{
			if (!rule.Enabled || rule.ExcludedIds.Contains(d.Id))
			{
				continue;
			}
			int num;
			bool flag;
			switch (rule.Mode)
			{
			case "below115":
			{
				int? minLevel = d.MinLevel;
				if (minLevel.HasValue)
				{
					int valueOrDefault = minLevel.GetValueOrDefault();
					if (valueOrDefault >= 1)
					{
						num = ((valueOrDefault < 115) ? 1 : 0);
						goto IL_0095;
					}
				}
				num = 0;
				goto IL_0095;
			}
			case "levels":
				flag = d.MinLevel.HasValue && d.MinLevel >= rule.MinLevel && d.MinLevel <= rule.MaxLevel;
				break;
			case "selected":
				flag = rule.DungeonIds.Contains(d.Id);
				break;
			default:
				{
					flag = false;
					break;
				}
				IL_0095:
				flag = (byte)num != 0;
				break;
			}
			if (flag)
			{
				return new Match(d.Id, rule.Id, "draft-match", (rule.HpMode == "pvf") ? 100 : rule.Percent, (!(rule.RowsMode == "pvf")) ? rule.MaxRows : 0, d.OrdinaryMazeIndexes, rule.BossHpBar, rule.SmallHpBar, (rule.AttackMode == "pvf") ? 100 : rule.AttackPercent, (rule.AttackSpeedMode == "pvf") ? 100 : rule.AttackSpeedPercent, (rule.MoveSpeedMode == "pvf") ? 100 : rule.MoveSpeedPercent, (rule.DefenseMode == "pvf") ? 100 : rule.DefensePercent, (rule.AttackWaitMode == "pvf") ? 100 : rule.AttackWaitPercent, (rule.SightMode == "pvf") ? 100 : rule.SightPercent, (rule.WarlikeMode == "pvf") ? 100 : rule.WarlikePercent, (rule.SkillCooldownMode == "pvf") ? 100 : rule.SkillCooldownPercent, (rule.BossAttackWaitMode == "pvf") ? 100 : rule.BossAttackWaitPercent, (rule.BossSightMode == "pvf") ? 100 : rule.BossSightPercent, (rule.BossWarlikeMode == "pvf") ? 100 : rule.BossWarlikePercent, (rule.BossSkillCooldownMode == "pvf") ? 100 : rule.BossSkillCooldownPercent, (rule.HitRecoveryMode == "pvf") ? 100 : rule.HitRecoveryPercent, (rule.HitResistanceMode == "pvf") ? 100 : rule.HitResistancePercent, (rule.HitResistanceIncreaseTimeMode == "pvf") ? 100 : rule.HitResistanceIncreaseTimePercent, (rule.HitResistanceDecreaseTimeMode == "pvf") ? 100 : rule.HitResistanceDecreaseTimePercent, (rule.BossHitRecoveryMode == "pvf") ? 100 : rule.BossHitRecoveryPercent, (rule.BossHitResistanceMode == "pvf") ? 100 : rule.BossHitResistancePercent, (rule.BossHitResistanceIncreaseTimeMode == "pvf") ? 100 : rule.BossHitResistanceIncreaseTimePercent, (rule.BossHitResistanceDecreaseTimeMode == "pvf") ? 100 : rule.BossHitResistanceDecreaseTimePercent);
			}
		}
		return new Match(d.Id, null, "no-match", 100, 0, Array.Empty<int>());
	}

	public GmDungeonUsagePolicy UsagePolicy(uint dungeonId, Action<string>? log = null)
	{
		try
		{
			State state = Read();
			// 资源失效清理发生后（换/关 MOD），把清理结论随告警一起送出，GM 侧知道"规则已置空待重存"。
			string? quarantined = LastQuarantine;
			if (quarantined != null)
			{
				log?.Invoke(quarantined);
			}
			Dungeon dungeon = Dungeons.FirstOrDefault((Dungeon d) => d.Id == (int)dungeonId);
			Match match = (((object)dungeon == null) ? null : Evaluate(dungeon, state.Rules));
			Rule rule = state.Rules.FirstOrDefault(delegate(Rule r)
			{
				Guid id = r.Id;
				Guid? obj = match?.RuleId;
				return id == obj;
			});
			return ((object)rule == null) ? new GmDungeonUsagePolicy() : new GmDungeonUsagePolicy(rule.Id, Limit(rule.ReviveMode, rule.ReviveLimit), Limit(rule.PotionMode, rule.PotionLimit));
		}
		catch (Exception ex) when (((ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) ? 1 : 0) != 0)
		{
			log?.Invoke($"dungeon={dungeonId}; usage rules unavailable ({ex.GetType().Name}); both uses blocked for this run");
			return new GmDungeonUsagePolicy(null, 0, 0);
		}
		static int? Limit(string mode, int value)
		{
			if (!(mode == "pvf"))
			{
				return (!(mode == "disabled")) ? value : 0;
			}
			return null;
		}
	}

	public byte[] Policy(State state, int dungeonId, int version = 2)
	{
		Dungeon dungeon = Array.Find(Dungeons, (Dungeon d) => d.Id == dungeonId);
		Match match = (((object)dungeon == null) ? null : Evaluate(dungeon, state.Rules));
		uint revision = ((!(state.Revision == Guid.Empty)) ? BitConverter.ToUInt32(state.Revision.ToByteArray()) : 0u);
		if (!(match?.RuleId).HasValue)
		{
			return EncodePolicy(dungeonId, 100, 0, revision, version);
		}
		return EncodePolicy(dungeonId, match.Percent, match.MaxRows, revision, version, match.BossHpBar, match.SmallHpBar, match.AttackPercent, match.AttackSpeedPercent, match.MoveSpeedPercent, match.DefensePercent, match.AttackWaitPercent, match.SightPercent, match.WarlikePercent, match.SkillCooldownPercent, match.BossAttackWaitPercent, match.BossSightPercent, match.BossWarlikePercent, match.BossSkillCooldownPercent, match.HitRecoveryPercent, match.HitResistancePercent, match.HitResistanceIncreaseTimePercent, match.HitResistanceDecreaseTimePercent, match.BossHitRecoveryPercent, match.BossHitResistancePercent, match.BossHitResistanceIncreaseTimePercent, match.BossHitResistanceDecreaseTimePercent);
	}

	public static byte[] NoPolicy(int dungeonId, int version = 2)
	{
		return EncodePolicy(dungeonId, 100, 0, 0u, version);
	}

	private static byte[] EncodePolicy(int dungeonId, int percent, int maxRows, uint revision, int version = 2, int bossHpBar = 0, int smallHpBar = 0, int attackPercent = 100, int attackSpeedPercent = 100, int moveSpeedPercent = 100, int defensePercent = 100, int attackWaitPercent = 100, int sightPercent = 100, int warlikePercent = 100, int skillCooldownPercent = 100, int bossAttackWaitPercent = 100, int bossSightPercent = 100, int bossWarlikePercent = 100, int bossSkillCooldownPercent = 100, int hitRecoveryPercent = 100, int hitResistancePercent = 100, int hitResistanceIncreaseTimePercent = 100, int hitResistanceDecreaseTimePercent = 100, int bossHitRecoveryPercent = 100, int bossHitResistancePercent = 100, int bossHitResistanceIncreaseTimePercent = 100, int bossHitResistanceDecreaseTimePercent = 100)
	{
		bool flag = (uint)(version - 4) <= 5u;
		if (!flag && (percent > 10000 || maxRows > 10 || (percent > 100 && maxRows == 0)))
		{
			percent = 100;
			maxRows = 0;
		}
		byte[] array = new byte[version switch
		{
			3 => 24, 
			4 => 28, 
			5 => 44, 
			6 => 52, 
			7 => 60, 
			8 => 76, 
			9 => 108, 
			_ => 20, 
		}];
		(version switch
		{
			3 => "HP03"u8, 
			4 => "HP04"u8, 
			5 => "HP05"u8, 
			6 => "HP06"u8, 
			7 => "HP07"u8, 
			8 => "HP08"u8, 
			9 => "HP09"u8, 
			_ => "HP02"u8, 
		}).CopyTo(array);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), dungeonId);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), percent);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(12), maxRows);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(16), revision);
		if ((uint)(version - 3) <= 6u)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(20), bossHpBar);
		}
		if ((uint)(version - 4) <= 5u)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(24), smallHpBar);
		}
		if ((uint)(version - 5) <= 4u)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(28), attackPercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(32), attackSpeedPercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(36), moveSpeedPercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(40), defensePercent);
		}
		if ((uint)(version - 6) <= 3u)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(44), attackWaitPercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(48), sightPercent);
		}
		if ((uint)(version - 7) <= 2u)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(52), warlikePercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(56), skillCooldownPercent);
		}
		if ((uint)(version - 8) <= 1u)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(60), bossAttackWaitPercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(64), bossSightPercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(68), bossWarlikePercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(72), bossSkillCooldownPercent);
		}
		if (version == 9)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(76), hitRecoveryPercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(80), hitResistancePercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(84), hitResistanceIncreaseTimePercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(88), hitResistanceDecreaseTimePercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(92), bossHitRecoveryPercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(96), bossHitResistancePercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(100), bossHitResistanceIncreaseTimePercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(104), bossHitResistanceDecreaseTimePercent);
		}
		return array;
	}

	public byte[] PolicyBundle(State state)
	{
		Dungeon[] array = Dungeons.OrderBy((Dungeon d) => d.Id).ToArray();
		byte[] array2 = new byte[8 + array.Length * 108];
		"HPA1"u8.CopyTo(array2);
		BinaryPrimitives.WriteInt32LittleEndian(array2.AsSpan(4), array.Length);
		for (int num = 0; num < array.Length; num++)
		{
			Policy(state, array[num].Id, 9).CopyTo(array2, 8 + num * 108);
		}
		return array2;
	}
}
