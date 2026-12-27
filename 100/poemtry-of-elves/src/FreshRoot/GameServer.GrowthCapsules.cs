using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using static FreshRoot.GrowthCapsules;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task RefreshTrainingBalancesAsync(Stream stream, GameSession s)
    {
        var ledger = _store.AdventureSnapshot(s.Account);
        await PublishAdventureTeamAsync(stream,s,ledger,false);
        foreach (var peer in _online.Values.Where(p => p != s && p.Account == s.Account &&
            p.Phase == "Town" && CurrentPlayer(p)).Distinct().ToArray())
        {
            try { await PublishAdventureTeamAsync(peer.Stream, peer, ledger, false); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
    }

    // Handle by actual slot before either generic potion path. A failed grant must not
    // fall through to the ordinary use handler, which only decrements the stack.
    private async Task<bool> TryUseCapsuleAsync(Stream stream, GameSession s, ushort op, byte[] body,
        ushort slot, uint action, long item)
    {
        var rule = GrowthCapsules.Lookup(item);
        bool expedition = AeternaCN.Capsule(item) > 0;
        if (rule == null && !expedition && item is not (10317076 or 490014596)) return false;
        async Task<bool> Denied(string hint = "")
        {
            if (op == 507) await SendTicket507FailAsync(stream,s,slot,action);
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"capsule-denied44");
            if (hint.Length > 0) await ActivityFeedbackAsync(stream,s,hint);
            return true;
        }
        var row = s.Selected;
        if (row == null || row.AccountId != s.Account || !CurrentPlayer(s) || s.Phase != "Town" ||
            IsDuelChannel(s) || EpicReplay(s,op,s.EpicSequence) || GiftCatalog.RetiredEventItem(item) ||
            !CharStore.CanSpendCapsule(row,slot,item)) return await Denied();
        if (op == 507)
        {
            if (body.Length != 19 || body[2] != 0 || BitConverter.ToUInt32(body,3) != 0 ||
                BitConverter.ToUInt64(body,11) != 0 || action == 0 || action == 58 ||
                (action != 193 && !expedition && rule?.Effect is not (Kind.Jump or Kind.Pass or Kind.Dimension)))
                return await Denied();
        }
        else
        {
            if (op != 44 || body.Length != 15 || body[2] != 0) return await Denied();
            uint code = BitConverter.ToUInt32(body,7);
            if (code != 0 && code != item) return await Denied();
        }

        if (rule == null && !expedition) return await Denied("请从礼盒开启界面领取胶囊。");
        if (rule != null)
        {
            if (!rule.Eligible(row)) return await Denied("当前角色不符合该胶囊的等级或职业要求。");
            if (rule.Seria && !(s.Town == 38 && s.Area == 1)) return await Denied("请在赛丽亚旅馆使用。");
            if (rule.Cooldown > 0 && s.PotionReadyAt.GetValueOrDefault((int)item) > Environment.TickCount64)
                return await Denied();
            if (rule.Effect == Kind.Jump && BladeSongRestricted(s)) return await Denied("当前活动角色无法使用直升胶囊。");
        }
        CharRow? saved;
        CharStore.BattlePassState? pass = null;
        if (expedition)
        {
            if (!ExpeditionTown(s)) return await Denied("请在永恒大陆城镇使用探险经验胶囊。");
            saved = _store.ConsumeExpeditionCapsule(row,slot,item,out var reason);
            if (saved == null) return await Denied(reason);
        }
        else if (rule.Effect == Kind.Pass)
        {
            if (!BattlePassOpen()) return await Denied("阿拉德探险记尚未开放。");
            pass = _store.GetBattlePass(s.Account);
            BattlePassRefresh(pass);
            if (pass.Level is < 1 or >= 100) return await Denied("探险记等级已满或不可用。");
            BattlePassGainExperience(pass,rule.Amount);
            if (pass.Level == 100) pass.Experience = 0;
            saved = _store.SaveBattlePassCapsule(row,pass,slot);
        }
        else
        {
            if (rule.Effect == Kind.Dimension && (!DimensionOpen(s) || !StandardEquipmentTown(s)))
                return await Denied("请先开放次元活动并完成前置任务。");
            saved = _store.SpendCapsule(row,slot,item);
        }
        if (saved == null) return await Denied("未达到使用条件、已达上限或数据已变化，胶囊未扣除。");
        RememberEpic(s,op,s.EpicSequence);
        if (rule is { Cooldown: > 0 }) s.PotionReadyAt[(int)item] = Environment.TickCount64 + rule.Cooldown;
        ApplyTicketRow(s,saved);
        byte[] ack = op == 507 ? [1,..BitConverter.GetBytes(slot),0,..BitConverter.GetBytes(action)] :
            [1,..body[..7],..BitConverter.GetBytes((uint)item)];
        await SendAsync(stream,s,1,op,ack,"capsule-use");
        var left = CharStore.GetInventory(saved).FirstOrDefault(x => x.Slot == slot && x.ItemId == item).Count;
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,left > 0 ? item : uint.MaxValue,left,
            CharStore.GetUnsealed(saved),CharStore.GetDurability(saved)),"capsule-item14");
        if (expedition) await PublishExpeditionAsync(stream,s);
        else switch (rule.Effect)
        {
            case Kind.Training: await RefreshTrainingBalancesAsync(stream,s); break;
            case Kind.Pass: await SendBattlePassProjectionAsync(stream,s,pass); break;
            case Kind.Dimension: await DimensionPanelAsync(stream,s); break;
            case Kind.Honor:
                var state=JsonNode.Parse(saved.StateJson);
                await ActivityFeedbackAsync(stream,s,$"角色熟练度已提升，当前等级 {state["honor_level"]}，本级经验 {state["honor_exp"]}。");
                break;
            default: await ProjectLevelUpTicketAsync(stream,s); break;
        }
        return true;
    }
}
