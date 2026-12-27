namespace Dnf115;

internal sealed partial class ConsoleWindow
{
    enum AiAction { Read, Save, Optimize, ReadBook }

    void OpenBotPlugin()
    {
        if (_status is not { Ready: true, Running: { } server })
        {
            Tell("假人编队", "请先用本控制台启动服务器，再打开假人编队。");
            return;
        }
        AiPartyDialog(server.Pid, initialAccount: _account.Length > 0 ? _account : S.DefaultAccount);
    }

    void AiPartyDialog(int pid, AiPartyState? loaded = null, bool advanced = false, string initialAccount = "")
    {
        const string user = "aiParty.user", password = "aiParty.password";
        const int pageSize = 7;
        var lifetime = new CancellationTokenSource();
        var cancel = lifetime.Token;
        AiPartyConfig config = loaded?.Config!;
        List<int> slots = loaded?.Selection.ToList() ?? [];
        int page = 0;
        AiPlaybook? book = null;
        int bookPage = 0;
        bool confirming = false, pending = false, consent = false;
        int? heroSlot = loaded?.ActiveHero?.Slot;
        string message = "";
        Color ink = Ink.Mute;
        bool NeedsConsent() => config.AutoSkill && (config.Enabled || !loaded!.Config.AutoSkill)
            || config.AutoAwaken && (config.Enabled || !loaded!.Config.AutoAwaken);

        void Reset()
        {
            loaded = null;
            initialAccount = "";
            heroSlot = null;
            consent = advanced = false;
            slots.Clear();
            ForgetInput(user, password);
            message = "";
            Rebuild();
            FocusInput(user);
        }
        void Changed()
        {
            consent = false;
            message = "尚未保存。";
            ink = Ink.Gold;
            Rebuild();
        }
        void Suggest(AiPlan plan)
        {
            if (loaded?.Preview(heroSlot, plan) is not { } preview) return;
            config = preview.Settings;
            slots = [.. preview.Slots];
            consent = false;
            message = $"已预选 {slots.Count} 人，可手动调整，点「保存编队」生效。";
            ink = Ink.Gold;
            Rebuild();
        }
        async void Request(AiAction action)
        {
            bool save = action == AiAction.Save;
            if (pending || cancel.IsCancellationRequested || save && (loaded == null || NeedsConsent() && !consent)) return;
            if (action == AiAction.Optimize && !confirming)
            {
                confirming = true;
                Rebuild();
                return;
            }
            confirming = false;
            string account = Value(user).Trim(), pass = Value(password);
            if (pass.Length == 0 && account.Length > 0) pass = S.PasswordFor(account);
            if (LoginApi.Check(account, pass) is { } warning)
            {
                message = warning; ink = Ink.Red; Rebuild(); return;
            }
            pending = true;
            message = action switch
            {
                AiAction.Save => "正在保存编队…",
                AiAction.Optimize => "正在调整离线角色，关闭面板不会撤销操作。",
                AiAction.ReadBook => "正在读取全服副本学习记忆…",
                _ => "正在读取编队…"
            };
            Rebuild();
            try
            {
                if (action == AiAction.ReadBook)
                {
                    book = await _core.ReadAiPlaybook(pid, account, pass, cancel);
                    bookPage = 0;
                    message = "全服共享，最多显示 150 个副本。";
                    ink = Ink.Green;
                    return;
                }
                AiOptimization? result = null;
                AiPartyState state;
                if (action == AiAction.Optimize)
                {
                    result = await _core.OptimizeAiParty(pid, account, pass, loaded!, cancel);
                    state = result.State;
                }
                else state = save
                    ? await _core.SaveAiParty(pid, account, pass, loaded!, config, slots.ToArray(), cancel)
                    : await _core.ReadAiParty(pid, account, pass, cancel);
                if (cancel.IsCancellationRequested) return;
                heroSlot = state.ActiveHero?.Slot ?? (save ? heroSlot : null);
                loaded = state;
                config = state.Config;
                slots = [.. state.Selection];
                consent = false;
                page = 0;
                message = result != null ? $"已调整 {result.Optimized} 个离线角色，在线角色跳过。"
                    : save ? config.Enabled ? "已保存。实际随行队友以进图时为准。" : "已暂停随行，保留当前编队。"
                    : "已读取，关闭面板不会自动保存。";
                ink = Ink.Green;
            }
            catch (Exception e)
            {
                message = e is Trouble t ? t.Text : "未能确认结果，请重新读取。";
                ink = Ink.Red;
            }
            finally
            {
                pending = false;
                if (!cancel.IsCancellationRequested && !IsDisposed) Rebuild();
            }
        }
        void Book(AiPlaybook data)
        {
            var pt = DialogFrame(960, 648, "副本学习记忆 · 全服共享");
            float x = pt.X, y = pt.Y;
            int pages = Math.Max(1, (data.Entries.Length + pageSize - 1) / pageSize);
            Label($"版本 {data.Revision}  ·  {data.Entries.Length} 个副本", x, y, 300, 28, 17, bold: true);
            Label("统计来自服务端，偏好不表示客户端已执行战术。", x + 320, y, 568, 28, 14, Ink.Mute, align: ContentAlignment.MiddleRight);
            Label("副本 / 熟练度", x, y + 40, 286, 26, 14, Ink.Mute);
            Label("进图 / 通关 / 死亡 / 破防", x + 304, y + 40, 240, 26, 14, Ink.Mute);
            Label("平均通关", x + 548, y + 40, 108, 26, 14, Ink.Mute);
            Label("策略 / 撤退血量", x + 668, y + 40, 220, 26, 14, Ink.Mute);
            int first = bookPage * pageSize;
            for (int i = first; i < Math.Min(data.Entries.Length, first + pageSize); i++)
            {
                var e = data.Entries[i];
                float row = y + 70 + (i - first) * 46;
                Rule(x, row, 888);
                Label(e.Label, x, row, 292, 24, 15, bold: true);
                Label($"#{e.DungeonId}  ·  熟练度 {e.MasteryLevel}", x, row + 22, 292, 22, 13, Ink.Mute);
                Label($"{e.Encounters} / {e.Clears} / {e.Deaths} / {e.GroggyEvents}", x + 304, row, 240, 44, 15);
                Label(e.AvgClearMs > 0 ? $"{e.AvgClearMs / 1000.0:F1} 秒" : "—", x + 548, row, 108, 44, 15);
                string style = e.WaitGroggy ? "等破防" : e.BurstOnSight ? "直接爆发" : "常规";
                Label($"{style}  /  {e.RetreatHp}%", x + 668, row, 220, 44, 15);
            }
            Button("上一页", x, y + 404, 90, 36, bookPage > 0 ? () => { bookPage--; Rebuild(); } : null);
            Label($"{bookPage + 1} / {pages}", x + 96, y + 404, 104, 36, 15, Ink.Mute, align: ContentAlignment.MiddleCenter);
            Button("下一页", x + 206, y + 404, 90, 36, bookPage + 1 < pages ? () => { bookPage++; Rebuild(); } : null);
            Rule(x, y + 456, 888);
            Label(message, x, y + 476, 590, 48, 14, ink);
            Button("刷新", x + 606, y + 476, 102, 48, () => Request(AiAction.ReadBook));
            Button("返回编队", x + 720, y + 476, 168, 48, () =>
            {
                book = null;
                message = Edited() ? "编队尚未保存。" : "";
                ink = Ink.Gold;
                Rebuild();
            }, Look.Main);
        }
        bool Edited() => config != loaded!.Config || !slots.SequenceEqual(loaded.Selection);

        void Body()
        {
            if (pending)
            {
                var pt = DialogFrame(560, 212, "假人编队");
                Label(message, pt.X, pt.Y, 480, 28, 16, Ink.Mute);
                ButtonLeft("关闭", pt.X + 488, pt.Y + 50, 42, CloseDialog);
                return;
            }
            if (loaded == null)
            {
                var pt = DialogFrame(560, 380, "假人编队");
                Label("仅连接本机。已记住密码的账号可留空密码，本次输入不会保存。", pt.X, pt.Y, 488, 24, 14, Ink.Mute);
                Input(user, "游戏账号", pt.X, pt.Y + 38, 488, initial: initialAccount);
                Input(password, "游戏密码", pt.X, pt.Y + 110, 488, password: true);
                Label(message, pt.X, pt.Y + 177, 488, 26, 14, ink);
                Actions(pt.X + 488, pt.Y + 214, ("读取编队", () => Request(AiAction.Read)), ("取消", CloseDialog));
                return;
            }
            if (confirming)
            {
                var pt = DialogFrame(560, 326, "确认全号优化？");
                string scope = $"本账号的全部离线角色（含未编队和满级角色）都会重新分配技能、快捷键和技能定制，可能覆盖手动配置。{(loaded.Config.AutoAwaken ? "满足条件还会自动觉醒。" : "不改变觉醒。")}此操作不能一键撤销。";
                Para(scope, pt.X, pt.Y, 488, 16, 28);
                Actions(pt.X + 488, pt.Y + 156, ("取消", () => { confirming = false; Rebuild(); }),
                    ("确认优化", () => Request(AiAction.Optimize)));
                return;
            }
            if (book != null) { Book(book); return; }

            var at = DialogFrame(960, 648, "假人编队  ·  " + Value(user).Trim());
            float x = at.X, y = at.Y, right = x + 476;
            var roles = loaded.Characters;
            var hero = roles.FirstOrDefault(c => c.Slot == heroSlot);
            bool onlineKnown = roles.All(c => c.Online.HasValue);
            bool anyOnline = roles.Any(c => c.Online == true);
            int pages = Math.Max(1, (roles.Length + pageSize - 1) / pageSize);
            Label($"同账号角色 {roles.Length}  ·  {page + 1}/{pages} 页", x, y, 210, 28, 16, bold: true);
            Label(onlineKnown && hero == null ? "请先选「我玩」的角色" : "点角色加入或移除队友", x + 216, y, 220, 28, 14, Ink.Mute, align: ContentAlignment.MiddleRight);
            if (roles.Length == 0) Label("暂无角色，请先在游戏内创建。", x, y + 66, 420, 32, 15, Ink.Mute);
            for (int i = page * pageSize; i < Math.Min(roles.Length, (page + 1) * pageSize); i++)
            {
                var role = roles[i];
                int position = slots.IndexOf(role.Slot);
                bool selected = position >= 0, mine = role.Slot == heroSlot;
                bool available = selected || !mine && role.CanJoin && slots.Count < 3;
                float row = y + 40 + 50 * (i % pageSize);
                string job = string.IsNullOrWhiteSpace(role.JobName) ? AccountStore.JobName(role.Job) : role.JobName;
                string tag = role.IsBuffer ? "辅助" : role.Awakening > 0 ? $"{role.Awakening} 觉" : "";
                var box = R(x, row, 364, 46);
                Add(box, (p, hover) =>
                {
                    p.Fill(box, selected ? Color.FromArgb(38, Ink.Gold) : hover ? Color.FromArgb(38, Ink.Text) : Ink.Field, 4);
                    p.Text(selected ? $"{position + 1}" : available ? "+" : "—", R(x, row, 40, 46), 17,
                        selected ? Ink.Gold : Ink.Mute, true, ContentAlignment.MiddleCenter);
                    p.Text(role.Name, R(x + 38, row, 123, 46), 15, selected ? Ink.Gold : Ink.Text, true);
                    p.Text($"Lv.{role.Level}", R(x + 162, row, 57, 46), 14, Ink.Mute, false);
                    p.Text(job, R(x + 220, row, 96, 46), 14, Ink.Mute, false);
                    p.Text(tag, R(x + 317, row, 46, 46), 14, role.IsBuffer ? Ink.Green : Ink.Mute, false);
                }, available ? () =>
                {
                    if (selected) slots.Remove(role.Slot); else slots.Add(role.Slot);
                    Changed();
                } : null);
                if (mine || anyOnline && role.Online != true || !onlineKnown)
                    Label(mine ? "本人" : role.CanJoin ? (onlineKnown ? "离线" : "—") : "不可用", x + 370, row, 66, 46, 14,
                        mine ? Ink.Gold : Ink.Dim, align: ContentAlignment.MiddleCenter);
                else
                    Button(role.Online == true ? "在线" : "我玩", x + 370, row + 5, 66, 36, () =>
                    {
                        heroSlot = role.Slot;
                        if (slots.Remove(role.Slot)) Changed();
                        else { message = "请选择右侧的编队方案。"; ink = Ink.Gold; Rebuild(); }
                    });
            }
            Button("上一页", x, y + 400, 90, 36, page > 0 ? () => { page--; Rebuild(); } : null);
            if (advanced)
                Button("全号优化", x + 100, y + 400, 108, 36, roles.Length == 0 || Edited() ? null : () => Request(AiAction.Optimize));
            else
                Button("撤销修改", x + 100, y + 400, 108, 36, !Edited() ? null : () =>
                {
                    slots = [.. loaded.Selection]; config = loaded.Config; heroSlot = loaded.ActiveHero?.Slot;
                    message = "已恢复上次读取的设置。"; ink = Ink.Mute; consent = false; Rebuild();
                });
            Button("学习记忆", x + 218, y + 400, 118, 36, () => Request(AiAction.ReadBook));
            Button("下一页", x + 346, y + 400, 90, 36, page + 1 < pages ? () => { page++; Rebuild(); } : null);

            Label($"出战顺序  ·  {slots.Count} / 3", right, y, 188, 28, 17, bold: true);
            Check(config.Enabled ? "随行已开启" : "已暂停，保留编队", right + 244, y + 2, config.Enabled,
                () => { config = config with { Enabled = !config.Enabled }; Changed(); });
            for (int i = 0; i < 3; i++)
            {
                int n = i;
                float row = y + 38 + n * 42;
                bool chosen = n < slots.Count;
                Label($"{n + 1}", right, row, 28, 36, 16, chosen ? Ink.Gold : Ink.Dim, true);
                Label(chosen ? roles.First(c => c.Slot == slots[n]).Name : "空位", right + 32, row, 208, 36, 15, chosen ? Ink.Text : Ink.Dim);
                if (chosen)
                {
                    Button("上移", right + 254, row, 74, 34, n == 0 ? null : () =>
                    {
                        (slots[n - 1], slots[n]) = (slots[n], slots[n - 1]); Changed();
                    });
                    Button("移除", right + 338, row, 74, 34, () => { slots.RemoveAt(n); Changed(); });
                }
            }
            Rule(right, y + 172, 412);
            Button(advanced ? "返回简易" : "高级设置", right + 308, y + 180, 104, 32, () => { advanced = !advanced; Rebuild(); });
            if (!advanced)
            {
                Label("快捷编队", right, y + 182, 280, 28, 16, bold: true);
                bool ready = false;
                void Preset(int col, string label, AiPlan plan)
                {
                    var preview = loaded.Preview(heroSlot, plan);
                    ready |= preview.HasValue;
                    bool match = preview is { } p && p.Settings == config && slots.SequenceEqual(p.Slots);
                    Button((match ? "✓ " : "") + label, right + 140 * col, y + 222, 132, 42,
                        preview.HasValue ? () => Suggest(plan) : null, match ? Look.Main : Look.Plain);
                }
                Preset(0, "推荐刷图", AiPlan.Farm);
                Preset(1, "带小号", AiPlan.Train);
                Preset(2, "只帮打", AiPlan.Assist);
                string help = roles.Length < 2 ? "先用同一账号创建至少两个角色。"
                    : !onlineKnown ? "一键编队需要新版服务端，可先手选队友。"
                    : hero == null ? "先在左边点「我玩」，再选一个方案。"
                    : !ready ? "没有可用的离线队友，请换角色或重新读取。"
                    : "刷图优先补辅助和高等级输出，带小号优先低等级。";
                Label(help, right, y + 269, 412, 25, 14, ready ? Ink.Mute : Ink.Gold);
                Label("方案使用原生模式，关闭自动加点和觉醒。只帮打不同步。", right, y + 294, 412, 25, 13, Ink.Mute);
            }
            else
            {
                Label("战斗偏好", right, y + 184, 200, 26, 16, bold: true);
                string[] modes = ["native", "smart", "aggressive", "support"];
                string[] titles = ["原生", "智能", "爆发", "辅助"];
                for (int i = 0; i < modes.Length; i++)
                {
                    string mode = modes[i];
                    bool on = config.TacticsMode == mode;
                    Button((on ? "✓ " : "") + titles[i], right + 105 * i, y + 218, 97, 36,
                        () => { if (on) return; config = config with { TacticsMode = mode }; Changed(); }, on ? Look.Main : Look.Plain);
                }
                Label("智能、爆发、辅助需要客户端战术组件支持。", right, y + 260, 412, 26, 14,
                    config.TacticsMode == "native" ? Ink.Mute : Ink.Gold);
            }
            int syncY = advanced ? 298 : 326;
            Check("同步刷图经验", right, y + syncY, config.AutoXpSync, () => { config = config with { AutoXpSync = !config.AutoXpSync }; Changed(); });
            Check("同步任务进度", right + 200, y + syncY, config.AutoQuestSync, () => { config = config with { AutoQuestSync = !config.AutoQuestSync }; Changed(); });
            if (advanced)
            {
                Check("自动加点", right, y + 334, config.AutoSkill, () => { config = config with { AutoSkill = !config.AutoSkill }; Changed(); });
                Check("自动觉醒", right + 200, y + 334, config.AutoAwaken, () => { config = config with { AutoAwaken = !config.AutoAwaken }; Changed(); });
                Label("自动加点或觉醒可能改动随行角色。保存时不会立即重算。", right, y + 366, 412, 26, 14, Ink.Gold);
            }
            else
            {
                string flags = $"加点：{(config.AutoSkill ? "自动" : "关")}  觉醒：{(config.AutoAwaken ? "自动" : "关")}";
                string mode = config.TacticsMode == "native" ? "原生模式" : "非原生模式需战术组件";
                Label($"{mode}  ·  {flags}", right, y + 365, 412, 26, 14,
                    config.TacticsMode != "native" || config.AutoSkill || config.AutoAwaken ? Ink.Gold : Ink.Mute);
            }
            if (NeedsConsent())
                Check("我同意按上述设置改动随行角色", right, y + 402, consent, () => { consent = !consent; Rebuild(); });
            else Label(slots.Any(s => s == heroSlot || roles.Any(r => r.Slot == s && !r.CanJoin)) ? "本人或在线角色不会随行，可重新选择编队。" : "同账号共享编队，建议回城后再调整。", right, y + 402, 412, 26, 14, Ink.Mute);

            Rule(x, y + 456, 888);
            Label(message, x, y + 476, 422, 48, 14, ink);
            Button("换账号", x + 432, y + 476, 90, 48, Reset);
            Button("重新读取", x + 532, y + 476, 104, 48, () => Request(AiAction.Read));
            Button("关闭", x + 646, y + 476, 90, 48, CloseDialog);
            Button("保存编队", x + 746, y + 476, 142, 48, !Edited() || NeedsConsent() && !consent ? null : () => Request(AiAction.Save), Look.Main, 17);
        }
        void Finish()
        {
            FormClosed -= WindowClosed;
            lifetime.Cancel();
            lifetime.Dispose();
            ForgetInput(user, password);
        }
        void WindowClosed(object? sender, FormClosedEventArgs e) => Finish();
        FormClosed += WindowClosed;
        ShowDialogBody(Body, Finish);
        FocusInput(user);
    }
}
