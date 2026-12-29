using System.Buffers.Binary;
using System.Reflection;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

int count = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidDataException(name);
    Console.WriteLine("PASS " + name);
    count++;
}

static PartyCn115.CreateRequest Party(byte mode, uint tail = 0, uint selection = 0)
    => PartyCn115.ParseCreate(PartyCn115.EncodeCreate(new(1, 0, [], 1, 0, 0, 0, 0, mode, 0, new byte[8], 0, selection, 0, 0, tail)));

var now = new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.FromHours(8));
Check(Enumerable.Range(0, 10).All(i => LegionRun.ParseApocalypseExtraHpPercent(Party(38, (uint)i * 100)) == i * 100), "末世录 C12 原生尾字段 1–10 倍");
Check(LegionRun.ParseApocalypseExtraHpPercent(Party(38, 500) with { Extra = 7 }) == 500 &&
      LegionRun.ParseApocalypseExtraHpPercent(Party(38) with { Extra = 7 }) == 700 &&
      LegionRun.ParseApocalypseExtraHpPercent(Party(38) with { NativeField20 = 8 }) == 800, "末世录优先原生尾字段，旧字段不叠加");
Check(LegionRun.ParseApocalypseExtraHpPercent(Party(38, 1000)) == 0 &&
      LegionRun.ParseApocalypseExtraHpPercent(Party(38, 150)) == 0 &&
      LegionRun.ParseApocalypseExtraHpPercent(Party(34, 900)) == 0, "非末世录或非法倍率不生效");

byte[] prefix = new byte[32];
prefix[31] = 1;
byte[] monsterRow = new byte[22];
monsterRow[6] = 11;
monsterRow[8] = 12;
monsterRow[12] = 115;
monsterRow[13] = 3;
monsterRow[17] = 1;
var room = new QuestAdventureRoom(Convert.ToHexString(StartMapCn115.Build(new(prefix, 1, [monsterRow], 0, new byte[5]), true)), true, [], "");
var profile = new QuestAdventureProfile(1, 0, "", "", "", "", "", "", "", "", [room], 0);
var rules = new PvfLegionStageProfile(profile, 12, 1, false, false, 0, 60)
    { BaseMonsterHp = new Dictionary<uint, long> { [12] = 3_000_000_000 } };
var battle = new LegionBattle("r", 1, rules, 10);
Check(battle.FindBoss(12)?.EffectiveMaxHp == 30_000_000_000L &&
      new LegionBattle("r", 1, rules, 0).HpMultiplier == 1 &&
      new LegionBattle("r", 1, rules, 11).HpMultiplier == 10, "军团 Boss 64 位血量及倍率边界");

var raid = typeof(Cn115RaidPreparation);
const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
var parse = raid.GetMethod("ParseRaidExtraHpPercent", PrivateStatic)!.CreateDelegate<Func<uint, int>>();
var worldType = raid.GetNestedType("DiregieWorldState", BindingFlags.NonPublic)!;
var nodeType = raid.GetNestedType("MichaelaNodeState", BindingFlags.NonPublic)!;
var append = raid.GetMethod("AppendHardObject", PrivateStatic)!;
foreach (uint extra in new uint[] { 0, 50, 100, 250, 500, 501 })
{
    var request = RaidCommandCn115.ParseCreate(RaidCommandCn115.EncodeCreate(new(15, [], [0, 0, 0, 0, 0, 7], extra, 0)));
    int percent = parse(request.NativeFilter);
    int scale = 100 + Math.Min(500, (int)extra);
    var node = Activator.CreateInstance(nodeType, 1, new MichaelaPvfPresetNode(1, 1, 1, "boss", 1, 1, 10000, HpLock: 2000), percent)!;
    Check(percent == scale - 100 && (int)nodeType.GetProperty("HpLock")!.GetValue(node)! == 20 * scale &&
          (long)nodeType.GetField("CurrentHp")!.GetValue(node)! == 100 * scale, $"米歇尔 C656 +{extra}% 节点与锁血");
    var world = Activator.CreateInstance(worldType, request.NativeFilter)!;
    object obj = append.Invoke(null, [world, new List<DiregieWorldCn115.ObjectRow>(), new List<DiregieWorldCn115.LocationRow>(),
        100u, -1, 77u, now, DiregieWorldCn115.AiIdle, (byte)1, null])!;
    var row = (DiregieWorldCn115.ObjectHpRow)obj.GetType().GetMethod("ToObjectHpRow")!.Invoke(obj, null)!;
    var packet = DiregieWorldCn115.EncodeObjectHp([row]);
    Check(BinaryPrimitives.ReadInt64LittleEndian(packet.AsSpan(8)) == 100 * scale &&
          (long)worldType.GetMethod("ScaleHp")!.Invoke(world, [30000L])! == 300 * scale,
          $"狄瑞吉 +{extra}% 困难召唤、N2788 与恢复量");
}

byte[] fame = Conquest115Cn115.EncodeNightmareChallengeFame(71179);
Check(fame.Length == 28 && BinaryPrimitives.ReadInt32LittleEndian(fame) == 1 &&
      BinaryPrimitives.ReadInt32LittleEndian(fame.AsSpan(4)) == 100004530 &&
      Enumerable.Range(0, 5).All(i => BinaryPrimitives.ReadInt32LittleEndian(fame.AsSpan(8 + 4 * i)) == 71179),
      "噩梦挑战 N2399 单一查询键及五档名望");
var encoded = Conquest115Cn115.EncodeNightmareChallengeScore(new(1, 50, -2, -3, -4, -5));
Check(encoded.Length == 24 && BinaryPrimitives.ReadUInt32LittleEndian(encoded) == 1 &&
      BinaryPrimitives.ReadInt32LittleEndian(encoded.AsSpan(20)) == -5, "噩梦 N2698/N2700 头字段为槽位");
Check(PvfNightmareCatalog.MonthlyPeriod(new DateTimeOffset(2027, 1, 1, 5, 59, 59, now.Offset)) == "M:2026-12" &&
      PvfNightmareCatalog.MonthlyPeriod(new DateTimeOffset(2027, 1, 1, 6, 0, 0, now.Offset)) == "M:2027-01", "月度奖励仍在东八区 06:00 换期");
if (args.Length == 0)
{
    Console.WriteLine($"PASS {count}，未传入客户端及独立缓存，跳过 PVF 组。");
    return;
}
if (args.Length != 2) throw new ArgumentException("指定客户端副本目录和独立缓存目录");
using var source = await PvfContentSource.OpenAsync(args[0], args[1]);
var live = new PvfGameContent(source);
var legions = live.GetPvfLegions();
LegionRun NewLegion(string name, PartyCn115.CreateRequest options)
{
    var definition = legions.Definitions[name];
    var route = PvfLegionRoute.Create(definition, "normal", now.DateTime, new Random(1229));
    return new LegionRun(definition, "normal", 2, [new(1, 2, 3)], route.Order, route.Pools, 123, now, 1000)
        { Recruitment = new(1, 1, options) };
}
var apocalypse = NewLegion("Apocalypse", Party(38, 900));
Check(apocalypse.HpMultiplier == 10 && LegionRun.Restore(legions.Definitions["Apocalypse"], apocalypse.Capture(), now, false).HpMultiplier == 10,
    "末世录 C12 建队及恢复");
foreach (byte mult in new byte[] { 1, 5, 10 })
{
    var venus = NewLegion("Venus Legion", Party(34));
    var ready = now.AddSeconds(2);
    Check(venus.Ready(ready) && venus.OpenVenusSelection(2, false, ready) &&
          !venus.SelectVenus(2, 0, 11, ready) && venus.SelectVenus(2, 0, mult, ready) && venus.HpMultiplier == mult &&
          LegionRun.Restore(legions.Definitions["Venus Legion"], venus.Capture(), ready, false).HpMultiplier == mult,
          $"维纳斯选择及恢复 {mult} 倍");
}
var nm = live.GetNightmare();
Check(nm.RequiredFame == 71179 && nm.ChallengeSlots.Length == 2 && nm.ChallengeSlotFor(uint.MaxValue) is null &&
      nm.ActiveChallengeSlot(now).Index == 0 && nm.ActiveChallengeSlot(now.AddMonths(1)).Index == 0, "噩梦 PVF 门槛、默认首槽与无效目标");
var scenes = new PvfConquest115Adventure(live, new("", new string('0', 128), "", "", "", "", "", Convert.ToHexString(prefix), new string('0', 18), ""));
var parties = new Cn115PartyDirectory();
await using var gate = new Cn115Conquest115Preparation(parties, null!, null!, live.GetApostateCastle(), live.GetFinalTrial(),
    null!, null!, null!, null!, null!, null!, null!, null!) { NightmareRules = nm, NightmareScene = scenes.NightmareDungeon };
var session = new LogicalSessionStore().Attach("raid-test");
session.Authenticate(1, "test", string.Empty);
session.TryAdvance(SessionState.RosterReady);
session.SelectCharacter(2);
var sink = new CaptureSink();
var conn = new GameConnectionState(3, 0, sink, session)
{
    Cn115ServerNo = 1, Cn115ChannelNo = 1, Cn115KeyMaterial = new byte[334],
    QuestTownId = (uint)nm.ChallengeRecruiting.Town, QuestTownArea = (uint)nm.ChallengeRecruiting.Index
};
bool sharedArea = nm.ChallengeWaiting.Town == nm.ChallengeRecruiting.Town && nm.ChallengeWaiting.Index == nm.ChallengeRecruiting.Index;
Check(gate.CanEnterWaitingRoom(conn, (uint)nm.ChallengeWaiting.Town, (uint)nm.ChallengeWaiting.Index) == sharedArea,
    sharedArea ? "噩梦招募与准备同区，允许未建队入招募区" : "噩梦未建队仍不能进独立准备房");
foreach (var slot in nm.ChallengeSlots)
{
    var party = Party(36, selection: (uint)slot.DungeonId);
    Check(nm.ChallengeSlotFor(party.Selection) == slot && nm.ChallengeSlotFor((uint)slot.Index) == slot, $"C12 选择槽位或副本 {slot.Index}");
    PartyCn115.CreateRequest create = party with { Action = (byte)slot.Index };
    parties.CreateOrUpdate(conn, create, (ushort)(10 + slot.Index), PartyCn115.EncodeCreate(create));
    sink.Frames.Clear();
    Check(gate.CanEnterWaitingRoom(conn, (uint)nm.ChallengeWaiting.Town, (uint)nm.ChallengeWaiting.Index) &&
          await gate.HandleRequestAsync(conn, 2315, new byte[13], default) && sink.Frames.Count == 2 &&
          BinaryPrimitives.ReadUInt16LittleEndian(sink.Frames[0].AsSpan(1)) == 2698 &&
          BinaryPrimitives.ReadUInt16LittleEndian(sink.Frames[1].AsSpan(1)) == 2399 &&
          BinaryPrimitives.ReadInt32LittleEndian(Cn115PacketCipher.Transform(conn.Cn115KeyMaterial, 2698, sink.Frames[0].AsSpan(16), false)) == slot.Index &&
          Cn115PacketCipher.Transform(conn.Cn115KeyMaterial, 2399, sink.Frames[1].AsSpan(16), false).AsSpan(0, 28).SequenceEqual(fame),
          $"噩梦挑战 {slot.Index} 建队后准备房、C2315→N2698→N2399 顺序及实际出包");
    var scene = scenes.NightmareDungeon(slot.DungeonId, true);
    var run = new Conquest115Run(nm, true, slot.Index, slot.DungeonId, scene, PvfNightmareCatalog.MonthlyPeriod(now), 2,
        false, [new(1, 2, 3, 0)], new(1, 1, party, [new(2, 1, 0, 0, 0)]), now);
    run.Advance(run.ReadyAt);
    Check(run.State == Conquest115Run.RunState.Fighting && run.ReserveActors(100) &&
          BinaryPrimitives.ReadInt32LittleEndian(run.EncodeNightmareChallengeScore()) == slot.Index &&
          run.NightmareActiveDungeonId == scene.Id && scene.HuntMonster == slot.BossMonsterId,
          $"噩梦挑战 {slot.Index} 开局、场景、首领与显示槽位");
    int bossRoom = Array.FindIndex(scene.Rooms, x => x.Map.MapId == scene.ClearMap);
    int boss = Array.FindIndex(scene.Rooms[bossRoom].Map.Records, x => x[13] == 3 && BinaryPrimitives.ReadUInt32LittleEndian(x.AsSpan(8)) == slot.BossMonsterId);
    long previous = run.Attempt;
    int nextActor = run.ActorNext;
    Check(run.RetryNightmareChallenge(2, 3, run.ReadyAt) && run.Attempt > previous &&
          run.ReserveActors(nextActor) && run.ActorStart == nextActor && run.RotationIndex == slot.Index,
          $"噩梦挑战 {slot.Index} 重试换代并保留槽位");
    // 沿实际 PVF 路径逐房清怪与过门，再从首领房的真实快照恢复。
    var visited = new HashSet<int>();
    Conquest115Run? ReachBoss(Conquest115Run state)
    {
        if (!visited.Add(state.Room)) return null;
        if (state.Room == bossRoom) return state;
        var records = scene.Rooms[state.Room].Map.Records;
        for (int i = 0; i < records.Length; i++)
            if (state.ActorAlive(state.Room, i))
                state.Kill(2, 3, state.Attempt, state.Room, i, BinaryPrimitives.ReadUInt32LittleEndian(records[i].AsSpan(8)),
                    state.ReadyAt.AddSeconds(1), Random.Shared, out _);
        foreach (var nextRoom in scene.Rooms)
        {
            byte[] xy = nextRoom.Map.Prefix;
            var copy = Conquest115Run.Restore(null, null, scene, state.Capture(), nightmare: nm);
            if (copy.Move(2, 3, copy.Attempt, xy[0], xy[1], copy.ReadyAt.AddSeconds(2)) && ReachBoss(copy) is { } found)
                return found;
        }
        return null;
    }
    var finalRoom = ReachBoss(run);
    Check(finalRoom != null && finalRoom.Room == bossRoom, $"噩梦挑战 {slot.Index} 原始 PVF 路线可达首领房");
    var restored = Conquest115Run.Restore(null, null, scene, finalRoom!.Capture(), nightmare: nm);
    var killed = restored.ReadyAt.AddSeconds(3);
    Check(!restored.Kill(2, 3, run.Attempt - 1, bossRoom, boss, slot.BossMonsterId, killed, Random.Shared, out _) &&
          !restored.Kill(2, 3, run.Attempt, bossRoom, boss, 0, killed, Random.Shared, out _) &&
          restored.Kill(2, 3, run.Attempt, bossRoom, boss, slot.BossMonsterId, killed, Random.Shared, out _) &&
          restored.State == Conquest115Run.RunState.Succeeded &&
          BinaryPrimitives.ReadInt32LittleEndian(restored.EncodeNightmareChallengeScore()) == slot.Index,
          $"噩梦挑战 {slot.Index} 首领房快照：拒绝过期/错误击杀，正确击杀结算");
    Conquest115Run.RewardBundle[] bundle = [new(2, [], true)];
    Check(!restored.RetryNightmareChallenge(2, 3, killed) && restored.FreezeRewards(bundle) && !restored.FreezeRewards(bundle)
          && restored.MarkClaimed(2) && !restored.MarkClaimed(2), $"噩梦挑战 {slot.Index} 成功后不可重试，奖励只冻结和领取一次");
}
sink.Frames.Clear();
sink.OnFirst = () => session.TryAdvance(SessionState.RosterReady);
Check(await gate.HandleRequestAsync(conn, 2315, new byte[13], default) && sink.Frames.Count == 1,
    "发 N2698 后退到选角，不再推送旧角色名望");
Console.WriteLine($"PASS {count}，含 PVF 组。");

sealed class CaptureSink : IPacketSink
{
    public readonly List<byte[]> Frames = [];
    public Action? OnFirst;
    public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
    {
        Frames.Add(frame.ToArray());
        if (Frames.Count == 1) OnFirst?.Invoke();
        return Task.CompletedTask;
    }
}
