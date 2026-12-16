using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // C2S 99 普通/黄金/巨匠/稀有克隆装扮合成器：两件同部位时装合成，普通款式必得，稀有款式按概率额外获得。
    private async Task HandleCompoundAvatarAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected == null)
        {
            _log.Write($"DIAG avatar-compound-reject phase={s.Phase} account={s.Account ?? "-"}");
            await SendAsync(stream, s, 1, 99, Packets.CompoundAvatarRejected(), "avatar-compound-phase99");
            return;
        }
        if (!CompoundAvatarRequest.TryParse(body, out var request, out string parseError) || request == null)
        {
            _log.Write($"DIAG avatar-compound-reject char={s.Selected.Id} parse={parseError}");
            await SendAsync(stream, s, 1, 99, Packets.CompoundAvatarRejected(), "avatar-compound-invalid99");
            return;
        }
        int roll = RandomNumberGenerator.GetInt32(100000);
        int styleRoll = RandomNumberGenerator.GetInt32(100000);
        if (!CompoundAvatarCatalog.TryPlan(s.Selected, request, roll, styleRoll, out var plan, out string planError) || plan == null)
        {
            _log.Write($"DIAG avatar-compound-reject char={s.Selected.Id} reason={planError}");
            await SendAsync(stream, s, 1, 99, Packets.CompoundAvatarRejected(), "avatar-compound-denied99");
            return;
        }
        var updated = _store.CommitCompoundAvatar(s.Selected, plan);
        if (updated == null)
        {
            _log.Write($"DIAG avatar-compound-reject char={s.Selected.Id} reason=数据库提交失败");
            await SendAsync(stream, s, 1, 99, Packets.CompoundAvatarRejected(), "avatar-compound-conflict99");
            return;
        }
        ApplyTicketRow(s, updated);
        await SendAsync(stream, s, 1, 99, Packets.CompoundAvatarAccepted(request, plan.Products), "avatar-compound-ok99");
        await SendItemMain13Async(stream, s);
        await SendAvatarInventoryAsync(stream, s);
        string products = string.Join(",", plan.Products.Select(p => $"{p.Slot}:{p.ItemId}"));
        _log.Write($"DIAG avatar-compound-ok char={s.Selected.Id} source={plan.SourceSlot}:{plan.SourceItemId} kind={request.Kind} roll={roll} styleRoll={styleRoll} products={products}");
    }

    // C2S 1113 完美/梦想装扮合成器：校验配方 → 原子扣除材料写入结果 → 回执并刷新背包与装扮栏。
    private async Task HandleAbsoluteAvatarCompoundAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected == null)
        {
            _log.Write($"DIAG avatar-absolute-reject phase={s.Phase} account={s.Account ?? "-"}");
            await SendAsync(stream, s, 1, 1113, Packets.AbsoluteAvatarRejected(), "avatar-absolute-phase1113");
            return;
        }
        if (!AbsoluteAvatarRequest.TryParse(body, out var request, out string parseError) || request == null)
        {
            _log.Write($"DIAG avatar-absolute-reject char={s.Selected.Id} parse={parseError}");
            await SendAsync(stream, s, 1, 1113, Packets.AbsoluteAvatarRejected(), "avatar-absolute-invalid1113");
            return;
        }
        if (!AbsoluteAvatarCatalog.TryPlan(s.Selected, request, out var plan, out string planError) || plan == null)
        {
            _log.Write($"DIAG avatar-absolute-reject char={s.Selected.Id} reason={planError}");
            await SendAsync(stream, s, 1, 1113, Packets.AbsoluteAvatarRejected(), "avatar-absolute-denied1113");
            return;
        }
        var updated = _store.CommitAbsoluteAvatarCompound(s.Selected, plan);
        if (updated == null)
        {
            _log.Write($"DIAG avatar-absolute-reject char={s.Selected.Id} reason=数据库提交失败");
            await SendAsync(stream, s, 1, 1113, Packets.AbsoluteAvatarRejected(), "avatar-absolute-conflict1113");
            return;
        }
        ApplyTicketRow(s, updated);
        ushort[] inputSlots = request.Inputs.Select(i => i.Slot).ToArray();
        await SendAsync(stream, s, 1, 1113,
            Packets.AbsoluteAvatarAccepted(request.Product, request.Ability, (ushort)plan.OutputSlot, inputSlots),
            "avatar-absolute-ok1113");
        await SendItemMain13Async(stream, s);
        await SendAvatarInventoryAsync(stream, s);
        _log.Write($"DIAG avatar-absolute-ok char={s.Selected.Id} source={plan.SourceSlot}:{plan.SourceItemId} product={plan.ProductItemId} output={plan.OutputSlot} ability={plan.Ability} inputs={request.Inputs.Length}");
    }
}