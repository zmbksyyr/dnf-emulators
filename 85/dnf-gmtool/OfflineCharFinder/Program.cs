using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

namespace OfflineCharFinder
{
    internal sealed class CharRecord
    {
        public string CharName;
        public string JobName;
        public int Level;
        public string MaskedAccount;
        public string CreateDate;
        public string LastOnline;
        public string SearchText;
    }

    internal sealed class MainForm : Form
    {
        private readonly List<CharRecord> _allRecords = new List<CharRecord>();
        private List<CharRecord> _filtered = new List<CharRecord>();

        private TextBox _txtSearch;
        private CheckBox _chkOnly85;
        private Button _btnClear;
        private DataGridView _grid;
        private StatusStrip _statusStrip;
        private ToolStripStatusLabel _lblStatus;
        private Timer _searchTimer;

        private int _sortCol = -1;
        private bool _sortAsc = true;

        public MainForm()
        {
            Text = "老角色自助查询工具 (纯离线版)";
            Size = new Size(1020, 640);
            MinimumSize = new Size(760, 460);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);

            BuildUi();
            LoadEmbeddedData();
            ApplyFilter();
        }

        private void BuildUi()
        {
            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 52,
                Padding = new Padding(12, 10, 12, 8),
                BackColor = Color.FromArgb(245, 246, 248)
            };

            var lbl = new Label
            {
                Text = "搜索 (角色名 / 账号 / 职业)：",
                AutoSize = true,
                Location = new Point(12, 16)
            };

            _txtSearch = new TextBox
            {
                Location = new Point(205, 12),
                Width = 340
            };
            _txtSearch.TextChanged += (s, e) =>
            {
                _searchTimer.Stop();
                _searchTimer.Start();
            };

            _chkOnly85 = new CheckBox
            {
                Text = "仅显示 85 级",
                AutoSize = true,
                Location = new Point(560, 15)
            };
            _chkOnly85.CheckedChanged += (s, e) => ApplyFilter();

            _btnClear = new Button
            {
                Text = "清空搜索",
                Width = 84,
                Height = 27,
                Location = new Point(675, 11)
            };
            _btnClear.Click += (s, e) =>
            {
                _txtSearch.Text = "";
                _chkOnly85.Checked = false;
                _txtSearch.Focus();
            };

            var lblTip = new Label
            {
                Text = "提示：点击列头可排序，双击单元格可复制",
                AutoSize = true,
                ForeColor = Color.DimGray,
                Location = new Point(775, 16)
            };

            topPanel.Controls.Add(lbl);
            topPanel.Controls.Add(_txtSearch);
            topPanel.Controls.Add(_chkOnly85);
            topPanel.Controls.Add(_btnClear);
            topPanel.Controls.Add(lblTip);

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                VirtualMode = true,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                RowHeadersVisible = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                GridColor = Color.FromArgb(228, 228, 228),
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };

            // 开启双缓冲，保证 5 万条数据滚动丝滑
            typeof(DataGridView).InvokeMember(
                "DoubleBuffered",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.SetProperty,
                null,
                _grid,
                new object[] { true });

            _grid.ColumnHeadersHeight = 32;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(242, 242, 242);
            _grid.EnableHeadersVisualStyles = false;
            _grid.RowTemplate.Height = 28;
            _grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(250, 250, 252);
            _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(180, 180, 180);
            _grid.DefaultCellStyle.SelectionForeColor = Color.Black;

            AddCol("角色名", 22, DataGridViewContentAlignment.MiddleCenter);
            AddCol("职业", 16, DataGridViewContentAlignment.MiddleCenter);
            AddCol("Lv", 8, DataGridViewContentAlignment.MiddleCenter);
            AddCol("账号 (已脱敏)", 20, DataGridViewContentAlignment.MiddleCenter);
            AddCol("注册/创建日期", 17, DataGridViewContentAlignment.MiddleCenter);
            AddCol("最后在线", 17, DataGridViewContentAlignment.MiddleCenter);

            _grid.CellValueNeeded += Grid_CellValueNeeded;
            _grid.ColumnHeaderMouseClick += Grid_ColumnHeaderMouseClick;
            _grid.CellDoubleClick += Grid_CellDoubleClick;

            _statusStrip = new StatusStrip();
            _lblStatus = new ToolStripStatusLabel("正在加载数据...");
            _statusStrip.Items.Add(_lblStatus);

            _searchTimer = new Timer { Interval = 120 };
            _searchTimer.Tick += (s, e) =>
            {
                _searchTimer.Stop();
                ApplyFilter();
            };

            Controls.Add(_grid);
            Controls.Add(topPanel);
            Controls.Add(_statusStrip);
        }

        private void AddCol(string header, float fillWeight, DataGridViewContentAlignment align)
        {
            var col = new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                FillWeight = fillWeight,
                SortMode = DataGridViewColumnSortMode.Programmatic
            };
            col.DefaultCellStyle.Alignment = align;
            _grid.Columns.Add(col);
        }

        private void LoadEmbeddedData()
        {
            var asm = Assembly.GetExecutingAssembly();
            Stream stream = asm.GetManifestResourceStream("chars_data.tsv.gz");
            if (stream == null)
            {
                string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "chars_data.tsv.gz");
                if (File.Exists(localPath))
                    stream = File.OpenRead(localPath);
            }

            if (stream == null)
            {
                MessageBox.Show("未找到内置离线数据文件 chars_data.tsv.gz！", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            using (stream)
            using (var gz = new GZipStream(stream, CompressionMode.Decompress))
            using (var reader = new StreamReader(gz, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    string[] parts = line.Split('\t');
                    if (parts.Length < 6) continue;

                    int lev;
                    int.TryParse(parts[2], out lev);

                    var rec = new CharRecord
                    {
                        CharName = parts[0],
                        JobName = parts[1],
                        Level = lev,
                        MaskedAccount = parts[3],
                        CreateDate = parts[4],
                        LastOnline = parts[5]
                    };
                    rec.SearchText = (rec.CharName + " " + rec.MaskedAccount + " " + rec.JobName).ToLowerInvariant();
                    _allRecords.Add(rec);
                }
            }
        }

        private static string MaskAccount(string acc)
        {
            acc = (acc ?? "").Trim();
            int n = acc.Length;
            if (n == 0) return "";
            if (n <= 2) return acc[0] + "*";
            if (n <= 4) return acc[0] + "**" + acc[n - 1];
            if (n <= 8) return acc.Substring(0, 2) + "****" + acc.Substring(n - 2);
            return acc.Substring(0, 5) + "****" + acc.Substring(n - 3);
        }

        private void ApplyFilter()
        {
            string kw = (_txtSearch.Text ?? "").Trim().ToLowerInvariant();
            if (kw.Length < 2)
            {
                _filtered = new List<CharRecord>();
                _grid.RowCount = 0;
                _grid.Invalidate();
                _lblStatus.Text = kw.Length == 0
                    ? "请输入角色名或账号关键词进行搜索（默认不展示全服列表）"
                    : "请至少输入 2 个字符后再搜索";
                return;
            }

            string maskedKw = kw.Length >= 4 && !kw.Contains("*") ? MaskAccount(kw).ToLowerInvariant() : "";
            bool only85 = _chkOnly85.Checked;

            const int maxDisplay = 100;
            int totalHit = 0;
            var list = new List<CharRecord>(64);
            for (int i = 0; i < _allRecords.Count; i++)
            {
                var r = _allRecords[i];
                if (only85 && r.Level != 85) continue;
                bool hit = r.SearchText.IndexOf(kw, StringComparison.Ordinal) >= 0;
                if (!hit && maskedKw.Length > 0)
                    hit = r.MaskedAccount.ToLowerInvariant().IndexOf(maskedKw, StringComparison.Ordinal) >= 0;
                if (!hit) continue;

                totalHit++;
                if (list.Count < maxDisplay)
                    list.Add(r);
            }

            _filtered = list;
            if (_sortCol >= 0) SortFiltered();

            _grid.RowCount = _filtered.Count;
            _grid.Invalidate();
            _lblStatus.Text = totalHit > maxDisplay
                ? string.Format("匹配到 {0:N0} 条结果，为防遍历仅展示前 {1} 条，请输入更精确的关键词", totalHit, maxDisplay)
                : string.Format("共找到 {0:N0} 条匹配结果", totalHit);
        }

        private void Grid_CellValueNeeded(object sender, DataGridViewCellValueEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _filtered.Count) return;
            var r = _filtered[e.RowIndex];
            switch (e.ColumnIndex)
            {
                case 0: e.Value = r.CharName; break;
                case 1: e.Value = r.JobName; break;
                case 2: e.Value = r.Level; break;
                case 3: e.Value = r.MaskedAccount; break;
                case 4: e.Value = r.CreateDate; break;
                case 5: e.Value = r.LastOnline; break;
            }
        }

        private void Grid_ColumnHeaderMouseClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (_sortCol == e.ColumnIndex)
                _sortAsc = !_sortAsc;
            else
            {
                _sortCol = e.ColumnIndex;
                _sortAsc = true;
            }

            for (int i = 0; i < _grid.Columns.Count; i++)
                _grid.Columns[i].HeaderCell.SortGlyphDirection =
                    i == _sortCol ? (_sortAsc ? SortOrder.Ascending : SortOrder.Descending) : SortOrder.None;

            SortFiltered();
            _grid.Invalidate();
        }

        private void SortFiltered()
        {
            int dir = _sortAsc ? 1 : -1;
            _filtered.Sort((a, b) =>
            {
                int cmp;
                switch (_sortCol)
                {
                    case 0: cmp = string.Compare(a.CharName, b.CharName, StringComparison.CurrentCultureIgnoreCase); break;
                    case 1: cmp = string.Compare(a.JobName, b.JobName, StringComparison.CurrentCultureIgnoreCase); break;
                    case 2: cmp = a.Level.CompareTo(b.Level); break;
                    case 3: cmp = string.Compare(a.MaskedAccount, b.MaskedAccount, StringComparison.OrdinalIgnoreCase); break;
                    case 4: cmp = string.Compare(a.CreateDate, b.CreateDate, StringComparison.Ordinal); break;
                    case 5: cmp = string.Compare(a.LastOnline, b.LastOnline, StringComparison.Ordinal); break;
                    default: cmp = 0; break;
                }
                return cmp * dir;
            });
        }

        private void Grid_CellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _filtered.Count) return;
            object val = _grid[e.ColumnIndex, e.RowIndex].Value;
            if (val != null)
            {
                string text = val.ToString();
                if (!string.IsNullOrEmpty(text))
                {
                    Clipboard.SetText(text);
                    _lblStatus.Text = string.Format("已复制到剪贴板：{0}", text);
                }
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
