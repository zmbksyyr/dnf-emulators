using System;
using System.Collections.Generic;
using System.Data;
using System.Text;
using GmTool.Core.Utils;
using MySql.Data.MySqlClient;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    public class DbService : IDisposable
    {
        private static readonly string[] PasswordFallbacks = new string[] { "123456", "uu5!^%jg" };

        private readonly ConfigService _config;
        private readonly object _connMapLock = new object();
        private readonly Dictionary<string, MySqlConnection> _connections = new Dictionary<string, MySqlConnection>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, object> _dbLocks = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private int _generation; // 每次断开 +1；_connMapLock 内读写
        private readonly HashSet<string> _opening = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // 后台正在开连接的库；_connMapLock 内读写
        private readonly HashSet<string> _batchUnsupported = new HashSet<string>(StringComparer.Ordinal); // 这台服务器合并不了的合并查询（TryQueryBatch 的 key）；断开时清空

        /// <summary>环境变量 GMTOOL_NO_BATCH=1：关掉合并查询，全部按原来逐条查（对比结果 / 万一某台服务器合并查询有问题时用）。</summary>
        private static readonly bool BatchOff = Environment.GetEnvironmentVariable("GMTOOL_NO_BATCH") == "1";

        public bool IsConnected { get; private set; }
        public string Host { get; private set; }
        public int Port { get; private set; }
        public string User { get; private set; }
        public string Password { get; private set; }
        public int EncodeModeIndex { get; set; }

        public DbService(ConfigService config)
        {
            _config = config;
            Host = _config.GetString("DB_IP", "192.168.200.131");
            Port = _config.GetInt("DB_PORT", 3306);
            User = _config.GetString("DB_USER", "game");
            Password = _config.GetString("DB_PWD", "123456");
            EncodeModeIndex = 0;
        }

        public void NeedDb()
        {
            if (!IsConnected)
            {
                throw new InvalidOperationException("请先连接数据库");
            }
        }

        public Dictionary<string, object> GetForm()
        {
            return new Dictionary<string, object>
            {
                { "host", _config.GetString("DB_IP", "").Trim() },
                { "port", _config.GetInt("DB_PORT", 3306) },
                { "user", _config.GetString("DB_USER", "") },
                { "password", _config.GetString("DB_PWD", "") },
                { "remember", true },
                { "auto_login", _config.GetBool("DB_AUTO_LOGIN", false) },
                { "connected", IsConnected },
                { "connections", _config.GetDbConnections() },
                { "servers", new object[0] },
                { "title", "老唐GMTool" },
                { "author", "很大丶1184582324" }
            };
        }

        public Dictionary<string, object> SaveConnection(JObject payload)
        {
            if (payload == null) payload = new JObject();
            string id = payload["id"] != null ? payload["id"].ToString() : "";
            string name = payload["name"] != null ? payload["name"].ToString() : "";
            string host = payload["host"] != null ? payload["host"].ToString() : "";
            int port = payload["port"] != null ? StringHelper.AsInt(payload["port"].ToString(), 3306) : 3306;
            string user = payload["user"] != null ? payload["user"].ToString() : "";
            string password = payload["password"] != null ? payload["password"].ToString() : "";
            string note = payload["note"] != null ? payload["note"].ToString() : "";

            var saved = _config.SaveDbConnection(id, name, host, port, user, password, note);
            return new Dictionary<string, object>
            {
                { "connection", saved },
                { "connections", _config.GetDbConnections() }
            };
        }

        public Dictionary<string, object> DeleteConnection(string id)
        {
            bool deleted = _config.DeleteDbConnection(id);
            return new Dictionary<string, object>
            {
                { "deleted", deleted },
                { "connections", _config.GetDbConnections() }
            };
        }

        public Dictionary<string, object> SetAutoLogin(bool enabled)
        {
            _config.SetValue("DB_AUTO_LOGIN", enabled);
            _config.SaveConfig();
            return new Dictionary<string, object> { { "auto_login", enabled } };
        }

        public Dictionary<string, object> Connect(string host, int port, string user, string password, bool remember)
        {
            Disconnect();
            Host = (host ?? string.Empty).Trim();
            if (Host.Length == 0) throw new InvalidOperationException("请填写数据库 IP");
            Port = (port >= 1 && port <= 65535) ? port : 3306;
            User = (user ?? string.Empty).Trim();
            Password = password ?? string.Empty;

            var candidates = BuildPasswordCandidates(Password);
            Exception lastEx = null;
            string usedPwd = Password;
            MySqlConnection firstConn = null;

            foreach (string pwd in candidates)
            {
                MySqlConnection testConn = null;
                try
                {
                    testConn = OpenNewConnection("d_taiwan", Host, Port, User, pwd);
                    using (var cmd = new MySqlCommand("SELECT 1", testConn))
                    {
                        cmd.ExecuteScalar();
                    }
                    firstConn = testConn;
                    usedPwd = pwd;
                    lastEx = null;
                    break;
                }
                catch (Exception ex)
                {
                    if (testConn != null) { try { testConn.Dispose(); } catch { } }
                    lastEx = ex;
                    if (!IsAuthError(ex)) throw;
                }
            }

            if (lastEx != null) throw lastEx;

            Password = usedPwd;
            // 试连成功的这条直接留作 d_taiwan 的常驻连接（以前用完就关，第一次查询又得重新开一条）
            lock (_connMapLock) _connections["d_taiwan"] = firstConn;
            IsConnected = true;
            WarmUpConnections();

            if (remember)
            {
                _config.SetValue("DB_IP", Host);
                _config.SetValue("DB_PORT", Port);
                _config.SetValue("DB_USER", User);
                _config.SetValue("DB_PWD", usedPwd);
                _config.SaveConfig();
            }
            _config.RecordDbConnection(Host, Port, User, usedPwd, remember);

            bool fallback = !string.Equals(usedPwd, password ?? string.Empty, StringComparison.Ordinal);
            if (fallback)
            {
                LogService.Append("数据库密码校验自动切换为备用密码并连接成功", "warn", "登录");
            }
            LogService.Append(string.Format("数据库已连接 {0}:{1}（{2}）", Host, Port, User), "success", "登录");

            return new Dictionary<string, object>
            {
                { "connected", true },
                { "message", string.Format("数据库连接成功 {0}:{1}", Host, Port) },
                { "host", Host },
                { "port", Port },
                { "user", User },
                { "password", usedPwd },
                { "fallback", fallback }
            };
        }

        public Dictionary<string, object> Disconnect()
        {
            bool wasConnected = IsConnected;
            lock (_connMapLock)
            {
                _generation++; // 还在路上的预热连接回来后发现代数变了，就自己关掉，不会混进新连接
                foreach (var kv in _connections)
                {
                    try { kv.Value.Close(); kv.Value.Dispose(); } catch { }
                }
                _connections.Clear();
                _batchUnsupported.Clear(); // 下次可能连的是另一台服务器

            }
            IsConnected = false;
            if (wasConnected)
            {
                LogService.Append("数据库已断开", "info", "登录");
            }
            return new Dictionary<string, object>
            {
                { "connected", false },
                { "message", "数据库已断开" }
            };
        }

        public MySqlConnection OpenDedicatedConnection(
            string db = null,
            int timeoutSeconds = 15,
            int commandTimeoutSeconds = 300,
            bool allowZeroDateTime = false,
            bool useCompression = false)
        {
            NeedDb();
            return OpenNewConnection(db, Host, Port, User, Password, timeoutSeconds, commandTimeoutSeconds, allowZeroDateTime, useCompression);
        }

        public List<Dictionary<string, object>> Query(string db, string sql, params KeyValuePair<string, object>[] parameters)
        {
            return ExecuteWithDb(db, false, conn =>
            {
                using (var cmd = BuildCommand(conn, sql, parameters))
                using (var reader = cmd.ExecuteReader())
                {
                    return ReadRows(reader);
                }
            });
        }

        private static List<Dictionary<string, object>> ReadRows(MySqlDataReader reader)
        {
            var rows = new List<Dictionary<string, object>>();
            while (reader.Read())
            {
                var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    object val = reader.IsDBNull(i) ? null : reader.GetValue(i);
                    row[reader.GetName(i)] = val;
                }
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// 几条 SELECT 一次发给服务器（一次网络往返），按顺序返回每条的结果行。
        ///
        /// 为什么要有：数据库在外网时，每次往返要几十 ms；一个操作要查好几张表（比如打开背包查 8 张），
        /// 一条一条查就是 8 个来回。合在一起只等 1 个来回。
        ///
        /// 用法：表名写全（库名.表名），因为这几条在同一条连接上执行；参数所有语句共用。
        /// 返回 null = 这次没合并成（这台服务器缺表 / 缺列等 SQL 错误，或者某行数据读不出来），
        /// 调用方照原来的逐条查询走一遍（逐条各自容错，结果和以前完全一样）。
        /// 缺表缺列这类错误按 key 记住，同一次连接里以后直接返回 null，不再白跑一次。连接断开这类错误照常抛出。
        /// </summary>
        public List<List<Dictionary<string, object>>> TryQueryBatch(string key, string db, string[] sqls, params KeyValuePair<string, object>[] parameters)
        {
            if (BatchOff) return null;
            lock (_connMapLock)
            {
                if (_batchUnsupported.Contains(key)) return null;
            }
            string sql = string.Join(";\n", sqls);
            try
            {
                var all = ExecuteWithDb(db, false, conn =>
                {
                    var sets = new List<List<Dictionary<string, object>>>();
                    using (var cmd = BuildCommand(conn, sql, parameters))
                    using (var reader = cmd.ExecuteReader())
                    {
                        do
                        {
                            sets.Add(ReadRows(reader));
                        } while (reader.NextResult());
                    }
                    return sets;
                });
                return all.Count == sqls.Length ? all : null;
            }
            catch (MySqlException ex)
            {
                if (IsConnectionError(ex.Number)) throw;
                lock (_connMapLock) _batchUnsupported.Add(key);
                TraceSqlError(db + "（合并查询 " + key + "，以后逐条查）", ex, false);
                return null;
            }
            catch (MySql.Data.Types.MySqlConversionException)
            {
                return null; // 某行数据转不了（比如零日期）：这次逐条查，各自容错
            }
        }

        public List<object[]> QueryRows(string db, string sql, params KeyValuePair<string, object>[] parameters)
        {
            return ExecuteWithDb(db, false, conn =>
            {
                using (var cmd = BuildCommand(conn, sql, parameters))
                using (var reader = cmd.ExecuteReader())
                {
                    var rows = new List<object[]>();
                    int fc = reader.FieldCount;
                    while (reader.Read())
                    {
                        object[] arr = new object[fc];
                        for (int i = 0; i < fc; i++)
                        {
                            arr[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                        }
                        rows.Add(arr);
                    }
                    return rows;
                }
            });
        }

        public int Execute(string db, string sql, params KeyValuePair<string, object>[] parameters)
        {
            return ExecuteWithDb(db, false, conn =>
            {
                using (var cmd = BuildCommand(conn, sql, parameters))
                {
                    return cmd.ExecuteNonQuery();
                }
            });
        }

        public int ExecuteLatin1(string db, string sql, params KeyValuePair<string, object>[] parameters)
        {
            return ExecuteWithDb(db, true, conn =>
            {
                using (var cmd = BuildCommand(conn, sql, parameters))
                {
                    return cmd.ExecuteNonQuery();
                }
            });
        }

        public long ExecuteInsertLatin1(string db, string sql, params KeyValuePair<string, object>[] parameters)
        {
            return ExecuteWithDb(db, true, conn =>
            {
                using (var cmd = BuildCommand(conn, sql, parameters))
                {
                    cmd.ExecuteNonQuery();
                    return cmd.LastInsertedId;
                }
            });
        }

        public long ExecuteInsert(string db, string sql, params KeyValuePair<string, object>[] parameters)
        {
            return ExecuteWithDb(db, false, conn =>
            {
                using (var cmd = BuildCommand(conn, sql, parameters))
                {
                    cmd.ExecuteNonQuery();
                    return cmd.LastInsertedId;
                }
            });
        }

        public object Scalar(string db, string sql, params KeyValuePair<string, object>[] parameters)
        {
            return ExecuteWithDb(db, false, conn =>
            {
                using (var cmd = BuildCommand(conn, sql, parameters))
                {
                    object val = cmd.ExecuteScalar();
                    return val == DBNull.Value ? null : val;
                }
            });
        }

        public List<string> ListDatabases()
        {
            var rows = QueryRows("d_taiwan", "SHOW DATABASES;");
            var list = new List<string>();
            foreach (var row in rows)
            {
                if (row.Length > 0 && row[0] != null) list.Add(row[0].ToString());
            }
            return list;
        }

        public static KeyValuePair<string, object> Param(string name, object value)
        {
            return new KeyValuePair<string, object>(name, value);
        }

        public string DecodeDbText(object rawVal)
        {
            return DecodeDbTextWithMode(rawVal, EncodeModeIndex);
        }

        private static string DecodeDbTextWithMode(object rawVal, int modeIndex)
        {
            if (rawVal == null || rawVal == DBNull.Value) return string.Empty;
            if (rawVal is byte[])
            {
                string modeName = (modeIndex >= 0 && modeIndex < DnfEncoding.SupportedModes.Length)
                    ? DnfEncoding.SupportedModes[modeIndex]
                    : "混合";
                return DnfEncoding.DecodeRawBytes((byte[])rawVal, modeName);
            }
            return DnfEncoding.DecodeWithMode(rawVal.ToString(), modeIndex);
        }

        /// <summary>
        /// 所有查询的入口。每个库一条常驻连接（库锁保证同一条连接不会被两个线程同时用）。
        ///
        /// 为什么这么写：MySql.Data 6.7 每新开一条连接都要查一次 WMI 系统信息，约 0.2 秒，而且多条同时开也是排队的。
        /// 所以某个库的连接还没开好时，不让用户的操作干等：先借连库时就开好的主连接（d_taiwan）切到这个库执行，
        /// 同时后台去开这个库自己的连接；开好以后就各用各的，互不排队。
        /// </summary>
        private T ExecuteWithDb<T>(string db, bool useLatin1Session, Func<MySqlConnection, T> action)
        {
            NeedDb();
            if (!IsPrimary(db) && !HasOpenConnection(db))
            {
                OpenOwnConnectionAsync(db);
                T borrowed;
                if (TryExecuteBorrowed(db, useLatin1Session, action, out borrowed)) return borrowed;
                // 主连接也不可用：走下面的老路，自己开连接
            }

            object dbLock = GetDbLock(db);
            lock (dbLock)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    MySqlConnection conn = EnsureConnection(db);
                    try
                    {
                        return RunOn(conn, useLatin1Session, action);
                    }
                    catch (MySqlException ex)
                    {
                        bool broken = IsBrokenConnection(conn, ex);
                        TraceSqlError(db, ex, broken);
                        // SQL 本身的错（列不存在、表不存在、主键冲突…）连接还是好的：直接抛给调用方，不要丢连接重连
                        // （以前每次 SQL 报错都丢掉连接再重开两次，白白多等约 0.4 秒）
                        if (!broken) throw;
                        DropConnection(db);
                        if (attempt == 1) throw;
                    }
                }
            }
            return default(T);
        }

        private static T RunOn<T>(MySqlConnection conn, bool useLatin1Session, Func<MySqlConnection, T> action)
        {
            PerfTrace.AddRoundTrips(useLatin1Session ? 3 : 1); // latin1 前后各多一次 SET NAMES
            if (useLatin1Session)
            {
                using (var setCmd = new MySqlCommand("SET NAMES latin1;", conn))
                {
                    setCmd.ExecuteNonQuery();
                }
            }
            try
            {
                return action(conn);
            }
            finally
            {
                if (useLatin1Session)
                {
                    try
                    {
                        using (var restoreCmd = new MySqlCommand("SET NAMES utf8;", conn))
                        {
                            restoreCmd.ExecuteNonQuery();
                        }
                    }
                    catch { }
                }
            }
        }

        /// <summary>借主连接（d_taiwan）切到 db 执行，执行完切回。主连接不可用返回 false（调用方走老路）；SQL 本身的错照常抛。</summary>
        private bool TryExecuteBorrowed<T>(string db, bool useLatin1Session, Func<MySqlConnection, T> action, out T result)
        {
            result = default(T);
            lock (GetDbLock(PrimaryDb))
            {
                MySqlConnection conn;
                lock (_connMapLock)
                {
                    if (!_connections.TryGetValue(PrimaryDb, out conn) || conn == null || conn.State != ConnectionState.Open) return false;
                }
                bool switched = false;
                try
                {
                    PerfTrace.AddRoundTrips(2); // 切过去、切回来
                    conn.ChangeDatabase(db);
                    switched = true;
                    result = RunOn(conn, useLatin1Session, action);
                    return true;
                }
                catch (MySqlException ex)
                {
                    bool broken = IsBrokenConnection(conn, ex);
                    TraceSqlError(db + "（借主连接）", ex, broken);
                    if (!broken) throw;
                    DropConnection(PrimaryDb);
                    return false;
                }
                finally
                {
                    if (switched && conn.State == ConnectionState.Open)
                    {
                        try { conn.ChangeDatabase(PrimaryDb); }
                        catch { DropConnection(PrimaryDb); }
                    }
                }
            }
        }

        private static void TraceSqlError(string db, MySqlException ex, bool broken)
        {
            if (PerfTrace.On)
                PerfTrace.Write(string.Format("[TRACE] SQL 出错 {0} #{1} {2}{3}", db, ex.Number, ex.Message, broken ? "（连接已断，重连）" : ""));
        }

        private const string PrimaryDb = "d_taiwan";

        private static bool IsPrimary(string db)
        {
            return string.Equals(db, PrimaryDb, StringComparison.OrdinalIgnoreCase);
        }

        private bool HasOpenConnection(string db)
        {
            lock (_connMapLock)
            {
                MySqlConnection conn;
                return _connections.TryGetValue(db ?? string.Empty, out conn) && conn != null && conn.State == ConnectionState.Open;
            }
        }

        /// <summary>后台给 db 开它自己的常驻连接（同一个库同时只开一次）。</summary>
        private void OpenOwnConnectionAsync(string db)
        {
            if (!MarkOpening(db)) return;
            System.Threading.ThreadPool.QueueUserWorkItem(_ => OpenOwnConnection(db));
        }

        private bool MarkOpening(string db)
        {
            lock (_connMapLock)
            {
                if (_opening.Contains(db)) return false;
                _opening.Add(db);
                return true;
            }
        }

        /// <summary>开 db 的常驻连接（调用前必须 MarkOpening 成功）。开不了就算了，用到时照常报错。</summary>
        private void OpenOwnConnection(string db)
        {
            try
            {
                long t = PerfTrace.Start();
                lock (GetDbLock(db))
                {
                    if (IsConnected) EnsureConnection(db);
                }
                if (PerfTrace.On) PerfTrace.Write(string.Format("[TRACE] 开连接 {0} {1:0.0}ms", db, PerfTrace.Ms(t)));
            }
            catch { }
            finally
            {
                lock (_connMapLock) _opening.Remove(db);
            }
        }

        /// <summary>连接是不是真的断了（网络断开 / 服务器重启 / 超时被踢），不是 SQL 语句本身的错。</summary>
        private static bool IsBrokenConnection(MySqlConnection conn, MySqlException ex)
        {
            // 网络断开 / 读写超时这类致命错误，驱动会自己把连接关掉（State 不再是 Open）
            if (conn == null || conn.State != ConnectionState.Open) return true;
            return IsConnectionError(ex.Number);
        }

        /// <summary>按错误号判断是不是连接层面的错（连不上 / 断开 / 超时），不是 SQL 语句本身的错。</summary>
        private static bool IsConnectionError(int number)
        {
            switch (number)
            {
                case 1040: // Too many connections
                case 1042: // Can't get hostname / Unable to connect
                case 1053: // Server shutdown in progress
                case 1152: // Aborted connection
                case 1158: case 1159: case 1160: case 1161: // 网络读写错误 / 超时
                case 2002: case 2003: case 2006: case 2013: case 2055: // 连不上 / gone away / lost connection
                    return true;
                default:
                    return false;
            }
        }

        private object GetDbLock(string db)
        {
            lock (_connMapLock)
            {
                object lk;
                if (!_dbLocks.TryGetValue(db ?? string.Empty, out lk))
                {
                    lk = new object();
                    _dbLocks[db ?? string.Empty] = lk;
                }
                return lk;
            }
        }

        /// <summary>
        /// 取某个库的常驻连接，没有就新开。调用方（ExecuteWithDb）已持有这个库的锁，同一个库不会同时开两条。
        /// 新开连接很慢（MySql.Data 6.7 每次都要查一遍 WMI 系统信息，约 0.2 秒），所以开的过程不占全局锁，
        /// 否则开一个库的连接时，所有别的库的查询都得干等。
        /// </summary>
        private MySqlConnection EnsureConnection(string db)
        {
            int gen;
            lock (_connMapLock)
            {
                MySqlConnection conn;
                if (_connections.TryGetValue(db, out conn))
                {
                    if (conn != null && conn.State == ConnectionState.Open) return conn;
                    try { if (conn != null) conn.Dispose(); } catch { }
                    _connections.Remove(db);
                }
                gen = _generation;
            }
            var fresh = OpenNewConnection(db, Host, Port, User, Password);
            lock (_connMapLock)
            {
                if (gen != _generation)
                {
                    // 开的过程中断开 / 换了库：这条是旧服务器的，不能用
                    try { fresh.Dispose(); } catch { }
                    throw new InvalidOperationException("数据库连接已断开，请重新连接");
                }
                _connections[db] = fresh;
                return fresh;
            }
        }

        /// <summary>
        /// 连库后在后台把常用库的连接先开好（每条约 0.2 秒）。开好之前用到的库会先借主连接，不用等。
        /// 按「连上后最先用到」的顺序一条一条开：WMI 查询在系统里是排队执行的，并行开反而所有库都要等到最后才好。
        /// 已经有别的线程在开的库跳过；开不了（比如某个库不存在）也跳过，用到时照常报错。
        /// </summary>
        private void WarmUpConnections()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                foreach (string db in WarmDbs)
                {
                    if (!IsConnected) return;
                    if (HasOpenConnection(db) || !MarkOpening(db)) continue;
                    OpenOwnConnection(db);
                }
            });
        }

        /// <summary>预热顺序 = 连上后用到的先后：账号列表（角色表 + 在线状态）→ 钱包 → 角色背包 / 技能 → 在线角色。</summary>
        private static readonly string[] WarmDbs = { "taiwan_cain", "taiwan_login", "taiwan_billing", "taiwan_cain_2nd", "taiwan_game_event" };

        private void DropConnection(string db)
        {
            lock (_connMapLock)
            {
                MySqlConnection conn;
                if (_connections.TryGetValue(db, out conn))
                {
                    try { if (conn != null) conn.Dispose(); } catch { }
                    _connections.Remove(db);
                }
            }
        }

        private static MySqlConnection OpenNewConnection(
            string db,
            string host,
            int port,
            string user,
            string password,
            int connTimeout = 5,
            int cmdTimeout = 60,
            bool allowZeroDateTime = false,
            bool useCompression = false)
        {
            var sb = new MySqlConnectionStringBuilder
            {
                Server = host,
                Port = (uint)port,
                UserID = user,
                Password = password,
                CharacterSet = "utf8",
                ConnectionTimeout = (uint)connTimeout,
                DefaultCommandTimeout = (uint)cmdTimeout,
                Pooling = false,
                AllowUserVariables = true,
                AllowZeroDateTime = allowZeroDateTime,
                UseCompression = useCompression,
                SslMode = MySqlSslMode.None
            };
            if (!string.IsNullOrEmpty(db)) sb.Database = db;
            var conn = new MySqlConnection(sb.ConnectionString);
            conn.Open();
            return conn;
        }

        private static MySqlCommand BuildCommand(MySqlConnection conn, string sql, KeyValuePair<string, object>[] parameters)
        {
            var cmd = new MySqlCommand(sql, conn);
            if (parameters != null)
            {
                foreach (var p in parameters)
                {
                    cmd.Parameters.AddWithValue(p.Key, p.Value ?? DBNull.Value);
                }
            }
            return cmd;
        }

        private static List<string> BuildPasswordCandidates(string primary)
        {
            var list = new List<string> { primary ?? string.Empty };
            foreach (string fb in PasswordFallbacks)
            {
                if (!list.Contains(fb)) list.Add(fb);
            }
            return list;
        }

        private static bool IsAuthError(Exception ex)
        {
            var myEx = ex as MySqlException;
            if (myEx != null && myEx.Number == 1045) return true;
            string msg = (ex.Message ?? string.Empty).ToLowerInvariant();
            return msg.Contains("1045") || msg.Contains("access denied");
        }

        public void Dispose()
        {
            Disconnect();
        }
    }
}
