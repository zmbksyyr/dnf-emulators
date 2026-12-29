// Adapted from DNF100CN-Perfect fe7b0a06, FreshRoot/MonsterMockBattleCN.cs
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Serve100.Game;

public sealed record MockCard(sbyte CardIdx, sbyte StarGrade, sbyte ReinforceLv, byte Locked, uint TraitMask)
{
    public static readonly MockCard Empty = new(-1, 0, 0, 0, 0);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => CardIdx < 0 || CardIdx >= MonsterMockBattleCN.Cards.Length;
}

public sealed record MockDeckSlot(short CardSlotIdx, byte Flag)
{
    public static readonly MockDeckSlot Empty = new(-1, 0);
}

public sealed record MockOpponent(
    int RankPoint,
    string Name,
    MockCard[] Cards,
    MockDeckSlot[] Deck,
    int TotalGrade,
    int ReinforceSum)
{
    public static MockOpponent Empty => new(
        0,
        "",
        Enumerable.Repeat(MockCard.Empty, 5).ToArray(),
        Enumerable.Repeat(MockDeckSlot.Empty, 9).ToArray(),
        0,
        0);
}

public sealed record MockBattleBook
{
    public Guid ActiveRun { get; init; }
    public long Revision { get; init; }
    public int Day { get; init; } = -1;
    public bool Initialized { get; init; }
    public int ActionPoint { get; init; } = MonsterMockBattleCN.MaxActionPoint;
    public int PvpActionPoint { get; init; } = MonsterMockBattleCN.MaxPvpActionPoint;
    public int MonsterCoin { get; init; } = 500;
    public long LastRecoverUtcSec { get; init; }
    public int TutorialMask { get; init; }
    public int PvpDailyCount { get; init; }
    public bool[] StoryCleared { get; init; } = new bool[21];
    public MockCard[] Cards { get; init; } = Enumerable.Repeat(MockCard.Empty, MonsterMockBattleCN.MaxCards).ToArray();
    public ushort[] AchProgress { get; init; } = new ushort[25];
    public byte[] AchClaimed { get; init; } = new byte[25];
    public ushort[] DailyAchProgress { get; init; } = new ushort[6];
    public byte[] DailyAchClaimed { get; init; } = new byte[6];
    public int RankPoint { get; init; }
    public int OrdealToken { get; init; }
    public int RankWins { get; init; }
    public int RankLosses { get; init; }
    public MockDeckSlot[] AttackDeck { get; init; } = Enumerable.Repeat(MockDeckSlot.Empty, 9).ToArray();
    public MockDeckSlot[] DefenseDeck { get; init; } = Enumerable.Repeat(MockDeckSlot.Empty, 9).ToArray();
    public string DefenseOwnerName { get; init; } = "";
    public int OrdealFloor { get; init; }
    public byte[] OrdealStageCleared { get; init; } = new byte[4];
    public byte[] BlackMarketIds { get; init; } = new byte[4];
    public byte BlackMarketBoughtMask { get; init; }
    public Dictionary<uint, int> ShopAccumulate { get; init; } = new();
    public Dictionary<string, int> ShopWeekly { get; init; } = new();

    public MockBattleBook Normalized()
    {
        var story = StoryCleared.Length == 21 ? StoryCleared : Resize(StoryCleared, 21, false);
        var cards = Cards.Length == MonsterMockBattleCN.MaxCards ? Cards : Resize(Cards, MonsterMockBattleCN.MaxCards, MockCard.Empty);
        var achP = AchProgress.Length == 25 ? AchProgress : Resize(AchProgress, 25, (ushort)0);
        var achC = AchClaimed.Length == 25 ? AchClaimed : Resize(AchClaimed, 25, (byte)0);
        var dAchP = DailyAchProgress.Length == 6 ? DailyAchProgress : Resize(DailyAchProgress, 6, (ushort)0);
        var dAchC = DailyAchClaimed.Length == 6 ? DailyAchClaimed : Resize(DailyAchClaimed, 6, (byte)0);
        var atk = AttackDeck.Length == 9 ? AttackDeck : Resize(AttackDeck, 9, MockDeckSlot.Empty);
        var def = DefenseDeck.Length == 9 ? DefenseDeck : Resize(DefenseDeck, 9, MockDeckSlot.Empty);
        var ord = OrdealStageCleared.Length == 4 ? OrdealStageCleared : Resize(OrdealStageCleared, 4, (byte)0);
        var bm = BlackMarketIds.Length == 4 ? BlackMarketIds : Resize(BlackMarketIds, 4, (byte)0);
        return this with
        {
            StoryCleared = story,
            Cards = cards,
            AchProgress = achP,
            AchClaimed = achC,
            DailyAchProgress = dAchP,
            DailyAchClaimed = dAchC,
            AttackDeck = atk,
            DefenseDeck = def,
            OrdealStageCleared = ord,
            BlackMarketIds = bm,
            ShopAccumulate = ShopAccumulate ?? new(),
            ShopWeekly = ShopWeekly ?? new(),
        };
    }

    // 存档用：去掉尾端空卡，Normalized 会补回 MaxCards 格。
    public MockBattleBook Trimmed() => this with { Cards = Cards[..(Array.FindLastIndex(Cards, c => !c.IsEmpty) + 1)] };

    private static T[] Resize<T>(T[]? src, int len, T fill)
    {
        var dst = new T[len];
        Array.Fill(dst, fill);
        if (src != null) Array.Copy(src, dst, Math.Min(src.Length, len));
        return dst;
    }

    public MockBattleBook EnsureReady(int day, long nowUtcSec, string ownerName, Random rng)
    {
        var b = Normalized();
        if (!b.Initialized)
        {
            // 对齐国服谋略战第二季官方开局：0 张初始卡、空攻防阵容、500 怪物硬币 + 50 活力，由 Null_0 新手引导抽卡编队。
            var cards = Enumerable.Repeat(MockCard.Empty, MonsterMockBattleCN.MaxCards).ToArray();
            var atk = Enumerable.Repeat(MockDeckSlot.Empty, 9).ToArray();
            var def = Enumerable.Repeat(MockDeckSlot.Empty, 9).ToArray();
            var bm = MonsterMockBattleCN.RollBlackMarket(rng);
            b = b with
            {
                Initialized = true,
                Day = day,
                ActionPoint = MonsterMockBattleCN.MaxActionPoint,
                PvpActionPoint = MonsterMockBattleCN.MaxPvpActionPoint,
                MonsterCoin = 500,
                LastRecoverUtcSec = nowUtcSec,
                Cards = cards,
                AttackDeck = atk,
                DefenseDeck = def,
                DefenseOwnerName = ownerName,
                BlackMarketIds = bm,
                BlackMarketBoughtMask = 0,
                Revision = checked(b.Revision + 1),
            };
        }
        // Time-based AP recovery (1 AP every 30 min up to MaxActionPoint).
        if (b.ActionPoint < MonsterMockBattleCN.MaxActionPoint && b.LastRecoverUtcSec > 0 && nowUtcSec > b.LastRecoverUtcSec)
        {
            long elapsed = nowUtcSec - b.LastRecoverUtcSec;
            long gained = elapsed / MonsterMockBattleCN.ActionPointRecoverSeconds;
            if (gained > 0)
            {
                int nextAp = (int)Math.Min(MonsterMockBattleCN.MaxActionPoint, b.ActionPoint + gained);
                long nextTick = nextAp >= MonsterMockBattleCN.MaxActionPoint
                    ? nowUtcSec
                    : b.LastRecoverUtcSec + gained * MonsterMockBattleCN.ActionPointRecoverSeconds;
                b = b with { ActionPoint = nextAp, LastRecoverUtcSec = nextTick, Revision = checked(b.Revision + 1) };
                }
        }
        else if (b.LastRecoverUtcSec <= 0)
        {
            b = b with { LastRecoverUtcSec = nowUtcSec };
        }
        // Daily 06:00 UTC+8 reset: daily achievements, PVP AP, daily PVP count, and black market offers.
        if (b.Day < day)
        {
            b = b with
            {
                Day = day,
                PvpActionPoint = Math.Max(b.PvpActionPoint, MonsterMockBattleCN.MaxPvpActionPoint),
                PvpDailyCount = 0,
                DailyAchProgress = new ushort[6],
                DailyAchClaimed = new byte[6],
                BlackMarketIds = MonsterMockBattleCN.RollBlackMarket(rng),
                BlackMarketBoughtMask = 0,
                Revision = checked(b.Revision + 1),
            };
        }
        if (string.IsNullOrEmpty(b.DefenseOwnerName) && !string.IsNullOrEmpty(ownerName))
        {
            b = b with { DefenseOwnerName = ownerName };
        }
        if (b.BlackMarketBoughtMask == 0 && b.BlackMarketIds.All(x => x == 0))
        {
            b = b with { BlackMarketIds = MonsterMockBattleCN.RollBlackMarket(rng), BlackMarketBoughtMask = 0 };
        }
        // 老存档自动迁移：已有谋略战操作痕迹的账号自动置位 TutorialMask bit1 (0x02)，避免重登重复弹出 Null_0 引导。
        if ((b.TutorialMask & 2) == 0 &&
            (b.OwnedCardCount() > 0 || b.StoryCleared.Any(x => x) || b.RankWins + b.RankLosses > 0 || b.OrdealFloor > 0))
        {
            b = b with { TutorialMask = b.TutorialMask | 2, Revision = checked(b.Revision + 1) };
        }
        return b;
    }

    public int OwnedCardCount()
    {
        int n = 0;
        for (int i = 0; i < Cards.Length; i++)
            if (!Cards[i].IsEmpty) n++;
        return n;
    }

    public int FindEmptyCardSlot()
    {
        for (int i = 0; i < Cards.Length; i++)
            if (Cards[i].IsEmpty) return i;
        return -1;
    }

    public int AttackDeckTotalGrade()
    {
        int sum = 0;
        foreach (var d in AttackDeck)
            if (d.CardSlotIdx >= 0 && d.CardSlotIdx < Cards.Length && !Cards[d.CardSlotIdx].IsEmpty)
                sum += Math.Max(1, (int)Cards[d.CardSlotIdx].StarGrade);
        return sum;
    }

    public MockOpponent? BuildDefenseSnapshot(string fallbackName)
    {
        var cards = new List<MockCard>();
        var deck = Enumerable.Repeat(MockDeckSlot.Empty, 9).ToArray();
        int totalGrade = 0, rfSum = 0;
        for (int pos = 0; pos < 9; pos++)
        {
            int slot = DefenseDeck[pos].CardSlotIdx;
            if (slot < 0 || slot >= Cards.Length) continue;
            var c = Cards[slot];
            if (c.IsEmpty || cards.Count >= 5) continue;
            short localIdx = (short)cards.Count;
            cards.Add(c);
            deck[pos] = new MockDeckSlot(localIdx, DefenseDeck[pos].Flag);
            totalGrade += Math.Max(1, (int)c.StarGrade);
            rfSum += Math.Max(0, (int)c.ReinforceLv);
        }
        if (cards.Count == 0) return null;
        while (cards.Count < 5) cards.Add(MockCard.Empty);
        string name = string.IsNullOrWhiteSpace(DefenseOwnerName) ? fallbackName : DefenseOwnerName;
        return new MockOpponent(RankPoint, name, cards.ToArray(), deck, totalGrade, rfSum);
    }

    public int[] ActiveAttackSynergies()
    {
        var counts = new int[11];
        var seenCards = new HashSet<int>();
        foreach (var d in AttackDeck)
        {
            if (d.CardSlotIdx < 0 || d.CardSlotIdx >= Cards.Length) continue;
            var c = Cards[d.CardSlotIdx];
            if (c.IsEmpty || !seenCards.Add(c.CardIdx)) continue;
            var def = MonsterMockBattleCN.FindCard(c.CardIdx);
            if (def == null) continue;
            foreach (int syn in def.Synergies)
                if (syn >= 0 && syn < counts.Length) counts[syn]++;
        }
        // Standard 2+ synergy threshold activates the synergy clear achievement.
        var active = new List<int>();
        for (int i = 0; i < counts.Length; i++)
            if (counts[i] >= 2) active.Add(i);
        return active.ToArray();
    }
}

public static partial class MonsterMockBattleCN
{
    public sealed record SpawnUnit(uint MonsterIndex, int ActorId, int Team, int ExtraParam, sbyte GridPos);

    public sealed class Run
    {
        public required string Account { get; init; }
        public required int Character { get; init; }
        public required WorldDef World { get; init; }
        public required int ModeParam { get; init; }
        public MockOpponent? Opponent { get; init; }
        public required SpawnUnit[] Spawns { get; init; }
        public required HashSet<uint> PlayerActorIds { get; init; }
        public required HashSet<uint> EnemyActorIds { get; init; }
        public readonly HashSet<uint> KilledPlayers = new();
        public readonly HashSet<uint> KilledEnemies = new();
        public bool SpawnPacketSent;
        public bool Settled;
        public bool Won;
        public bool ResultNotiSent;
        public DateTimeOffset EnteredAt { get; init; } = DateTimeOffset.UtcNow;

        // 记录一次倒下；一方全灭时返回胜负。
        public bool? Down(uint actor)
        {
            if (PlayerActorIds.Contains(actor))
            {
                KilledPlayers.Add(actor);
                if (KilledPlayers.Count >= PlayerActorIds.Count) return false;
            }
            else if (EnemyActorIds.Contains(actor))
            {
                KilledEnemies.Add(actor);
                if (KilledEnemies.Count >= EnemyActorIds.Count) return true;
            }
            return null;
        }

        // C46 只是客户端的说法：认输可信，胜利必须有敌方全灭的记录，否则返回 null。
        public bool? ClientResult(byte[] body) =>
            body.Length > 0 && body[0] == 0 ? false : KilledEnemies.Count >= EnemyActorIds.Count ? true : null;


    }

    private static readonly Lazy<Dictionary<int, CardDef>> CardsByIndex = new(() => (Cards ?? []).ToDictionary(c => c.UniqueIndex));
    private static readonly Lazy<Dictionary<uint, WorldDef>> WorldsByDungeon = new(() => (Worlds ?? []).ToDictionary(w => w.DungeonId));
    private static readonly Lazy<Dictionary<int, WorldDef>> WorldsByIndex = new(() => (Worlds ?? []).ToDictionary(w => w.Index));
    private static readonly Lazy<Dictionary<uint, ItemBoosterDef>> ItemBoostersById = new(() => (ItemBoosters ?? []).ToDictionary(b => b.ItemId));
    private static readonly Lazy<Dictionary<int, BlackMarketOffer>> BlackMarketById = new(() => (BlackMarketOffers ?? []).ToDictionary(o => o.Id));
    private static readonly Lazy<Dictionary<uint, ShopGood>> ShopGoodsById = new(() => (NolanShopGoods ?? []).ToDictionary(g => g.ItemId));
    private static readonly Lazy<Dictionary<uint, RewardBoxDef>> RewardBoxesById = new(() => (RewardBoxes ?? []).ToDictionary(b => b.BoxId));

    public static CardDef? FindCard(int uniqueIdx) => CardsByIndex.Value.GetValueOrDefault(uniqueIdx);
    public static WorldDef? FindWorldByDungeon(uint dungeonId) => WorldsByDungeon.Value.GetValueOrDefault(dungeonId);
    public static WorldDef? FindWorldByIndex(int worldIdx) => WorldsByIndex.Value.GetValueOrDefault(worldIdx);
    public static ItemBoosterDef? FindItemBooster(uint itemId) => ItemBoostersById.Value.GetValueOrDefault(itemId);
    public static BlackMarketOffer? FindBlackMarketOffer(int offerId) => BlackMarketById.Value.GetValueOrDefault(offerId);
    public static ShopGood? FindShopGood(uint itemId) => ShopGoodsById.Value.GetValueOrDefault(itemId);
    public static RewardBoxDef? FindRewardBox(uint boxId) => RewardBoxesById.Value.GetValueOrDefault(boxId);
    public static bool IsShop(uint shopId, uint npcId) =>
        NolanShopIds.Contains(shopId) || npcId == NolanNpc;

    public static int ShopTierForRank(int rankPoint)
    {
        int tier = 0;
        for (int i = 0; i < ShopOpenRank.Length; i++)
            if (rankPoint >= ShopOpenRank[i]) tier = i;
        return tier;
    }

    public static BoosterEntry RollWeighted(BoosterEntry[] pool, Random rng)
    {
        int total = 0;
        foreach (var e in pool) total += Math.Max(0, e.Weight);
        if (total <= 0) return pool[0];
        int roll = rng.Next(total);
        int acc = 0;
        foreach (var e in pool)
        {
            acc += Math.Max(0, e.Weight);
            if (roll < acc) return e;
        }
        return pool[^1];
    }

    public static byte[] RollBlackMarket(Random rng)
    {
        var picked = new List<byte>(4);
        var usedCards = new HashSet<int>();
        int total = 0;
        foreach (var o in BlackMarketOffers) total += Math.Max(1, o.Weight);
        for (int attempt = 0; attempt < 200 && picked.Count < 4; attempt++)
        {
            int roll = rng.Next(total);
            int acc = 0;
            BlackMarketOffer chosen = BlackMarketOffers[0];
            foreach (var o in BlackMarketOffers)
            {
                acc += Math.Max(1, o.Weight);
                if (roll < acc) { chosen = o; break; }
            }
            if (usedCards.Add(chosen.CardIdx))
                picked.Add((byte)chosen.Id);
        }
        while (picked.Count < 4) picked.Add((byte)(picked.Count + 1));
        return picked.ToArray();
    }

    public static (uint ItemId, int Count) RollRewardBox(RewardBoxDef box, Random rng)
    {
        int total = 0;
        foreach (var e in box.Entries) total += Math.Max(1, e.Weight);
        int roll = rng.Next(total);
        int acc = 0;
        foreach (var e in box.Entries)
        {
            acc += Math.Max(1, e.Weight);
            if (roll < acc) return (e.ItemId, e.Count);
        }
        var last = box.Entries[^1];
        return (last.ItemId, last.Count);
    }

    public static int ComputeRankDelta(int myRank, int oppRank, bool won)
    {
        int baseDelta = 30;
        foreach (var (minPt, delta) in StandardRatings)
        {
            if (myRank >= minPt) { baseDelta = delta; break; }
        }
        int winAdd = 30, loseAdd = 30;
        foreach (var (minPt, w, l) in AdditionalWeights)
        {
            if (myRank >= minPt) { winAdd = w; loseAdd = l; break; }
        }
        int diffAdj = Math.Clamp((oppRank - myRank) / 100, -10, 10);
        if (won) return Math.Max(10, baseDelta + winAdd + diffAdj);
        // Official S2 protects low ranks from losing below 0.
        int loss = Math.Max(5, baseDelta - loseAdd - diffAdj);
        return -Math.Min(myRank, loss);
    }

    public static int PvpReinforceBonusPercent(int reinforceSum)
    {
        int bonus = 0;
        foreach (var (minSum, pct) in PvpReinforceBonuses)
            if (reinforceSum >= minSum) bonus = pct;
        return bonus;
    }

    public static MockOpponent BuildAiOpponent(int seed, int targetRank, int targetStar, int targetReinforce, string name)
    {
        var rng = new Random(seed);
        int star = Math.Clamp(targetStar, 1, 5);
        int rf = Math.Clamp(targetReinforce, 0, 10);
        var chosen = new HashSet<int>();
        var cards = new MockCard[5];
        var deck = Enumerable.Repeat(MockDeckSlot.Empty, 9).ToArray();
        int[] slots = [1, 3, 4, 5, 7];
        int totalGrade = 0, rfSum = 0;
        for (int i = 0; i < 5; i++)
        {
            int cidx;
            if (i == 0)
                cidx = rng.Next(0, 5); // 1 throne boss card
            else
            {
                do { cidx = rng.Next(5, 40); } while (!chosen.Add(cidx));
            }
            chosen.Add(cidx);
            uint traitMask = 0;
            for (int t = 0; t < star; t++) traitMask |= (1u << (t * 2 + (rng.Next(2))));
            cards[i] = new MockCard((sbyte)cidx, (sbyte)star, (sbyte)rf, 0, traitMask);
            deck[slots[i]] = new MockDeckSlot((short)i, 0);
            totalGrade += star;
            rfSum += rf;
        }
        return new MockOpponent(Math.Max(0, targetRank), name, cards, deck, totalGrade, rfSum);
    }

    public static SpawnUnit[] BuildSpawns(MockBattleBook book, WorldDef world, MockOpponent? opponent, out HashSet<uint> playerActors, out HashSet<uint> enemyActors)
    {
        var units = new List<SpawnUnit>();
        playerActors = new HashSet<uint>();
        enemyActors = new HashSet<uint>();
        int nextPlayerActor = 2001;
        int nextEnemyActor = 1001;

        // Team 0: player's attack deck (N1813[+0] must be PVF MonsterIndex for 0x140cc0f80 lookup!)
        for (int pos = 0; pos < 9; pos++)
        {
            int slot = book.AttackDeck[pos].CardSlotIdx;
            if (slot < 0 || slot >= book.Cards.Length) continue;
            var c = book.Cards[slot];
            if (c.IsEmpty) continue;
            var def = FindCard(c.CardIdx);
            if (def == null) continue;
            int actorId = nextPlayerActor++;
            playerActors.Add((uint)actorId);
            units.Add(new SpawnUnit(def.MonsterIndex, actorId, 0, 0, (sbyte)pos));
        }

        // Team 1: PVP opponent cards via N1813; Scenario/Ordeal enemies come from real PVF .map via N29 (ActorId 1001..).
        if (opponent != null)
        {
            for (int pos = 0; pos < 9; pos++)
            {
                int local = opponent.Deck[pos].CardSlotIdx;
                if (local < 0 || local >= opponent.Cards.Length) continue;
                var c = opponent.Cards[local];
                if (c.IsEmpty) continue;
                var def = FindCard(c.CardIdx);
                if (def == null) continue;
                int actorId = nextEnemyActor++;
                enemyActors.Add((uint)actorId);
                units.Add(new SpawnUnit(def.MonsterIndex, actorId, 1, 0, (sbyte)pos));
            }
        }
        else if (MapMonsters.TryGetValue(world.MapId, out var stageMobs) && stageMobs.Length > 0)
        {
            for (int i = 0; i < stageMobs.Length; i++)
                enemyActors.Add((uint)(nextEnemyActor + i));
        }
        else
        {
            int stageTier = world.Type == "scenario" ? Math.Clamp(world.Index / 4 + 1, 1, 5) : Math.Clamp((world.Index - 50) / 8 + 1, 1, 5);
            int rf = world.Type == "ordeal tower" ? Math.Clamp((world.Index - 50) / 4, 0, 10) : Math.Clamp(world.Index / 5, 0, 4);
            var ai = BuildAiOpponent(unchecked((int)world.DungeonId * 397 ^ 0x5A17), 0, stageTier, rf, "Stage");
            for (int pos = 0; pos < 9; pos++)
            {
                int local = ai.Deck[pos].CardSlotIdx;
                if (local < 0 || local >= ai.Cards.Length) continue;
                var c = ai.Cards[local];
                if (c.IsEmpty) continue;
                var def = FindCard(c.CardIdx);
                if (def == null) continue;
                int actorId = nextEnemyActor++;
                enemyActors.Add((uint)actorId);
                units.Add(new SpawnUnit(def.MonsterIndex, actorId, 1, 0, (sbyte)pos));
            }
        }
        return units.ToArray();
    }

    // ACK 1760 (0x6E0): 1B success flag + 18B payload (total 19B), verified against 0x140BEB340.
    public static byte[] BuildAck1760(int result, int cmdType, byte[]? cardIds = null, byte[]? vals = null)
    {
        var buf = new byte[19];
        buf[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(1, 4), result);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(5, 4), cmdType);
        for (int i = 0; i < 5; i++)
        {
            buf[9 + i] = cardIds != null && i < cardIds.Length ? cardIds[i] : (byte)0xC8;
            buf[14 + i] = vals != null && i < vals.Length ? vals[i] : (byte)0;
        }
        return buf;
    }

    // NOTI 1812 (0x714): Exact 1,897 bytes (0x769), verified byte-for-byte against 0x140BEB6E0.
    public static byte[] BuildNoti1812(MockBattleBook rawBook, long nowUtcSec, bool blackMarketRefreshEffect = false)
    {
        var b = rawBook.Normalized();
        var buf = new byte[0x769];
        int recoverRem = 0;
        if (b.ActionPoint < MaxActionPoint && b.LastRecoverUtcSec > 0)
        {
            long elapsed = Math.Max(0, nowUtcSec - b.LastRecoverUtcSec);
            long rem = ActionPointRecoverSeconds - (elapsed % ActionPointRecoverSeconds);
            recoverRem = (int)Math.Clamp(rem, 0, ActionPointRecoverSeconds);
        }
        // 0x140aef480 (© MonsterCoin) reads [g_MMB+0x3c0] = N1812[0x000];
        // 0x140cc0680 (⚡ ActionPoint) reads [g_MMB+0x3c4] = N1812[0x004].
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x000, 4), Math.Max(0, b.MonsterCoin));
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x004, 4), Math.Max(0, b.ActionPoint));
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x008, 4), b.TutorialMask);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x00C, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x010, 4), recoverRem);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x014, 4), b.PvpDailyCount);

        // 0x018..0x080: 21 * 5B story stages
        for (int i = 0; i < 21; i++)
        {
            int off = 0x018 + i * 5;
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(off, 4), i);
            buf[off + 4] = b.StoryCleared[i] ? (byte)1 : (byte)0;
        }

        // 0x081..0x6C0: 200 * 8B owned card slots
        for (int i = 0; i < MaxCards; i++)
        {
            int off = 0x081 + i * 8;
            var c = b.Cards[i];
            if (c.IsEmpty)
            {
                buf[off] = 0xFF;
                continue;
            }
            buf[off + 0] = unchecked((byte)c.CardIdx);
            buf[off + 1] = unchecked((byte)c.StarGrade);
            buf[off + 2] = unchecked((byte)c.ReinforceLv);
            buf[off + 3] = c.Locked;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 4, 4), c.TraitMask);
        }

        // 0x6C1..0x70B: 25 * 3B normal achievements [u16 progress, u8 claimed]
        for (int i = 0; i < 25; i++)
        {
            int off = 0x6C1 + i * 3;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off, 2), b.AchProgress[i]);
            buf[off + 2] = b.AchClaimed[i];
        }

        // 0x70C..0x713: RankPoint + OrdealToken
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x70C, 4), b.RankPoint);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x710, 4), b.OrdealToken);

        // 0x714..0x725: 6 * 3B daily achievements [u16 progress, u8 claimed]
        for (int i = 0; i < 6; i++)
        {
            int off = 0x714 + i * 3;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off, 2), b.DailyAchProgress[i]);
            buf[off + 2] = b.DailyAchClaimed[i];
        }

        // 0x726..0x75B: 2 decks (0=Attack, 1=Defense) * 9 slots * 3B [i16 cardSlotIdx, u8 flag]
        for (int i = 0; i < 9; i++)
        {
            int offA = 0x726 + i * 3;
            BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(offA, 2), b.AttackDeck[i].CardSlotIdx);
            buf[offA + 2] = b.AttackDeck[i].Flag;
            int offD = 0x726 + 27 + i * 3;
            BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(offD, 2), b.DefenseDeck[i].CardSlotIdx);
            buf[offD + 2] = b.DefenseDeck[i].Flag;
        }

        // 0x75C..0x763: Ordeal Tower floor (0..10) + 4 cleared bytes for current floor
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x75C, 4), b.OrdealFloor);
        for (int i = 0; i < 4; i++) buf[0x760 + i] = b.OrdealStageCleared[i];

        // 0x764..0x767: 4 Black Market offer IDs (0 = sold out per DNF.exe 0x14118c3ab);
        // 0x768: [g_MMB+0x2bf8] refresh flip animation trigger (1 only on cmd=13 refresh, 0 otherwise, per 0x140cc4fc0).
        for (int i = 0; i < 4; i++)
            buf[0x764 + i] = (b.BlackMarketBoughtMask & (1 << i)) != 0 ? (byte)0 : b.BlackMarketIds[i];
        buf[0x768] = blackMarketRefreshEffect ? (byte)1 : (byte)0;
        return buf;
    }

    // NOTI 1813 (0x715): 1B count + count * 18B spawn entries, verified against 0x140cbb9e0 + 0x140cc0f80 + 0x1436d8b10.
    public static byte[] BuildNoti1813(SpawnUnit[] units)
    {
        int count = Math.Min(255, units.Length);
        var buf = new byte[1 + count * 18];
        buf[0] = (byte)count;
        for (int i = 0; i < count; i++)
        {
            var u = units[i];
            int off = 1 + i * 18;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 0, 4), u.MonsterIndex);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(off + 4, 4), u.ActorId);
            buf[off + 8] = 0;
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(off + 9, 4), u.Team);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(off + 13, 4), u.ExtraParam);
            buf[off + 17] = unchecked((byte)u.GridPos);
        }
        return buf;
    }

    private static Encoding GbkEncoding => Encoding.GetEncoding(54936);

    public static void WriteFixedGbk(Span<byte> dst, string? text)
    {
        dst.Clear();
        if (string.IsNullOrEmpty(text)) return;
        GbkEncoding.GetEncoder().Convert(text.AsSpan(), dst, flush: true, out _, out _, out _);
    }

    public static string ReadFixedGbk(ReadOnlySpan<byte> src)
    {
        int nul = src.IndexOf((byte)0);
        var slice = nul >= 0 ? src.Slice(0, nul) : src;
        return slice.Length == 0 ? "" : GbkEncoding.GetString(slice);
    }

    private static void WriteOpponent85(Span<byte> dst, MockOpponent? opp)
    {
        dst.Clear();
        if (opp == null || opp.TotalGrade <= 0)
        {
            for (int i = 0; i < 5; i++) dst[0x12 + i * 8] = 0xFF;
            for (int i = 0; i < 9; i++) BinaryPrimitives.WriteInt16LittleEndian(dst.Slice(0x3A + i * 3, 2), -1);
            return;
        }
        dst[0x00] = (byte)Math.Clamp(opp.TotalGrade, 1, 127);
        WriteFixedGbk(dst.Slice(0x01, 16), opp.Name);
        dst[0x11] = 0;
        for (int i = 0; i < 5; i++)
        {
            int off = 0x12 + i * 8;
            var c = i < opp.Cards.Length ? opp.Cards[i] : MockCard.Empty;
            if (c.IsEmpty) { dst[off] = 0xFF; continue; }
            dst[off + 0] = unchecked((byte)c.CardIdx);
            dst[off + 1] = unchecked((byte)c.StarGrade);
            dst[off + 2] = unchecked((byte)c.ReinforceLv);
            dst[off + 3] = c.Locked;
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(off + 4, 4), c.TraitMask);
        }
        for (int i = 0; i < 9; i++)
        {
            int off = 0x3A + i * 3;
            var d = i < opp.Deck.Length ? opp.Deck[i] : MockDeckSlot.Empty;
            BinaryPrimitives.WriteInt16LittleEndian(dst.Slice(off, 2), d.CardSlotIdx);
            dst[off + 2] = d.Flag;
        }
    }

    // NOTI 1814 (0x716): 255 bytes = 3 * 85B normal PVP candidates, verified against 0x140cbb430.
    public static byte[] BuildNoti1814(MockOpponent[] candidates)
    {
        var buf = new byte[255];
        for (int i = 0; i < 3; i++)
            WriteOpponent85(buf.AsSpan(i * 85, 85), i < candidates.Length ? candidates[i] : null);
        return buf;
    }

    // NOTI 1815 (0x717): 85 bytes = 1 searched opponent, verified against 0x140cbb8b0.
    public static byte[] BuildNoti1815(MockOpponent? opponent)
    {
        var buf = new byte[85];
        WriteOpponent85(buf, opponent);
        return buf;
    }

    // NOTI 1816 (0x718): 92 bytes (0x5C) = Rank PVP matched opponent, verified against 0x140cbb590.
    public static byte[] BuildNoti1816(MockOpponent? opp, int matchState)
    {
        var buf = new byte[92];
        if (opp == null || matchState == 0)
        {
            for (int i = 0; i < 5; i++) buf[0x15 + i * 8] = 0xFF;
            for (int i = 0; i < 9; i++) BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(0x3D + i * 3, 2), -1);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x58, 4), 0);
            return buf;
        }
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x00, 4), opp.RankPoint);
        WriteFixedGbk(buf.AsSpan(0x04, 16), opp.Name);
        buf[0x14] = 0;
        for (int i = 0; i < 5; i++)
        {
            int off = 0x15 + i * 8;
            var c = i < opp.Cards.Length ? opp.Cards[i] : MockCard.Empty;
            if (c.IsEmpty) { buf[off] = 0xFF; continue; }
            buf[off + 0] = unchecked((byte)c.CardIdx);
            buf[off + 1] = unchecked((byte)c.StarGrade);
            buf[off + 2] = unchecked((byte)c.ReinforceLv);
            buf[off + 3] = c.Locked;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 4, 4), c.TraitMask);
        }
        for (int i = 0; i < 9; i++)
        {
            int off = 0x3D + i * 3;
            var d = i < opp.Deck.Length ? opp.Deck[i] : MockDeckSlot.Empty;
            BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(off, 2), d.CardSlotIdx);
            buf[off + 2] = d.Flag;
        }
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x58, 4), matchState);
        return buf;
    }

    // NOTI 1817 (0x719): 12 bytes = 3 * i32 stats/result popup, verified against 0x140cbb840 / 0x141197500.
    public static byte[] BuildNoti1817(int v0, int v1, int v2)
    {
        var buf = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), v0);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4, 4), v1);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8, 4), v2);
        return buf;
    }
}
