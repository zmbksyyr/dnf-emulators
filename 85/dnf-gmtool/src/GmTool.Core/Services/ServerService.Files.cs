using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using GmTool.Core.Utils;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace GmTool.Core.Services
{
    /// <summary>
    /// 服务器页 · 文件管理（SFTP）与后台传输任务。
    /// 上传：文件夹 / 多个文件先在本地打成 tar(.gz)，一次传上去再在服务器上解开（解到临时目录再 cp 覆盖，已存在文件的权限不变）。
    /// 下载：文件夹 / 多选 / 能压的大文件先在服务器上 tar -cz，下载后本地解开。
    /// 传输在后台线程跑，前端轮询 server_transfers 看进度，可取消。
    /// </summary>
    public sealed partial class ServerService
    {
        private readonly object _sftpLock = new object();
        private SftpClient _sftp;

        private readonly object _xferLock = new object();
        private readonly List<Transfer> _transfers = new List<Transfer>();
        private int _xferSeq;

        private const long TextEditLimit = 2 * 1024 * 1024;

        // 已经是压缩格式、gzip 也压不动的扩展名（下载时直接传）
        private static readonly string[] NoGzipExt = { ".pvf", ".npk", ".zip", ".gz", ".tgz", ".rar", ".7z", ".xz", ".bz2", ".zst", ".jpg", ".jpeg", ".png", ".mp4", ".iso", ".img", ".rpm", ".deb", ".jar" };

        private sealed class Transfer
        {
            public int Id;
            public string Kind;      // up / down
            public string Title;
            public string Phase = "准备中";
            public long Total;
            public long Done;
            public string State = "running"; // running / done / error / cancelled
            public string Message = "";
            public DateTime Started = DateTime.Now;
            public DateTime? Ended;
            public volatile bool Cancel;
            public string Mode = "";  // tar.gz / tar / sftp

            public Dictionary<string, object> ToDict()
            {
                double secs = ((Ended ?? DateTime.Now) - Started).TotalSeconds;
                return new Dictionary<string, object>
                {
                    { "id", Id }, { "kind", Kind }, { "title", Title }, { "phase", Phase },
                    { "total", Total }, { "done", Done }, { "state", State }, { "message", Message },
                    { "mode", Mode }, { "seconds", Math.Round(secs, 1) },
                    { "speed", secs > 0.2 ? (long)(Done / secs) : 0 },
                };
            }
        }

        // ==================== SFTP 基础 ====================

        private SftpClient Sftp()
        {
            ConnectionInfo info = CurrentConnectionInfo(false);
            if (_sftp != null && _sftp.IsConnected && ReferenceEquals(_sftp.ConnectionInfo, info)) return _sftp;
            CloseSftp();
            var c = new SftpClient(info);
            c.OperationTimeout = TimeSpan.FromSeconds(30);
            c.Connect();
            _sftp = c;
            return c;
        }

        private void CloseSftp()
        {
            lock (_sftpLock)
            {
                try { if (_sftp != null) { if (_sftp.IsConnected) _sftp.Disconnect(); _sftp.Dispose(); } } catch { }
                _sftp = null;
            }
        }

        /// <summary>SFTP 操作统一入口：连接断了自动重连一次。</summary>
        private T WithSftp<T>(Func<SftpClient, T> fn)
        {
            lock (_sftpLock)
            {
                try
                {
                    return fn(Sftp());
                }
                catch (Renci.SshNet.Common.SshConnectionException)
                {
                    CloseSftpNoLock();
                    return fn(Sftp());
                }
                catch (ObjectDisposedException)
                {
                    CloseSftpNoLock();
                    return fn(Sftp());
                }
            }
        }

        private void CloseSftpNoLock()
        {
            try { if (_sftp != null) _sftp.Dispose(); } catch { }
            _sftp = null;
        }

        /// <summary>单引号转义，拼 shell 命令用。</summary>
        public static string ShQuote(string s)
        {
            return "'" + (s ?? "").Replace("'", "'\\''") + "'";
        }

        public static string RemoteJoin(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir)) return name;
            return dir.EndsWith("/") ? dir + name : dir + "/" + name;
        }

        public static string RemoteParent(string path)
        {
            string p = (path ?? "").TrimEnd('/');
            int i = p.LastIndexOf('/');
            if (i <= 0) return "/";
            return p.Substring(0, i);
        }

        private static string RemoteName(string path)
        {
            string p = (path ?? "").TrimEnd('/');
            int i = p.LastIndexOf('/');
            return i >= 0 ? p.Substring(i + 1) : p;
        }

        /// <summary>在服务器上跑一条独立命令（不走终端），返回退出码和输出。</summary>
        public Dictionary<string, object> Exec(string cmd, int timeoutSec = 120)
        {
            SshClient client;
            lock (_sshLock)
            {
                if (!_connected || _client == null || !_client.IsConnected) throw new InvalidOperationException("SSH 未连接");
                client = _client;
            }
            using (var c = client.CreateCommand(cmd))
            {
                c.CommandTimeout = TimeSpan.FromSeconds(timeoutSec <= 0 ? 120 : timeoutSec);
                string output = c.Execute() ?? "";
                return new Dictionary<string, object>
                {
                    { "exit", c.ExitStatus },
                    { "output", output },
                    { "error", c.Error ?? "" },
                };
            }
        }

        private string ExecOrThrow(string cmd, int timeoutSec, string what)
        {
            var r = Exec(cmd, timeoutSec);
            if ((int)r["exit"] != 0)
            {
                string err = ((string)r["error"]).Trim();
                if (err == "") err = ((string)r["output"]).Trim();
                throw new InvalidOperationException(what + "失败：" + (err == "" ? "退出码 " + r["exit"] : err));
            }
            return (string)r["output"];
        }

        // ==================== 文件列表与操作 ====================

        public Dictionary<string, object> ListDir(string path)
        {
            return WithSftp(sftp =>
            {
                string dir = (path ?? "").Trim();
                if (dir == "" || dir == "~")
                {
                    string home = StringHelper.AsText(GetForm()["home_dir"], "").Trim();
                    dir = home != "" ? home : sftp.WorkingDirectory;
                }
                if (!dir.StartsWith("/")) dir = RemoteJoin(sftp.WorkingDirectory, dir);
                dir = NormalizeRemote(dir);

                var items = new List<Dictionary<string, object>>();
                foreach (SftpFile f in sftp.ListDirectory(dir))
                {
                    if (f.Name == "." || f.Name == "..") continue;
                    bool isDir = f.IsDirectory;
                    bool isLink = f.IsSymbolicLink;
                    long size = f.Length;
                    if (isLink)
                    {
                        try
                        {
                            var a = sftp.GetAttributes(f.FullName); // stat 跟随链接
                            isDir = a.IsDirectory;
                            size = a.Size;
                        }
                        catch { }
                    }
                    items.Add(new Dictionary<string, object>
                    {
                        { "name", f.Name },
                        { "path", f.FullName },
                        { "dir", isDir },
                        { "link", isLink },
                        { "size", isDir ? 0 : size },
                        { "mtime", f.LastWriteTime.ToString("yyyy-MM-dd HH:mm") },
                        { "perm", PermText(f) },
                        { "uid", f.UserId },
                    });
                }
                items.Sort((a, b) =>
                {
                    bool da = (bool)a["dir"], db = (bool)b["dir"];
                    if (da != db) return da ? -1 : 1;
                    return string.Compare((string)a["name"], (string)b["name"], StringComparison.OrdinalIgnoreCase);
                });
                return new Dictionary<string, object> { { "path", dir }, { "items", items } };
            });
        }

        private static string NormalizeRemote(string path)
        {
            var parts = new List<string>();
            foreach (string seg in path.Split('/'))
            {
                if (seg == "" || seg == ".") continue;
                if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
                parts.Add(seg);
            }
            return "/" + string.Join("/", parts.ToArray());
        }

        private static string PermText(SftpFile f)
        {
            var sb = new StringBuilder(10);
            sb.Append(f.IsDirectory ? 'd' : f.IsSymbolicLink ? 'l' : '-');
            sb.Append(f.OwnerCanRead ? 'r' : '-').Append(f.OwnerCanWrite ? 'w' : '-').Append(f.OwnerCanExecute ? 'x' : '-');
            sb.Append(f.GroupCanRead ? 'r' : '-').Append(f.GroupCanWrite ? 'w' : '-').Append(f.GroupCanExecute ? 'x' : '-');
            sb.Append(f.OthersCanRead ? 'r' : '-').Append(f.OthersCanWrite ? 'w' : '-').Append(f.OthersCanExecute ? 'x' : '-');
            return sb.ToString();
        }

        public Dictionary<string, object> MakeDir(string path)
        {
            string p = (path ?? "").Trim();
            if (p == "" || !p.StartsWith("/")) throw new ArgumentException("目录路径不对");
            ExecOrThrow("mkdir -p -- " + ShQuote(p), 30, "新建目录");
            return new Dictionary<string, object> { { "ok", true }, { "path", p } };
        }

        public Dictionary<string, object> Rename(string from, string to)
        {
            if (StringHelper.IsNullOrWhiteSpace(from) || StringHelper.IsNullOrWhiteSpace(to)) throw new ArgumentException("路径不能为空");
            ExecOrThrow("mv -- " + ShQuote(from) + " " + ShQuote(to), 60, "重命名");
            return new Dictionary<string, object> { { "ok", true } };
        }

        /// <summary>删除（rm -rf）。拒绝根目录和 /etc /usr 这类一级系统目录，防手滑。</summary>
        public Dictionary<string, object> Delete(List<string> paths)
        {
            if (paths == null || paths.Count == 0) throw new ArgumentException("没有选中要删除的文件");
            var sb = new StringBuilder("rm -rf --");
            foreach (string raw in paths)
            {
                string p = NormalizeRemote((raw ?? "").Trim());
                if (!(raw ?? "").Trim().StartsWith("/")) throw new ArgumentException("路径不对: " + raw);
                int depth = p.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Length;
                if (depth < 2) throw new InvalidOperationException("不允许直接删除一级目录: " + p);
                sb.Append(' ').Append(ShQuote(p));
            }
            ExecOrThrow(sb.ToString(), 300, "删除");
            LogService.Append("服务器删除: " + string.Join(", ", paths.ToArray()), "warning", "server");
            return new Dictionary<string, object> { { "ok", true }, { "count", paths.Count } };
        }

        public Dictionary<string, object> Chmod(List<string> paths, string mode)
        {
            string m = (mode ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(m, @"^[0-7]{3,4}$|^[ugoa]*[+\-=][rwxXst]+$"))
                throw new ArgumentException("权限格式不对，例如 755 或 +x");
            if (paths == null || paths.Count == 0) throw new ArgumentException("没有选中文件");
            var sb = new StringBuilder("chmod " + m + " --");
            foreach (string p in paths) sb.Append(' ').Append(ShQuote(p));
            ExecOrThrow(sb.ToString(), 60, "改权限");
            return new Dictionary<string, object> { { "ok", true } };
        }

        public Dictionary<string, object> ReadText(string path)
        {
            return WithSftp(sftp =>
            {
                var attr = sftp.GetAttributes(path);
                if (attr.IsDirectory) throw new InvalidOperationException("这是目录");
                if (attr.Size > TextEditLimit)
                    throw new InvalidOperationException("文件太大（" + StringHelper.FormatSize(attr.Size) + "），在线编辑只支持 2MB 以内，请下载后编辑");
                byte[] data = sftp.ReadAllBytes(path);
                for (int i = 0; i < data.Length && i < 8000; i++)
                    if (data[i] == 0) throw new InvalidOperationException("这是二进制文件，不能在线编辑");
                string enc = "utf-8";
                string text;
                try
                {
                    text = new UTF8Encoding(false, true).GetString(data);
                }
                catch (DecoderFallbackException)
                {
                    enc = "gbk";
                    text = DnfEncoding.GetEncodingByName("gbk").GetString(data);
                }
                bool bom = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
                if (bom) text = text.Substring(1);
                return new Dictionary<string, object>
                {
                    { "path", path }, { "text", text }, { "encoding", enc }, { "bom", bom },
                    { "crlf", text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 }, { "size", attr.Size },
                };
            });
        }

        public Dictionary<string, object> WriteText(string path, string text, string encoding, bool bom)
        {
            if (StringHelper.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空");
            Encoding enc = (encoding ?? "").ToLowerInvariant() == "gbk" ? DnfEncoding.GetEncodingByName("gbk") : new UTF8Encoding(false);
            byte[] body = enc.GetBytes(text ?? "");
            if (bom && enc is UTF8Encoding)
            {
                var b = new byte[body.Length + 3];
                b[0] = 0xEF; b[1] = 0xBB; b[2] = 0xBF;
                Buffer.BlockCopy(body, 0, b, 3, body.Length);
                body = b;
            }
            WithSftp(sftp =>
            {
                // 打开已有文件截断写入，权限 / 属主保持不变
                using (var s = sftp.Open(path, FileMode.Create, FileAccess.Write))
                {
                    s.Write(body, 0, body.Length);
                }
                return true;
            });
            LogService.Append("服务器文件已保存: " + path, "success", "server");
            return new Dictionary<string, object> { { "ok", true }, { "bytes", body.Length } };
        }

        // ==================== 传输任务 ====================

        public Dictionary<string, object> ListTransfers()
        {
            var list = new List<object>();
            lock (_xferLock)
            {
                for (int i = _transfers.Count - 1; i >= 0; i--) list.Add(_transfers[i].ToDict());
            }
            bool busy = false;
            lock (_xferLock) foreach (var t in _transfers) if (t.State == "running") busy = true;
            return new Dictionary<string, object> { { "items", list }, { "busy", busy } };
        }

        public Dictionary<string, object> CancelTransfer(int id)
        {
            lock (_xferLock)
                foreach (var t in _transfers) if (t.Id == id && t.State == "running") { t.Cancel = true; t.Phase = "正在取消"; }
            return ListTransfers();
        }

        public Dictionary<string, object> ClearTransfers()
        {
            lock (_xferLock) _transfers.RemoveAll(t => t.State != "running");
            return ListTransfers();
        }

        private Transfer NewTransfer(string kind, string title)
        {
            var t = new Transfer { Kind = kind, Title = title };
            lock (_xferLock)
            {
                t.Id = ++_xferSeq;
                _transfers.Add(t);
                while (_transfers.Count > 40)
                {
                    int idx = _transfers.FindIndex(x => x.State != "running");
                    if (idx < 0) break;
                    _transfers.RemoveAt(idx);
                }
            }
            return t;
        }

        private void RunTransfer(Transfer t, Action body)
        {
            var th = new Thread(() =>
            {
                try
                {
                    body();
                    t.State = "done";
                    t.Phase = "完成";
                    LogService.Append((t.Kind == "up" ? "上传完成: " : "下载完成: ") + t.Title + (t.Message != "" ? "（" + t.Message + "）" : ""), "success", "server");
                }
                catch (Exception ex)
                {
                    if (t.Cancel || ex is OperationCanceledException)
                    {
                        t.State = "cancelled";
                        t.Phase = "已取消";
                    }
                    else
                    {
                        t.State = "error";
                        t.Phase = "失败";
                        t.Message = ex.Message;
                        LogService.Append((t.Kind == "up" ? "上传失败: " : "下载失败: ") + t.Title + "：" + ex.Message, "error", "server");
                    }
                }
                finally
                {
                    t.Ended = DateTime.Now;
                }
            });
            th.IsBackground = true;
            th.Name = "sftp-" + t.Kind + "-" + t.Id;
            th.Start();
        }

        private SftpClient NewTransferSftp()
        {
            var c = new SftpClient(CurrentConnectionInfo(false));
            c.OperationTimeout = TimeSpan.FromMinutes(5);
            c.BufferSize = 64 * 1024;
            c.Connect();
            return c;
        }

        private static string LocalTempDir()
        {
            string d = Path.Combine(Path.GetTempPath(), "gmtool_xfer");
            Directory.CreateDirectory(d);
            return d;
        }

        /// <summary>
        /// 上传本地文件 / 文件夹到 remoteDir。compress = 允许 gzip（是否真压按抽样判断，压不动就只打 tar）。
        /// 文件夹或 4 个以上文件一律打 tar 一次传完；1~3 个普通文件、或压不动时直接 SFTP。
        /// </summary>
        public Dictionary<string, object> Upload(List<string> localPaths, string remoteDir, bool compress)
        {
            if (localPaths == null || localPaths.Count == 0) throw new ArgumentException("没有选择本地文件");
            string dir = NormalizeRemote((remoteDir ?? "").Trim());
            CurrentConnectionInfo(false); // 先确认已连接

            var entries = TarArchive.Collect(localPaths);
            if (entries.Count == 0) throw new FileNotFoundException("选择的文件不存在");
            int fileCount = 0;
            bool anyDir = false;
            foreach (var e in entries) { if (e.IsDir) anyDir = true; else fileCount++; }
            long total = TarArchive.TotalSize(entries);

            string title = localPaths.Count == 1 ? Path.GetFileName(localPaths[0].TrimEnd('\\', '/')) : localPaths.Count + " 项";
            var t = NewTransfer("up", title + " → " + dir);
            t.Total = total;

            RunTransfer(t, () =>
            {
                bool useTar = anyDir || fileCount > 3;
                bool gzip = false;
                if (compress && total > 512 * 1024)
                {
                    t.Phase = "检测能否压缩";
                    gzip = TarArchive.WorthCompressing(entries);
                    if (gzip) useTar = true;
                }
                if (!useTar) UploadPlain(t, entries, dir);
                else UploadTar(t, entries, dir, gzip);
            });
            return new Dictionary<string, object> { { "ok", true }, { "id", t.Id } };
        }

        private void UploadPlain(Transfer t, List<TarArchive.Entry> entries, string dir)
        {
            t.Mode = "sftp";
            long baseDone = 0;
            using (var sftp = NewTransferSftp())
            {
                foreach (var e in entries)
                {
                    if (t.Cancel) throw new OperationCanceledException();
                    t.Phase = "上传 " + e.Name;
                    long start = baseDone;
                    using (var fs = new FileStream(e.LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var ps = new ProgressStream(fs, n => t.Done = start + n, () => t.Cancel))
                    {
                        sftp.UploadFile(ps, RemoteJoin(dir, e.Name), true, null);
                    }
                    baseDone += e.Size;
                    t.Done = baseDone;
                }
                sftp.Disconnect();
            }
        }

        private void UploadTar(Transfer t, List<TarArchive.Entry> entries, string dir, bool gzip)
        {
            t.Mode = gzip ? "tar.gz" : "tar";
            string tag = ".gmtool_up_" + Guid.NewGuid().ToString("N").Substring(0, 10);
            string localPkg = Path.Combine(LocalTempDir(), tag + (gzip ? ".tgz" : ".tar"));
            try
            {
                // 1) 本地打包（进度按读源文件算，占总进度的一半）
                long raw = t.Total;
                t.Phase = gzip ? "本地压缩中" : "本地打包中";
                t.Total = raw * 2;
                using (var fs = new FileStream(localPkg, FileMode.Create, FileAccess.Write))
                {
                    TarArchive.Write(fs, entries, gzip, n => t.Done = n, () => t.Cancel);
                }
                long pkgSize = new FileInfo(localPkg).Length;
                t.Message = gzip ? string.Format("压缩后 {0} / 原 {1}", StringHelper.FormatSize(pkgSize), StringHelper.FormatSize(raw)) : "";

                // 2) 上传包（后一半进度）
                t.Phase = "上传中";
                string remotePkg = RemoteJoin(dir, tag + (gzip ? ".tgz" : ".tar"));
                string tmpDir = RemoteJoin(dir, tag + "_x");
                using (var sftp = NewTransferSftp())
                {
                    using (var lfs = File.OpenRead(localPkg))
                    using (var ps = new ProgressStream(lfs, n => t.Done = raw + (pkgSize == 0 ? 0 : (long)((double)n / pkgSize * raw)), () => t.Cancel))
                    {
                        sftp.UploadFile(ps, remotePkg, true, null);
                    }
                    sftp.Disconnect();
                }
                t.Done = t.Total;

                // 3) 服务器上解开：先解到临时目录，再 cp 覆盖（已存在的文件保留原权限，比如 df_game_r 的可执行位）
                t.Phase = "服务器解压中";
                string cmd = string.Format(
                    "mkdir -p {1} && tar -x{3}f {0} -C {1} --no-same-owner && cp -rf {1}/. {2}/ ; rc=$? ; rm -rf {0} {1} ; exit $rc",
                    ShQuote(remotePkg), ShQuote(tmpDir), ShQuote(dir), gzip ? "z" : "");
                ExecOrThrow(cmd, 1800, "服务器解压");
            }
            finally
            {
                try { File.Delete(localPkg); } catch { }
            }
        }

        /// <summary>下载服务器上的文件 / 目录到本地 localDir。compress = 允许服务器端 gzip。</summary>
        public Dictionary<string, object> Download(List<string> remotePaths, string localDir, bool compress)
        {
            if (remotePaths == null || remotePaths.Count == 0) throw new ArgumentException("没有选中要下载的文件");
            if (StringHelper.IsNullOrWhiteSpace(localDir)) throw new ArgumentException("没有选择本地目录");
            Directory.CreateDirectory(localDir);

            // 先 stat 一遍，算大小、判断有没有目录
            var infos = WithSftp(sftp =>
            {
                var list = new List<KeyValuePair<string, SftpFileAttributes>>();
                foreach (string p in remotePaths) list.Add(new KeyValuePair<string, SftpFileAttributes>(p, sftp.GetAttributes(p)));
                return list;
            });
            bool anyDir = false;
            long total = 0;
            bool compressible = false;
            foreach (var kv in infos)
            {
                if (kv.Value.IsDirectory) { anyDir = true; compressible = true; }
                else
                {
                    total += kv.Value.Size;
                    if (Array.IndexOf(NoGzipExt, Path.GetExtension(kv.Key).ToLowerInvariant()) < 0 && kv.Value.Size > 1024 * 1024) compressible = true;
                }
            }

            string title = remotePaths.Count == 1 ? RemoteName(remotePaths[0]) : remotePaths.Count + " 项";
            var t = NewTransfer("down", title + " → " + localDir);
            t.Total = total;

            RunTransfer(t, () =>
            {
                bool useTar = anyDir || remotePaths.Count > 3 || (compress && compressible);
                if (!useTar) DownloadPlain(t, infos, localDir);
                else DownloadTar(t, remotePaths, localDir, compress && compressible);
            });
            return new Dictionary<string, object> { { "ok", true }, { "id", t.Id } };
        }

        private void DownloadPlain(Transfer t, List<KeyValuePair<string, SftpFileAttributes>> infos, string localDir)
        {
            t.Mode = "sftp";
            long baseDone = 0;
            using (var sftp = NewTransferSftp())
            {
                foreach (var kv in infos)
                {
                    if (t.Cancel) throw new OperationCanceledException();
                    string name = RemoteName(kv.Key);
                    t.Phase = "下载 " + name;
                    string local = Path.Combine(localDir, name);
                    long start = baseDone;
                    using (var fs = new FileStream(local, FileMode.Create, FileAccess.Write))
                    using (var ps = new ProgressStream(fs, n => t.Done = start + n, () => t.Cancel))
                    {
                        sftp.DownloadFile(kv.Key, ps, null);
                    }
                    baseDone += kv.Value.Size;
                    t.Done = baseDone;
                }
                sftp.Disconnect();
            }
        }

        private void DownloadTar(Transfer t, List<string> remotePaths, string localDir, bool gzip)
        {
            t.Mode = gzip ? "tar.gz" : "tar";
            string parent = RemoteParent(remotePaths[0]);
            string tag = ".gmtool_dl_" + Guid.NewGuid().ToString("N").Substring(0, 10) + (gzip ? ".tgz" : ".tar");
            string remotePkg = "/tmp/" + tag;
            string localPkg = Path.Combine(LocalTempDir(), tag);
            try
            {
                // 1) 服务器打包（拿不到进度）
                t.Phase = gzip ? "服务器压缩中" : "服务器打包中";
                var sb = new StringBuilder();
                sb.AppendFormat("cd {0} && tar -c{1}f {2} --", ShQuote(parent), gzip ? "z" : "", ShQuote(remotePkg));
                foreach (string p in remotePaths)
                {
                    if (RemoteParent(p) != parent) throw new InvalidOperationException("打包下载只支持同一目录下的文件");
                    sb.Append(' ').Append(ShQuote(RemoteName(p)));
                }
                ExecOrThrow(sb.ToString(), 1800, "服务器打包");
                if (t.Cancel) throw new OperationCanceledException();

                // 2) 下载包
                using (var sftp = NewTransferSftp())
                {
                    long pkgSize = sftp.GetAttributes(remotePkg).Size;
                    t.Message = gzip && t.Total > 0 ? string.Format("压缩后 {0}", StringHelper.FormatSize(pkgSize)) : "";
                    long raw = t.Total > 0 ? t.Total : pkgSize;
                    t.Total = raw * 2;
                    t.Done = 0;
                    t.Phase = "下载中";
                    using (var fs = new FileStream(localPkg, FileMode.Create, FileAccess.Write))
                    using (var ps = new ProgressStream(fs, n => t.Done = pkgSize == 0 ? 0 : (long)((double)n / pkgSize * raw), () => t.Cancel))
                    {
                        sftp.DownloadFile(remotePkg, ps, null);
                    }
                    try { sftp.DeleteFile(remotePkg); } catch { }
                    sftp.Disconnect();

                    // 3) 本地解开
                    t.Phase = "本地解压中";
                    t.Done = raw;
                    using (var lfs = File.OpenRead(localPkg))
                    {
                        TarArchive.Extract(lfs, localDir, n => t.Done = raw + Math.Min(n, raw), () => t.Cancel);
                    }
                    t.Done = t.Total;
                }
            }
            finally
            {
                try { File.Delete(localPkg); } catch { }
                try { Exec("rm -f " + ShQuote(remotePkg), 30); } catch { }
            }
        }

        /// <summary>包一层流：统计读写字节数报进度，取消时抛异常让 SSH.NET 停下。</summary>
        private sealed class ProgressStream : Stream
        {
            private readonly Stream _inner;
            private readonly Action<long> _progress;
            private readonly Func<bool> _cancel;
            private long _count;

            public ProgressStream(Stream inner, Action<long> progress, Func<bool> cancel)
            {
                _inner = inner;
                _progress = progress;
                _cancel = cancel;
            }

            private void Tick(int n)
            {
                if (_cancel != null && _cancel()) throw new OperationCanceledException();
                _count += n;
                if (_progress != null) _progress(_count);
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = _inner.Read(buffer, offset, count);
                Tick(n);
                return n;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                _inner.Write(buffer, offset, count);
                Tick(count);
            }

            public override bool CanRead { get { return _inner.CanRead; } }
            public override bool CanSeek { get { return _inner.CanSeek; } }
            public override bool CanWrite { get { return _inner.CanWrite; } }
            public override long Length { get { return _inner.Length; } }
            public override long Position { get { return _inner.Position; } set { _inner.Position = value; } }
            public override void Flush() { _inner.Flush(); }
            public override long Seek(long offset, SeekOrigin origin) { return _inner.Seek(offset, origin); }
            public override void SetLength(long value) { _inner.SetLength(value); }
        }
    }
}
