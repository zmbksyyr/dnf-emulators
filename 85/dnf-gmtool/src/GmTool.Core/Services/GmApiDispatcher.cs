using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using GmTool.Core.Models;
using GmTool.Core.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    public interface IUiDialogBridge
    {
        string PickOpenFile(string filter, string title);
        /// <summary>多选文件，取消返回空数组。</summary>
        string[] PickOpenFiles(string filter, string title);
        string PickSaveFile(string filter, string defaultFileName, string title);
        string PickFolder(string description);
        bool GetTopMost();
        bool SetTopMost(bool topMost);
        /// <summary>true = 弹出悬浮登录器并最小化主窗口；false = 关掉登录器、恢复主窗口。</summary>
        bool ShowLauncher(bool show);
        /// <summary>通知所有窗口某类数据变了（如 "launcher"），origin = 发起页面的桥前缀。</summary>
        void Broadcast(string evt, string origin);
    }

    public sealed class GmApiDispatcher : IDisposable
    {
        public ConfigService Config { get; private set; }
        public DiagService Diag { get; private set; }
        public DbService Db { get; private set; }
        public PvfService Pvf { get; private set; }
        public IconService Icons { get; private set; }
        public CharService Chars { get; private set; }
        public AccountService Accounts { get; private set; }
        public InventoryService Inventory { get; private set; }
        public MailService Mail { get; private set; }
        public LauncherService Launcher { get; private set; }
        public EventService Events { get; private set; }
        public MiscService Misc { get; private set; }
        public QuestService Quests { get; private set; }
        public ServerService Server { get; private set; }
        public IndexService Index { get; private set; }
        public SearchService Search { get; private set; }
        public CharBackupService CharBackup { get; private set; }
        public BackupService Backup { get; private set; }
        public CrashService Crash { get; private set; }
        public PvfCheckService PvfCheck { get; private set; }
        public WelfareService Welfare { get; private set; }

        public IUiDialogBridge UiBridge { get; set; }

        public GmApiDispatcher() : this(null)
        {
        }

        public GmApiDispatcher(string baseRootOverride)
        {
            Config = new ConfigService(baseRootOverride);
            Diag = new DiagService(Config);
            Diag.StartSession();
            if (PerfTrace.On) PerfTrace.Sink = line => Diag.AppendFrontend(line);

            Db = new DbService(Config);
            Pvf = new PvfService(Config);
            Icons = new IconService(Config, Pvf);
            Chars = new CharService(Config, Db, Pvf);
            Accounts = new AccountService(Db);
            Inventory = new InventoryService(Db, Pvf);
            Mail = new MailService(Config, Db, Pvf, Chars);
            Launcher = new LauncherService(Config, Db, Accounts);
            StartupIconIndex();
            Events = new EventService(Config, Db);
            Misc = new MiscService(Db, Pvf);
            Quests = new QuestService(Db, Pvf);
            Server = new ServerService(Config);
            Index = new IndexService(Config, Db);
            Search = new SearchService(Index, Pvf);
            CharBackup = new CharBackupService(Config, Db);
            Backup = new BackupService(Config, Db);
            Crash = new CrashService(Config, Db, Pvf, Chars, CharBackup);
            PvfCheck = new PvfCheckService(Config, Pvf);
            Welfare = new WelfareService(Config, Db, Pvf, Chars, Accounts, Mail);

            LogService.Append("GM 工具核心已就绪 (.NET 3.5) · 版本 " + AppVersion.Value, "info", "boot");
        }

        public string DispatchJson(string method, string argsJson)
        {
            try
            {
                long t = PerfTrace.Start();
                PerfTrace.TakeRoundTrips();
                JArray args = string.IsNullOrEmpty(argsJson) ? new JArray() : JArray.Parse(argsJson);
                object result = Dispatch(method, args);
                if (!PerfTrace.On) return JsonConvert.SerializeObject(ApiResponse.Success(result));
                double tBiz = PerfTrace.Ms(t);
                int trips = PerfTrace.TakeRoundTrips();
                t = PerfTrace.Start();
                string json = JsonConvert.SerializeObject(ApiResponse.Success(result));
                PerfTrace.Write(string.Format("[TRACE] {0} · 业务 {1:0.0}ms / 序列化 {2:0.0}ms / 数据库往返 {3} 次", method, tBiz, PerfTrace.Ms(t), trips));
                return json;
            }
            catch (Exception ex)
            {
                string msg = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                LogService.Append(string.Format("[API:{0}] {1}", method, msg), "error", "api");
                return JsonConvert.SerializeObject(ApiResponse.Fail(msg));
            }
        }

        public object Dispatch(string method, JArray args)
        {
            if (args == null) args = new JArray();

            switch ((method ?? "").Trim())
            {
                // ==================== Core / App ====================
                case "ping":
                    return new Dictionary<string, object> { { "pong", true } };

                case "get_app_info":
                    return new Dictionary<string, object>
                    {
                        { "name", "老唐GMTool" },
                        { "author", "很大丶1184582324" },
                        { "version", ReadVersion() },
                        { "db_connected", Db.IsConnected },
                        { "pvf_loaded", Pvf.IsLoaded },
                        { "imagepacks_ready", Icons.IsReady },
                        { "imagepacks_path", Icons.ImagePacksPath },
                        { "follow_launcher", FollowLauncher },
                        { "stage", "account-hub" },
                        { "stage_hint", "先到「登录」页连库，再打开「账号管理」搜账号/角色，发邮件和背包都围绕当前选中角色。" },
                        { "current", Chars.GetCurrentDto() },
                    };

                // ==================== DB ====================
                case "get_db_form":
                    return Db.GetForm();

                case "connect_db":
                    return Db.Connect(
                        ArgStr(args, 0),
                        ArgInt(args, 1, 3306),
                        ArgStr(args, 2),
                        ArgStr(args, 3),
                        ArgBool(args, 4, true));

                case "set_db_auto_login":
                    return Db.SetAutoLogin(ArgBool(args, 0, false));

                case "disconnect_db":
                    return Db.Disconnect();


                case "save_db_connection":
                    return Db.SaveConnection(ArgObj(args, 0));

                case "delete_db_connection":
                    return Db.DeleteConnection(ArgStr(args, 0));

                // ==================== Characters & Accounts ====================
                case "search_characters":
                    return Chars.SearchCharacters(
                        ArgStr(args, 0),
                        ArgStr(args, 1, "all"),
                        ArgInt(args, 2, 100),
                        ArgInt(args, 3, 0),
                        ArgStr(args, 4, "both"));

                case "list_account_characters":
                    return Chars.ListAccountCharacters(ArgInt(args, 0));

                case "select_character":
                    return Chars.SelectCharacter(ArgInt(args, 0), ArgNullableInt(args, 1), ArgStr(args, 2), ArgStr(args, 3));

                case "select_account":
                    return Chars.SelectAccount(ArgInt(args, 0), ArgStr(args, 1));

                case "list_online_accounts":
                    return Chars.ListOnlineAccounts();

                case "list_online_characters":
                    return Chars.ListOnlineCharacters();

                case "set_password":
                    return Accounts.SetPassword(ArgInt(args, 0), ArgStr(args, 1), ArgBool(args, 2, false));

                case "get_password":
                    return Accounts.GetPassword(ArgInt(args, 0));

                case "set_gm_account":
                    return Accounts.SetGmAccount(ArgInt(args, 0), ArgInt(args, 1, 7));

                case "remove_gm_account":
                    return Accounts.RemoveGmAccount(ArgInt(args, 0));

                case "unlock_all_character_slots":
                    return Accounts.UnlockAllCharacterSlots(ArgInt(args, 0), ArgInt(args, 1, 24));

                case "fix_login_6846":
                    return Accounts.FixLogin6846(ArgInt(args, 0));

                case "reset_create_character_count":
                    return Accounts.ResetCreateCharacterCount(ArgInt(args, 0));

                case "get_wallet":
                    return Accounts.GetWallet(ArgInt(args, 0), ArgInt(args, 1, 0));

                case "charge_wallet":
                    return Accounts.ChargeWallet(ArgInt(args, 0), ArgInt(args, 1), ArgStr(args, 2), ArgLong(args, 3));

                case "clear_wallet":
                    return Accounts.ClearWallet(ArgInt(args, 0), ArgInt(args, 1), ArgStr(args, 2));

                case "search_item_holder":
                    return Chars.SearchItemHolder(ArgInt(args, 0));

                case "job_catalog":
                    return Chars.JobCatalog();

                case "transfer_job":
                    return Chars.TransferJob(ArgInt(args, 0), ArgInt(args, 1), ArgInt(args, 2));

                // ==================== PVF & Icons ====================
                case "search_items":
                {
                    var items = Pvf.SearchItems(ArgStr(args, 0), ArgInt(args, 1, 200));
                    return new Dictionary<string, object>
                    {
                        { "items", items },
                        { "total", items.Count },
                        { "pvf_loaded", Pvf.IsLoaded },
                    };
                }

                case "query_mail_catalog":
                    return Pvf.QueryCatalog(ArgObj(args, 0));

                case "get_item_info":
                    return Pvf.GetItemInfo(ArgInt(args, 0));

                case "get_item_rarity":
                    return new Dictionary<string, object> { { "id", ArgInt(args, 0) }, { "rarity", Pvf.GetItemRarity(ArgInt(args, 0)) } };

                case "get_item_rarities":
                    return new Dictionary<string, object> { { "rarities", Pvf.GetItemRarities(ArgIntList(args, 0)) } };


                case "get_item_icons":
                    return Icons.GetItemIcons(ArgIntList(args, 0));

                case "get_imagepacks_status":
                    return Icons.GetStatus();


                case "pick_imagepacks_dir":
                {
                    string folder = PickFolderSafe("选择客户端根目录或 ImagePacks2 目录");
                    if (string.IsNullOrEmpty(folder))
                        return new Dictionary<string, object> { { "cancelled", true } };
                    var st = Icons.SetImagePacksPath(folder);
                    st["cancelled"] = false;
                    return st;
                }

                case "import_pvf":
                    return Pvf.ImportPvf(ArgStr(args, 0), ArgStr(args, 1, "big5"), ArgStr(args, 2, ""));

                case "import_pvf_start":
                    return Pvf.StartImportPvf(ArgStr(args, 0), ArgStr(args, 1, "auto"), ArgStr(args, 2, ""));

                case "pvf_check_start":
                    return PvfCheck.Start(ArgStr(args, 0, ""));

                case "pvf_check_poll":
                    return PvfCheck.Poll(ArgInt(args, 0, 0));

                case "pvf_check_cancel":
                    return PvfCheck.Cancel();

                case "import_pvf_status":
                    return Pvf.ImportStatus();

                case "import_pvf_cancel":
                    return Pvf.ImportCancel();

                case "set_pvf_load_detail":
                    return Pvf.SetLoadDetail(ArgBool(args, 0, true));

                case "export_pvf_csv":
                {
                    string kind = ArgStr(args, 0, "all");
                    string defaultFn = kind == "equipment" ? "PVF_装备代码表.csv" : (kind == "stackable" ? "PVF_物品代码表.csv" : "PVF_代码表.csv");
                    string outPath = PickSaveFileSafe("CSV 文件 (*.csv)|*.csv", defaultFn, "导出 PVF 代码表");
                    return Pvf.ExportCsv(kind, outPath);
                }

                case "pick_pvf_file":
                {
                    string p = PickOpenFileSafe("PVF 文件 (*.pvf)|*.pvf|所有文件|*.*", "选择 Script.pvf");
                    return string.IsNullOrEmpty(p)
                        ? new Dictionary<string, object> { { "cancelled", true }, { "path", "" } }
                        : new Dictionary<string, object> { { "cancelled", false }, { "path", p } };
                }

                case "list_pvf_caches":
                    return Pvf.ListCaches();

                case "rename_pvf_cache":
                    return Pvf.RenameCache(ArgStr(args, 0), ArgStr(args, 1));

                case "delete_pvf_cache":
                    return Pvf.DeleteCache(ArgStr(args, 0));

                case "use_pvf_cache":
                    return Pvf.UseCache(ArgStr(args, 0), ArgBool(args, 1, false));


                case "auto_load_pvf_cache":
                    return AutoLoadPvf();

                // 跟随登录器：启动默认用登录器客户端目录里的 PVF 和 ImagePacks2
                case "get_pvf_follow":
                    return FollowStatus();

                case "set_pvf_follow":
                {
                    Config.SetValue("follow_launcher_client", ArgBool(args, 0, true));
                    Config.SaveConfig();
                    if (FollowLauncher)
                    {
                        ApplyClientDirToIcons(StringHelper.AsText(Launcher.GetSettings()["client_dir"], ""));
                        var st = FollowStatus();
                        st["load"] = AutoLoadPvf();
                        return st;
                    }
                    return FollowStatus();
                }

                // ==================== Mail & Batch Mail ====================
                case "send_mail":
                    return Mail.SendMail(ArgInt(args, 0), ArgObj(args, 1));

                case "send_mail_online":
                    return Mail.SendMailOnline(ArgObj(args, 0));

                case "list_mails":
                    return Mail.ListMails(ArgInt(args, 0), ArgBool(args, 1, true));

                case "delete_mails":
                    return Mail.DeleteMails(ArgInt(args, 0), ArgArr(args, 1));

                case "clear_mails":
                    return Mail.ClearMails(ArgInt(args, 0));

                case "send_mail_batch":
                    return Mail.SendMailBatch(ArgArr(args, 0), ArgArr(args, 1), ArgStr(args, 2), ArgStr(args, 3));


                case "batch_import_targets":
                    return Mail.BatchImportTargetsFromFile(PickOpenFileSafe("文本文件 (*.txt)|*.txt|所有文件|*.*", "导入目标角色列表"));

                case "batch_import_items":
                    return Mail.BatchImportItemsFromFile(PickOpenFileSafe("文本文件 (*.txt)|*.txt|所有文件|*.*", "导入批量道具列表"));

                case "batch_export_targets":
                    return Mail.BatchExportTargetsToFile(PickSaveFileSafe("文本文件 (*.txt)|*.txt", "targets.txt", "导出目标角色"), ArgArr(args, 0));

                case "batch_export_items":
                    return Mail.BatchExportItemsToFile(PickSaveFileSafe("文本文件 (*.txt)|*.txt", "items.txt", "导出批量道具"), ArgArr(args, 0));

                case "normalize_batch_item":
                    return Mail.NormalizeItemPayload(ArgObj(args, 0));

                // ==================== Inventory ====================
                case "unpack_inventory":
                    return Inventory.UnpackInventory(ArgInt(args, 0), ArgBool(args, 1, false));

                case "search_magic_seals":
                    return new Dictionary<string, object>
                    {
                        { "loaded", Pvf.IsLoaded },
                        { "items", Pvf.SearchMagicSeals(ArgStr(args, 0), ArgInt(args, 1, 60)) },
                    };

                case "commit_items":
                    return Inventory.CommitItems(ArgInt(args, 0), ArgArr(args, 1));

                case "add_inventory_item":
                    return Inventory.AddInventoryItem(ArgInt(args, 0), ArgObj(args, 1));

                case "set_inventory_money":
                    return Inventory.SetInventoryMoney(ArgInt(args, 0), ArgLong(args, 1));

                case "clear_inventory_tab":
                    return Inventory.ClearInventoryTab(ArgInt(args, 0), ArgStr(args, 1));

                // ==================== System File / Shell ====================
                case "pick_file":
                {
                    string p = PickOpenFileSafe("所有文件|*.*", "选择文件");
                    return string.IsNullOrEmpty(p)
                        ? new Dictionary<string, object> { { "cancelled", true }, { "path", "" } }
                        : new Dictionary<string, object> { { "cancelled", false }, { "path", p } };
                }

                case "pick_save_file":
                {
                    string fn = ArgStr(args, 1, "export.txt");
                    string p = PickSaveFileSafe("所有文件|*.*", fn, "保存文件");
                    return string.IsNullOrEmpty(p)
                        ? new Dictionary<string, object> { { "cancelled", true }, { "path", "" } }
                        : new Dictionary<string, object> { { "cancelled", false }, { "path", p } };
                }

                case "pick_folder":
                {
                    string f = PickFolderSafe("选择目录");
                    return string.IsNullOrEmpty(f)
                        ? new Dictionary<string, object> { { "cancelled", true }, { "path", "" } }
                        : new Dictionary<string, object> { { "cancelled", false }, { "path", f } };
                }

                case "open_path":
                    OpenFolderInExplorer(ArgStr(args, 0));
                    return new Dictionary<string, object> { { "ok", true } };

                case "window_get_topmost":
                    return new Dictionary<string, object> { { "topmost", UiBridge != null && UiBridge.GetTopMost() } };

                case "window_set_topmost":
                {
                    bool current = UiBridge != null && UiBridge.GetTopMost();
                    bool target = (args.Count > 0 && args[0] != null && args[0].Type != JTokenType.Null)
                        ? ArgBool(args, 0, !current)
                        : !current;
                    bool actual = UiBridge != null ? UiBridge.SetTopMost(target) : target;
                    string msg = actual ? "已置顶全部窗口" : "已取消全部窗口置顶";
                    LogService.Append(msg, "info", "window");
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "topmost", actual },
                        { "message", msg },
                    };
                }

                // ==================== Launcher ====================
                case "launcher_get_settings":
                    return Launcher.GetSettings();

                case "launcher_save_settings":
                {
                    string before = StringHelper.AsText(Launcher.GetSettings()["client_dir"], "");
                    var saved = Launcher.SaveSettings(ArgObj(args, 0));
                    string after = StringHelper.AsText(saved["client_dir"], "");
                    if (!string.Equals(before, after, StringComparison.OrdinalIgnoreCase) || !Icons.IsReady)
                        ApplyClientDirToIcons(after);
                    NotifyLauncherChanged(ArgObj(args, 0));
                    return saved;
                }

                case "launcher_set_account":
                {
                    var o = ArgObj(args, 0);
                    bool changed = Launcher.SetAccount(StringHelper.AsText(o["account"], ""), StringHelper.AsText(o["uid"], ""));
                    if (changed) NotifyLauncherChanged(o);
                    return new Dictionary<string, object> { { "changed", changed } };
                }

                case "launcher_pick_client_dir":
                {
                    string d = PickFolderSafe("选择客户端目录");
                    return string.IsNullOrEmpty(d)
                        ? new Dictionary<string, object> { { "cancelled", true }, { "path", "" } }
                        : new Dictionary<string, object> { { "cancelled", false }, { "path", d } };
                }

                case "launcher_window":
                {
                    bool show = ArgBool(args, 0, true);
                    bool ok = UiBridge != null && UiBridge.ShowLauncher(show);
                    return new Dictionary<string, object> { { "ok", ok } };
                }



                case "launcher_list_pvf":
                    return Launcher.ListPvf(ArgStr(args, 0));

                case "launcher_pick_pvf_dir":
                {
                    string d = PickFolderSafe("选择放 PVF 的目录（里面的 .pvf 都会列出来选，复制到客户端时一律改名 Script.pvf）");
                    return string.IsNullOrEmpty(d)
                        ? new Dictionary<string, object> { { "cancelled", true }, { "path", "" } }
                        : new Dictionary<string, object> { { "cancelled", false }, { "path", d } };
                }

                case "launcher_pick_config_dir":
                {
                    string d = PickFolderSafe("选择登录器配置目录");
                    return string.IsNullOrEmpty(d)
                        ? new Dictionary<string, object> { { "cancelled", true }, { "path", "" } }
                        : new Dictionary<string, object> { { "cancelled", false }, { "path", d } };
                }

                case "launcher_import_config":
                {
                    var r = Launcher.ImportConfigDir(ArgStr(args, 0));
                    NotifyLauncherChanged(null);
                    return r;
                }

                case "launcher_launch":
                {
                    var r = Launcher.Launch(ArgObj(args, 0));
                    NotifyLauncherChanged(ArgObj(args, 0)); // 主窗口收到后会再查一次 PVF 有没有变
                    return r;
                }

                case "launcher_copy_pvf":
                {
                    var r = Launcher.CopyPvfToClient(ArgObj(args, 0));
                    NotifyLauncherChanged(null);
                    return r;
                }

                case "launcher_register":
                {
                    var r = Launcher.Register(
                        ArgStr(args, 0), ArgStr(args, 1), ArgStr(args, 2), ArgStr(args, 3),
                        ArgBool(args, 4, false), ArgBool(args, 5, false), ArgBool(args, 6, false));
                    NotifyLauncherChanged(null);
                    return r;
                }

                // ==================== 数据库备份（整库+快速已合并） ====================
                case "backup_list_databases":
                    return Backup.ListDatabases();

                case "backup_list_sets":
                    return Backup.ListSets();

                case "backup_list_files":
                    return Backup.ListFiles(ArgStr(args, 0));

                case "backup_start":
                    return Backup.StartBackup(ArgStrList(args, 0), ArgBool(args, 1, false));

                case "backup_restore":
                    return Backup.StartRestore(ArgArr(args, 0));

                case "backup_status":
                    return Backup.Status();

                case "backup_cancel":
                    return Backup.Cancel();

                case "backup_verify":
                    return Backup.Verify(ArgStr(args, 0));

                case "backup_delete_files":
                    return Backup.DeleteFiles(ArgStrList(args, 0));

                case "backup_delete_set":
                    return Backup.DeleteSet(ArgStr(args, 0));

                case "backup_open_dir":
                {
                    string d = ArgStr(args, 0);
                    OpenFolderInExplorer(string.IsNullOrEmpty(d) ? Config.SqlBakDir : d);
                    return new Dictionary<string, object> { { "ok", true } };
                }

                // ==================== Char Backup ====================

                case "char_backup_list":
                    return CharBackup.ListBackups();

                case "char_backup_now":
                    return CharBackup.BackupNow(ArgInt(args, 0));

                case "char_backup_restore":
                    return CharBackup.Restore(
                        ArgInt(args, 0),
                        ArgStr(args, 1),
                        ArgStrList(args, 2),
                        ArgNullableInt(args, 3),
                        ArgBool(args, 4, false),
                        ArgBool(args, 5, false));

                case "char_backup_inspect":
                    return CharBackup.InspectBackup(ArgStr(args, 0));

                case "char_clone_brief":
                    return CharBackup.GetCharacterBrief(ArgInt(args, 0));

                case "char_clone_execute":
                    return CharBackup.CloneCharacter(
                        ArgInt(args, 0),
                        ArgInt(args, 1),
                        ArgStrList(args, 2),
                        ArgBool(args, 3, true),
                        ArgBool(args, 4, true));

                case "char_backup_pick":
                {
                    string p = PickOpenFileSafe("角色备份 (*.zip)|*.zip|所有文件|*.*", "选择角色备份包");
                    return string.IsNullOrEmpty(p)
                        ? new Dictionary<string, object> { { "cancelled", true }, { "path", "" } }
                        : new Dictionary<string, object> { { "cancelled", false }, { "path", p } };
                }

                case "char_backup_delete":
                    return CharBackup.DeleteBackup(ArgStr(args, 0));

                case "char_backup_open_dir":
                    OpenFolderInExplorer(Config.CharBakDir);
                    return new Dictionary<string, object> { { "ok", true } };

                // ==================== Events ====================
                case "event_list_available":
                    return Events.ListAvailable();

                case "event_list_running":
                    return Events.ListRunning();

                case "event_add":
                    return Events.AddEvent(ArgInt(args, 0), ArgInt(args, 1, 0), ArgInt(args, 2, 0));

                case "event_delete":
                    return Events.DeleteEvent(ArgInt(args, 0));

                // ==================== Server SSH ====================
                case "server_get_form":
                    return Server.GetForm();

                case "server_save_form":
                    return Server.SaveForm(ArgObj(args, 0));

                case "server_pick_key":
                {
                    string p = PickOpenFileSafe("私钥文件 (*.pem;*.key;*.*)|*.pem;*.key;*.*", "选择 SSH 私钥");
                    return string.IsNullOrEmpty(p)
                        ? new Dictionary<string, object> { { "cancelled", true }, { "path", "" } }
                        : new Dictionary<string, object> { { "cancelled", false }, { "path", p } };
                }

                case "server_connect":
                    return Server.Connect(ArgStr(args, 0), ArgInt(args, 1, 22), ArgStr(args, 2), ArgStr(args, 3), ArgStr(args, 4));

                case "server_disconnect":
                    return Server.Disconnect();


                case "server_run_cmd":
                    return Server.RunCmd(ArgStr(args, 0), ArgInt(args, 1, 60));

                case "server_run_script":
                    return Server.RunScript(ArgStr(args, 0, "start"));

                case "server_send_key":
                    return Server.SendKey(ArgStr(args, 0));

                case "server_profile_add":
                    return Server.AddProfile(ArgObj(args, 0));

                case "server_profile_delete":
                    return Server.DeleteProfile(ArgStr(args, 0));

                case "server_profile_select":
                    return Server.SelectProfile(ArgStr(args, 0));

                case "server_exec":
                    return Server.Exec(ArgStr(args, 0), ArgInt(args, 1, 120));

                // ---- 文件管理（SFTP）----
                case "server_ls":
                    return Server.ListDir(ArgStr(args, 0));

                case "server_mkdir":
                    return Server.MakeDir(ArgStr(args, 0));

                case "server_rename":
                    return Server.Rename(ArgStr(args, 0), ArgStr(args, 1));

                case "server_delete":
                    return Server.Delete(ArgStrList(args, 0));

                case "server_chmod":
                    return Server.Chmod(ArgStrList(args, 0), ArgStr(args, 1));

                case "server_read_text":
                    return Server.ReadText(ArgStr(args, 0));

                case "server_write_text":
                    return Server.WriteText(ArgStr(args, 0), ArgStr(args, 1), ArgStr(args, 2, "utf-8"), ArgBool(args, 3, false));

                case "server_upload":
                {
                    // args: 远程目录, 方式("files" 多选文件 / "folder" 选文件夹 / "paths" 直接给本地路径数组), 是否压缩, [本地路径数组]
                    string mode = ArgStr(args, 1, "files");
                    var locals = new List<string>();
                    if (mode == "folder")
                    {
                        string d = PickFolderSafe("选择要上传的文件夹（整个文件夹会传到服务器当前目录下）");
                        if (!string.IsNullOrEmpty(d)) locals.Add(d);
                    }
                    else if (mode == "paths")
                    {
                        locals = ArgStrList(args, 3);
                    }
                    else if (UiBridge != null)
                    {
                        locals.AddRange(UiBridge.PickOpenFiles("所有文件|*.*", "选择要上传的文件（可多选）") ?? new string[0]);
                    }
                    if (locals.Count == 0) return new Dictionary<string, object> { { "cancelled", true } };
                    return Server.Upload(locals, ArgStr(args, 0), ArgBool(args, 2, true));
                }

                case "server_download":
                {
                    string d = PickFolderSafe("下载到哪个本地文件夹");
                    if (string.IsNullOrEmpty(d)) return new Dictionary<string, object> { { "cancelled", true } };
                    return Server.Download(ArgStrList(args, 0), d, ArgBool(args, 1, true));
                }

                case "server_transfers":
                    return Server.ListTransfers();

                case "server_transfer_cancel":
                    return Server.CancelTransfer(ArgInt(args, 0));

                case "server_transfers_clear":
                    return Server.ClearTransfers();

                case "server_poll_log":
                    return Server.PollLog(ArgInt(args, 0, 0));

                case "server_upload_pvf":
                {
                    string localPath = ArgStr(args, 0).Trim();
                    string remotePath = ArgStr(args, 1, "/home/neople/game/Script.pvf");
                    bool pickIfEmpty = ArgBool(args, 2, true);
                    if (string.IsNullOrEmpty(localPath))
                    {
                        if (pickIfEmpty)
                        {
                            localPath = PickOpenFileSafe("PVF 文件 (*.pvf)|*.pvf|所有文件|*.*", "选择要上传到服务器的 Script.pvf");
                            if (string.IsNullOrEmpty(localPath))
                            {
                                return new Dictionary<string, object>
                                {
                                    { "ok", false },
                                    { "cancelled", true },
                                    { "message", "已取消上传" },
                                };
                            }
                        }
                        else
                        {
                            var settings = Launcher.GetSettings();
                            localPath = StringHelper.AsText(settings["pvf_source_path"], "").Trim();
                            if (string.IsNullOrEmpty(localPath))
                                localPath = Config.GetString("PVF_PATH", "").Trim();
                        }
                    }
                    return Server.UploadPvf(localPath, remotePath);
                }

                // ==================== Quests ====================
                case "quest_status":
                    return Quests.GetStatus(ArgInt(args, 0));

                case "quest_catalog":
                    return Quests.GetCatalog(ArgStr(args, 0), ArgInt(args, 1, 400));

                case "quest_complete_ids":
                    return Quests.CompleteIds(ArgInt(args, 0), ArgArr(args, 1), ArgInt(args, 2, 1));

                case "quest_complete_filtered":
                    return Quests.CompleteFiltered(ArgInt(args, 0), ArgStr(args, 1), args.Count > 2 ? (object)args[2] : null);

                case "quest_reset_all":
                    return Quests.ResetAll(ArgInt(args, 0));

                // ==================== Logs & Crash & Global Search ====================
                case "log_poll":
                    return LogService.Poll(ArgInt(args, 0, 0));

                case "log_clear":
                    return LogService.Clear();

                case "app_log":
                    LogService.Append(ArgStr(args, 0), ArgStr(args, 1, "info"), ArgStr(args, 2));
                    return new Dictionary<string, object> { { "ok", true } };



                case "crash_start_scan":
                    return Crash.StartScan(ArgStr(args, 0, "char"), ArgInt(args, 1, 0), ArgInt(args, 2, 0));

                case "crash_start_apply":
                    return Crash.StartApply(ArgArr(args, 0), ArgBool(args, 1, true));

                case "crash_poll_job":
                    return Crash.PollJob(ArgInt(args, 0, 0));

                case "crash_cancel_job":
                    return Crash.CancelJob();

                case "crash_rewind_login":
                    return Crash.RewindLogin(ArgStr(args, 0));

                case "item_search_status":
                    return Search.GetStatus();

                case "item_search_start_scan":
                    return Search.StartScan();

                case "item_search_poll":
                    return Search.PollJob();

                case "item_search_cancel":
                    return Search.Cancel();

                case "item_search":
                    return Search.SearchItem(
                        ArgInt(args, 0, 0),
                        ArgStrList(args, 1),
                        ArgInt(args, 2, 2000),
                        ArgInt(args, 3, 1),
                        ArgInt(args, 4, 0),
                        ArgStr(args, 5, "qty"),
                        ArgStr(args, 6, "descending"));

                // ==================== Misc ====================
                case "misc_get_pvp":
                    return Misc.GetPvp(ArgInt(args, 0));

                case "misc_set_pvp":
                    return Misc.SetPvp(ArgInt(args, 0), ArgInt(args, 1), ArgInt(args, 2), ArgInt(args, 3), ArgInt(args, 4));

                case "misc_unlock_account_limit":
                    return Misc.UnlockAccountLimit(ArgInt(args, 0));

                case "misc_enable_lr_slot":
                    return Misc.EnableLrSlot(ArgInt(args, 0));

                case "misc_unlock_dungeon":
                    return Misc.UnlockDungeon(ArgInt(args, 0));

                case "misc_unlock_equip_level":
                    return Misc.UnlockEquipLevel(ArgInt(args, 0));

                case "misc_reset_altar":
                    return Misc.ResetAltar(ArgInt(args, 0));

                case "misc_max_expert":
                    return Misc.MaxExpert(ArgInt(args, 0));

                case "misc_reset_dimension":
                    return Misc.ResetDimension(ArgInt(args, 0));

                case "misc_unlimited_weight":
                    return Misc.UnlimitedWeight(ArgInt(args, 0));


                // ==================== Welfare ====================
                case "welfare_status":
                    return Welfare.GetStatus();

                case "welfare_start":
                    return Welfare.Start();

                case "welfare_stop":
                    return Welfare.Stop();

                case "welfare_list_templates":
                    return Welfare.ListTemplates();

                case "welfare_blank_template":
                    return Welfare.BlankTemplate();

                case "welfare_blank_reward":
                    return Welfare.BlankReward();

                case "welfare_save_template":
                    return Welfare.SaveTemplate(ArgObj(args, 0));

                case "welfare_delete_template":
                    return Welfare.DeleteTemplate(ArgStr(args, 0));

                case "welfare_copy_template":
                    return Welfare.CopyTemplate(ArgStr(args, 0), ArgStr(args, 1));

                case "welfare_toggle_template":
                    return Welfare.ToggleTemplate(ArgStr(args, 0));


                case "welfare_list_schemes":
                    return Welfare.ListSchemes();

                case "welfare_blank_scheme":
                    return Welfare.BlankScheme();

                case "welfare_save_scheme":
                    return Welfare.SaveScheme(ArgObj(args, 0));

                case "welfare_delete_scheme":
                    return Welfare.DeleteScheme(ArgStr(args, 0));

                case "welfare_toggle_scheme":
                    return Welfare.ToggleScheme(ArgStr(args, 0));

                case "welfare_reset_today":
                    return Welfare.ResetToday(ArgStr(args, 0));

                case "welfare_preview":
                    return Welfare.PreviewTargets(ArgStr(args, 0));

                case "welfare_dispatch_now":
                    return Welfare.DispatchNow(ArgStr(args, 0));

                case "welfare_list_logs":
                    return Welfare.ListLogs(ArgStr(args, 0), ArgStr(args, 1), ArgStr(args, 2), ArgInt(args, 3, 2000));

                case "welfare_export_logs":
                {
                    string csvPath = PickSaveFileSafe("CSV 文件 (*.csv)|*.csv", "welfare_logs.csv", "导出在线福利发放记录");
                    return Welfare.ExportLogsToCsv(csvPath, ArgStr(args, 0), ArgStr(args, 1), ArgStr(args, 2));
                }

                case "welfare_clear_logs":
                    return Welfare.ClearLogs(ArgInt(args, 0, 0));

                // ==================== Diagnostics ====================
                case "gm_diag_log":
                    Diag.AppendFrontend(ArgStr(args, 0));
                    return new Dictionary<string, object> { { "ok", true } };

                case "gm_diag_report":
                    return Diag.ReportClient(args.Count > 0 ? args[0].ToString() : "");




                default:
                    throw new NotSupportedException("未知 API 方法: " + method);
            }
        }

        public void Dispose()
        {
            try { Welfare.Stop(); } catch { }
            try { Server.Disconnect(); } catch { }
            try { Db.Disconnect(); } catch { }
        }

        private static string ReadVersion()
        {
            return AppVersion.Value;
        }

        private string PickOpenFileSafe(string filter, string title)
        {
            return UiBridge != null ? (UiBridge.PickOpenFile(filter, title) ?? "") : "";
        }

        private string PickSaveFileSafe(string filter, string defaultFileName, string title)
        {
            return UiBridge != null ? (UiBridge.PickSaveFile(filter, defaultFileName, title) ?? "") : "";
        }

        /// <summary>登录器配置变了：通知悬浮窗和主窗口重新读取（payload._from 是发起方，页面忽略自己的回声）。</summary>
        private void NotifyLauncherChanged(JObject payload)
        {
            if (UiBridge == null) return;
            string origin = payload != null ? StringHelper.AsText(payload["_from"], "") : "";
            try { UiBridge.Broadcast("launcher", origin); } catch { }
        }

        /// <summary>跟随登录器（默认开）：PVF 和 ImagePacks2 默认都取登录器里设置的客户端目录。</summary>
        private bool FollowLauncher
        {
            get { return Config.GetBool("follow_launcher_client", true); }
        }

        private Dictionary<string, object> AutoLoadPvf()
        {
            if (!FollowLauncher) return Pvf.AutoLoadLast();
            string reason;
            string path = Launcher.ResolveFollowPvf(out reason);
            return Pvf.AutoLoadFollow(path, reason);
        }

        private Dictionary<string, object> FollowStatus()
        {
            string reason = "";
            string path = FollowLauncher ? Launcher.ResolveFollowPvf(out reason) : "";
            return new Dictionary<string, object>
            {
                { "enabled", FollowLauncher },
                { "pvf_path", path },
                { "pvf_reason", reason },
                { "client_dir", StringHelper.AsText(Launcher.GetSettings()["client_dir"], "") },
                { "imagepacks_path", Icons.ImagePacksPath },
            };
        }

        /// <summary>启动时后台建贴图索引：跟随登录器时优先客户端目录，否则用手动选过的目录。</summary>
        private void StartupIconIndex()
        {
            string clientDir = StringHelper.AsText(Launcher.GetSettings()["client_dir"], "");
            string saved = Config.GetString("imagepacks_path", "");
            bool clientOk = !StringHelper.IsNullOrWhiteSpace(clientDir) && System.IO.Directory.Exists(System.IO.Path.Combine(clientDir, "ImagePacks2"));
            if (FollowLauncher && clientOk)
                Icons.StartIndexInBackground(clientDir, false);
            else if (!StringHelper.IsNullOrWhiteSpace(saved))
                Icons.StartIndexInBackground(saved, false);
            else if (clientOk)
                Icons.StartIndexInBackground(clientDir, true);
        }

        /// <summary>客户端目录同时作为物品图标的 ImagePacks2 来源（后台建索引，不卡界面）。</summary>
        private void ApplyClientDirToIcons(string clientDir)
        {
            if (StringHelper.IsNullOrWhiteSpace(clientDir) || !System.IO.Directory.Exists(clientDir)) return;
            string packs = System.IO.Path.Combine(clientDir, "ImagePacks2");
            if (Icons.IsReady && (string.Equals(Icons.ImagePacksPath, clientDir, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Icons.ImagePacksPath, packs, StringComparison.OrdinalIgnoreCase))) return;
            Icons.StartIndexInBackground(clientDir, !FollowLauncher);
        }

        private string PickFolderSafe(string description)
        {
            return UiBridge != null ? (UiBridge.PickFolder(description) ?? "") : "";
        }

        private static void OpenFolderInExplorer(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                Directory.CreateDirectory(path);
                Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch { }
        }

        private static string ArgStr(JArray args, int idx, string def = "")
        {
            if (idx >= args.Count || args[idx] == null || args[idx].Type == JTokenType.Null) return def;
            return args[idx].ToString();
        }

        private static int ArgInt(JArray args, int idx, int def = 0)
        {
            if (idx >= args.Count || args[idx] == null || args[idx].Type == JTokenType.Null) return def;
            return StringHelper.AsInt(args[idx], def);
        }

        private static int? ArgNullableInt(JArray args, int idx)
        {
            if (idx >= args.Count || args[idx] == null || args[idx].Type == JTokenType.Null) return null;
            int val;
            string s = args[idx].ToString().Trim();
            if (string.IsNullOrEmpty(s)) return null;
            return int.TryParse(s, out val) ? (int?)val : null;
        }

        private static long ArgLong(JArray args, int idx, long def = 0)
        {
            if (idx >= args.Count || args[idx] == null || args[idx].Type == JTokenType.Null) return def;
            return StringHelper.AsLong(args[idx], def);
        }

        private static bool ArgBool(JArray args, int idx, bool def = false)
        {
            if (idx >= args.Count || args[idx] == null || args[idx].Type == JTokenType.Null) return def;
            return StringHelper.AsBool(args[idx], def);
        }

        private static JObject ArgObj(JArray args, int idx)
        {
            if (idx >= args.Count) return new JObject();
            return args[idx] as JObject ?? new JObject();
        }

        private static JArray ArgArr(JArray args, int idx)
        {
            if (idx >= args.Count) return new JArray();
            return args[idx] as JArray ?? new JArray();
        }

        private static List<int> ArgIntList(JArray args, int idx)
        {
            var list = new List<int>();
            if (idx >= args.Count) return list;
            if (args[idx] is JArray arr)
            {
                foreach (var t in arr) list.Add(StringHelper.AsInt(t));
            }
            return list;
        }

        private static List<string> ArgStrList(JArray args, int idx)
        {
            var list = new List<string>();
            if (idx >= args.Count || args[idx] == null || args[idx].Type == JTokenType.Null) return list;
            if (args[idx] is JArray arr)
            {
                foreach (var t in arr) list.Add(t.ToString());
            }
            else if (args[idx].Type == JTokenType.String && !string.IsNullOrEmpty(args[idx].ToString()))
            {
                list.Add(args[idx].ToString());
            }
            return list;
        }
    }
}
