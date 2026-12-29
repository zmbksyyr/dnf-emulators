using System.Globalization;

namespace Dnf115;

internal sealed partial class Core
{
    public const int RecommendedTownBots = 20, MaxTownBots = 100;
    string TownBotsPath => Path.Combine(P.ServerRoot, "config", "town-bots.txt");

    // 只在明确保存时写入。没有配置为关闭；无法读取或格式不对时不能误报已关闭。
    public int? ReadTownBots()
    {
        try
        {
            string value = File.ReadAllText(TownBotsPath).Trim();
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                && count is >= 0 and <= MaxTownBots ? count : null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void SaveTownBots(int count)
    {
        if (count is < 0 or > MaxTownBots) throw new ArgumentOutOfRangeException(nameof(count));
        string path = TownBotsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, count.ToString(CultureInfo.InvariantCulture));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
