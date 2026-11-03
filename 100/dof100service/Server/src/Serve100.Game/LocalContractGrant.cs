namespace Serve100.Game;

/// <summary>
/// 契约道具折算出的账号特权增量。作为资产事务的专用证明传下去：
/// store 只用它放行 "premium 按契约天数递增" 这一种变更，其余情况仍然拒绝。
/// </summary>
public sealed record LocalContractGrantProof(LocalAccountPremium Premium,int Contracts);
