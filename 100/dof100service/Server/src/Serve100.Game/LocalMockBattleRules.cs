// C1760 rules adapted from DNF100CN-Perfect fe7b0a06, GameServer.MonsterMockBattle.cs.
// Changes to cards, shared inventory and currency are committed together by the account owner.
using System.Buffers.Binary;

namespace Serve100.Game;

public sealed record LocalMockBattlePlan(MockBattleBook Book, int Result, byte[] Ack,
    MockBattleBook? Display, uint Cost, (uint ItemId,int Count)[] Grants,
    MockOpponent[]? Candidates = null, MockOpponent? Opponent = null, int RankState = 0);

public static class LocalMockBattleRules
{
    private static MockBattleBook ApplyDeckAchievement(MockBattleBook book)
    {
        int totalGrade = book.AttackDeckTotalGrade();
        if (totalGrade >= 25 && book.AchProgress[13] < 1)
        {
            var prog = (ushort[])book.AchProgress.Clone();
            prog[13] = 1;
            return book with { AchProgress = prog };
        }
        return book;
    }

    public static MockBattleBook IncrementAch(MockBattleBook book, int idx, int delta, bool daily = false)
    {
        if (delta <= 0) return book;
        if (daily)
        {
            if (idx < 0 || idx >= 6) return book;
            int cap = MonsterMockBattleCN.DailyAchievements[idx].Count;
            ushort next = (ushort)Math.Min(cap, book.DailyAchProgress[idx] + delta);
            if (next == book.DailyAchProgress[idx]) return book;
            var arr = (ushort[])book.DailyAchProgress.Clone();
            arr[idx] = next;
            return book with { DailyAchProgress = arr };
        }
        else
        {
            if (idx < 0 || idx >= 25) return book;
            int cap = MonsterMockBattleCN.Achievements[idx].Count;
            ushort next = (ushort)Math.Min(cap, book.AchProgress[idx] + delta);
            if (next == book.AchProgress[idx]) return book;
            var arr = (ushort[])book.AchProgress.Clone();
            arr[idx] = next;
            return book with { AchProgress = arr };
        }
    }

    private static MockBattleBook RemoveSlotFromDecks(MockBattleBook book, int slot)
    {
        MockDeckSlot[]? atk = null, def = null;
        for (int i = 0; i < 9; i++)
        {
            if (book.AttackDeck[i].CardSlotIdx == slot)
            {
                atk ??= (MockDeckSlot[])book.AttackDeck.Clone();
                atk[i] = MockDeckSlot.Empty;
            }
            if (book.DefenseDeck[i].CardSlotIdx == slot)
            {
                def ??= (MockDeckSlot[])book.DefenseDeck.Clone();
                def[i] = MockDeckSlot.Empty;
            }
        }
        if (atk == null && def == null) return book;
        return book with { AttackDeck = atk ?? book.AttackDeck, DefenseDeck = def ?? book.DefenseDeck };
    }

    private static MockOpponent[] CollectPvpCandidates(IEnumerable<MockBattleBook> opponents, string selfAccount, MockBattleBook selfBook)
    {
        var real = new List<MockOpponent>();
        foreach (var opponent in opponents)
        {
            var snap = opponent.BuildDefenseSnapshot("冒险家");
            if (snap != null) real.Add(snap);
        }
        var picked = new List<MockOpponent>(3);
        foreach (var opp in real.OrderBy(o => Math.Abs(o.TotalGrade - Math.Max(5, selfBook.AttackDeckTotalGrade()))).Take(3))
            picked.Add(opp);
        int baseStar = Math.Clamp(Math.Max(1, selfBook.AttackDeckTotalGrade() / 5), 1, 5);
        string[] aiNames = ["布万加战队", "索德罗斯战队", "西岚战队"];
        for (int i = picked.Count; i < 3; i++)
        {
            int seed = HashCode.Combine(selfAccount, selfBook.Day, selfBook.Revision, i);
            picked.Add(MonsterMockBattleCN.BuildAiOpponent(
                seed,
                Math.Max(0, selfBook.RankPoint + (i - 1) * 150),
                Math.Clamp(baseStar + (i - 1), 1, 5),
                Math.Clamp(i * 2, 0, 10),
                aiNames[i]));
        }
        return picked.ToArray();
    }

    private static MockOpponent? FindOpponentByName(IEnumerable<MockBattleBook> opponents, string selfAccount, string query, MockBattleBook selfBook)
    {
        string trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        foreach (var opponent in opponents)
        {
            var mb = opponent;
            if (string.Equals(mb.DefenseOwnerName, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                var snap = mb.BuildDefenseSnapshot(trimmed);
                if (snap != null) return snap;
            }
        }
        // Deterministic sparring opponent when searching "AI" / "训练" in solo mode.
        if (trimmed.StartsWith("AI", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("训练", StringComparison.Ordinal))
        {
            int star = Math.Clamp(Math.Max(1, selfBook.AttackDeckTotalGrade() / 5), 1, 5);
            return MonsterMockBattleCN.BuildAiOpponent(trimmed.GetHashCode(StringComparison.OrdinalIgnoreCase), selfBook.RankPoint, star, 2, trimmed);
        }
        return null;
    }

    private static MockOpponent MatchRankOpponent(IEnumerable<MockBattleBook> opponents, string selfAccount, MockBattleBook selfBook)
    {
        MockOpponent? best = null;
        int bestDiff = int.MaxValue;
        foreach (var opponent in opponents)
        {
            var snap = opponent.BuildDefenseSnapshot("决斗家");
            if (snap == null) continue;
            int diff = Math.Abs(snap.RankPoint - selfBook.RankPoint);
            if (diff < bestDiff) { bestDiff = diff; best = snap; }
        }
        if (best != null) return best;
        int tierStar = Math.Clamp(1 + selfBook.RankPoint / 1000, 1, 5);
        int tierRf = Math.Clamp(selfBook.RankPoint / 600, 0, 10);
        int seed = HashCode.Combine(selfAccount, selfBook.RankWins, selfBook.RankLosses, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 5);
        return MonsterMockBattleCN.BuildAiOpponent(seed, Math.Max(0, selfBook.RankPoint + Random.Shared.Next(-80, 81)), tierStar, tierRf, "排位挑战者");
    }


    public static LocalMockBattlePlan Apply(MockBattleBook book, byte[] body,string account,string nameOfOwner,
        IEnumerable<MockBattleBook> opponents,Random rng)
    {
        if(body.Length!=65)throw new InvalidDataException("C1760 requires 65 bytes");
        int cmd=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(13));
        int p1=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(17));
        int p2=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(21));
        var payload=body[25..];
        int result=0,sendN1816State=0;
        byte[]? ackCardIds=null,ackVals=null;
        MockBattleBook? n1812BookOverride=null;
        MockOpponent[]? sendN1814=null;
        MockOpponent? sendN1815=null,sendN1816=null;
        bool sendN1812=true;
        uint costItem=0;
        List<(uint ItemId,int Count)> grants=[];
        switch (cmd)
        {
            case 0: // Coin Summon (1x=100 or 5x=450, deducts MockBattleBook.MonsterCoin shown at N1812[0x000])
            {
                int count = p1 is 1 or 5 ? p1 : 0;
                if (count == 0 || book.OwnedCardCount() + count > MonsterMockBattleCN.MaxCards)
                {
                    result = 2;
                    break;
                }
                int totalCost = count == 5 ? 450 : MonsterMockBattleCN.CardBuyCost;
                if (book.MonsterCoin < totalCost) { result = 3; break; }
                var cards = (MockCard[])book.Cards.Clone();
                var outIds = new byte[5];
                var outVals = new byte[5];
                Array.Fill(outIds, (byte)0xC8);
                for (int i = 0; i < count; i++)
                {
                    var rolled = MonsterMockBattleCN.RollWeighted(MonsterMockBattleCN.CoinBoosterPool, rng);
                    int emptySlot = Array.FindIndex(cards, c => c.IsEmpty);
                    if (emptySlot < 0) { result = 2; break; }
                    cards[emptySlot] = new MockCard((sbyte)rolled.CardIdx, (sbyte)rolled.StarGrade, 0, 0, 0);
                    // ACK 1760 outIds[i] 必须为新卡所在槽位号 (0..199)，而非卡牌种类索引 (0..39)。
                    outIds[i] = (byte)emptySlot;
                    outVals[i] = (byte)rolled.StarGrade;
                }
                if (result != 0) break;
                book = book with { MonsterCoin = book.MonsterCoin - totalCost, Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                book = IncrementAch(book, 5, count);
                book = IncrementAch(book, 6, count);
                ackCardIds = outIds;
                ackVals = outVals;
                break;
            }
            case 1: // Use Card Booster Item (490018567..490018571)
            {
                uint itemId = unchecked((uint)p1);
                var booster = MonsterMockBattleCN.FindItemBooster(itemId);
                if (booster == null || book.OwnedCardCount() >= MonsterMockBattleCN.MaxCards)
                {
                    result = 2;
                    break;
                }
                MonsterMockBattleCN.BoosterEntry chosen;
                if (booster.IsSelect)
                {
                    int idx = p2 - 1;
                    if (idx < 0 || idx >= booster.Entries.Length) { result = 4; break; }
                    chosen = booster.Entries[idx];
                }
                else
                {
                    chosen = MonsterMockBattleCN.RollWeighted(booster.Entries, rng);
                }
                costItem = itemId;
                var cards = (MockCard[])book.Cards.Clone();
                int emptySlot = Array.FindIndex(cards, c => c.IsEmpty);
                if (emptySlot < 0) { result = 2; break; }
                cards[emptySlot] = new MockCard((sbyte)chosen.CardIdx, (sbyte)chosen.StarGrade, 0, 0, 0);
                book = book with { Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                book = IncrementAch(book, 5, 1);
                book = IncrementAch(book, 6, 1);
                ackCardIds = [(byte)emptySlot];
                ackVals = [(byte)chosen.StarGrade];
                break;
            }
            case 2: // Sell / Dismiss Card
            {
                if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards) { result = 4; break; }
                var target = book.Cards[p1];
                if (target.IsEmpty || target.Locked != 0) { result = 5; break; }
                var def = MonsterMockBattleCN.FindCard(target.CardIdx);
                int sellCoins = def?.SellingPrice > 0 ? def.SellingPrice : 0;
                var cards = (MockCard[])book.Cards.Clone();
                cards[p1] = MockCard.Empty;
                book = RemoveSlotFromDecks(book with { MonsterCoin = Math.Min(9_999_999, book.MonsterCoin + sellCoins), Cards = cards, Revision = checked(book.Revision + 1) }, p1);
                break;
            }
            case 3: // Compose / Upgrade Star Grade
            {
                if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards || p2 < 0 || p2 >= MonsterMockBattleCN.MaxCards || p1 == p2)
                {
                    result = 4;
                    break;
                }
                var baseCard = book.Cards[p1];
                var matCard = book.Cards[p2];
                if (baseCard.IsEmpty || matCard.IsEmpty || matCard.Locked != 0 ||
                    baseCard.CardIdx != matCard.CardIdx || baseCard.StarGrade != matCard.StarGrade ||
                    baseCard.StarGrade is < 1 or >= 5)
                {
                    result = 5;
                    break;
                }
                int cost = MonsterMockBattleCN.ComposeCosts[baseCard.StarGrade - 1];
                if (book.MonsterCoin < cost) { result = 3; break; }
                var cards = (MockCard[])book.Cards.Clone();
                cards[p1] = baseCard with { StarGrade = (sbyte)(baseCard.StarGrade + 1) };
                cards[p2] = MockCard.Empty;
                book = RemoveSlotFromDecks(book with { MonsterCoin = book.MonsterCoin - cost, Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) }, p2);
                book = ApplyDeckAchievement(book);
                break;
            }
            case 4: // Lock / Unlock Card
            {
                if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards || book.Cards[p1].IsEmpty) { result = 4; break; }
                byte lockFlag = p2 != 0 ? (byte)1 : (byte)0;
                var cards = (MockCard[])book.Cards.Clone();
                cards[p1] = cards[p1] with { Locked = lockFlag };
                book = book with { Cards = cards, Revision = checked(book.Revision + 1) };
                break;
            }
            case 5: // Save Deck (0=Attack, 1=Defense)
            {
                if (p1 is not (0 or 1)) { result = 4; break; }
                var newDeck = Enumerable.Repeat(MockDeckSlot.Empty, 9).ToArray();
                var usedSlots = new HashSet<short>();
                var usedPositions = new HashSet<byte>();
                int count = 0;
                for (int i = 0; i < 5; i++)
                {
                    short slotIdx = BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(i * 4, 2));
                    byte gridPos = payload[i * 4 + 2];
                    byte flag = payload[i * 4 + 3];
                    if (slotIdx < 0) continue;
                    if (slotIdx >= MonsterMockBattleCN.MaxCards || book.Cards[slotIdx].IsEmpty ||
                        gridPos >= 9 || !usedSlots.Add(slotIdx) || !usedPositions.Add(gridPos))
                    {
                        result = 4;
                        break;
                    }
                    newDeck[gridPos] = new MockDeckSlot(slotIdx, flag);
                    count++;
                }
                if (result != 0) break;
                book = p1 == 0
                    ? book with { AttackDeck = newDeck, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) }
                    : book with { DefenseDeck = newDeck, DefenseOwnerName = nameOfOwner, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                book = ApplyDeckAchievement(book);
                break;
            }
            case 6: // Select Card Trait (p1=slot, p2=tier 1..5, payload[0]=choice 0|1)
            {
                byte choice = payload[0];
                if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards || book.Cards[p1].IsEmpty ||
                    p2 is < 1 or > 5 || choice > 1)
                {
                    result = 4;
                    break;
                }
                var card = book.Cards[p1];
                if (card.StarGrade < p2) { result = 5; break; }
                int bitBase = (p2 - 1) * 2;
                uint mask = card.TraitMask & ~(3u << bitBase);
                mask |= (1u << (bitBase + choice));
                var cards = (MockCard[])book.Cards.Clone();
                cards[p1] = card with { TraitMask = mask };
                book = book with { Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                break;
            }
            case 7: // Fetch / Refresh 3 Normal PVP Opponents
            {
                var candidates = CollectPvpCandidates(opponents, account, book);
                sendN1814 = candidates;
                sendN1812 = false;
                break;
            }
            case 8: // Search Friend / Player PVP Opponent by Name
            {
                string name = MonsterMockBattleCN.ReadFixedGbk(payload);
                var opp = FindOpponentByName(opponents, account, name, book);
                sendN1815 = opp;
                sendN1812 = false;
                break;
            }
            case 9: // Claim Achievement / Daily Achievement (p1=index, p2=0 normal | 1 daily)
            {
                if (p2 == 1)
                {
                    if (p1 < 0 || p1 >= 6) { result = 4; break; }
                    var def = MonsterMockBattleCN.DailyAchievements[p1];
                    if (book.DailyAchClaimed[p1] != 0 || book.DailyAchProgress[p1] < def.Count) { result = 5; break; }
                    grants.Add((def.RewardItem, def.RewardCount));
                    var claimed = (byte[])book.DailyAchClaimed.Clone();
                    claimed[p1] = 1;
                    int addToken = def.RewardItem == MonsterMockBattleCN.OrdealTokenItem ? def.RewardCount : 0;
                    int addCoins = def.RewardItem == MonsterMockBattleCN.MonsterCoin ? def.RewardCount : 0;
                    book = book with
                    {
                        DailyAchClaimed = claimed,
                        MonsterCoin = Math.Min(9_999_999, book.MonsterCoin + addCoins),
                        OrdealToken = checked(book.OrdealToken + addToken),
                        Revision = checked(book.Revision + 1)
                    };
                }
                else if (p2 == 0)
                {
                    // Collect either single target achievement or (when p1==20 and #20 itself isn't ready) all ready normal achievements.
                    var targets = new List<int>();
                    if (p1 >= 0 && p1 < 25 && book.AchClaimed[p1] == 0 && book.AchProgress[p1] >= MonsterMockBattleCN.Achievements[p1].Count)
                    {
                        targets.Add(p1);
                    }
                    else if (p1 == 20)
                    {
                        for (int i = 0; i < 25; i++)
                            if (book.AchClaimed[i] == 0 && book.AchProgress[i] >= MonsterMockBattleCN.Achievements[i].Count)
                                targets.Add(i);
                    }
                    if (targets.Count == 0) { result = 5; break; }
                    int addTokens = 0;
                    int addCoins = 0;
                    foreach (int idx in targets)
                    {
                        var def = MonsterMockBattleCN.Achievements[idx];
                        grants.Add((def.RewardItem,def.RewardCount));
                        if (def.RewardItem == MonsterMockBattleCN.OrdealTokenItem) addTokens += def.RewardCount;
                        if (def.RewardItem == MonsterMockBattleCN.MonsterCoin) addCoins += def.RewardCount;
                    }
                    var claimed = (byte[])book.AchClaimed.Clone();
                    foreach (int idx in targets) claimed[idx] = 1;
                    book = book with
                    {
                        AchClaimed = claimed,
                        MonsterCoin = Math.Min(9_999_999, book.MonsterCoin + addCoins),
                        OrdealToken = checked(book.OrdealToken + addTokens),
                        Revision = checked(book.Revision + 1)
                    };
                }
                else
                {
                    result = 4;
                }
                break;
            }
            case 10: // Rank PVP Match Start (p1=1) / Cancel (p1=0)
            {
                if (p1 is not (0 or 1)) { result = 4; break; }
                if (p1 == 1)
                {
                    var opp = MatchRankOpponent(opponents, account, book);
                    sendN1816 = opp;
                    sendN1816State = 1;
                }
                else
                {
                    sendN1816 = null;
                    sendN1816State = 0;
                }
                sendN1812 = false;
                break;
            }
            case 11: // Reinforce Card (p1=slot)
            {
                if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards) { result = 4; break; }
                var card = book.Cards[p1];
                if (card.IsEmpty || card.ReinforceLv is < 0 or >= 10) { result = 5; break; }
                var rfDef = MonsterMockBattleCN.ReinforceTable[card.ReinforceLv];
                var cardDef = MonsterMockBattleCN.FindCard(card.CardIdx);
                int coinCost = cardDef?.IsThrone == true ? rfDef.ThroneCost : rfDef.NormalCost;
                if (book.MonsterCoin < coinCost) { result = 3; break; }
                bool success = rng.Next(1_000_000) < rfDef.RatePerMillion;
                sbyte newLv = success ? (sbyte)(card.ReinforceLv + 1) : card.ReinforceLv;
                var cards = (MockCard[])book.Cards.Clone();
                cards[p1] = card with { ReinforceLv = newLv };
                book = book with { MonsterCoin = book.MonsterCoin - coinCost, Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                book = IncrementAch(book, 10, 1);
                book = IncrementAch(book, 11, 1);
                ackCardIds = [(byte)p1];
                ackVals = [success ? (byte)1 : (byte)0, (byte)newLv];
                break;
            }
            case 12: // Buy Black Market Offer (p1=bmSlot 0..3)
            {
                if (p1 is < 0 or >= 4 || (book.BlackMarketBoughtMask & (1 << p1)) != 0 ||
                    book.OwnedCardCount() >= MonsterMockBattleCN.MaxCards)
                {
                    result = 5;
                    break;
                }
                int offerId = book.BlackMarketIds[p1];
                var offer = MonsterMockBattleCN.FindBlackMarketOffer(offerId);
                if (offer == null || book.OrdealToken < offer.Cost) { result = 3; break; }
                var cards = (MockCard[])book.Cards.Clone();
                int emptySlot = Array.FindIndex(cards, c => c.IsEmpty);
                if (emptySlot < 0) { result = 2; break; }
                cards[emptySlot] = new MockCard((sbyte)offer.CardIdx, (sbyte)offer.StarGrade, 0, 0, 0);
                book = book with
                {
                    Cards = cards,
                    OrdealToken = book.OrdealToken - offer.Cost,
                    BlackMarketBoughtMask = (byte)(book.BlackMarketBoughtMask | (1 << p1)),
                    Revision = checked(book.Revision + 1)
                };
                ackCardIds = [(byte)emptySlot];
                ackVals = [(byte)offer.StarGrade];
                break;
            }
            case 13: // Refresh Black Market (costs 500 OrdealToken)
            {
                if (book.OrdealToken < MonsterMockBattleCN.BlackMarketRefreshCost) { result = 3; break; }
                book = book with
                {
                    OrdealToken = book.OrdealToken - MonsterMockBattleCN.BlackMarketRefreshCost,
                    BlackMarketIds = MonsterMockBattleCN.RollBlackMarket(rng),
                    BlackMarketBoughtMask = 0,
                    Revision = checked(book.Revision + 1)
                };
                break;
            }
            case 14: // Open / Sync State (N1817 仅在有未读离线防守战绩时下发，避免弹出全 0 上次战斗结果空窗)
            {
                // 新玩家首次打开谋略战：本次 N1812 保留 bit1=0 让其体验一次 Null_0 引导，
                // 同时库内落盘 bit1=1，确保即使按 ESC 跳过、重登也不再复弹。
                if ((book.TutorialMask & 2) == 0)
                {
                    n1812BookOverride = book;
                    book = book with { TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                }
                break;
            }
            default:
                result = 4;
                break;
        }


        return new(book,result,MonsterMockBattleCN.BuildAck1760(result,cmd,ackCardIds,ackVals),
            sendN1812?n1812BookOverride??book:null,costItem,grants.ToArray(),sendN1814,sendN1815??sendN1816,sendN1816State);
    }
}
