using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// Current client: N1850=21B, N1851=529B (6+6+32), N1852=28B.
public sealed partial class GameServer
{
    private bool BattlePassOpen(){var snapshot=Activities.Read();var e=snapshot.Events.FirstOrDefault(e=>e.Id==2520);var now=DateTimeOffset.UtcNow;return snapshot.MasterEnabled&&e!=null&&e.Enabled&&(e.StartUtc==null||now>=e.StartUtc)&&(e.EndUtc==null||now<e.EndUtc);}
    private bool SaveBattlePass(GameSession s,CharStore.BattlePassState state,IReadOnlyList<(int Item,int Count)> grants=null,int consumeSlot=-1,int ceraCost=0){var saved=_store.SaveBattlePass(s.Selected,state,grants,consumeSlot,ceraCost);if(saved==null)return false;ApplyTicketRow(s,saved);return true;}

    private static bool ActivateBattlePass(CharStore.BattlePassState st,bool deluxe){
        if(deluxe?st.LuxuryPurchased:st.Premium)return false;
        st.Premium=true;
        if(deluxe){st.LuxuryPurchased=true;if(st.Level<50){st.Level=50;st.Experience=0;}}
        return true;
    }
    // Recover previously purchased, unused contracts using the same atomic
    // consumption as manual activation. Never charge a second purchase.
    private bool RecoverBattlePassContract(GameSession s,CharStore.BattlePassState st){
        var cat=BattlePassCatalog.Value;
        var item=CharStore.GetInventory(s.Selected).Where(i=>i.Count>0&&(!st.LuxuryPurchased&&i.ItemId==cat.Package||!st.Premium&&i.ItemId==cat.Certificate)).OrderByDescending(i=>i.ItemId==cat.Package).ThenBy(i=>i.Slot).FirstOrDefault();
        if(item.Count<=0)return false;
        var previous=(st.Premium,st.LuxuryPurchased,st.Level,st.Experience);
        if(!ActivateBattlePass(st,item.ItemId==cat.Package))return false;
        if(!SaveBattlePass(s,st,consumeSlot:item.Slot)){(st.Premium,st.LuxuryPurchased,st.Level,st.Experience)=previous;_log.Write("DIAG battlepass contract recovery deferred: concurrent state change");return false;}
        return true;
    }
    private async Task<bool> HandleBattlePassPurchaseAsync(Stream stream,GameSession s,byte[] body,uint commodity,int quantity,CashShopCatalog.Offer offer){
        var cat=BattlePassCatalog.Value;
        if(offer.Item!=cat.Certificate&&offer.Item!=cat.Package)return false;
        var st=_store.GetBattlePass(s.Account??"");
        bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&BattlePassOpen()&&body.Length==19&&quantity==1&&offer.Count==1&&offer.Cera>0&&offer.Cera<=int.MaxValue;
        if(valid){BattlePassRefresh(st);valid=ActivateBattlePass(st,offer.Item==cat.Package);}
        if(!valid||!SaveBattlePass(s,st,ceraCost:(int)offer.Cera)){
            _log.Write($"DIAG battlepass-reject char={s.Selected?.Id} commodity={commodity} phase={s.Phase} open={BattlePassOpen()} eligible={valid} premium={st.Premium} deluxe={st.LuxuryPurchased}");
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,commodity),"battlepass-purchase-rejected64");
            await SendAsync(stream,s,0,53,Wallet53(s,s.Selected==null?0:_store.GetCera(s.Selected)),"battlepass-wallet53");return true;
        }
        await SendAsync(stream,s,1,64,Packets.CashShopPurchased(commodity,0,0),"battlepass-purchased64");
        await SendAsync(stream,s,0,53,Wallet53(s,_store.GetCera(s.Selected)),"battlepass-wallet53");
        await SendBattlePassProjectionAsync(stream,s,st);
        _log.Write($"DIAG battlepass-purchase account={s.Account} commodity={commodity} premium={st.Premium} deluxe={st.LuxuryPurchased} level={st.Level}");return true;
    }

    // S100 的任务日界线：UTC+2（unix+7200）/86400；周 = 日 - 日%7。
    private static long BattlePassDay(long unixSeconds) => (unixSeconds + 7200) / 86400;
    private static long BattlePassDayNow() => BattlePassDay(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static long BattlePassWeek(long day) => day - ((day+3)%7+7)%7;

    // ---- 包体 ----

    private static byte[] BattlePassPassBody(CharStore.BattlePassState st)
    {
        var body = new byte[21];
        body[0] = (byte)(st.Premium ? 1 : 0);
        BitConverter.GetBytes((uint)st.Level).CopyTo(body, 4);
        BitConverter.GetBytes((uint)st.Experience).CopyTo(body, 8);
        return body;
    }

    private static byte[] BattlePassMissionsBody(CharStore.BattlePassState st)
    {
        var body = new byte[529];
        int off = 0;
        foreach (var row in st.Daily.Concat(st.Weekly).Concat(st.Seasonal))
        {
            BitConverter.GetBytes((ushort)row.Id).CopyTo(body, off);
            BitConverter.GetBytes((uint)row.Count).CopyTo(body, off + 4);
            body[off + 8] = (byte)(row.Ready ? 1 : 0);
            body[off + 9] = (byte)(row.Claimed ? 1 : 0);
            off += 12;
        }
        body[528]=(byte)(st.Weekly.Count(r=>r.Claimed)>=BattlePassCatalog.Value.WeeklyClaimLimit?1:0);
        return body;
    }

    private static byte[] BattlePassRewardsBody(CharStore.BattlePassState st)
        => (byte[])st.Claimed.Clone();

    private async Task SendBattlePassProjectionAsync(Stream stream, GameSession s, CharStore.BattlePassState st)
    {
        await SendAsync(stream, s, 0, 1850, BattlePassPassBody(st), "battlepass-pass1850");
        await SendAsync(stream, s, 0, 1851, BattlePassMissionsBody(st), "battlepass-missions1851");
        await SendAsync(stream, s, 0, 1852, BattlePassRewardsBody(st), "battlepass-rewards1852");
    }

    // ---- 轮换 ----
    // 首次：锚点 = 本周起始日；日常 = 当天组，每周 = 本周组（第 0 组），赛季 = 固定 32 个。
    // 之后：天变了换日常组，周变了换每周组；赛季组不变。
    // 同一天/同一周内，已有进度原样保留。
    private static List<CharStore.BattlePassMissionRow> BattlePassRows(int[] ids)
        => ids.Select(id => new CharStore.BattlePassMissionRow { Id = id }).ToList();

    private static void BattlePassRefresh(CharStore.BattlePassState st)
    {
        var cat = BattlePassCatalog.Value;
        long nowDay = BattlePassDayNow();
        long week = BattlePassWeek(nowDay);
        if (st.AnchorDay < 0)
        {
            st.AnchorDay = week;
            st.Day = nowDay;
            st.Week = week;
            st.Daily = BattlePassRows(cat.Daily[(int)((nowDay - week) % cat.Daily.Length)]);
            st.Weekly = BattlePassRows(cat.Weekly[0]);
            st.Seasonal = BattlePassRows(cat.Seasonal);
            return;
        }
        if (st.Day != nowDay)
        {
            long di = (nowDay - st.AnchorDay) % cat.Daily.Length;
            if (di < 0) di += cat.Daily.Length;
            st.Daily = BattlePassRows(cat.Daily[(int)di]);
            st.Day = nowDay;
        }
        if (st.Week != week)
        {
            long wi = ((week - st.AnchorDay) / 7) % cat.Weekly.Length;
            if (wi < 0) wi += cat.Weekly.Length;
            st.Weekly = BattlePassRows(cat.Weekly[(int)wi]);
            st.Week = week;
        }
        if (st.Seasonal.Count == 0) st.Seasonal = BattlePassRows(cat.Seasonal);
    }

    // ---- 进度事实 ----
    // 与 S100 的 Apply 相同：未领取的行，事实类型 == 任务类型，
    // 且（任务参数 == -1 或 事实参数 == 任务参数）时累加，封顶 Required。
    private static bool BattlePassApplyFact(CharStore.BattlePassState st, int type, int count, int param = -1)
    {
        bool changed = false;
        foreach (var row in st.Daily.Concat(st.Weekly).Concat(st.Seasonal))
        {
            if (row.Claimed) continue;
            var m = BattlePassCatalog.MissionById(row.Id);
            if (m == null || m.Type != type) continue;
            if (m.Param != -1 && param != m.Param) continue;
            int next = Math.Min(m.Required, row.Count + count);
            if (next == row.Count) continue;
            row.Count = next;
            row.Ready = next >= m.Required;
            changed = true;
        }
        return changed;
    }

    // ---- 经验/升级 ----
    // 与 S100 的 GainExperience 相同：经验攒够当前等级所需就升一级并扣掉，
    // 直到不够或到 100 级。Exp 表是“离开该等级所需经验”，100 级为 0。
    private static void BattlePassGainExperience(CharStore.BattlePassState st, int earned)
    {
        long exp = (long)st.Experience + earned;
        int level = st.Level;
        while (level < 100 && exp >= BattlePassCatalog.ExpForLevel(level))
        {
            exp -= BattlePassCatalog.ExpForLevel(level);
            level++;
        }
        st.Level = level;
        st.Experience = (int)exp;
    }

    // ---- 发布：进城时发 1850/1851/1852 ----
    // 在 TownBurstAsync 末尾（Phase 已置 Town）调用。
    // 首次进城初始化轮换；每天首次进城记一次登录事实（type 30，周常任务 23）。
    private async Task PublishBattlePassAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s)||!BattlePassOpen()) return;
        var st = _store.GetBattlePass(s.Account);
        if(st.Claimed==null||st.Claimed.Length!=28)throw new InvalidDataException("Battle Pass claim bitmap is invalid; progress was preserved");
        BattlePassRefresh(st);
        bool recovered=RecoverBattlePassContract(s,st);
        long nowDay = BattlePassDayNow();
        if (st.LastLoginDay != nowDay)
        {
            BattlePassApplyFact(st, 30, 1);
            st.LastLoginDay = nowDay;
            _log.Write($"DIAG battlepass-login account={s.Account} char={s.Selected.Id} day={nowDay} level={st.Level} exp={st.Experience}");
        }
        if(!SaveBattlePass(s,st))return;
        if (st.Daily.Count != 6 || st.Weekly.Count != 6 || st.Seasonal.Count != 32)
        {
            _log.Write($"DIAG battlepass-rows-bad account={s.Account} daily={st.Daily.Count} weekly={st.Weekly.Count} seasonal={st.Seasonal.Count}");
            return;
        }
        if(recovered)await SendItemMain13Async(stream,s);
        await SendBattlePassProjectionAsync(stream, s, st);
        await SendAsync(stream,s,0,1863,PassCommunityView(st,nowDay),"pass-community-login");
        _log.Write($"DIAG battlepass-publish account={s.Account} char={s.Selected.Id} level={st.Level} exp={st.Experience} premium={st.Premium}");
    }

    // ---- C2S 1767 任务请求 ----
    private async Task HandleBattlePassMissionAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.Phase != "Town" || !CurrentPlayer(s)||!BattlePassOpen())
        {
            _log.Write($"DIAG battlepass-mission-reject phase={s.Phase} account={s.Account ?? "-"} body={body.Length}");
            return;
        }
        // 体 29 = 13 字节前缀 + 16 字节；前缀 S100 也不解析，原样跳过，只记 DIAG。
        if (body.Length != 29)
        {
            _log.Write($"DIAG battlepass-mission-badbody account={s.Account} len={body.Length} hex={Convert.ToHexString(body)}");
            return;
        }
        byte[] payload = body.AsSpan(13, 16).ToArray();
        byte mode = payload[0];
        ushort missionId = BitConverter.ToUInt16(payload, 1);
        int fieldA = BitConverter.ToInt32(payload, 3);
        int fieldB = BitConverter.ToInt32(payload, 7);
        bool tailZero = payload.AsSpan(11, 5).ToArray().All(b => b == 0);
        _log.Write($"DIAG battlepass-mission1767 account={s.Account} mode={mode} id={missionId} a={fieldA} b={fieldB} tailZero={tailZero} prefix={Convert.ToHexString(body.AsSpan(0, 13))}");
        if (!tailZero) return;
        var st = _store.GetBattlePass(s.Account);
        BattlePassRefresh(st);
        if (mode == 0)
        {
            // 访问：[3..6] 是次数（须 >0），[7..10] 须为 0。
            // S100 的 VisitShop：只接受任务 2（访问商城，type 11，Required 1，Param -1）。
            var m = BattlePassCatalog.MissionById(missionId);
            if (missionId == 0 || fieldA <= 0 || fieldB != 0 || m == null || m.Type != 11 || m.Required != 1 || m.Param != -1)
            {
                _log.Write($"DIAG battlepass-visit-unsupported account={s.Account} id={missionId}");
                return;
            }
            BattlePassApplyFact(st, 11, 1);
            if(!SaveBattlePass(s,st))return;
            var ack = new byte[17];
            ack[0] = 1;
            payload.CopyTo(ack, 1);
            await SendAsync(stream, s, 1, 1767, ack, "battlepass-ack1767");
            await SendBattlePassProjectionAsync(stream, s, st);
            _log.Write($"DIAG battlepass-visit account={s.Account} id={missionId} level={st.Level} exp={st.Experience}");
            return;
        }
        if (mode != 1) return;
        // 领取：[3..6] 是类别（0 日常/1 每周/2 赛季），[7..10] 是序号。
        int category = fieldA;
        int index = fieldB;
        if (category < 0 || category > 2 || index < 0 || index >= (category == 2 ? 32 : 6)) return;
        List<CharStore.BattlePassMissionRow> rows = category == 0 ? st.Daily : category == 1 ? st.Weekly : st.Seasonal;
        int pos = rows.FindIndex(r => r.Id == missionId);
        if (pos < 0)
        {
            _log.Write($"DIAG battlepass-claim-notinperiod account={s.Account} id={missionId} cat={category}");
            return;
        }
        var row = rows[pos];
        var mission = BattlePassCatalog.MissionById(missionId);
        if (mission == null) return;
        if (row.Claimed)
        {
            _log.Write($"DIAG battlepass-claim-already account={s.Account} id={missionId} cat={category}");
            return;
        }
        if (row.Count < mission.Required)
        {
            _log.Write($"DIAG battlepass-claim-incomplete account={s.Account} id={missionId} cat={category} count={row.Count} required={mission.Required}");
            return;
        }
        if (category == 1 && rows.Count(r => r.Claimed) >= BattlePassCatalog.Value.WeeklyClaimLimit)
        {
            _log.Write($"DIAG battlepass-claim-weeklylimit account={s.Account} id={missionId} limit={BattlePassCatalog.Value.WeeklyClaimLimit}");
            return;
        }
        row.Claimed = true;
        BattlePassGainExperience(st, checked(mission.Exp*(category==0&&st.Premium?BattlePassCatalog.Value.GoldenRatio:1)));
        // 领日常/每周任务后，赛季累计任务（type 36，param=类别）也涨 1。
        if (category < 2) BattlePassApplyFact(st, 36, 1, category);
        if(!SaveBattlePass(s,st))return;
        var ack2 = new byte[17];
        ack2[0] = 1;
        payload.CopyTo(ack2, 1);
        await SendAsync(stream, s, 1, 1767, ack2, "battlepass-ack1767");
        await SendBattlePassProjectionAsync(stream, s, st);
        _log.Write($"DIAG battlepass-claim account={s.Account} id={missionId} cat={category} exp={mission.Exp} level={st.Level} totalExp={st.Experience}");
    }

    // ---- C2S 1768 奖励请求 ----
    private async Task HandleBattlePassRewardAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.Phase != "Town" || !CurrentPlayer(s)||!BattlePassOpen())
        {
            _log.Write($"DIAG battlepass-reward-reject phase={s.Phase} account={s.Account ?? "-"} body={body.Length}");
            return;
        }
        // 体 19 = 13 字节前缀 + 6 字节。
        if (body.Length != 19)
        {
            _log.Write($"DIAG battlepass-reward-badbody account={s.Account} len={body.Length} hex={Convert.ToHexString(body)}");
            return;
        }
        byte[] payload = body.AsSpan(13, 6).ToArray();
        byte mode = payload[0];
        byte track = payload[1];
        int level = BitConverter.ToInt32(payload, 2);
        _log.Write($"DIAG battlepass-reward1768 account={s.Account} mode={mode} track={track} level={level}");
        var st = _store.GetBattlePass(s.Account);
        BattlePassRefresh(st);
        if(mode==2){
            if(st.Level!=100||st.Experience<10000||track>1){await SendAsync(stream,s,1,1768,Packets.Fail(20),"battlepass-max-locked");return;}
            st.Experience-=10000;if(!SaveBattlePass(s,st,new[]{(490710351,1)})){await SendAsync(stream,s,1,1768,Packets.Fail(20),"battlepass-max-full");return;}
            await SendAsync(stream,s,1,1768,new byte[]{1},"battlepass-max-reward");await SendItemMain13Async(stream,s);await SendBattlePassProjectionAsync(stream,s,st);return;
        }
        // S100 的 Claim 校验：mode 2 未开放；mode>1、track>1、等级超范围、
        // 付费 track 要求 Premium、一键领取要求等级 == 当前等级且 track 匹配，均拒绝。
        if (mode == 2 || mode > 1 || track > 1 || level < 1 || level > st.Level
            || (track == 1 && !st.Premium)
            || (mode == 1 && (level != st.Level || track != (st.Premium ? 1 : 0))))
        {
            _log.Write($"DIAG battlepass-reward-locked account={s.Account} mode={mode} track={track} level={level} curLevel={st.Level} premium={st.Premium}");
            return;
        }
        // 收集待领奖励：mode 0 只领指定等级+指定 track；mode 1 领 1..level 全部未领的。
        var rewards = new List<(int Item, int Count)>();
        var claimed = (byte[])st.Claimed.Clone();
        int maxTrack = mode == 0 ? track : (st.Premium ? 1 : 0);
        for (int lv = mode == 0 ? level : 1; lv <= level; lv++)
        {
            for (int tr = 0; tr <= maxTrack; tr++)
            {
                if (mode == 0 && tr != track) continue;
                int byteIdx = tr * 14 + (lv - 1) / 8;
                int bit = 1 << ((lv - 1) % 8);
                if ((claimed[byteIdx] & bit) != 0) continue;
                var rs = BattlePassCatalog.RewardsForLevel(lv).Where(r => r.Track == tr).ToArray();
                if (rs.Length == 0) continue;
                foreach (var r in rs) rewards.Add((r.Item, r.Count));
                claimed[byteIdx] |= (byte)bit;
            }
        }
        if (rewards.Count == 0)
        {await SendAsync(stream,s,1,1768,new byte[]{1},"battlepass-reward-replay1768");await SendBattlePassProjectionAsync(stream,s,st);
            _log.Write($"DIAG battlepass-reward-claimed account={s.Account} mode={mode} track={track} level={level}");
            return;
        }
        st.Claimed=claimed;
        if(!SaveBattlePass(s,st,rewards)){await SendAsync(stream,s,1,1768,Packets.Fail(20),"battlepass-full1768");return;}
        await SendAsync(stream,s,1,1768,new byte[]{1},"battlepass-ack1768");
        await SendItemMain13Async(stream,s);
        await SendBattlePassProjectionAsync(stream, s, st);
        _log.Write($"DIAG battlepass-reward-granted account={s.Account} char={s.Selected.Id} mode={mode} track={track} level={level} items=[{string.Join(",", rewards.Select(r => r.Item + "x" + r.Count))}]");
    }

    // ---- C2S 1772 社区请求 ----
    private async Task HandleBattlePassCommunityAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.Phase != "Town" || !CurrentPlayer(s)||!BattlePassOpen())
        {
            _log.Write($"DIAG battlepass-community-reject phase={s.Phase} account={s.Account ?? "-"} body={body.Length}");
            return;
        }
        // 体 15 = 13 字节前缀 + 2 字节。
        if (body.Length != 15)
        {
            await SendAsync(stream,s,1,1772,Packets.Fail(20),"pass-community-invalid-length");
            return;
        }
        await ApplyPassCommunityAsync(stream,s,body[13],body[14]);
    }

    // ---- 进度事实（op39/op46/op34 钩子）----
    // 只更新战令状态并保存；人在城镇时立刻把最新状态发过去，
    // 在本里时不发（回城进 TownBurstAsync 的 Publish 时再发）。
    // type：0 通关，1 杀怪，13 完成任务（v1 只接这三条；其余类型见报告）。
    // V34 chn_battlepass.etc and ui.chn.str. One settlement may advance
    // several periods. Save all matching rows once before notifying the client.
    // C46 carries score points. V34 etc/ranksysteminfo.etc [rank grade]
    // starts with 99, 90, 80 (SSS, SS, S), followed by 60, 50, 30, 20, 10.
    private static bool IsClearRankS(byte points) => points is >=80 and <=100;

    private async Task BattlePassClearAsync(Stream stream, GameSession s, byte rank)
    {
        if (!CurrentPlayer(s) || !BattlePassOpen() || !s.SettlementPublished) return;
        var state=_store.GetBattlePass(s.Account);
        BattlePassRefresh(state);
        uint id=s.DungeonId;
        bool changed=false;
        if(Packets.SeasonRecommended(s.Selected,id))changed|=BattlePassApplyFact(state,0,1);
        if(IsClearRankS(rank))changed|=BattlePassApplyFact(state,6,1);
        if(id is 100000151 or 100002511 or 100002512)changed|=BattlePassApplyFact(state,8,1,95);
        if(Packets.IsStorm(id))changed|=BattlePassApplyFact(state,8,1,93);
        if(id is >=100000176 and <=100000181)changed|=BattlePassApplyFact(state,52,1);
        if(Festival.IsOther(id))changed|=BattlePassApplyFact(state,69,1);
        if(!changed || !SaveBattlePass(s,state))return;
        await SendAsync(stream,s,0,1851,BattlePassMissionsBody(state),"battlepass-clear1851");
        _log.Write($"DIAG battlepass-clear char={s.Selected.Id} dungeon={id} weekly={string.Join(",",state.Weekly.Select(m=>$"{m.Id}:{m.Count}"))}");
    }

    private async Task BattlePassFactAsync(Stream stream, GameSession s, int type, int count, int param = -1)
    {
        if (!CurrentPlayer(s)||!BattlePassOpen()||count<=0) return;
        var st = _store.GetBattlePass(s.Account);
        BattlePassRefresh(st);
        if (!BattlePassApplyFact(st, type, count, param)) return;
        if(!SaveBattlePass(s,st))return;
        _log.Write($"DIAG battlepass-fact account={s.Account} type={type} count={count} param={param} level={st.Level} exp={st.Experience}");
        if (s.Phase == "Town" && s.Selected != null)
            await SendBattlePassProjectionAsync(stream, s, st);
    }
    private async Task<bool> HandleBattlePassContractAsync(Stream stream,GameSession s,byte[] body){
        if(body.Length!=19||BitConverter.ToUInt32(body,7)!=44)return false;
        ushort slot=BitConverter.ToUInt16(body,0);var item=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot);
        var cat=BattlePassCatalog.Value;if(item.ItemId!=cat.Certificate&&item.ItemId!=cat.Package)return false;
        bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&BattlePassOpen()&&body[2]==0&&BitConverter.ToUInt32(body,3)==0&&BitConverter.ToUInt32(body,11)==0&&BitConverter.ToUInt32(body,15)==0;
        if(!valid){await SendTicket507FailAsync(stream,s,slot,44);return true;}
        var st=_store.GetBattlePass(s.Account);BattlePassRefresh(st);
        bool deluxe=item.ItemId==cat.Package;
        if(!ActivateBattlePass(st,deluxe)){await SendTicket507FailAsync(stream,s,slot,44);return true;}
        if(!SaveBattlePass(s,st,consumeSlot:slot)){await SendTicket507FailAsync(stream,s,slot,44);return true;}
        var ack=new byte[8];ack[0]=1;BitConverter.GetBytes(slot).CopyTo(ack,1);BitConverter.GetBytes(44u).CopyTo(ack,4);await SendAsync(stream,s,1,507,ack,"battlepass-activation507");await SendItemMain13Async(stream,s);await SendBattlePassProjectionAsync(stream,s,st);return true;
    }

}
