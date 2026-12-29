namespace Citris60.Server;

/// <summary>
/// 每日免费复活币领取资格判定与发放（对应 C++ data/free_coin_store.cpp）。
/// dailyLimit 为当日免费复活币上限：默认 1（原版）；活动 4「复活币每日赠送」开启时取 EventEffects.FreeCoinDailyLimit（默认 3），
/// 与原版规则一致——当日首次领取时一次性补足到上限（0→3 / 1→2 / 2→1 / ≥3 不可领）。
/// </summary>
public sealed partial class CharacterStore
{
    public bool FreeRevivalCoinEligible(long accountId, long characterId, long day, out bool eligible)
        => FreeRevivalCoinEligible(accountId, characterId, day, 1, out eligible);

    public bool FreeRevivalCoinEligible(long accountId, long characterId, long day, int dailyLimit, out bool eligible)
    {
        eligible = false;
        if (accountId <= 0 || characterId <= 0 || day < 0 || dailyLimit < 1 || dailyLimit > 10)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var query = Prepare(
                "SELECT revival_coins<?4 AND free_coin_day<?3 FROM characters " +
                "WHERE account_id=?1 AND character_id=?2;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, accountId);
            query.BindInt64(2, characterId);
            query.BindInt64(3, day);
            query.BindInt(4, dailyLimit);
            if (!query.StepRow())
                return false;

            eligible = query.ColInt(0) != 0;
            return true;
        }
    }

    public bool ClaimFreeRevivalCoin(long accountId, long characterId, long day, out bool granted)
        => ClaimFreeRevivalCoin(accountId, characterId, day, 1, out granted);

    public bool ClaimFreeRevivalCoin(long accountId, long characterId, long day, int dailyLimit, out bool granted)
    {
        granted = false;
        if (accountId <= 0 || characterId <= 0 || day < 0 || dailyLimit < 1 || dailyLimit > 10)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var update = Prepare(
                "UPDATE characters SET revival_coins=?4,free_coin_day=?3,updated_at=CURRENT_TIMESTAMP " +
                "WHERE account_id=?1 AND character_id=?2 AND revival_coins<?4 AND free_coin_day<?3;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, accountId);
            update.BindInt64(2, characterId);
            update.BindInt64(3, day);
            update.BindInt(4, dailyLimit);
            if (!update.StepDone())
                return false;

            granted = Changes() == 1;
            return true;
        }
    }
}