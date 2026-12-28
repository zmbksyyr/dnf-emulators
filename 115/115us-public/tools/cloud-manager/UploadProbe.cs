using System.Text.Json;

namespace SshManager;

static class UploadProbe
{
    public static int Run(string configPath, string localDirectory, string output)
    {
        var checks = new List<string>(); string? remoteRoot = null;
        var loaded = ConfigStore.Load(configPath);
        string password = Console.ReadLine() ?? "";
        if (password.Length == 0) password = ConfigStore.Unprotect(loaded.EncryptedPassword);
        using var remote = new RemoteSession(loaded, password, _ => false);
        try
        {
            var config = ConfigStore.Load(configPath);
            remote.Connect(false); checks.Add("SSH authenticated with pinned host key");
            remoteRoot = Paths.RemoteRoot(config.RemoteDirectory) + "/.ssh-manager-validation-" + Guid.NewGuid().ToString("N");
            remote.Execute("mkdir -- " + Paths.Quote(remoteRoot));
            remote.Execute("mkdir -- " + Paths.Quote(remoteRoot + "/bin") + " && printf old > " + Paths.Quote(remoteRoot + "/bin/test-server"));
            Directory.CreateDirectory(Path.Combine(localDirectory, "bin"));
            File.WriteAllText(Path.Combine(localDirectory, "bin/test-server"), "new test content 中文\n");
            File.WriteAllText(Path.Combine(localDirectory, "quote'$(not-executed).txt"), "safe name");
            Directory.CreateDirectory(Path.Combine(localDirectory, "storage"));
            File.WriteAllText(Path.Combine(localDirectory, "storage/save.sqlite3"), "not a real save; must not upload");
            var plan = UploadPlan.Scan(localDirectory);
            string backup = remote.Upload(plan, remoteRoot, new Progress<(long, long, string)>(), CancellationToken.None);
            if (remote.Execute("cat -- " + Paths.Quote(backup + "/bin/test-server")).Trim() != "old") throw new IOException("backup differs");
            if (remote.Execute("cat -- " + Paths.Quote(remoteRoot + "/bin/test-server")) != "new test content 中文\n") throw new IOException("new content differs");
            checks.Add("SFTP upload, SHA256 verification, replacement and old-file backup");
            remote.Execute("test ! -e " + Paths.Quote(remoteRoot + "/storage/save.sqlite3")); checks.Add("game-save exclusion");
            remote.Execute("test -f " + Paths.Quote(remoteRoot + "/quote'$(not-executed).txt")); checks.Add("special filename without shell injection");
            // Both target and parent symlinks are explicitly refused.
            remote.Execute("printf sentinel > " + Paths.Quote(remoteRoot + "/sentinel") + " && rm -- " + Paths.Quote(remoteRoot + "/bin/test-server")
                + " && ln -s " + Paths.Quote(remoteRoot + "/sentinel") + " " + Paths.Quote(remoteRoot + "/bin/test-server"));
            bool rejected = false;
            try { remote.Upload(plan, remoteRoot, new Progress<(long, long, string)>(), CancellationToken.None); }
            catch (IOException) { rejected = true; }
            if (!rejected) throw new IOException("symlink unexpectedly accepted");
            if (remote.Execute("cat -- " + Paths.Quote(remoteRoot + "/sentinel")) != "sentinel") throw new IOException("symlink target modified");
            checks.Add("remote symlink refused; target unchanged");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            try { remote.Upload(plan, remoteRoot, new Progress<(long, long, string)>(), cancel.Token); throw new IOException("cancel unexpectedly ignored"); }
            catch (OperationCanceledException) { checks.Add("upload cancellation"); }
            File.WriteAllText(output, JsonSerializer.Serialize(new { passed = true, checks }, ConfigStore.JsonOptions)); return 0;
        }
        catch (Exception e) { File.WriteAllText(output, JsonSerializer.Serialize(new { passed = false, checks, error = e.GetType().Name, message = e.Message }, ConfigStore.JsonOptions)); return 1; }
        finally
        {
            if (remoteRoot != null)
            {
                // Only our uniquely-created test directory; no application/service operations.
                try { remote.Execute("rm -rf -- " + Paths.Quote(remoteRoot)); } catch { }
            }
        }
    }
}
