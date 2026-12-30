using System.Buffers.Binary;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

static void Check(bool ok, string description)
{
    if (!ok) throw new InvalidDataException(description);
    Console.WriteLine("OK " + description);
}

var row = new byte[212];
Check(!Cn115ItemExpiration.MarkPermanent(row, false), "无日期物品保持原样");
Check(Cn115ItemExpiration.MarkPermanent(row, true) &&
    BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(56)) == Cn115ItemExpiration.PermanentUntil &&
    !Cn115ItemExpiration.MarkPermanent(row, true), "永久模式补写一次");
BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(56), 2114380800);
Check(!Cn115ItemExpiration.MarkPermanent(row, true), "已有兼容时间不变");
Check(Convert.ToHexString(EquipmentQualityCn115.Success(10, 2)) == "010A00020000000100", "调整箱成功回执保留窗口");
Check(Convert.ToHexString(Cn115TownMovementRequests.BuildSetUserAreaRejected(237, 2)) ==
    "001300ED000000020000000000000000", "准备房拒绝回执");
Check(Cn115WeaponMorph.Product(10308836, false) == 0 && Cn115WeaponMorph.Product(10308836, true) == 10308800 &&
    Cn115WeaponMorph.Product(490704427, false) == 490012391 && Cn115WeaponMorph.Product(0, true) == 0, "幻化模具和职业限制");
Check(Cn115WeaponMorphHandler.Selection([4,2,0,0,0,0,9,0])?.Slot == 9 &&
    Cn115WeaponMorphHandler.Selection([4,2,0,0,0,0,8,0]) == null && SkinStorageCn115.Width(4) == 1, "幻化选槽及外观页");
Check(Cn115ProficiencyLeveling.Apply(1, 1_039_999, 1) == (2, 0L) &&
    Cn115ProficiencyLeveling.Apply(305, 589999999, 1) == (305, 590000000L), "熟练度跨级及突破旧上限");
Check(Cn115ProficiencyLeveling.Apply(342, 700000000, 1) == (342, 700000000L) &&
    Cn115ProficiencyLeveling.Apply(305, 150644626480L, 1) == (305, 150644626480L), "历史熟练度超限时保留等级与经验");
Check(Cn115ProficiencyLeveling.Apply(305, 150644626478L, 5) == (305, 150644626479L) &&
    Cn115ProficiencyLeveling.Apply(305, 150644626479L, 1) == (305, 150644626479L), "熟练度按末档封顶");
Check(Convert.ToHexString(OathSelectionCn115.Performance(0x1234, 0x01020304)) == "3412040302010000" &&
    OathSelectionCn115.Snapshot(5, new byte[11]).Length == 16, "誓约首次演出与快照分帧");
var representative = new ExplorerCharacterCn115(5, 1, 753, 753, "Hero"u8.ToArray(), 4, 3, 115);
var candidate = ExplorerCollectionCn115.CandidatesReply(4, [representative]).AsSpan(4).ToArray();
var collected = ExplorerCollectionCn115.Roster([representative], [new(5, 1, 3)]);
Check(candidate.Length == 52 && candidate[8] == 115 && candidate[20] == 'H' && candidate[42] == 4 &&
    collected.Length == 5500 && BinaryPrimitives.ReadUInt32LittleEndian(collected.AsSpan(8)) == 753 &&
    collected[12] == 'H' && collected[44] == 3 && collected[48] == 115 && collected[5202] == 3,
    "冒险图鉴候选与登记行分别下发等级、姓名和角色编号");
var sessions = new LogicalSessionStore();
var session = sessions.Attach("test");
var shared = sessions.Attach("test");
session.Detach();
Check(ReferenceEquals(session, shared) && !sessions.RemoveIfDetached(session), "共享连接仍在线");
shared.Detach();
Check(sessions.RemoveIfDetached(shared) && sessions.Count == 0, "最后连接回收");
var conn = new GameConnectionState(1, 0, null!, session);
for (ushort i = 0; i < 1000; ++i) conn.NoteSeen(1, i);
conn.NoteSeen(1, 0);
Check(conn.Seen.Count == 64 && conn.SeenTotal == 1001 && conn.SeenOmitted == 936, "连接日志上限");

var temp = Directory.CreateTempSubdirectory("cn115-regression-");
var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "fixture.db"));
try
{
    var bootstrap = new SqliteBootstrapStore(db);
    Check(bootstrap.Migrate() == 83 && bootstrap.Migrate() == 83, "v83 重复建库");
    using var connection = db.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = """
        INSERT INTO account(account_name,salt_hex,hash_hex,iterations,created_at) VALUES('fixture','','',1,'');
        INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at) VALUES(1,0,'test',X'74657374',0,0,'');
        INSERT INTO character_skin(character_id,skin_id) VALUES(1,123);
        """;
    cmd.ExecuteNonQuery();
    Check(new SqliteInventoryStore(db).ArmoryHolyPartSet(1, 1) == 0, "空装备库无启封记录");
    using (var legacy = connection.BeginTransaction())
    {
        cmd.Transaction = legacy;
        cmd.CommandText = "INSERT INTO character_proficiency VALUES(1,342,700000000)";
        cmd.ExecuteNonQuery();
        Check(!SqliteProficiencyStore.Apply(connection, legacy, 1, new(342, 700000000, 305, 1)), "旧档熟练度禁止降级");
        legacy.Rollback();
        cmd.Transaction = null;
    }
    cmd.CommandText = "DROP TABLE character_oath_performance";
    cmd.ExecuteNonQuery();
    var oaths = new SqliteOathSelectionStore(db);
    Check(bootstrap.Migrate() == 83 && !oaths.MarkPerformance(2, 1, 150) && oaths.MarkPerformance(1, 1, 150)
        && bootstrap.Migrate() == 83 && !new SqliteOathSelectionStore(db).MarkPerformance(1, 1, 150)
        && oaths.MarkPerformance(1, 1, 151), "誓约旧库补表、账号归属、重开去重与换装");
    var skins = new SqliteSkinStore(db);
    Check(!skins.SelectWeapon(2, 1, 123) && !skins.SelectWeapon(1, 1, 456) &&
        skins.SelectWeapon(1, 1, 123) && skins.SelectedWeapon(1, 1) == 123 &&
        skins.SelectWeapon(1, 1, 0) && skins.SelectedWeapon(1, 1) == 0, "武器外观归属、选择和解除");
    using (var tx = connection.BeginTransaction())
    {
        Check(SqliteProficiencyStore.Apply(connection, tx, 1, new(-1, 0, 2, 10)) &&
            !SqliteProficiencyStore.Apply(connection, tx, 1, new(-1, 0, 2, 10)) &&
            SqliteProficiencyStore.Apply(connection, tx, 1, new(2, 10, 2, 11)), "熟练度写入及重复拦截");
        tx.Rollback();
    }
    cmd.CommandText = "SELECT count(*) FROM character_proficiency";
    Check(cmd.ExecuteScalar() is 0L, "熟练度回滚");
    var store = new SqliteInventoryStore(db);
    static byte[] Item(uint id, short slot, uint count = 1)
    {
        byte[] state = new byte[212];
        BinaryPrimitives.WriteInt16LittleEndian(state, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), id);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), count);
        return state;
    }
    InventoryItemRecord Seed(uint id, short slot, uint count = 1)
    {
        cmd.Parameters.Clear();
        cmd.CommandText = """
            INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)
            VALUES(1,$key,$id,0,$slot,$state,X'',X'')
            """;
        cmd.Parameters.AddWithValue("$key", $"fixture-{slot}");
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$slot", slot);
        cmd.Parameters.AddWithValue("$state", Item(id, slot, count));
        cmd.ExecuteNonQuery();
        return store.List(1, 1).Single(x => x.Address.Slot == slot);
    }
    var capsule = Seed(101, 20);
    InventoryUseResult? Use(string key, CharacterProficiencyChange change) =>
        store.UseOnce(1, 1, key, new byte[16], capsule, null, [], new byte[16], proficiency: change);
    Check(Use("stale", new(2, 0, 3, 0)) == null && store.List(1, 1).Single().Instance == capsule.Instance &&
        store.FindUse(1, 1, "stale", new byte[16]) == null, "熟练度冲突回滚道具和回执");
    Check(Use("once", new(-1, 0, 2, 11)) is { Replayed: false } &&
        Use("once", new(-1, 0, 2, 11)) is { Replayed: true } && !store.List(1, 1).Any() &&
        store.FindProficiency(1, 1) is { Level: 2, Experience: 11 }, "重复使用胶囊只扣一次且只入账一次");
    var weapon = Seed(102, 12);
    var mold = Seed(103, 21, 2);
    MorphResult Craft(long owner) => store.CraftWeaponAppearance(owner, 1, weapon.Instance, mold.Instance, 30, 32,
        1700000000, (_, _) => new MailAttachment(104, 1, Item(104, 0), [], []));
    Check(Craft(2) == MorphResult.Rejected && store.List(1, 1).Count == 2, "跨账号幻化拒绝且不扣材料");
    cmd.CommandText = "CREATE TRIGGER fixture_stop BEFORE INSERT ON character_item WHEN NEW.item_id=104 BEGIN SELECT RAISE(ABORT,'fixture'); END";
    cmd.ExecuteNonQuery();
    bool failed = false;
    try { Craft(1); }
    catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteExtendedErrorCode == 1811) { failed = true; }
    Check(failed && store.List(1, 1).Any(x => x.Instance == weapon.Instance) &&
        store.List(1, 1).Single(x => x.Instance == mold.Instance).State.SequenceEqual(mold.State), "幻化入包失败回滚武器和模具");
    cmd.CommandText = "DROP TRIGGER fixture_stop";
    cmd.ExecuteNonQuery();
    Check(Craft(1) == MorphResult.Bag && Craft(1) == MorphResult.Rejected &&
        store.List(1, 1).Single(x => x.Item == 104).Address.Slot == 30 &&
        store.List(1, 1).Single(x => x.Instance == mold.Instance).State.SequenceEqual(Item(103, 21)) &&
        store.List(1, 1).Count == 2, "幻化仅交付一次且模具扣一件");
}
finally
{
    db.ClearPool();
    temp.Delete(true);
}
if (args.Length == 0) return;
if (args.Length != 2) throw new ArgumentException("请指定客户端副本目录和独立缓存目录");
using var source = await PvfContentSource.OpenAsync(args[0], args[1]);
var live = new PvfGameContent(source);
await new InventoryRefreshTests().Run(live);
await new ExplorerTests().Run(live);
Check(Cn115HolyEquipmentCatalog.AllBaseItems.Count == 132 &&
    Cn115HolyEquipmentCatalog.AllBaseItems.All(i => live.Items.FindEquipment((int)i) != null), "十二套圣遗物物品索引");
var tokens = live.Documents.Tokens("etc/randomtitleenchant.etc");
Check(tokens.GetArrayLength() > 0, "称号附魔随机池可读取");
var castle = live.GetApostateCastle();
var trial = live.GetFinalTrial();
await using var gate = new Cn115Conquest115Preparation(new(), null!, null!, castle, trial,
    null!, null!, null!, null!, null!, null!, null!, null!);
Check(gate.CanEnterWaitingRoom(conn, (uint)castle.Recruiting.Town, (uint)castle.Recruiting.Index) &&
    !gate.CanEnterWaitingRoom(conn, (uint)castle.Waiting.Town, (uint)castle.Waiting.Index) &&
    gate.CanEnterWaitingRoom(conn, 38, 1), "未建队允许招募区与普通城镇，拒绝准备房");
void Pool(string name, PvfConquest115DropPool pool)
{
    var levels = pool.Equipment.Select(e => live.Items.FindEquipment((int)e.Item)!
        .Sections.GetProperty("[minimum level]")[0][0].GetInt32()).Distinct().ToArray();
    var random = new Random(1229);
    for (int i = 0; i < 100; i++)
    {
        var draw = pool.Roll(random, i % 2 == 0);
        if (draw.Length < 2 || draw.Any(x => x.Item is 0 or 10330673 || x.Count == 0 ||
            (pool.TingRewardGroups.Length > 0 && x.Item == pool.TingReward?.Item) ||
            (pool.MonsterPieceGroups.Length > 0 && x.Item == pool.MonsterPiece?.Item)))
            throw new InvalidDataException(name + " 掉落异常");
    }
    Check(levels is [115], $"{name} 等级 {string.Join(',', levels)}，装备 {pool.Equipment.Length}，奖励组 {pool.TingRewardGroups.Length}/{pool.MonsterPieceGroups.Length}");
}
Pool("叛教者城堡", castle.Drops);
Pool("星座灵龟大书库", live.GetZodiacLibrary().Drops);
Pool("噩梦循环", live.GetNightmare().WeeklyDrops);
Pool("幽冥女神殿", live.GetTempleOfDeath().Drops);
Pool("蔚蓝号", live.GetAzureMainDrops());
Pool("沉月湖", live.GetMoonLake().Drops);
Pool("最后试炼", trial.Drops);
