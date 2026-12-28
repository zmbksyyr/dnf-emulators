namespace Citris60.Server;

/// <summary>
/// 幸运光环类道具的 PVF 规则（s158）：[stackable type] `[global effect]` + [int data] type value durationSec [/int data]。
/// ACT8 全 PVF 仅 7451（成长）/7452（财富）/7453（成功）三件：
///   type 1=物品掉落率 / 2=经验值 / 3=强化成功率；value 以 10000 为基准（20000=×2.0，10500=×1.05）；durationSec 光环持续秒数。
/// 官方语义：「获得此物品后，使当前频道立即获得光环」——客户端右键不发送任何使用协议（原版官方就已废弃右键，会掉线）。
/// </summary>
public readonly record struct GlobalEffectInfo(uint Type, uint Value, uint DurationSec);

public static class GlobalEffectRules
{
    public static bool TryRead(string text, out GlobalEffectInfo info)
    {
        info = default;
        if (string.IsNullOrEmpty(text))
            return false;

        List<string> tokens = PvfScriptHelpers.ItemScriptTokens(text);
        bool global = false;
        var ints = new List<uint>();
        for (int i = 0; i < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag == "[stackable type]" && i + 1 < tokens.Count)
            {
                global = tokens[i + 1] == "`[global effect]`";
            }
            else if (tag == "[int data]")
            {
                int j = i + 1;
                while (j < tokens.Count && tokens[j] != "[/int data]")
                {
                    if (ItemScriptSectionHelpers.StrictInt64(tokens[j], out long n) && n >= 0 && n <= uint.MaxValue)
                        ints.Add((uint)n);
                    j++;
                }
                i = j < tokens.Count ? j : tokens.Count - 1;
            }
        }

        if (!global || ints.Count < 3)
            return false;
        if (ints[0] is < 1 or > 3 || ints[1] == 0 || ints[2] == 0)
            return false;

        info = new GlobalEffectInfo(ints[0], ints[1], ints[2]);
        return true;
    }
}