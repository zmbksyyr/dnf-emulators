using FreshRoot;
using Npgsql;
using TestSupport;

string pvf = args.Length > 0 ? args[0] : "docker/deploy/pvf/Script.pvf";
void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL " + name); Console.WriteLine("PASS " + name); }

long Scalar(string cs, string sql)
{
    using var conn = new NpgsqlConnection(cs);
    conn.Open();
    using var cmd = new NpgsqlCommand(sql, conn);
    return Convert.ToInt64(cmd.ExecuteScalar());
}

Environment.SetEnvironmentVariable("PVF_PATH", Path.GetFullPath(pvf));
PvfResources.Reset();
Check(PvfResources.Initialize(new AppConfig(), null, Directory.GetCurrentDirectory()), "initialize from PVF_PATH");
Check(PvfResources.Available, "provider available");
Check(!PvfResources.ArchiveLoaded, "initialize keeps archive lazy");
Console.WriteLine("INFO " + PvfResources.Status);

Check(PvfResources.TryRead("Contents/2021/TheWatcherOfCrack/Dungeon/TheWatcherOfCrack.dgn", out string crack)
    && crack.Contains("[use fatigue only start dungeon]") && crack.Contains("[minimum enter fatigue]"), "read dungeon by path");
Check(PvfResources.ArchiveLoaded, "first read opens archive on demand");
Check(PvfResources.TryReadByListId("list/dungeon.lst", 100002576u, out string qPath, out string questDgn)
    && qPath.EndsWith("TheWatcherOfCrack_Q.dgn", StringComparison.OrdinalIgnoreCase)
    && questDgn.Contains("100003453") && questDgn.Contains("100003512"), "dungeon list lookup");
Check(PvfResources.TryReadByListId("list/map.lst", 100003512u, out string mapPath, out string mapText)
    && mapPath.EndsWith("100003512.map", StringComparison.OrdinalIgnoreCase)
    && mapText.Contains("[monster]"), "map list lookup");
Check(PvfResources.TryGetList("list/dungeon.lst", out var dungeons) && dungeons.Count > 500
    && PvfResources.TryGetList("list/map.lst", out var maps) && maps.Count > 1000, "catalog lists cached");
Check(!PvfResources.TryRead("no/such/file.dgn", out _), "missing path returns false");

var sw = System.Diagnostics.Stopwatch.StartNew();
Console.WriteLine("INFO autogen " + AutogenDungeons.BuildReport + " ms=" + sw.ElapsedMilliseconds);
Check(AutogenDungeons.LayoutCount >= 1500, "autogen layouts generated from PVF");
Check(AutogenDungeons.TryGeneric(100002511u, out var w1) && w1.First == 100003442u && w1.Boss == 100003443u && w1.Basis == 135,
    "autogen watcher layout and basis");
Check(AutogenDungeons.TryGeneric(100002512u, out var w2) && w2.Rooms.Length == 11 && w2.First == 100003454u && w2.Boss == 100003473u,
    "autogen lead-of-end layout");
Check(AutogenDungeons.TryGetRoom(100003443u, out var w2room) && w2room.Monsters.Length > 0 && w2room.Enemies.Length > 0,
    "autogen map room monsters");
Check(Packets.IsMapDataReady(100003512u) && Packets.IsMapDataReady(100003443u), "room readiness covers curated and autogen maps");
Check(DungeonDropRules.IsNoDrop(123u) && !DungeonDropRules.IsNoDrop(100002511u), "no-drop rule from PVF dgn flag");

// ---- 指纹缓存：首次 miss 写库，二次启动命中库且不打开 PVF 归档 ----
using var db = new TestDatabase("pvf_base");
PvfResources.Reset();
PvfModuleCache.Reset();
AutogenDungeons.ResetForTests();
DungeonDropRules.ResetForTests();
QuestCatalog.ResetForTests();
SkillBranches.ResetForTests();
EquipmentCatalog.ResetForTests();
Check(PvfResources.Initialize(new AppConfig(), db.Log, Directory.GetCurrentDirectory()), "cache: initialize pvf");
PvfModuleCache.Initialize(db.Cfg, db.Log);
Check(!PvfResources.ArchiveLoaded, "cache: archive lazy before warmup");
string report1 = AutogenDungeons.Warmup();
int noDrop1 = DungeonDropRules.Warmup();
int quest1 = QuestCatalog.Warmup();
int skill1 = SkillBranches.Warmup();
string equip1 = EquipmentCatalog.Warmup();
Check(report1.Contains("layouts=1600") && report1.Contains("rooms=4647"), "cache: first build report");
Check(noDrop1 == 156, "cache: first build no-drop count");
Check(quest1 >= 2926, "cache: first build quest catalog count");
Check(skill1 == 3755, "cache: first build job skill count");
Check(equip1.Contains("items=217751") && equip1.Contains("wear=82014") && equip1.Contains("repair=59415"), "cache: first build equipment catalog");
Check(PvfResources.ArchiveLoaded, "cache: first build opened archive");
Check(Scalar(db.Cfg.ConnectionString, "SELECT count(*) FROM pvf_module_cache") == 5, "cache: module payloads stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='quest-catalog'") > 10000, "cache: quest payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='all-job-skills'") > 10000, "cache: skill payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='equipment-catalog'") > 100000, "cache: equipment payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT count(*) FROM pvf_cache_meta") == 1, "cache: pvf meta stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='dungeon-autogen'") > 0, "cache: payload bytes recorded");

PvfResources.ReleaseArchive();
Check(!PvfResources.ArchiveLoaded, "cache: archive released after import");

// 模拟重启：清空进程内状态，重新初始化（PVF 仍懒打开）
PvfResources.Reset();
AutogenDungeons.ResetForTests();
DungeonDropRules.ResetForTests();
QuestCatalog.ResetForTests();
SkillBranches.ResetForTests();
EquipmentCatalog.ResetForTests();
PvfModuleCache.ResetMemory();
Check(PvfResources.Initialize(new AppConfig(), db.Log, Directory.GetCurrentDirectory()), "cache: reinitialize pvf");
string logBefore = File.ReadAllText(db.Log.Path);
string report2 = AutogenDungeons.Warmup();
int noDrop2 = DungeonDropRules.Warmup();
int quest2 = QuestCatalog.Warmup();
int skill2 = SkillBranches.Warmup();
string equip2 = EquipmentCatalog.Warmup();
string delta = File.ReadAllText(db.Log.Path)[logBefore.Length..];
Check(report2 == report1 && noDrop2 == noDrop1 && quest2 == quest1 && skill2 == skill1 && equip2 == equip1, "cache: second start returns same data");
Check(!PvfResources.ArchiveLoaded, "cache: second start did not open archive");
Check(delta.Contains("hit=true source=db"), "cache: second start served from database");
Check(delta.Contains("module=quest-catalog schema=1 hit=true source=db"), "cache: quest catalog served from database");
Check(delta.Contains("module=all-job-skills schema=1 hit=true source=db"), "cache: job skills served from database");
Check(delta.Contains("module=equipment-catalog schema=1 hit=true source=db"), "cache: equipment catalog served from database");
var probeRow = new CharRow(1, "probe", 1, "probe", 100, 0, "{\"grow_type\":0}");
Check(QuestCatalog.CharacterEligible(probeRow, 62u), "cache: quest payload decoded correctly");
var probeSkill = SkillBranches.Get(0, 1, 0);
Check(probeSkill != null && probeSkill.Costs.Length > 0 && probeSkill.Costs[0] == 20 && probeSkill.RequiredLevel == 5, "cache: skill payload decoded correctly");
Check(EquipmentMetadata.WornSlot(10018) == 13 && EquipmentMetadata.SellPrice(10018) == 1152
    && EquipmentMetadata.Rarity(10018) == 0 && EquipmentMetadata.Level(10018) == 20, "cache: equipment payload decoded correctly");
Check(RepairCatalog.Rule(10018) == (6400, 20, 28) && EquipmentMetadata.WornSlot(101010919) == 11
    && EquipmentCatalog.Kinds.GetValueOrDefault(2681070) == "[title name]", "cache: equipment derived tables decoded correctly");
Check(delta.Contains("source=metadata"), "cache: fingerprint reused size/mtime metadata");

// 损坏 payload：校验哈希失败后删除并重建
{
    using var conn = new NpgsqlConnection(db.Cfg.ConnectionString);
    conn.Open();
    using var cmd = new NpgsqlCommand("UPDATE pvf_module_cache SET payload=decode('00','hex'), payload_sha256='deadbeef' WHERE module='dungeon-drop-rules'", conn);
    cmd.ExecuteNonQuery();
    using var oldSchema = new NpgsqlCommand("INSERT INTO pvf_module_cache(module, schema_version, fingerprint, payload, payload_sha256, payload_bytes) VALUES('dungeon-drop-rules', 0, 'legacy', decode('00','hex'), 'legacy', 1)", conn);
    oldSchema.ExecuteNonQuery();
}
PvfModuleCache.ResetMemory();
DungeonDropRules.ResetForTests();
PvfResources.ReleaseArchive();
string logCorrupt = File.ReadAllText(db.Log.Path);
int noDrop3 = DungeonDropRules.Warmup();
string deltaCorrupt = File.ReadAllText(db.Log.Path)[logCorrupt.Length..];
Check(noDrop3 == noDrop1, "cache: corrupt payload rebuilt");
Check(PvfResources.ArchiveLoaded, "cache: corrupt rebuild opened archive");
Check(deltaCorrupt.Contains("corrupt=hash-mismatch"), "cache: corrupt payload detected");
Check(Scalar(db.Cfg.ConnectionString, "SELECT count(*) FROM pvf_module_cache WHERE module='dungeon-drop-rules' AND schema_version=1") == 1,
    "cache: corrupt row replaced");
Check(Scalar(db.Cfg.ConnectionString, "SELECT count(*) FROM pvf_module_cache WHERE module='dungeon-drop-rules' AND schema_version<>1") == 0,
    "cache: rebuild prunes old schema versions");

// PVF 缺失：回退使用数据库最近缓存，不打开归档
{
    string oldCwd = Directory.GetCurrentDirectory();
    string? oldEnv = Environment.GetEnvironmentVariable("PVF_PATH");
    string empty = Path.Combine(Path.GetTempPath(), "pvf-none-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(empty);
    try
    {
        Directory.SetCurrentDirectory(empty);
        Environment.SetEnvironmentVariable("PVF_PATH", Path.Combine(empty, "missing.pvf"));
        PvfResources.Reset();
        PvfModuleCache.ResetMemory();
        DungeonDropRules.ResetForTests();
        Check(!PvfResources.Initialize(new AppConfig(), db.Log, empty), "cache: missing pvf detected");
        Check(!PvfResources.Available, "cache: provider unavailable");
        string logFallback = File.ReadAllText(db.Log.Path);
        int noDrop4 = DungeonDropRules.Warmup();
        string deltaFallback = File.ReadAllText(db.Log.Path)[logFallback.Length..];
        Check(noDrop4 == noDrop1, "cache: fallback latest payload when pvf missing");
        Check(!PvfResources.ArchiveLoaded, "cache: fallback did not open archive");
        Check(deltaFallback.Contains("source=fallback-latest"), "cache: fallback source logged");
    }
    finally
    {
        Directory.SetCurrentDirectory(oldCwd);
        Environment.SetEnvironmentVariable("PVF_PATH", oldEnv);
        try { Directory.Delete(empty, true); } catch { }
    }
}

PvfModuleCache.Reset();
PvfResources.Reset();
Check(PvfResources.Status.Contains("unavailable"), "reset closes provider");
Check(!PvfResources.Load("no/such/Script.pvf") && !PvfResources.Available && PvfResources.LastError != null,
    "missing PVF falls back without throwing");
PvfModuleCache.Reset();
Console.WriteLine("PVF BASE PASS");
