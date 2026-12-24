#nullable enable annotations
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
partial class Glass
{
    readonly object growthSwitchLock = new();
    string? FindGrowthPackRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            DirectoryInfo? dir = new DirectoryInfo(start);
            for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "成长活动保留", "profiles.json")) &&
                    (Directory.Exists(Path.Combine(dir.FullName, "FreshRoot")) || Directory.Exists(Path.Combine(dir.FullName, "src", "FreshRoot"))))
                    return dir.FullName;
            }
        }
        return null;
    }

    string GrowthServerRoot(string root) => Directory.Exists(Path.Combine(root, "src", "FreshRoot")) ? root : Path.Combine(root, "FreshRoot");

    string Sha256FileHex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    string Sha256BytesHex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    List<string> RunningGameOrServerProcs()
    {
        var found = new List<string>();
        foreach (string name in new[] { "DNF", "FreshRoot" })
        {
            try
            {
                if (Process.GetProcessesByName(name).Length > 0) found.Add(name + ".exe");
            }
            catch { }
        }
        var root = FindGrowthPackRoot();
        if (root != null)
        {
            var pidPath = Path.Combine(GrowthServerRoot(root), "state", "server.pid");
            try
            {
                if (File.Exists(pidPath) && int.TryParse(File.ReadAllText(pidPath).Trim(), out int pid))
                {
                    using var process = Process.GetProcessById(pid);
                    if (!process.HasExited && (process.ProcessName.Equals("dotnet", StringComparison.OrdinalIgnoreCase) || process.ProcessName.Equals("FreshRoot", StringComparison.OrdinalIgnoreCase)))
                        found.Add(process.ProcessName + " (server.pid=" + pid + ")");
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
        return found;
    }

    List<string> ExistingGrowthPvfs(string root)
    {
        var list = new List<string>();
        string srvPvf = Path.Combine(GrowthServerRoot(root), "Script.pvf");
        if (File.Exists(srvPvf)) list.Add(srvPvf);
        DirectoryInfo? parent = new DirectoryInfo(root);
        for (int depth = 0; depth < 4 && parent != null; depth++, parent = parent.Parent)
        {
            string cliPvf = Path.Combine(parent.FullName, "DNF_SEASON4_OB_V34.1.6.0", "Script.pvf");
            if (File.Exists(cliPvf)) { list.Add(cliPvf); break; }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    object GetGrowthModeStatus()
    {
        string? root = FindGrowthPackRoot();
        if (root == null)
            return new { success = false, error = "未找到“成长活动保留”目录。" };

        string packDir = Path.Combine(root, "成长活动保留");
        string cfgPath = Path.Combine(GrowthServerRoot(root), "state", "activities.json");
        var pvfs = ExistingGrowthPvfs(root);
        if (pvfs.Count == 0)
            return new { success = false, error = "找不到客户端或服务端 Script.pvf。" };

        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(packDir, "profiles.json")))!.AsObject();
        string bladeHash = manifest["blade"]!["hash"]!.GetValue<string>().ToLowerInvariant();
        string speedHash = manifest["speed"]!["hash"]!.GetValue<string>().ToLowerInvariant();

        var hashes = pvfs.Select(Sha256FileHex).ToList();
        bool pvfSynced = hashes.Distinct().Count() == 1;
        string primaryHash = hashes[0];
        string pvfMode = !pvfSynced ? "mismatch" : primaryHash == bladeHash ? "blade" : primaryHash == speedHash ? "speed" : "unknown";

        bool masterEnabled = false, ev2107 = false, ev368 = false, ev851 = false;
        if (File.Exists(cfgPath))
        {
            var act = JsonNode.Parse(File.ReadAllText(cfgPath))!.AsObject();
            masterEnabled = act["MasterEnabled"]?.GetValue<bool>() ?? false;
            if (act["Events"] is JsonArray arr)
            {
                foreach (var node in arr)
                {
                    int id = node?["Id"]?.GetValue<int>() ?? 0;
                    bool en = node?["Enabled"]?.GetValue<bool>() ?? false;
                    if (id == 2107) ev2107 = en;
                    else if (id == 368) ev368 = en;
                    else if (id == 851) ev851 = en;
                }
            }
        }

        var running = RunningGameOrServerProcs();
        return new
        {
            success = true,
            pvfMode,
            pvfSynced,
            pvfCount = pvfs.Count,
            masterEnabled,
            events = new { ev2107, ev368, ev851 },
            running,
            canSwitch = running.Count == 0 && pvfSynced && (pvfMode == "blade" || pvfMode == "speed")
        };
    }

    object SwitchGrowthMode(string mode)
    {
        lock (growthSwitchLock)
        {
            var running = RunningGameOrServerProcs();
            if (running.Count > 0)
                throw new InvalidOperationException("请先停止游戏和服务端再切换，检测到正在运行：" + string.Join("、", running));

            string? root = FindGrowthPackRoot();
            if (root == null)
                throw new InvalidOperationException("未找到“成长活动保留”目录。");

            string packDir = Path.Combine(root, "成长活动保留");
            string cfgPath = Path.Combine(GrowthServerRoot(root), "state", "activities.json");
            var pvfs = ExistingGrowthPvfs(root);

            if (!File.Exists(cfgPath)) throw new InvalidOperationException("找不到 activities.json：" + cfgPath);
            if (pvfs.Count == 0) throw new InvalidOperationException("找不到客户端或服务端 Script.pvf。");

            byte[] cfgBytes = File.ReadAllBytes(cfgPath);
            var cfgObj = JsonNode.Parse(cfgBytes)!.AsObject();
            if (cfgObj["MasterEnabled"]?.GetValue<bool>() != true)
                throw new InvalidOperationException("活动总开关已关闭，未修改。请先在活动管理中开启总开关。");

            var evMap = new Dictionary<int, JsonObject>();
            foreach (var node in cfgObj["Events"]!.AsArray())
            {
                if (node is JsonObject eo && eo["Id"] != null)
                    evMap[eo["Id"]!.GetValue<int>()] = eo;
            }
            foreach (int k in new[] { 368, 851, 2107 })
            {
                if (evMap.TryGetValue(k, out var eo))
                    eo["Enabled"] = (k == 2107) == (mode == "blade");
            }

            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(packDir, "profiles.json")))!.AsObject();
            var target = manifest[mode]!.AsObject();
            string targetHash = target["hash"]!.GetValue<string>().ToLowerInvariant();
            string partPath = Path.Combine(packDir, target["part"]!.GetValue<string>());
            int[] offsets = target["offsets"]!.AsArray().Select(n => n!.GetValue<int>()).ToArray();

            byte[] pvfBytes = File.ReadAllBytes(pvfs[0]);
            string primaryHash = Sha256BytesHex(pvfBytes);
            for (int i = 1; i < pvfs.Count; i++)
            {
                if (Sha256FileHex(pvfs[i]) != primaryHash)
                    throw new InvalidOperationException("服务端与客户端 Script.pvf 不一致，已拒绝修改。");
            }

            string bladeHash = manifest["blade"]!["hash"]!.GetValue<string>().ToLowerInvariant();
            string speedHash = manifest["speed"]!["hash"]!.GetValue<string>().ToLowerInvariant();
            if (primaryHash != bladeHash && primaryHash != speedHash)
                throw new InvalidOperationException("当前 Script.pvf 版本已变化（非预设版本），为防止覆盖新修改已拒绝切换。");

            byte[] chunk = File.ReadAllBytes(partPath);
            byte[] patched = (byte[])pvfBytes.Clone();
            for (int n = 0; n < offsets.Length; n++)
                Buffer.BlockCopy(chunk, n * 4096, patched, offsets[n], 4096);

            if (Sha256BytesHex(patched) != targetHash)
                throw new InvalidOperationException("补丁后 PVF 哈希校验失败，未写入任何文件。");

            int oldRev = cfgObj["Revision"]?.GetValue<int>() ?? 0;
            cfgObj["Revision"] = oldRev + 1;
            byte[] newCfgBytes = Encoding.UTF8.GetBytes(cfgObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            string backupDir = Path.Combine(packDir, "backups", "backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(backupDir);
            File.WriteAllBytes(Path.Combine(backupDir, "activities.json"), cfgBytes);
            File.WriteAllBytes(Path.Combine(backupDir, "Script.pvf"), pvfBytes);

            var targets = new List<(string dest, byte[] content, string bakName)>();
            foreach (var p in pvfs) targets.Add((p, patched, "Script.pvf"));
            targets.Add((cfgPath, newCfgBytes, "activities.json"));

            var staged = new List<(string dest, string tmp, string bakName)>();
            var replaced = new List<(string dest, string bakName)>();
            try
            {
                foreach (var t in targets)
                {
                    string tmp = Path.Combine(Path.GetDirectoryName(t.dest)!, ".growth-tmp-" + Guid.NewGuid().ToString("N"));
                    File.WriteAllBytes(tmp, t.content);
                    staged.Add((t.dest, tmp, t.bakName));
                }
                if (!File.ReadAllBytes(cfgPath).SequenceEqual(cfgBytes))
                    throw new InvalidOperationException("activities.json 在切换期间发生变化，已取消。");

                try
                {
                    foreach (var s in staged)
                    {
                        File.Move(s.tmp, s.dest, overwrite: true);
                        replaced.Add((s.dest, s.bakName));
                    }
                }
                catch
                {
                    foreach (var r in replaced)
                    {
                        try { File.Copy(Path.Combine(backupDir, r.bakName), r.dest, overwrite: true); } catch { }
                    }
                    throw;
                }
            }
            finally
            {
                foreach (var s in staged)
                {
                    try { if (File.Exists(s.tmp)) File.Delete(s.tmp); } catch { }
                }
            }

            string label = mode == "blade" ? "刃影之歌" : "加速成长";
            return new
            {
                success = true,
                mode,
                backupDir,
                message = $"已一键切换到【{label}】模式（已更新 {pvfs.Count} 处 Script.pvf 与活动开关，备份已保存）。重新启动服务端并登录游戏即可生效。",
                status = GetGrowthModeStatus()
            };
        }
    }
}
