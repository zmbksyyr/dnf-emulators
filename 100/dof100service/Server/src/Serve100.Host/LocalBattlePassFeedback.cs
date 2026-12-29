namespace Serve100.Host;

// Presentation of an already rejected claim; never changes its business result.
internal static class LocalBattlePassFeedback
{
    internal static string ClaimFailure(string? reason)=>"探险记 · "+(reason switch
    {
        "Asset destination category is full"=>"物品栏放不下奖励，请整理后重试。本次未领取。",
        "Carried inventory weight would exceed the character limit"=>"领取后会超过角色负重上限。",
        "Carried gold would exceed the prepared level limit"=>"领取后金币余额会超过上限。",
        "Battle Pass reward qualification is not met"=>"等级尚未达到，或需先取得高级探险家资格。",
        "Battle Pass reward already claimed or absent"=>"目前没有可领取的奖励。",
        "Battle Pass season is outside its configured opening period"=>"活动未开启，未领取奖励。",
        "Battle Pass maximum-level experience is insufficient"=>"满级后经验累积足够才可领惊喜礼盒。",
        "Battle Pass requires active resources and a ready town"=>"请回城后再领取奖励。",
        "Battle Pass maximum-level reward is absent"=>"满级奖励配置缺失。",
        "Battle Pass bonus template is unavailable"=>"满级奖励的物品配置不可用。",
        "Battle Pass bonus needs a complete instance planner"=>"满级奖励物品的发放功能尚未接入。",
        "Battle Pass reward template has no verified delivery owner"=>"奖励物品的发放配置尚未接入。",
        "Battle Pass equipment reward needs an explicit instance planner"=>"该装备奖励的完整实例发放尚未接入。",
        "Battle Pass resource season changed; explicit season migration required"=>"活动配置与已保存的赛季不一致，需要服务端处理。",
        "Invalid Battle Pass claim body"=>"领取信息不完整，请重新打开探险记。",
        "Invalid Battle Pass reward key" or "Invalid Battle Pass reward level"=>"奖励信息已变化，请刷新后再领。",
        "Battle Pass value exceeds native range"=>"奖励数值超出允许范围。",
        "Commit rolled back"=>"本次未能保存，请重新打开探险记再领。",
        null or ""=>"服务端未提供具体原因。",
        // These are the executor's explicit rejection reasons, not exception
        // dumps, stack traces or packet contents. Keep a bounded single line.
        _=>new string(reason.Take(160).Select(c=>char.IsControl(c)?' ':c).ToArray())
    });
}
