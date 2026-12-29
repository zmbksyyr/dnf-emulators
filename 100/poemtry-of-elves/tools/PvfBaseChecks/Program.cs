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
Check(PvfResources.FindPaths("stackable/", ".stk").Length > 100000, "archive path enumeration finds stackable scripts");
Check(!PvfResources.TryRead("no/such/file.dgn", out _), "missing path returns false");

var sw = System.Diagnostics.Stopwatch.StartNew();
Console.WriteLine("INFO autogen " + AutogenDungeons.BuildReport + " ms=" + sw.ElapsedMilliseconds);
// V34, same client script evaluated with the previous and current routing.
// Storm Route and the tower now register rooms before automatic generation.
// Keep the old coverage floors, and require the moved rooms to be readable.
static void VerifyRoutes(Action<bool,string> check)
{
    uint[] movedDungeons=[7322u,..Enumerable.Range(100000008,143).Select(i=>(uint)i)];
    uint[] movedRooms=[
        311393,311394,311395,311396,311397,311398,311399,311400,311401,655529,
        655530,655531,655533,655534,655535,655536,655537,655538,655539,655540,
        655541,655542,655543,655544,655568,655569,655570,655571,655634,655635,
        655636,655639,655640,655641,655642,655644,655645,655646,655647,655648,
        655732,655733,655734,655735,655736,655737,655738,655739,655740,655742,
        655743,655745,655746,655747,655748,655749,655754,655755,655756,655757,
        655758,655759,655760,655761,655762,655824,655825,655826,655827,655837,
        655838,655839,655840,655841,655961,655962,655963,655964,655976,655980,
        655981,655982,655983,655984,100000091,100000094,100000095,100000098,100000100,100000101,
        100000102,100000103,100000104,100000105,100000106,100000107,100000108,100000109,100000110,100000111,
        100000112,100000113,100000114,100000115,100000116,100000117,100000118,100000119,100000120,100000121,
        100000122,100000123,100000124,100000125,100000126,100000127,100000128,100000129,100000130,100000131,
        100000132,100000133,100000134,100000135,100000136,100000137,100000138,100000139,100000140,100000141,
        100000142,100000143,100000144,100000145,100000146,100000147,100000148,100000149,100000155,100000156,
        100000157,100000218,100000219,100000220,100000447,100000448,100000449,100000450,100000451,100000452,
        100000453,100000454,100000455,100000456,100000457,100000458,100002586,100002587,100002588,100002589,
        100002590,100002591,100002592,100002593,100002594,100002595,100002596,100002597,292105281,292105282,
        400004000,400004001,400004002,400004003,400004005,400004006,
    ];
    foreach(uint dungeon in movedDungeons){
        var rooms=Packets.DungeonRooms(dungeon);
        check(Packets.HasNativeDungeonRooms(dungeon) && rooms.Length>0 &&
            rooms.All(Packets.IsMapDataReady) && !AutogenDungeons.TryGeneric(dungeon,out _),
            "V34 dedicated route "+dungeon);
    }
    check(movedRooms.Length==176 && movedRooms.Distinct().Count()==176 &&
        movedRooms.All(id=>Packets.HasCuratedRoom(id) && Packets.IsMapDataReady(id) && !AutogenDungeons.TryGetRoom(id,out _)),
        "all 176 previously generated rooms have explicit data");
    check(AutogenDungeons.LayoutCount==1464 && AutogenDungeons.StoryLayouts.Length==230 &&
        AutogenDungeons.LayoutCount+movedDungeons.Length==1608 && AutogenDungeons.RoomCount==4526 &&
        AutogenDungeons.RoomCount+movedRooms.Length==4702,"V34 generated plus migrated layouts and rooms");
}
VerifyRoutes(Check);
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
NpcQuests.ResetForTests();
PastQuests.ResetForTests();
QuestRewards.ResetForTests();
NpcShopCatalog.ResetForTests();
EmblemCatalog.ResetForTests();
EnchantCatalog.ResetForTests();
GiftCatalog.ResetForTests();
AccountCargoPolicy.ResetForTests();
GrowthBoosterCatalog.ResetForTests();
BattlePassCatalog.ResetForTests();
NamedMonsterCatalog.ResetForTests();
CharStore.ResetTalismanPoolsForTests();
RuneBoxCatalog.ResetForTests();
SpecialRewardCatalog.ResetForTests();
BossDropCatalog.ResetForTests();
Check(PvfResources.Initialize(new AppConfig(), db.Log, Directory.GetCurrentDirectory()), "cache: initialize pvf");
PvfModuleCache.Initialize(db.Cfg, db.Log);
Check(!PvfResources.ArchiveLoaded, "cache: archive lazy before warmup");
string report1 = AutogenDungeons.Warmup();
int noDrop1 = DungeonDropRules.Warmup();
int quest1 = QuestCatalog.Warmup();
int skill1 = SkillBranches.Warmup();
string equip1 = EquipmentCatalog.Warmup();
int npcQuest1 = NpcQuests.Warmup();
int pastQuest1 = PastQuests.Warmup();
int reward1 = QuestRewards.Warmup();
int shop1 = NpcShopCatalog.Warmup();
int emblem1 = EmblemCatalog.Warmup();
int enchant1 = EnchantCatalog.Warmup();
int gift1 = GiftCatalog.Warmup();
int cargo1 = AccountCargoPolicy.Warmup();
int growth1 = GrowthBoosterCatalog.Warmup();
int battlePass1 = BattlePassCatalog.Warmup();
int namedMonster1 = NamedMonsterCatalog.Warmup();
string talismanPool1 = CharStore.WarmupTalismanPools();
string runeBox1 = RuneBoxCatalog.Warmup();
int specialReward1 = SpecialRewardCatalog.Warmup();
string specialRewardReport1 = SpecialRewardCatalog.BuildReport;
int bossDrop1 = BossDropCatalog.Warmup();
string bossDropReport1 = BossDropCatalog.BuildReport;
string asset1 = PvfAssetCache.WarmupAll();
Console.WriteLine($"INFO gift={gift1} report={GiftCatalog.BuildReport} cargo={cargo1} report={AccountCargoPolicy.BuildReport} growth={growth1} report={GrowthBoosterCatalog.BuildReport} battlePass={battlePass1} report={BattlePassCatalog.BuildReport} named={namedMonster1} report={NamedMonsterCatalog.BuildReport} talisman=[{talismanPool1}] runeBoxes=[{runeBox1}] {asset1}");
Check(report1.Contains("targets=1910 dgnOk=1910 layouts=1464 generic=1234 quest=230") &&
      report1.Contains("rooms=4526 failures=676"),"cache: first build V34 routing report");
VerifyRoutes(Check);
Check(noDrop1 == 156, "cache: first build no-drop count");
Check(quest1 >= 2926, "cache: first build quest catalog count");
Check(skill1 == 3755, "cache: first build job skill count");
Check(equip1.Contains("items=217751") && equip1.Contains("wear=82014") && equip1.Contains("repair=59415"), "cache: first build equipment catalog");
Check(npcQuest1 == 637, "cache: first build npc quest count");
Check(pastQuest1 == 1022, "cache: first build past quest count");
Check(reward1 == 2929 && QuestRewards.ItemCategoryCount == 2181, "cache: first build quest rewards");
Check(shop1 == 9409 && NpcShopCatalog.Current.IsAccountCommon(490710872) && NpcShopCatalog.Current.IsShopGood(3175)
    && NpcShopCatalog.Current.Find(100000558, 100000334, 10316917) is { Price: 0, Materials: [10312876, 18] }
    && NpcShopCatalog.Current.IsOrphanShop(100000334),
    "cache: first build npc shops");
Check(emblem1 == 2395 && EmblemCatalog.Current.IsEmblem(2050) && EmblemCatalog.Current.InitialSockets(101550507) is { Length: 30 },
    "cache: first build emblem catalog");
// The local Seria event replaces three bead scripts with exchange products.
foreach(uint id in new uint[]{490009766,490009768,490009769})
    Check(PvfResources.TryReadByListId("list/stackable.lst",id,out _,out var product) &&
        product.Contains("[waste]") && product.Contains("[need material]") &&
        !EnchantCatalog.Contains(id),"V34 event good is not a bead "+id);
Check(enchant1 == 3755-3 && EnchantCatalog.TryGet(490710447, out var giftBead) && giftBead.Card == 490708173
    && giftBead.Types.Contains("support") && giftBead.Rarities != null && !giftBead.Rarities.Contains(2)
    && EnchantCatalog.TryGet(490703763, out var randomBead) && randomBead.RandomTitle == 10001
    && randomBead.Limited.Contains(400330167L), "cache: first build enchant beads");
Check(battlePass1 == 89 && BattlePassCatalog.BuildReport.Contains("missions=89") && BattlePassCatalog.BuildReport.Contains("levels=100"), "cache: first build battle pass catalog");
Check(namedMonster1 == 1208 && NamedMonsterCatalog.BuildReport.Contains("named=1208"), "cache: first build named monsters");
Check(talismanPool1.Contains("talisman=630") && talismanPool1.Contains("saint=882") && asset1.Contains("assetModules=60"), "cache: first build talisman pools/assets: "+talismanPool1+" "+asset1);
Check(runeBox1.Contains("boxes=217") && runeBox1.Contains("choices=32") && runeBox1.Contains("runes=16835"), "cache: first build rune random boxes: "+runeBox1);
// The active V34 event has 18 milestones, independent of the legacy fallback.
int[] eventLevels=[17,20,25,30,35,40,45,50,55,60,65,70,75,80,85,90,95,100];
Check(growth1 == eventLevels.Length && GrowthBoosterCatalog.Current.FirstLoginItem==490025807 &&
    eventLevels.Select((level,i)=>GrowthBoosterCatalog.RewardForLevel(level) is {Count:1} reward &&
        reward.Item==490022926+i).All(ok=>ok) &&
    GrowthBoosterCatalog.Current.ConnectEventIndex==851,"cache: all V34 level rewards");
Check(specialReward1 == 15 && specialRewardReport1.Contains("blocks=15") && specialRewardReport1.Contains("boosters=48") && specialRewardReport1.Contains("smart=4") && specialRewardReport1.Contains("fatigue=27")
    && SpecialRewardCatalog.TryGet(100000180, out var srShare) && srShare.Id == 100000179 && srShare.Cap == 2 && !srShare.Weekly
    && SpecialRewardCatalog.TryGet(100000002, out var srGhent) && srGhent.Cap == 6 && !srGhent.Weekly
    && SpecialRewardCatalog.TryGet(400001011, out var srWeekly) && srWeekly.CountId == 400001010 && srWeekly.Cap == 3
    && SpecialRewardCatalog.FixedFatigue(100000002) == 8 && SpecialRewardCatalog.FixedFatigue(5349) == 10
    && SpecialRewardCatalog.FixedFatigue(400001010) == 30
    && SpecialRewardCatalog.Roll(100000177, 2, 0, new Random(1)).Any(x => x.Item == 10313057 && x.Count is >= 22 and <= 26)
    && SpecialRewardCatalog.Roll(100000002, 1, 0, new Random(1)).Any(x => x.Item == 10313056 && x.Count is >= 54 and <= 58),
    "cache: first build special reward catalog: "+specialReward1+" "+specialRewardReport1);
bool bossLegendaryHit = false;
for (int seed = 0; seed < 200000 && !bossLegendaryHit; seed++)
    bossLegendaryHit = BossDropCatalog.RollIndependent(109010644, 0, new Random(seed))
        .Any(x => EquipmentMetadata.Rarity(x.Item) == 6 && EquipmentMetadata.Level(x.Item) >= 100);
Check(bossDrop1 > 300 && bossDropReport1.Contains("monsters=") && bossDropReport1.Contains("skipped=")
    && BossDropCatalog.Data.ByMonster.TryGetValue(109010644, out var bossList) && bossList.Length == 1 && bossList[0].Items.Length == 59
    && BossDropCatalog.Data.ByMonster.TryGetValue(109010778, out var bossList2) && bossList2.Length == 1 && bossList2[0].Items.Length == 59
    && bossList[0].Items.All(x => EquipmentMetadata.Rarity(x.Item) == 6 && EquipmentMetadata.Level(x.Item) >= 100)
    && bossLegendaryHit,
    "cache: first build boss drop catalog: "+bossDrop1+" "+bossDropReport1);
Check(PvfResources.ArchiveLoaded, "cache: first build opened archive");
Check(Scalar(db.Cfg.ConnectionString, "SELECT count(*) FROM pvf_module_cache") == 81, "cache: module payloads stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='quest-catalog'") > 10000, "cache: quest payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='all-job-skills'") > 10000, "cache: skill payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='equipment-catalog'") > 100000, "cache: equipment payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='npc-quests'") > 1000, "cache: npc quest payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='past-quests'") > 5000, "cache: past quest payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='quest-rewards'") > 5000, "cache: quest rewards payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT count(*) FROM pvf_cache_meta") == 1, "cache: pvf meta stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='dungeon-autogen'") > 0, "cache: payload bytes recorded");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='npc-shops'") > 5000, "cache: npc shops payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='emblem-catalog'") > 50000, "cache: emblem catalog payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='enchant-beads'") > 5000, "cache: enchant beads payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='gift-resources'") > 100000, "cache: gift resources payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='account-cargo-policy'") > 50000, "cache: account cargo policy payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='growth-booster'") > 100, "cache: growth booster payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='battlepass-catalog'") > 3000, "cache: battle pass payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='named-monsters'") > 1000, "cache: named monsters payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='talisman-box-pool'") > 3000, "cache: talisman pool payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='saint-talisman-box-pool'") > 4000, "cache: saint talisman pool payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='rune-boxes'") > 50000, "cache: rune boxes payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='special-reward'") > 3000, "cache: special reward payload stored");
Check(Scalar(db.Cfg.ConnectionString, "SELECT payload_bytes FROM pvf_module_cache WHERE module='boss-drops'") > 3000, "cache: boss drops payload stored");

PvfResources.ReleaseArchive();
Check(!PvfResources.ArchiveLoaded, "cache: archive released after import");

// 模拟重启：清空进程内状态，重新初始化（PVF 仍懒打开）
PvfResources.Reset();
AutogenDungeons.ResetForTests();
DungeonDropRules.ResetForTests();
QuestCatalog.ResetForTests();
SkillBranches.ResetForTests();
EquipmentCatalog.ResetForTests();
NpcQuests.ResetForTests();
PastQuests.ResetForTests();
QuestRewards.ResetForTests();
NpcShopCatalog.ResetForTests();
EmblemCatalog.ResetForTests();
EnchantCatalog.ResetForTests();
GiftCatalog.ResetForTests();
AccountCargoPolicy.ResetForTests();
GrowthBoosterCatalog.ResetForTests();
BattlePassCatalog.ResetForTests();
NamedMonsterCatalog.ResetForTests();
CharStore.ResetTalismanPoolsForTests();
RuneBoxCatalog.ResetForTests();
SpecialRewardCatalog.ResetForTests();
BossDropCatalog.ResetForTests();
PvfModuleCache.ResetMemory();
Check(PvfResources.Initialize(new AppConfig(), db.Log, Directory.GetCurrentDirectory()), "cache: reinitialize pvf");
string logBefore = File.ReadAllText(db.Log.Path);
string report2 = AutogenDungeons.Warmup();
int noDrop2 = DungeonDropRules.Warmup();
int quest2 = QuestCatalog.Warmup();
int skill2 = SkillBranches.Warmup();
string equip2 = EquipmentCatalog.Warmup();
int npcQuest2 = NpcQuests.Warmup();
int pastQuest2 = PastQuests.Warmup();
int reward2 = QuestRewards.Warmup();
int shop2 = NpcShopCatalog.Warmup();
int emblem2 = EmblemCatalog.Warmup();
int enchant2 = EnchantCatalog.Warmup();
int gift2 = GiftCatalog.Warmup();
int cargo2 = AccountCargoPolicy.Warmup();
int growth2 = GrowthBoosterCatalog.Warmup();
int battlePass2 = BattlePassCatalog.Warmup();
int namedMonster2 = NamedMonsterCatalog.Warmup();
string talismanPool2 = CharStore.WarmupTalismanPools();
string runeBox2 = RuneBoxCatalog.Warmup();
int specialReward2 = SpecialRewardCatalog.Warmup();
int bossDrop2 = BossDropCatalog.Warmup();
string asset2 = PvfAssetCache.WarmupAll();
string delta = File.ReadAllText(db.Log.Path)[logBefore.Length..];
Check(report2 == report1 && noDrop2 == noDrop1 && quest2 == quest1 && skill2 == skill1 && equip2 == equip1 && npcQuest2 == npcQuest1 && pastQuest2 == pastQuest1 && reward2 == reward1 && shop2 == shop1 && emblem2 == emblem1 && enchant2 == enchant1 && gift2 == gift1 && cargo2 == cargo1 && growth2 == growth1 && battlePass2 == battlePass1 && namedMonster2 == namedMonster1 && talismanPool2 == talismanPool1 && runeBox2 == runeBox1 && specialReward2 == specialReward1 && bossDrop2 == bossDrop1 && asset2 == asset1, "cache: second start returns same data");
VerifyRoutes(Check);
Check(!PvfResources.ArchiveLoaded, "cache: second start did not open archive");
Check(delta.Contains("hit=true source=db"), "cache: second start served from database");
Check(delta.Contains("module=quest-catalog schema=2 hit=true source=db"), "cache: quest catalog served from database");
Check(delta.Contains("module=all-job-skills schema=1 hit=true source=db"), "cache: job skills served from database");
Check(delta.Contains("module=equipment-catalog schema=1 hit=true source=db"), "cache: equipment catalog served from database");
Check(delta.Contains("module=npc-quests schema=1 hit=true source=db"), "cache: npc quests served from database");
Check(delta.Contains("module=past-quests schema=1 hit=true source=db"), "cache: past quests served from database");
Check(delta.Contains("module=quest-rewards schema=1 hit=true source=db"), "cache: quest rewards served from database");
Check(delta.Contains("module=npc-shops schema=2 hit=true source=db"), "cache: npc shops served from database");
Check(delta.Contains("module=emblem-catalog schema=1 hit=true source=db"), "cache: emblem catalog served from database");
Check(delta.Contains("module=enchant-beads schema=1 hit=true source=db"), "cache: enchant beads served from database");
Check(delta.Contains("module=gift-resources schema=1 hit=true source=db"), "cache: gift resources served from database");
Check(delta.Contains("module=account-cargo-policy schema=1 hit=true source=db"), "cache: account cargo policy served from database");
Check(delta.Contains("module=growth-booster schema=1 hit=true source=db"), "cache: growth booster served from database");
Check(delta.Contains("module=battlepass-catalog schema=1 hit=true source=db"), "cache: battle pass served from database");
Check(delta.Contains("module=named-monsters schema=1 hit=true source=db"), "cache: named monsters served from database");
Check(delta.Contains("module=talisman-box-pool schema=2 hit=true source=db"), "cache: talisman pool served from database");
Check(delta.Contains("module=saint-talisman-box-pool schema=2 hit=true source=db"), "cache: saint talisman pool served from database");
Check(delta.Contains("module=rune-boxes schema=1 hit=true source=db"), "cache: rune boxes served from database");
Check(delta.Contains("module=special-reward schema=1 hit=true source=db"), "cache: special reward served from database");
Check(delta.Contains("module=boss-drops schema=1 hit=true source=db"), "cache: boss drops served from database");
Check(delta.Contains("module=story-drops schema=1 hit=true source=db") && delta.Contains("module=miang-catalog schema=1 hit=true source=db") && delta.Contains("module=professions schema=1 hit=true source=db") && delta.Contains("module=story-cast schema=1 hit=true source=db"), "cache: static asset modules served from database");
var probeRow = new CharRow(1, "probe", 1, "probe", 100, 0, "{\"grow_type\":0}");
Check(QuestCatalog.CharacterEligible(probeRow, 62u), "cache: quest payload decoded correctly");
var eventProbe = new CharRow(1, "probe", 1, "probe", 66, 8, "{\"grow_type\":0}");
var eventOffers = QuestCatalog.Available(eventProbe);
Check(new uint[]{20546u,20561u,20666u,20736u,8535u,20715u,6700u}.All(id=>!eventOffers.Contains(id))
    && !QuestCatalog.CanRequestStory(eventProbe, 20666u)
    && eventOffers.Count > 10,
    "cache: unopened activity quests hidden from offers and requests");
var probeSkill = SkillBranches.Get(0, 1, 0);
Check(probeSkill != null && probeSkill.Costs.Length > 0 && probeSkill.Costs[0] == 20 && probeSkill.RequiredLevel == 5, "cache: skill payload decoded correctly");
Check(EquipmentMetadata.WornSlot(10018) == 13 && EquipmentMetadata.SellPrice(10018) == 1152
    && EquipmentMetadata.Rarity(10018) == 0 && EquipmentMetadata.Level(10018) == 20, "cache: equipment payload decoded correctly");
Check(RepairCatalog.Rule(10018) == (6400, 20, 28) && EquipmentMetadata.WornSlot(101010919) == 11
    && EquipmentCatalog.Kinds.GetValueOrDefault(2681070) == "[title name]", "cache: equipment derived tables decoded correctly");
Check(NpcQuests.Handles(62u) && NpcQuests.Handles(2680u) && !NpcQuests.Handles(1u)
    && NpcQuests.Items(3173u).SequenceEqual(new[] { 10164787, 1, 10164789, 1 }), "cache: npc quests payload decoded correctly");
var pastProbe = new CharRow(1, "probe", 1, "probe", 100, 11, "{\"grow_type\":1}");
Check(PastQuests.CanAcceptKnownQuest(pastProbe, 4873u) && PastQuests.CanAcceptKnownQuest(pastProbe, 3358u), "cache: past quests payload decoded correctly");
var pastBlocked = new CharRow(1, "probe", 1, "probe", 100, 11, "{\"grow_type\":1,\"completed_quests\":[3357]}");
Check(!PastQuests.CanAcceptKnownQuest(pastBlocked, 3358u), "cache: past quest collisions recomputed");
var rewardProbe = new CharRow(1, "probe", 1, "probe", 60, 0, "{\"grow_type\":0}");
var resolved62 = QuestRewards.Resolve(rewardProbe, 62u, 0);
var resolved7341 = QuestRewards.Resolve(rewardProbe, 7341u, 0);
Check(resolved62.Exp == 270519u && resolved62.Gold == 4428u && resolved62.Items.Count == 0, "cache: quest rewards payload decoded correctly");
Check(resolved7341.Exp == 343001u && resolved7341.Items.Contains((3307L, 1L)), "cache: quest reward items decoded correctly");
Check(QuestRewards.IsEquipment(24164) && QuestRewards.CategoryRange(3307) == (121, 176) && !QuestRewards.IsEquipment(3307), "cache: quest reward item categories decoded correctly");
Check(CharStore.CategoryRange(490023244) == (121, 176) && CharStore.CategoryRange(490023243) == (121, 176)
    && CharStore.CategoryRange(2683441) == (121, 176) && CharStore.CategoryRange(15) == (65, 120)
    && CharStore.CategoryRange(490710281)==(121,176) && CharStore.CategoryRange(490706388)==(121,176) && CharStore.CategoryRange(490706389)==(121,176) && CharStore.CategoryRange(490710315) == (65, 120)
    && CharStore.CategoryRange(1117) == (65, 120),
    "cache: ore 2683441 and event materials use 121-176, consumables use 65-120");
Check(delta.Contains("source=metadata"), "cache: fingerprint reused size/mtime metadata");
var shopProbe = NpcShopCatalog.Current.Find(1u, 2u, 3175);
Check(shopProbe != null && shopProbe.Price == 10 && shopProbe.Stackable
    && NpcShopCatalog.Current.Find(1u, 2u, 401000104) is { Price: 3500, Stackable: false }
    && NpcShopCatalog.Current.IsAccountCommon(490710872), "cache: npc shop payload decoded correctly");
Check(EnchantCatalog.TryGet(490710447, out var cachedBead) && cachedBead.Card == 490708173 && cachedBead.Rarities.Length == 3
    && EnchantCatalog.RandomTitleJob(10001) >= 0, "cache: enchant bead payload decoded correctly");
Check(GiftCatalog.Contains(27) && GiftCatalog.Contains(490710470) && GiftCatalog.Contains(490710469)
    && !GiftCatalog.Contains(490710514), "cache: gift resources payload decoded correctly");
Check(GrowthBoosterCatalog.NextReward(0) is { Level: 17, Item: 490022926 }
    && GrowthBoosterCatalog.NextReward(17) is { Level: 20, Item: 490022927 }
    && GrowthBoosterCatalog.NextReward(90) is { Level: 95, Item: 490022942 }
    && GrowthBoosterCatalog.NextReward(100) == null, "cache: growth booster payload decoded correctly");
Check(BattlePassCatalog.Value.Certificate == 490705043 && BattlePassCatalog.Value.Package == 490705044
    && BattlePassCatalog.Value.WeeklyClaimLimit == 3 && BattlePassCatalog.Value.GoldenRatio == 2
    && BattlePassCatalog.Value.CeraConsumptionPercent == 50
    && BattlePassCatalog.Value.Missions.Length == 89
    && BattlePassCatalog.MissionById(1) is { Required: 2, Exp: 200, Type: 0, Param: -1, Name: "<20::chn_battle_pass_misson_0>" }
    && BattlePassCatalog.MissionById(49) is { Name: "<20::chn_battle_pass_misson_siroco_challenge>" }
    && BattlePassCatalog.Value.Daily.Length == 127 && BattlePassCatalog.Value.Weekly.Length == 18
    && BattlePassCatalog.Value.Seasonal.Length == 32
    && BattlePassCatalog.ExpForLevel(1) == 1000 && BattlePassCatalog.ExpForLevel(99) == 10000 && BattlePassCatalog.ExpForLevel(100) == 0
    && BattlePassCatalog.RewardsForLevel(5).SequenceEqual(new[] {
        new BattlePassCatalog.Reward(15, 1, 0), new BattlePassCatalog.Reward(15, 3, 1), new BattlePassCatalog.Reward(490710284, 1, 1) })
    && BattlePassCatalog.RewardsForLevel(100).Length == 5 && BattlePassCatalog.RewardsForLevel(100)[0] == new BattlePassCatalog.Reward(490706388, 1, 0),
    "cache: battle pass payload decoded correctly");
Check(NamedMonsterCatalog.Ids.Length == 1208 && NamedMonsterCatalog.Ids[0] == 56010 && NamedMonsterCatalog.Set.Contains(407004417) && !NamedMonsterCatalog.Set.Contains(1u),
    "cache: named monsters payload decoded correctly");
Check(CharStore.TalismanPoolsDecoded, "cache: talisman pools decoded correctly");
var rbData = RuneBoxCatalog.Value;
Check(rbData != null && rbData.Boxes.Count == 217 && rbData.Choices.Count == 32
    && rbData.Boxes.TryGetValue(490708142, out var rbMagic) && rbMagic == new RuneBoxCatalog.Box(1, 0)
    && rbData.Boxes.TryGetValue(490708141, out var rbJob) && rbJob == new RuneBoxCatalog.Box(1, 5)
    && RuneBoxCatalog.GetChoice(1, 0) is { JobWeight: 500 } c10 && c10.Pools.Any(p => p.Rarity == 2 && p.Weight == 9700)
    && RuneBoxCatalog.GetChoice(2, 0) is { JobWeight: 300 } c20 && c20.Pools.Any(p => p.Rarity == 3 && p.Weight == 500)
    && RuneBoxCatalog.RuneMeta(10321819) is { Job: "demonic lancer", Grow: 2 }
    && EvildomBossRewards.ItemsForRarity(3).Length == 4115,
    "cache: rune boxes decoded correctly");
Check(AccountCargoPolicy.Allows(101550507, false) && AccountCargoPolicy.Allows(101550507, true)
    && AccountCargoPolicy.Allows(10018, true)
    && AccountCargoPolicy.Allows(10020, false) && !AccountCargoPolicy.Allows(10020, true)
    && !AccountCargoPolicy.Allows(26070, false) && !AccountCargoPolicy.Allows(999999999, false),
    "cache: account cargo policy payload decoded correctly");
Check(EmblemCatalog.Current.GetEmblem(2050) is { Grade: 1, Mask: 1 }
    && EmblemCatalog.Current.GetEmblem(2057) is { Mask: 4 }
    && EmblemCatalog.Current.RecipeRoot(1, 2) != null
    && EmblemCatalog.Current.TierFor(15) != null, "cache: emblem payload decoded correctly");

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
