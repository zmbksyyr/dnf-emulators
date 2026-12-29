namespace Citris60.Server;

/// <summary>
/// s255：活动 57「消费陷阱与拍卖行的保护费」配置
/// （WebGM 写入 dnf_event_protection_fee，服务端拍卖行 / 点券商城结算时读取）。
/// 未填写（-1 / 0）的项按系统默认值处理：
///   · 拍卖行押金：10,000 金币（可填 0 = 不收押金）；
///   · 拍卖行手续费：普通 5% / 拍卖行优惠券（premium 29）3%（可填 0 = 不收手续费，0~100 字面生效）；
///   · 商城中售商品：系统原价（可设「X 折」或「上涨 X%」二选一，0 不表示关闭，留空才默认）。
/// </summary>
public sealed class EventProtectionFeeConfig
{
    public const int EventId = 57;
    public const int SystemDepositGold = 10_000;
    public const int SystemFeePercent = 5;
    public const int SystemFeePercentWithCoupon = 3;
    public const int MinDepositGold = 0;
    public const int MaxDepositGold = 2_000_000_000;
    public const int MinFeePercent = 0;
    public const int MaxFeePercent = 100;
    public const int MinDiscountTenths = 10;   // 1.0 折
    public const int MaxDiscountTenths = 100;  // 10.0 折
    public const int MinIncreasePercent = 0;
    public const int MaxIncreasePercent = 1000;

    /// <summary>拍卖行上架押金（金币）；-1 = 系统默认 10,000；0 = 免押金（字面值）。</summary>
    public int DepositGold { get; set; } = -1;
    /// <summary>拍卖行成交手续费 %；-1 = 系统默认（普通 5% / 有拍卖行优惠券 3%）；0 = 免手续费（字面值）。</summary>
    public int FeePercent { get; set; } = -1;
    /// <summary>商城中售商品调价方式：0 = 系统默认，1 = 折扣（X 折），2 = 上涨 %。</summary>
    public int MallMode { get; set; }
    /// <summary>折扣值（十分之一折）：10 = 1.0 折，85 = 8.5 折，100 = 10 折（原价）；仅 MallMode=1 时有效。</summary>
    public int MallDiscountTenths { get; set; }
    /// <summary>上涨百分比（0~1000）；仅 MallMode=2 时有效。</summary>
    public int MallIncreasePercent { get; set; }

    public EventProtectionFeeConfig Clone() => (EventProtectionFeeConfig)MemberwiseClone();

    public bool HasAnyOverride => DepositGold >= 0 || FeePercent >= 0 || MallMode != 0;

    public uint EffectiveDepositGold => DepositGold >= 0 ? (uint)DepositGold : (uint)SystemDepositGold;

    public int EffectiveFeePercent(bool hasAuctionCoupon) =>
        FeePercent >= 0 ? FeePercent : (hasAuctionCoupon ? SystemFeePercentWithCoupon : SystemFeePercent);

    public bool HasMallAdjust => MallMode is 1 or 2;

    /// <summary>把钱/点券按活动配置调价；未配置或金额为 0 时原样返回。</summary>
    public uint AdjustCurrency(uint baseAmount)
    {
        if (baseAmount == 0 || MallMode == 0)
            return baseAmount;

        decimal raw = baseAmount;
        if (MallMode == 1)
        {
            int tenths = Math.Clamp(MallDiscountTenths, MinDiscountTenths, MaxDiscountTenths);
            raw = decimal.Round(raw * tenths / 100m, 0, MidpointRounding.AwayFromZero);
            if (raw < 1m)
                raw = 1m;
        }
        else
        {
            int pct = Math.Clamp(MallIncreasePercent, MinIncreasePercent, MaxIncreasePercent);
            raw = decimal.Round(raw * (100m + pct) / 100m, 0, MidpointRounding.AwayFromZero);
        }

        if (raw < 1m)
            raw = 1m;
        if (raw > MaxDepositGold)
            raw = MaxDepositGold;
        return (uint)raw;
    }

    public string MallAdjustText()
    {
        if (MallMode == 1)
        {
            int tenths = Math.Clamp(MallDiscountTenths, MinDiscountTenths, MaxDiscountTenths);
            return tenths % 10 == 0 ? $"{tenths / 10} 折" : $"{tenths / 10.0:0.0} 折";
        }
        if (MallMode == 2)
            return $"上涨 {Math.Clamp(MallIncreasePercent, MinIncreasePercent, MaxIncreasePercent)}%";
        return "系统原价";
    }

    public string FormatSummary()
    {
        string deposit = DepositGold >= 0 ? $"{DepositGold:N0} 金币" : $"{SystemDepositGold:N0} 金币（系统默认）";
        string fee = FeePercent >= 0
            ? $"{FeePercent}%（覆盖系统 5% / 拍卖行优惠券 3%）"
            : "系统默认（普通 5%；有拍卖行优惠券 3%）";
        string mall = MallMode switch
        {
            1 => $"在售商品 {MallAdjustText()}",
            2 => $"在售商品 {MallAdjustText()}",
            _ => "在售商品系统原价（不调价）",
        };
        return $"拍卖行押金：{deposit}；拍卖行手续费：{fee}；商城：{mall}";
    }

    public string Signature() =>
        $"{DepositGold}|{FeePercent}|{MallMode}|{MallDiscountTenths}|{MallIncreasePercent}";
}

/// <summary>s255：活动 57「消费陷阱与拍卖行的保护费」参数解析 / 校验辅助。</summary>
public static class EventProtectionFeeRules
{
    public const int EventId = EventProtectionFeeConfig.EventId;
}