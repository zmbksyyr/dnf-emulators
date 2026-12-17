using System.Collections.Generic;

namespace FreshRoot;

// 商城优惠券（客户端 PVF：stackable/cash 下 [coupon] 道具 + etc/chn_coupon.etc 的 组->原商品/折后商品 映射）。
// 客户端把选中优惠券后的折后 commodity 发进 op64 购物车，并在行尾带优惠券模板与来源槽位；
// 服务端据此校验优惠券与折后商品匹配，并在结算时扣掉对应槽位的优惠券道具。
public static class CashCouponCatalog
{
    // 优惠券道具模板 -> 允许使用的折后 commodity。
    private static readonly Dictionary<long, uint> CouponDestinations = new()
    {
        { 490710479L, 108753u }, // 2022耕耘礼包优惠券（group 83: 106188 -> 108753）
        { 490710871L, 108754u }, // 2022年耕耘礼包7折优惠券（group 84: 106188 -> 108754）
    };

    public static bool RequiresCoupon(uint commodity) => CouponDestinations.ContainsValue(commodity);

    public static bool TryGetDestination(long couponTemplate, out uint commodity)
    {
        return CouponDestinations.TryGetValue(couponTemplate, out commodity);
    }
}
