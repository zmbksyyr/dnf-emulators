using System.Security.Cryptography;
using System.Text.Json;

namespace SshManager;

static class SelfTests
{
    public static int Run(string output)
    {
        var results = new List<string>();
        string sandbox = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, "self-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        void Check(bool ok, string name) { if (!ok) throw new Exception(name); results.Add(name); }
        void Reject(Action action, string name) { try { action(); } catch (ArgumentException) { results.Add(name); return; } throw new Exception(name); }
        try
        {
            Check(Paths.Quote("a'b;$(id)") == "'a'\"'\"'b;$(id)'", "POSIX shell quoting");
            var permissions = (Renci.SshNet.Sftp.SftpFileAttributes)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Renci.SshNet.Sftp.SftpFileAttributes));
            Reject(() => permissions.SetPermissions(448), "SSH.NET rejects old directory bitmask 448 (reproduces mode failure)");
            Reject(() => permissions.SetPermissions(384), "SSH.NET rejects old file bitmask 384");
            permissions.SetPermissions(SftpPermissions.PrivateDirectory);
            Check(permissions.OwnerCanRead && permissions.OwnerCanWrite && permissions.OwnerCanExecute
                && !permissions.GroupCanRead && !permissions.GroupCanWrite && !permissions.GroupCanExecute
                && !permissions.OthersCanRead && !permissions.OthersCanWrite && !permissions.OthersCanExecute,
                "SSH.NET 700 grants directory access only to owner");
            permissions.SetPermissions(SftpPermissions.PrivateFile);
            Check(permissions.OwnerCanRead && permissions.OwnerCanWrite && !permissions.OwnerCanExecute
                && !permissions.GroupCanRead && !permissions.GroupCanWrite && !permissions.GroupCanExecute
                && !permissions.OthersCanRead && !permissions.OthersCanWrite && !permissions.OthersCanExecute,
                "SSH.NET 600 grants file read/write only to owner");
            for (short mode = 0; mode <= 777; mode++)
            {
                if (mode % 10 > 7 || mode / 10 % 10 > 7 || mode / 100 > 7) continue;
                permissions.SetPermissions(mode);
                if (SftpPermissions.FromAttributes(permissions) != mode) throw new Exception("Permission round trip failed: " + mode);
            }
            Check(true, "all 512 POSIX permission combinations round trip through SSH.NET");
            foreach (short mode in new[] { SftpPermissions.ExecutableFile, SftpPermissions.RegularFile })
            {
                permissions.SetPermissions(mode);
                Check(SftpPermissions.FromAttributes(permissions) == mode, "SSH.NET upload mode accepted: " + mode);
            }
            foreach (short mode in new short[] { 4750, 2750, 1777, 7755 })
            {
                permissions.SetPermissions(mode);
                if (SftpPermissions.FromAttributes(permissions) != mode) throw new Exception("Special permission bits lost: " + mode);
            }
            Check(true, "existing setuid/setgid/sticky permission bits preserved");
            Reject(() => RemoteSession.ValidateGmPassword("short", "short"), "GM short password rejected");
            Reject(() => RemoteSession.ValidateGmPassword("valid-new", "different"), "GM confirmation mismatch rejected");
            Reject(() => RemoteSession.ValidateGmPassword("valid\nnew", "valid\nnew"), "GM newline injection rejected");
            Reject(() => RemoteSession.ValidateGmPassword(new string('a', 129), new string('a', 129)), "GM excessive password length rejected");
            byte[] original = System.Text.Encoding.UTF8.GetBytes("# preserved\r\nOTHER=keep\r\nGM_TOOL_PASSWORD=old\r\nTOKEN=untouched\r\n");
            string replaced = System.Text.Encoding.UTF8.GetString(RemoteSession.ReplaceGmPassword(original, "a\"b\\c$%中文"));
            Check(replaced == "# preserved\r\nOTHER=keep\r\nGM_TOOL_PASSWORD=\"a\\\"b\\\\c$%中文\"\r\nTOKEN=untouched\r\n", "GM env quoting, Unicode and unrelated settings preserved");
            Check(Paths.Protected(".ssh-gm-password-backups/gm.env-old"), "GM password backups excluded from uploads");
            bool duplicateRejected = false;
            try { RemoteSession.ReplaceGmPassword(System.Text.Encoding.UTF8.GetBytes("GM_TOOL_PASSWORD=a\nGM_TOOL_PASSWORD=b\n"), "valid-new"); }
            catch (IOException) { duplicateRejected = true; }
            Check(duplicateRejected, "duplicate GM settings rejected");
            Reject(() => Paths.RemoteRoot("/"), "root upload rejected");
            Reject(() => Paths.RemoteRoot("/home/../etc"), "parent traversal rejected");
            Reject(() => Paths.RemoteRoot("/home\nwhoami"), "control character rejected");
            Reject(() => new ServerConfig { Host = "example.invalid", User = "tester", Services = ["x;id"] }.Validate(), "service injection rejected");
            Check(Paths.Protected("runtime/storage/dfolan.sqlite3") && Paths.Protected("gm.env") && Paths.Protected("storage/local.json")
                && !Paths.Protected("configs/channel.json"), "saves and credentials protected");
            Directory.CreateDirectory(Path.Combine(sandbox, "package/bin"));
            Directory.CreateDirectory(Path.Combine(sandbox, "package/storage"));
            File.WriteAllText(Path.Combine(sandbox, "package/bin/server"), "binary");
            File.WriteAllText(Path.Combine(sandbox, "package/storage/save.sqlite3"), "must not upload");
            var plan = UploadPlan.Scan(Path.Combine(sandbox, "package"));
            Check(plan.Files.Count == 1 && plan.Files[0].Relative == "bin/server" && plan.Skipped == 1, "relative upload layout and save exclusion");
            Check(RemoteSession.Installer.Contains("os.path.lexists(home)") && RemoteSession.Installer.Contains("h.hexdigest()==digest"), "Ubuntu clean install guard and upload checksum");
            using(var desk=new LocalDesk())Check(desk.Text.Contains("127.0.0.1"),"local panel construction only");
            using(var desk=new LocalDesk()){
                var buttons=desk.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().ToArray();
                var bar=desk.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<ProgressBar>()).Single();
                Check(buttons.Length==4 && buttons.All(b=>!b.Enabled),"desk locked initially");
                var first=LocalDesk.ResourceStage("GM_PROGRESS: 首次准备 1/7：生成中文名称…");
                var end=LocalDesk.ResourceStage("GM_PROGRESS: 首次准备 7/7：生成任务说明…");
                Check(first.points>0 && end.points>first.points && end.points<30 &&
                    LocalDesk.ResourceStage("首次准备 0/0：无效").points==0,"resource substeps contribute without unlocking");
                desk.ShowStage(55,"GM 生成任务说明 7/7    ·    频道 0/46    ·    首次加载可能需要几分钟");
                desk.ShowInTaskbar=false;desk.Opacity=0;desk.Show();desk.PerformLayout();
                using(var bitmap=new Bitmap(desk.Width,desk.Height)){
                    desk.DrawToBitmap(bitmap,new Rectangle(Point.Empty,desk.Size));
                    bitmap.Save(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"desk-loading.png"));
                }
                Check(buttons.All(b=>!b.Enabled) && bar.Value==55,"desk locked during startup");
                desk.ShowStage(100,"就绪",true);
                Check(buttons.All(b=>b.Enabled) && bar.Value==100,"desk ready");
                desk.ShowStage(0,"失败");
                Check(buttons.Take(3).All(b=>!b.Enabled) && bar.Value==0,"desk relocks on failure");
            }
            Check(PlayerLink.Address(7001).ToString()=="127.0.0.1" && PlayerLink.Address(27001).ToString()=="127.0.0.1" &&
                PlayerLink.Ports(7001).Count(p=>PlayerLink.Address(p).ToString()=="127.0.0.2")==46,"distinct directory and game loopbacks");
            using(var good=JsonDocument.Parse("""{"pid":27,"channels":46,"address":"127.0.0.2:7101","advertise":"127.0.0.2:7101"}"""))
            using(var bad=JsonDocument.Parse("""{"pid":27,"channels":46,"address":"127.0.0.2:7101","advertise":"127.0.0.1:7101"}"""))
                Check(LocalDesk.ValidGateway(good.RootElement,27) && !LocalDesk.ValidGateway(good.RootElement,28)
                    && !LocalDesk.ValidGateway(bad.RootElement,27),"reject stale gateway or filtered game address");
            string secret = "test-only-" + Guid.NewGuid();
            string cipher = ConfigStore.Protect(secret);
            Check(cipher != secret && ConfigStore.Unprotect(cipher) == secret, "DPAPI current-user round trip");
            var cfg = new ServerConfig { Host = "example.invalid", User = "tester", EncryptedPassword = cipher, Services = ["example.service"] };
            string path = Path.Combine(sandbox, "config.json"); ConfigStore.Save(path, cfg);
            Check(ConfigStore.Load(path).Host == cfg.Host && !File.ReadAllText(path).Contains(secret), "config round trip without plaintext password");
            Check(PlayerLink.ChooseChannel(_=>true)==7001,"default channel");
            Check(PlayerLink.ChooseChannel(p=>p>27001)==27002,"busy directory port fallback");
            Reject(()=>PlayerLink.Cloud("127.0.0.1"),"reject loopback export");
            Reject(()=>PlayerLink.Cloud("203.0.113.5:22"),"exclude ssh port");
            string cloud=PlayerLink.Cloud("203.0.113.5");
            Check(cloud=="{\"version\":1,\"ip\":\"203.0.113.5\"}","public fields only");
            PlayerLink.WriteAtomic(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"server.json"),cloud);
            Reject(()=>PlayerLink.Validate(sandbox),"reject incomplete game directory");
            File.WriteAllText(Path.Combine(sandbox,"DFO.exe"),"");
            File.WriteAllText(Path.Combine(sandbox,"Script.pvf"),"");
            Check(PlayerLink.Validate(sandbox)==sandbox,"accept chosen client directory");
            string mods = Path.Combine(sandbox, ".115us-mods");
            string ini = Path.Combine(mods, "chinese-input.ini");
            Directory.CreateDirectory(mods);
            void ExpectSkip(Action action, string label)
            {
                try { action(); } catch(IOException) { Check(true, label); return; }
                throw new Exception(label);
            }
            ExpectSkip(()=>ChineseInputFix.Apply(sandbox),"missing plugin leaves client unchanged");
            File.WriteAllBytes(Path.Combine(mods,"ChineseInputProbe.dll"),new byte[236544]);
            ExpectSkip(()=>ChineseInputFix.Apply(sandbox),"unrecognized plugin digest skipped");
            Check(!File.Exists(ini),"no ini written without matching plugin");
            ChineseInputFix.ApplySettings(mods);
            var baseline=File.ReadAllBytes(ini);
            Check(Convert.ToHexString(SHA256.HashData(baseline))=="43B4D2E76A91C318F6CB47C9158FF83E65916EF8282EF8ECE2071277E3EE5014","missing ini uses accepted template");
            var legacy=(byte[])baseline.Clone();
            legacy[5872]=(byte)'1';
            Check(Convert.ToHexString(SHA256.HashData(legacy))=="193C8D9E2C60CB114482828CAD574E97DE7CA2C11298236D0E730C89893B1A92","recreate shipped ini");
            File.WriteAllBytes(ini,legacy);
            ChineseInputFix.ApplySettings(mods);
            Check(File.ReadAllBytes(ini).SequenceEqual(baseline),"shipped ini becomes accepted ini byte for byte");
            var stamp=File.GetLastWriteTimeUtc(ini);
            ChineseInputFix.ApplySettings(mods);
            var backup=Directory.GetFiles(mods,"*.bak").Single();
            Check(stamp==File.GetLastWriteTimeUtc(ini) && File.ReadAllBytes(backup).SequenceEqual(legacy),"repeat launch keeps timestamp and original backup");
            File.Copy(backup,ini,true);
            Check(File.ReadAllBytes(ini).SequenceEqual(legacy),"manual rollback exact bytes");
            var custom=new System.Text.UTF8Encoding(true);
            File.WriteAllText(ini,"# 中文 name_diag=1\r\nNAME_DIAG= 1 ; note\r\nother=1",custom);
            var expected=File.ReadAllBytes(ini);
            expected[Array.IndexOf(expected,(byte)';')-2]=(byte)'0';
            ChineseInputFix.ApplySettings(mods);
            Check(File.ReadAllBytes(ini).SequenceEqual(expected),"custom BOM, UTF8, mixed case and comments retained");
            File.WriteAllText(ini,"custom=1");
            ChineseInputFix.ApplySettings(mods);
            Check(File.ReadAllText(ini)=="custom=1\nname_diag=0\n","append absent key on its own line");
            File.WriteAllText(ini,"name_diag=11");
            ExpectSkip(()=>ChineseInputFix.ApplySettings(mods),"malformed value skipped");
            Check(File.ReadAllText(ini)=="name_diag=11" && !Directory.EnumerateFiles(mods,"*.tmp").Any(),"no write on invalid input");
            File.WriteAllBytes(ini,new byte[16384]);
            ExpectSkip(()=>ChineseInputFix.ApplySettings(mods),"oversized ini preserved");
            using (var form = new MainForm(path))
            {
                Check(form.OnLocalPage && form.Text.EndsWith("单机"), "default local page");
                Check(SinglePage.GroupNumber == "" && form.Home.QrImage.Size == new Size(236,222), "embedded group card");
                var controls=form.Home.Controls.OfType<Button>().ToArray();
                var gated=controls.Where(b=>b.Text=="打开登录器" || b.Text=="本机 GM 后台").ToArray();
                Check(gated.Length==2 && gated.All(b=>!b.Enabled),"home gated before launch");
                form.Home.ApplyStatus("starting",80,false);
                Check(controls.All(b=>!b.Enabled),"home disabled while starting");
                form.Home.ApplyStatus("ready",100,true);
                Check(controls.All(b=>b.Enabled),"home unlocked on verified readiness");
                form.Home.ApplyStatus("ready",100,false);
                Check(gated.All(b=>!b.Enabled),"home relocked on partial outage");
                form.SelectPage(true);
                var fields = form.Controls.Find("CloudHost",true);
                Check(!form.OnLocalPage && form.Text.EndsWith("外网") && fields.Single().Text == cfg.Host, "cloud tab loads configuration");
                fields[0].Text = "edited.invalid";
                form.SelectPage(false);
                form.SelectPage(true);
                Check(fields[0].Text == "edited.invalid", "tab changes retain unsaved edits");
            }
            File.WriteAllText(output, JsonSerializer.Serialize(new { passed = true, checks = results }, ConfigStore.JsonOptions));
            return 0;
        }
        catch (Exception e) { File.WriteAllText(output, JsonSerializer.Serialize(new { passed = false, checks = results, error = e.ToString() }, ConfigStore.JsonOptions)); return 1; }
        finally { Directory.Delete(sandbox, true); }
    }
}
