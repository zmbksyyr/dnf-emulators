using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed class CashCartLine
    {
        public uint Commodity;
        public CashShopCatalog.Offer Offer;
        public bool IsAvatar;
        public bool Voucher;
        public int Period;
        public int Ability;
        public long CouponTemplate;
        public int CouponSlot;
    }

    private sealed class CashCartNotice
    {
        public int Slot;
        public long ItemId;
        public long Count;
        public bool IsNew;
        public bool IsAvatar;
        public int Period;
        public long PurchasedAt;
        public int Ability;
    }

    private static void UpdateCashCartSelectedRow(GameSession s, CharRow row)
    {
        s.Selected = row;
        int idx = s.Roster.FindIndex(c => c.Id == row.Id);
        if (idx >= 0) s.Roster[idx] = row;
    }

    private static int ExpansionStageIndex(uint commodity) => commodity switch
    {
        101098u => 0,
        102046u => 1,
        102531u => 2,
        _ => -1
    };

    private static int CargoStageIndex(uint commodity) => commodity switch
    {        100063u => 0,
        100064u => 1,
        100065u => 2,
        100066u => 3,
        100067u => 4,
        100068u => 5,
        100069u => 6,
        101062u => 7,
        101063u => 8,
        103662u => 9,
        103663u => 10,
        103664u => 11,
        104889u => 12,
        104890u => 13,
        104891u => 14,
        104892u => 15,
        _ => -1
    };

    private static int AvatarStageIndex(uint commodity) => ExpansionCatalog.CashAvatarStageIndex(commodity);

    private static bool IsSpecialContainerCommodity(uint commodity) =>
        ExpansionStageIndex(commodity) >= 0 || CargoStageIndex(commodity) >= 0
        || AvatarStageIndex(commodity) >= 0 || commodity == ExpansionCatalog.CashSkillTreeCommodity;

    // 商城 C64 结算：一次请求是一个购物车，每行 15B 可以有各自的商品。
    // 旧实现强制整单同一 commodity，结算两种商品时被 malformed 拒绝。
    private async Task HandleCashShopCartAsync(Stream stream, GameSession s, byte[] body)
    {
        if(body.Length>0 && body[0]==1){await HandleMileageAsync(stream,s,body);return;}
        if (await HandleSewingBasketAsync(stream, s, body)) return;
        await EnsureBackpackInitAsync(stream, s);
        int ceraBefore = s.Selected != null ? _store.GetCera(s.Selected) : 0;

        async Task RejectAsync(ushort error, uint commodity, string tag, string diag)
        {
            _log.Write($"DIAG buy-cerashop64-{diag} id={s.Selected?.Id} commodity={commodity} -> Rejected({error})");
            await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(error, commodity), "buy-cerashop64-rejected-" + tag);
            await SendAsync(stream, s, 0, 53, Wallet53(s,ceraBefore), "buy-cerashop64-noti53");
        }

        // header: [0]=mileage页(0/1) [1]=0 [2]=行数 [3]=是否带优惠券(0/1)；每行 15B：
        // [0]=装扮标记 [1]=ability [2]=period [3..6]=commodity [7..8]=0 [9..12]=优惠券模板 [13..14]=优惠券槽位。
        bool malformed = body.Length < 4 || body[0] > 1 || body[1] != 0 || body[3] > 1 || body[2] < 1 || body[2] > 32 || body.Length != 4 + 15 * body[2];
        uint firstCommodity = malformed ? 0u : BitConverter.ToUInt32(body, 7);
        if (malformed)
        {
            _log.Write($"DIAG buy-cerashop64-malformed id={s.Selected?.Id} body={body.Length} count={(body.Length >= 3 ? body[2] : 0)} commodity={firstCommodity} -> Rejected(20)");
            await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, firstCommodity), "buy-cerashop64-rejected-malformed");
            await SendAsync(stream, s, 0, 53, Wallet53(s,ceraBefore), "buy-cerashop64-noti53");
            return;
        }

        int lineCount = body[2];
        var lines = new List<CashCartLine>(lineCount);
        for (int i = 0; i < lineCount; i++)
        {
            int off = 4 + 15 * i;
            byte avatarFlag = body[off];
            int ability = body[off + 1];
            int period = body[off + 2];
            uint commodity = BitConverter.ToUInt32(body, off + 3);
            byte detailA = body[off + 7];
            byte detailB = body[off + 8];
            long couponTemplate = BitConverter.ToUInt32(body, off + 9);
            int couponSlot = BitConverter.ToUInt16(body, off + 13);
            if (avatarFlag > 1 || detailA != 0 || detailB != 0)
            {
                await RejectAsync(20, commodity, "malformed", "malformed");
                return;
            }
            if (CashCouponCatalog.RequiresCoupon(commodity) != (couponTemplate != 0) ||
                couponTemplate != 0 && (!CashCouponCatalog.TryGetDestination(couponTemplate, out uint couponCommodity) || couponCommodity != commodity))
            {
                _log.Write($"DIAG buy-cerashop64-coupon-mismatch id={s.Selected?.Id} commodity={commodity} coupon={couponTemplate} slot={couponSlot} -> Rejected(20)");
                await RejectAsync(20, commodity, "coupon-mismatch", "coupon-mismatch");
                return;
            }
            if (commodity is 100043 or 100061 or 100122 or 292735 or 102232)
            {
                await RejectAsync(20,commodity,"display","premium-display-row");return;
            }
            if (commodity is >=105723 and <=105735 or >=101650 and <=101661 or 101801 or 108054 or 108248 or 108514 or 103156)
            {
                await RejectAsync(20,commodity,"hidden","hidden-legacy");return;
            }
            CashShopCatalog.Offer offer = null;
            bool isAvatar = false;
            if (CashShopCatalog.TryGet(commodity, out CashShopCatalog.Offer ordinary) && (object)ordinary != null)
            {
                offer = ordinary;
            }
            else if (CashShopCatalog.TryGetAvatar(commodity, out CashShopCatalog.AvatarOffer avatar) && (object)avatar != null)
            {
                if ((ability == 255 && avatarFlag==0) || period < 1 || period > 3 || avatar.Period != period)
                {
                    _log.Write($"DIAG buy-cerashop64-avatar-period id={s.Selected?.Id} commodity={commodity} rowPeriod={avatar.Period} reqPeriod={period} ability={ability} -> Rejected(20)");
                    await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, commodity), "buy-cerashop64-rejected-avatar-period");
                    await SendAsync(stream, s, 0, 53, Wallet53(s,ceraBefore), "buy-cerashop64-noti53");
                    return;
                }
                offer = new CashShopCatalog.Offer(avatar.Item, 1L, avatar.Cera);
                isAvatar = true;
            }
            if ((object)offer == null)
            {
                await RejectAsync(20, commodity, "unknown", "unknown");
                return;
            }
            if(avatarFlag==1 && (!isAvatar || couponTemplate!=0 || couponSlot!=0 || s.Phase!="Town" ||
                !CurrentPlayer(s) || s.Selected==null || EpicReplay(s,64,s.EpicSequence)))
            {
                await RejectAsync(20,commodity,"voucher","invalid-voucher");return;
            }
            if(commodity==SummerNative.Product){
                if(lineCount!=1||avatarFlag!=0||couponTemplate!=0||body[3]!=0||
                   !CurrentPlayer(s)||s.Phase!="Town"||!Activities.Active(802)){
                    await RejectAsync(20,commodity,"pass21","invalid-pass-cart");return;
                }
                await PurchasePass21Async(stream,s);return;
            }
            // V34: the reroll ticket expired with the 2022 promotion.
            // The key requires the notebook event to be enabled explicitly.
            if (commodity == 106191 || (commodity == 106202 && !Activities.Active(2636)))
            {
                await RejectAsync(20, commodity, "inactive", "inactive-event");
                return;
            }
            if ((CashShopCatalog.WeddingJobs.ContainsKey(commodity)||commodity is 102401 or 102463)
                && (s.Phase!="Town"||!CurrentPlayer(s)||!_store.EligibleWedding(s.Selected,commodity)))
            {
                await RejectAsync(20,commodity,"wedding","wedding-eligibility");return;
            }
            if (offer.Cera <= 0 && offer.Gold <= 0)
            {
                _log.Write($"DIAG buy-cerashop64-no-cera-price id={s.Selected?.Id} commodity={commodity} item={offer.Item} count={offer.Count} cera={offer.Cera} -> Rejected(20)");
                await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, commodity), "buy-cerashop64-rejected-noprice");
                await SendAsync(stream, s, 0, 53, Wallet53(s,ceraBefore), "buy-cerashop64-noti53");
                return;
            }
            lines.Add(new CashCartLine { Commodity = commodity, Offer = offer, IsAvatar = isAvatar, Voucher = avatarFlag==1, Period = period, Ability = ability, CouponTemplate = couponTemplate, CouponSlot = couponSlot });
        }

        // 请求头优惠券标记必须与行内优惠券一致；同一槽位可被多行共用，但模板必须一致且数量足够。
        var couponUses = new Dictionary<int, (long Template, int Uses)>();
        foreach (var line in lines)
        {
            if (line.CouponTemplate == 0) continue;
            if (line.CouponSlot <= 0)
            {
                await RejectAsync(20, line.Commodity, "coupon-slot", "coupon-slot");
                return;
            }
            if (couponUses.TryGetValue(line.CouponSlot, out var existing))
            {
                if (existing.Template != line.CouponTemplate)
                {
                    await RejectAsync(20, line.Commodity, "coupon-slot-conflict", "coupon-slot-conflict");
                    return;
                }
                couponUses[line.CouponSlot] = (existing.Template, existing.Uses + 1);
            }
            else couponUses[line.CouponSlot] = (line.CouponTemplate, 1);
        }
        if ((body[3] == 1) != (couponUses.Count > 0))
        {
            await RejectAsync(20, firstCommodity, "coupon-flag", "coupon-flag");
            return;
        }
        // Explicit coupons use the header flag. Voucher lines reserve their own items
        // in the same transaction, so failed or mixed baskets cannot spend them twice.
        foreach(var line in lines.Where(l=>l.Voucher))
        {
            if(!CharStore.ReserveAvatarVoucher(s.Selected,line.Commodity,line.Offer.Item,line.Period,line.Ability,couponUses))
            {
                await RejectAsync(20,line.Commodity,"voucher","no-matching-voucher");return;
            }
            line.Offer=line.Offer with{Cera=0};
        }
        if (couponUses.Count > 0)
        {
            if (s.Selected == null || s.Account == null)
            {
                await RejectAsync(20, firstCommodity, "coupon-context", "coupon-context");
                return;
            }
            var couponInventory = CharStore.GetInventory(s.Selected);
            foreach (var pair in couponUses)
            {
                var source = couponInventory.FirstOrDefault(x => x.Slot == pair.Key && x.ItemId == pair.Value.Template && x.Count > 0);
                if (source.Slot != pair.Key || source.ItemId != pair.Value.Template || source.Count < pair.Value.Uses)
                {
                    _log.Write($"DIAG buy-cerashop64-coupon-source id={s.Selected.Id} slot={pair.Key} template={pair.Value.Template} uses={pair.Value.Uses} have={source.Count} -> Rejected(20)");
                    await RejectAsync(20, firstCommodity, "coupon-source", "coupon-source");
                    return;
                }
            }
        }

        // 账号金库/战令只支持单行结算；它们走各自的原子事务和回包。
        if (lineCount > 1)
        {
            foreach (var line in lines)
            {
                bool accountCargo = Array.IndexOf(CharStore.AccountCargoSales, line.Commodity) >= 0;
                bool battlePass = line.Offer.Item == BattlePassCatalog.Value.Certificate || line.Offer.Item == BattlePassCatalog.Value.Package;
                if (accountCargo || battlePass || IsSpecialContainerCommodity(line.Commodity))
                {
                    await RejectAsync(20, line.Commodity, "mixed-special", "mixed-special");
                    return;
                }
            }
        }
        if (lineCount == 1 && lines[0].CouponTemplate != 0)
        {
            var single = lines[0];
            bool special = Array.IndexOf(CharStore.AccountCargoSales, single.Commodity) >= 0
                || single.Offer.Item == BattlePassCatalog.Value.Certificate || single.Offer.Item == BattlePassCatalog.Value.Package
                || IsSpecialContainerCommodity(single.Commodity);
            if (special)
            {
                await RejectAsync(20, single.Commodity, "coupon", "coupon-unsupported");
                return;
            }
        }
        if (lineCount == 1)
        {
            var only = lines[0];
            if (Array.IndexOf(CharStore.AccountCargoSales, only.Commodity) >= 0)
            {
                await BuyAccountCargoAsync(stream, s, only.Commodity, 1, only.Offer);
                return;
            }
            if (await HandleBattlePassPurchaseAsync(stream, s, body, only.Commodity, 1, only.Offer)) return;
        }

        int expansionIndex = lineCount == 1 ? ExpansionStageIndex(lines[0].Commodity) : -1;
        int cargoIndex = lineCount == 1 ? CargoStageIndex(lines[0].Commodity) : -1;
        int avatarIndex = lineCount == 1 ? AvatarStageIndex(lines[0].Commodity) : -1;
        bool isSkillTree = lineCount == 1 && lines[0].Commodity == ExpansionCatalog.CashSkillTreeCommodity && lines[0].Offer.Item == ExpansionCatalog.CashSkillTreeItem;
        bool isExpansion = expansionIndex >= 0 && s.Selected != null;
        bool isCargo = cargoIndex >= 0 && s.Selected != null;
        bool isAvatarExpansion = avatarIndex >= 0 && s.Selected != null;
        // Ordinary cash rows (including avatar capacity services) carry ability=255
        // and purchase model 0/255 from the native client; only the avatar flag and
        // an attached coupon invalidate an expansion row.
        if (avatarIndex >= 0 && (s.Selected == null || lines[0].IsAvatar || lines[0].CouponTemplate != 0 || s.Account != s.Selected.AccountId))
        {
            _log.Write($"DIAG buy-cerashop64-avatar-expansion-malformed id={s.Selected?.Id} commodity={lines[0].Commodity} avatarFlag={lines[0].IsAvatar} coupon={lines[0].CouponTemplate} ability={lines[0].Ability} period={lines[0].Period} -> Rejected(20)");
            await RejectAsync(20, lines[0].Commodity, "avatar-expansion-malformed", "avatar-expansion-malformed");
            return;
        }
        if (isExpansion && CharStore.GetExpansionStage(s.Selected) != expansionIndex)
        {
            _log.Write($"DIAG buy-cerashop64-expansion-stage id={s.Selected?.Id} commodity={lines[0].Commodity} stage={CharStore.GetExpansionStage(s.Selected)} want={expansionIndex} -> Rejected(20)");
            await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, lines[0].Commodity), "buy-cerashop64-rejected-expansion-stage");
            await SendAsync(stream, s, 0, 53, Wallet53(s,ceraBefore), "buy-cerashop64-noti53");
            return;
        }
        if (isCargo && CharStore.GetCargoStage(s.Selected) != cargoIndex)
        {
            _log.Write($"DIAG buy-cerashop64-cargo-stage id={s.Selected?.Id} commodity={lines[0].Commodity} stage={CharStore.GetCargoStage(s.Selected)} want={cargoIndex} -> Rejected(20)");
            await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, lines[0].Commodity), "buy-cerashop64-rejected-cargo-stage");
            await SendAsync(stream, s, 0, 53, Wallet53(s,ceraBefore), "buy-cerashop64-noti53");
            return;
        }
        if (isAvatarExpansion && CharStore.GetAvatarStage(s.Selected) != avatarIndex)
        {
            _log.Write($"DIAG buy-cerashop64-avatar-stage id={s.Selected?.Id} commodity={lines[0].Commodity} stage={CharStore.GetAvatarStage(s.Selected)} want={avatarIndex} -> Rejected(20)");
            await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, lines[0].Commodity), "buy-cerashop64-rejected-avatar-stage");
            await SendAsync(stream, s, 0, 53, Wallet53(s,ceraBefore), "buy-cerashop64-noti53");
            return;
        }
        if (isSkillTree && (s.Selected == null || CharStore.IsSkillTreeExpanded(s.Selected)))
        {
            _log.Write($"DIAG buy-cerashop64-skilltree-expanded id={s.Selected?.Id} commodity={lines[0].Commodity} -> Rejected(20)");
            await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, lines[0].Commodity), "buy-cerashop64-rejected-skilltree");
            await SendAsync(stream, s, 0, 53, Wallet53(s,ceraBefore), "buy-cerashop64-noti53");
            return;
        }

        int goldCost = lines.Sum(line => line.Offer.Gold);
        bool privilege=lines.Any(l=>l.Offer.Item==490708180);
        long food=lines.Where(l=>l.Offer.Item==24).Sum(l=>l.Offer.Count);
        long relics=lines.Where(l=>l.Offer.Item==490711012).Sum(l=>l.Offer.Count);
        if(privilege && (s.Phase!="Town" || !Activities.Active(2484) || lines.Where(l=>l.Offer.Item==490708180).Sum(l=>l.Offer.Count)!=1))
        {
            await RejectAsync(20,firstCommodity,"privilege","inactive-or-duplicate");return;
        }
        int kingPacks = lines.Count(line => line.Commodity == 105773);
        if (kingPacks > 1 || (goldCost > 0 && (s.Selected == null || CharStore.GetGold(s.Selected) < goldCost)))
        {
            await RejectAsync(kingPacks > 1 ? (ushort)20 : (ushort)11, firstCommodity, "gold", $"gold cost={goldCost} packs={kingPacks}");
            return;
        }
        long total = 0;
        foreach (var line in lines) total = checked(total + line.Offer.Cera);
        if (total > ceraBefore)
        {
            _log.Write($"DIAG buy-cerashop64-insufficient id={s.Selected?.Id} commodity={firstCommodity} item={lines[0].Offer.Item} count={lineCount} price={lines[0].Offer.Cera} total={total} cera={ceraBefore} -> Rejected(11)");
            await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(11, firstCommodity), "buy-cerashop64-rejected-insufficient");
            await SendAsync(stream, s, 0, 53, Wallet53(s,ceraBefore), "buy-cerashop64-noti53");
            return;
        }

        int newCera = (int)(ceraBefore - total);
        int expansionNewStage = -1;
        int expansionExtra = 0;
        int cargoNewStage = -1;
        int cargoNewCapacity = 0;
        bool skillTreeUnlocked = false;
        bool premiumChanged = false;
        var notices = new List<CashCartNotice>();
        var staleCoinSlots = new HashSet<int>();
        var couponUpdates = new List<(int Slot, long ItemId, long Remaining)>();
        var springMilestones = new List<int>();
        if (!CurrentPlayer(s) || s.Account!=s.Selected?.AccountId || s.Selected==null)
        {
            await RejectAsync(20,firstCommodity,"context","context");
            return;
        }
        int avatarExpansionNew = -1;
        if (isAvatarExpansion)
        {
            var adv = _store.ExpandAvatarCapacity(s.Account, s.Selected.Id, avatarIndex, (int)total);
            if (adv.Row == null)
            {
                await RejectAsync(20, firstCommodity, "avatar-expansion", "avatar-expansion");
                return;
            }
            UpdateCashCartSelectedRow(s, adv.Row);
            avatarExpansionNew = adv.NewExpansion;
        }
        else if (isExpansion || isCargo || isSkillTree)
        {
            var updated=_store.SetCera(s.Account,s.Selected.Id,newCera,ceraBefore);
            if(updated==null){await RejectAsync(20,firstCommodity,"wallet","wallet");return;}
            UpdateCashCartSelectedRow(s,updated);
            if (isExpansion)
            {
                var adv = _store.AdvanceExpansionStage(s.Account, s.Selected.Id, expansionIndex);
                if (adv.Row != null)
                {
                    UpdateCashCartSelectedRow(s, adv.Row);
                    expansionNewStage = adv.NewStage;
                    expansionExtra = adv.NewStage * 8;
                }
            }
            else if (isCargo)
            {
                var adv = _store.AdvanceCargoStage(s.Account, s.Selected.Id, cargoIndex);
                if (adv.Row != null)
                {
                    UpdateCashCartSelectedRow(s, adv.Row);
                    cargoNewStage = adv.NewStage;
                    cargoNewCapacity = 8 + adv.NewStage * 16;
                }
            }
            else if (isSkillTree)
            {
                var unlocked = _store.UnlockSkillTree(s.Account, s.Selected.Id);
                if (unlocked != null)
                {
                    UpdateCashCartSelectedRow(s, unlocked);
                    skillTreeUnlocked = true;
                }
            }
        }
        else
        {
            // Validate the entire basket before spending any currency or coupons.
            var inv=CharStore.GetInventory(s.Selected);
            var avatars=CharStore.GetAvatarInventory(s.Selected);
            foreach(var (slot,use) in couponUses)
            {
                int idx=inv.FindIndex(x=>x.Slot==slot && x.ItemId==use.Template && x.Count>=use.Uses);
                if(idx<0){await RejectAsync(20,firstCommodity,"coupon","coupon");return;}
                long left=inv[idx].Count-use.Uses;
                if(left==0)inv.RemoveAt(idx);
                else inv[idx]=(slot,use.Template,left);
                couponUpdates.Add((slot,left==0?uint.MaxValue:use.Template,left));
            }
            var premiums=new List<GiftCatalog.Reward>();
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach(var line in lines)
            {
                long item=line.Offer.Item, count=line.Offer.Count;
                if(item is 490708180 or 24)continue;
                if(line.IsAvatar)
                {
                    // A timed voucher starts a fresh validity period, even for an owned design.
                    int idx=avatars.FindIndex(x=>x.ItemId==item && x.Period==line.Period && x.Ability==line.Ability
                        && (!line.Voucher || line.Period==3 || x.PurchasedAt==now));
                    int slot=idx>=0?avatars[idx].Slot:CharStore.FirstFreeSlot(avatars.Select(x=>x.Slot).ToHashSet(),0,CharStore.GetAvatarCapacity(s.Selected)-1);
                    if(slot<0 || (idx>=0 && avatars[idx].Count>=int.MaxValue)){await RejectAsync(20,line.Commodity,"full","avatar");return;}
                    long purchased=idx>=0?avatars[idx].PurchasedAt:now;
                    count=idx>=0?avatars[idx].Count+1:1;
                    var part=(slot,item,line.Period,purchased,count,line.Ability);
                    if(idx<0)avatars.Add(part);else avatars[idx]=part;
                    notices.Add(new CashCartNotice{Slot=slot,ItemId=item,Count=count,IsNew=idx<0,IsAvatar=true,Period=line.Period,PurchasedAt=purchased,Ability=line.Ability});
                }
                else if(PremiumContracts.TryResolveContractItem(item,out _,out _))
                    premiums.Add(new GiftCatalog.Reward(item,count,"premium"));
                else
                {
                    // Death UI reads reserved slot 1, even for a first purchase in a dungeon.
                    if(item==1)
                    {
                        if(inv.Any(x=>x.Slot==1 && x.ItemId!=1)){
                            await RejectAsync(20,line.Commodity,"reserved","coin-slot");return;
                        }
                        foreach(var old in inv.Where(x=>x.ItemId==1)){
                            if(old.Slot!=1)staleCoinSlots.Add(old.Slot);
                            count+=old.Count;
                        }
                        if(count<=0 || count>int.MaxValue){await RejectAsync(20,line.Commodity,"full","coins");return;}
                        inv.RemoveAll(x=>x.ItemId==1);
                        inv.Add((1,1,count));
                        notices.RemoveAll(n=>!n.IsAvatar && n.ItemId==1);
                        notices.Add(new CashCartNotice{Slot=1,ItemId=1,Count=count,IsNew=false});
                        continue;
                    }
                    int idx=inv.FindIndex(x=>x.ItemId==item);
                    var range=CharStore.CategoryRange(item);
                    var used=inv.Select(x=>x.Slot).ToHashSet();
                    int slot=idx>=0?inv[idx].Slot:-1;
                    if(slot<0 && (CashShopCatalog.IsPackageCommodity(line.Commodity)||range.Start==65))
                        slot=CharStore.FirstFreeSlot(used,3,8);
                    if(slot<0)slot=CharStore.FirstFreeSlot(used,range.Start,range.End);
                    if(idx>=0)count+=inv[idx].Count;
                    if(slot<0 || count<=0 || count>int.MaxValue){await RejectAsync(20,line.Commodity,"full","inventory");return;}
                    if(idx>=0)inv[idx]=(slot,item,count);else inv.Add((slot,item,count));
                    notices.Add(new CashCartNotice{Slot=slot,ItemId=item,Count=count,IsNew=idx<0});
                }
            }
            if(lines.Any(l=>l.Commodity==102401) && lineCount!=1)
            { await RejectAsync(20,firstCommodity,"limit","wedding-limit");return; }
            var packs=lines.Where(l=>Festival.IsStore(l.Commodity)).Select(l=>l.Commodity).ToArray();
            if(packs.Length>0 && (premiums.Count>0 || kingPacks!=0 || packs.Any(code=>!PackAllowed(code))))
            { await RejectAsync(20,firstCommodity,"festival","festival-unavailable-or-mixed-contract"); return; }
            var bonuses=new List<(int Slot,long Item,long Count)>();
            var cartResult=_store.CommitCart(s.Selected,inv,avatars,(int)total,premiums,goldCost,kingPacks==1,lines.Where(l=>!l.Voucher).Sum(l=>MileageShop.Earn(l.Commodity,l.Offer.Cera)),firstCommodity==102401,packs,bonuses,privilege,food,relics,lines.All(l=>l.Voucher));
            var saved=cartResult.Row;
            if(saved==null){await RejectAsync(20,firstCommodity,"changed","cart");return;}
            if(lines.Any(l=>l.Voucher))RememberEpic(s,64,s.EpicSequence);
            springMilestones=cartResult.Spring2022Milestones;
            foreach(var group in bonuses.GroupBy(x=>x.Slot))
            {
                var last=group.Last();
                bool fresh=!CharStore.GetInventory(s.Selected).Any(x=>x.Slot==last.Slot);
                notices.RemoveAll(x=>!x.IsAvatar && x.Slot==last.Slot);
                notices.Add(new CashCartNotice{Slot=last.Slot,ItemId=last.Item,Count=last.Count,IsNew=fresh});
            }
            UpdateCashCartSelectedRow(s,saved);
            newCera=_store.GetCera(saved);
            premiumChanged=premiums.Count>0;
        }

        if (lineCount == 1)
        {
            var line = lines[0];
            _log.Write($"DIAG buy-cerashop64 id={s.Selected?.Id} commodity={line.Commodity} item={line.Offer.Item} itemCount={line.Offer.Count} count=1 price={line.Offer.Cera} total={total} cera={ceraBefore}->{newCera} -> Purchased");
            await SendAsync(stream, s, 1, 64, Packets.CashShopPurchased(line.Commodity, 0, 0), "buy-cerashop64-purchased");
        }
        else
        {
            _log.Write($"DIAG buy-cerashop64 id={s.Selected?.Id} commodities=[{string.Join(",", lines.Select(l => l.Commodity))}] count={lineCount} total={total} cera={ceraBefore}->{newCera} -> Purchased");
            await SendBasketResultsAsync(stream, s, lines.Select(l => l.Commodity).ToArray(), "buy-cerashop64-purchased");
        }

        if (avatarExpansionNew >= 0)
        {
            _log.Write($"DIAG buy-cerashop64-avatar-expansion commodity={lines[0].Commodity} stage={avatarIndex}->{avatarIndex + 1} extra={avatarExpansionNew} capacity={CharStore.AvatarBaseCapacity + avatarExpansionNew}");
            await SendAsync(stream, s, 0, 53, Wallet53(s,newCera), "buy-cerashop64-avatar-expansion-53");
            await SendAvatarInventoryAsync(stream, s);
            return;
        }
        if (isExpansion)
        {
            _log.Write($"DIAG buy-cerashop64-expansion-granted commodity={lines[0].Commodity} stage={expansionIndex}->{expansionNewStage} extraSlots={expansionExtra}");
            if (expansionNewStage >= 1)
                await SendAsync(stream, s, 0, 66, Packets.InventoryExpanded66((ushort)expansionExtra), "buy-cerashop64-noti66-expanded");
        }
        else if (isCargo)
        {
            _log.Write($"DIAG buy-cerashop64-cargo-granted commodity={lines[0].Commodity} stage={cargoIndex}->{cargoNewStage} capacity={cargoNewCapacity}");
            if (cargoNewStage >= 1)
                await SendAsync(stream, s, 0, 66, Packets.CargoExpanded66((ushort)cargoNewCapacity), "buy-cerashop64-noti66-cargo-expanded");
        }
        else if (isSkillTree)
        {
            _log.Write($"DIAG buy-cerashop64-skilltree-granted commodity={lines[0].Commodity} unlocked={skillTreeUnlocked}");
            if (skillTreeUnlocked && s.Selected != null)
            {
                await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "buy-cerashop64-skilltree-mode0");
                await SendAsync(stream, s, 0, 19, Packets.SkillInfoTrees(CharStore.GetSkillTreeSnapshots(s.Selected, SkillMasterForDisplay(s))), "buy-cerashop64-skilltree-skills19");
            }
        }
        foreach(int slot in staleCoinSlots)
            if(!CharStore.GetInventory(s.Selected).Any(x=>x.Slot==slot))
                await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,uint.MaxValue,0),"buy-coin-remove-old14");
        foreach (var update in couponUpdates)
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(update.Slot, update.ItemId, update.Remaining), "buy-cerashop64-coupon14");
        foreach (var notice in notices)
        {
            if (notice.IsAvatar)
            {
                long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (!notice.IsNew)
                    await SendAsync(stream, s, 0, 14, Packets.UpdateAvatar14(notice.Slot, notice.ItemId, notice.Period, notice.PurchasedAt, notice.Ability, nowUnix, s.Selected != null ? CharStore.GetAvatarBagSocket(s.Selected,notice.Slot) : null), "buy-cerashop64-noti14-avatar");
                else
                    await SendAsync(stream, s, 0, 916, Packets.NewAvatar916(notice.Slot, notice.ItemId, notice.Period, notice.PurchasedAt, notice.Ability, nowUnix, s.Selected != null ? CharStore.GetAvatarBagSocket(s.Selected,notice.Slot) : null), "buy-cerashop64-noti916-avatar");
                _log.Write($"DIAG buy-cerashop64-avatar-granted item={notice.ItemId} period={notice.Period} ability={notice.Ability} slot={notice.Slot} slotCount={notice.Count} isNew={notice.IsNew}");
            }
            else
            {
                if (!notice.IsNew)
                    await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(notice.Slot, notice.ItemId, notice.Count), "buy-cerashop64-noti14");
                else
                    await SendAsync(stream, s, 0, 916, Packets.NewItem916(notice.Slot, notice.ItemId, notice.Count), "buy-cerashop64-noti916");
                _log.Write($"DIAG buy-cerashop64-item-granted item={notice.ItemId} slot={notice.Slot} slotCount={notice.Count} isNew={notice.IsNew}");
            }
        }
        if (goldCost > 0)
        {
            int balance = CharStore.GetGold(s.Selected);
            _log.Write($"DIAG cart-gold char={s.Selected.Id} cost={goldCost} balance={balance}");
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)balance),"cart-gold14");
        }
        if(privilege)await PublishPrivilegeAsync(stream,s);
        if(food>0)await SendPetsAsync(stream,s);
        if(total>0)await SendMileageAsync(stream,s);
        if (premiumChanged) await SendPremiumContractsAsync(stream, s);
        await SendAsync(stream, s, 0, 53, Wallet53(s,newCera), "buy-cerashop64-noti53");
        if (springMilestones.Count > 0 && s.Selected != null)
            await SendSpring2022MilestoneMailsAsync(s.Selected.Id, s.Selected.AccountId, springMilestones);
    }

    private async Task SendSpring2022MilestoneMailsAsync(int charId, string accountId, List<int> milestones)
    {
        if (milestones.Count == 0) return;
        var st = await EnsureAuctionStateAsync();
        var mails = new List<AuctionMail>();
        await _auctionLock.WaitAsync();
        try
        {
            foreach (int milestone in milestones)
            {
                var mail = AppendAuctionMail(st, charId, accountId, "赛丽亚", "2022新春礼包累计奖励",
                    $"您已累计购买2022新春礼包达到 {milestone} 套，获得2022年新春至尊称号礼盒和2022年新春至尊宠物自选礼盒。",
                    0, 0, new List<(long, long)> { (490710562L, 1L), (490710565L, 1L) });
                mails.Add(mail);
            }
        }
        finally { _auctionLock.Release(); }
        await AlarmMailboxAsync(charId);
        _log.Write($"DIAG spring2022-milestone-mail char={charId} milestones=[{string.Join(",", milestones)}] mails=[{string.Join(",", mails.Select(m => m.Id))}]");
    }
}
