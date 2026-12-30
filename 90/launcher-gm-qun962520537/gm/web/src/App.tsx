import { DelayedSpinner } from "./Loading";
import { useEffect, useState, useMemo } from "react";
import {
  LayoutDashboard,
  Backpack,
  Mail,
  ScrollText,
  WandSparkles,
  Gift,
  CalendarDays,
  ShieldCheck,
  Users,
  Settings2,
  Megaphone,
  Sun,
  Moon,
  PanelLeft,
  ChevronRight,
  CheckCircle2,
  AlertCircle,
  Palette,
  X,
  KeyRound,
  ArrowRightLeft,
  LoaderCircle,
  ExternalLink,
  Zap,
  Search,
  ArrowLeft,
  Copy,
  RefreshCw,
  ShieldAlert,
  Coins,
} from "lucide-react";
import type { Command, Section, Selection } from "./domain";
import { applyCommand, isDirectCommand, resolveRecipients } from "./domain";
import {
  Identity,
  IconButton,
  Modal,
  Field,
  CheckBox,
  number,
  type PageProps,
} from "./ui";
import { AccountManagerModal } from "./AccountManagerModal";
import { Inventory } from "./pages/Inventory";
import { Dashboard } from "./pages/Dashboard";
import { Players, PlayerPicker } from "./pages/Players";
import { MailPage } from "./pages/Mail";
import { QuestPage } from "./pages/Quests";
import { GmPage } from "./pages/Gm";
import { AntiCheatPage } from "./pages/AntiCheat";
import { ActivitiesPage } from "./pages/Activities";
import { BenefitsPage } from "./pages/Benefits";
import { SystemSettings } from "./pages/SystemSettings";
import { AbyssDropPage } from "./pages/AbyssDrop";
import { RaidRewardPage } from "./pages/RaidReward";
import { shouldRefreshOnVisibility } from "./api/http";
import { Settings } from "./pages/Settings";
import { ConsoleAPI } from "./api/console";
import { onAuthCleared } from "./api/auth-state";
import { emptyState } from "./api/model";
import { LiveContext } from "./api/context";
import { LoginPanel, LiveConfirmation, OperationHistory } from "./api/controls";
import { Empty } from "./ui";

const navigation = [
  {
    id: "query",
    label: "仪表盘",
    icon: LayoutDashboard,
    title: "仪表盘",
    sub: "账号增长、游戏活跃与运营动态。",
  },
  {
    id: "inventory",
    label: "背包",
    icon: Backpack,
    title: "背包与物品",
    sub: "物品、穿戴与仓库，在一个工作区中管理。",
  },
  {
    id: "mail",
    label: "邮件",
    icon: Mail,
    title: "邮件与发放",
    sub: "选择收件角色，配置奖励，一次确认完成发放。",
  },
  {
    id: "quests",
    label: "任务",
    icon: ScrollText,
    title: "角色任务",
    sub: "按章节查看任务进度，完成或重置选中任务。",
  },
  {
    id: "gm",
    label: "GM",
    icon: WandSparkles,
    title: "GM 管理",
    sub: "角色成长与资产调整。",
  },
  { id: "anti-cheat", label: "反作弊", icon: ShieldCheck, title: "反作弊", sub: "查看通关与异常频率，管理账号和 IP 封禁。" },
  { id: "activities", label: "活动管理", icon: CalendarDays, title: "游戏活动", sub: "管理全服活动开关，查看实际生效状态。" },
  { id: "benefits", label: "福利规则", icon: Gift, title: "福利规则", sub: "全局奖励自动发放，查看每个账号与角色的发放情况。" },
  {
    id: "accounts",
    label: "账号与角色",
    icon: Users,
    title: "账号与角色",
    sub: "查看账号归属与角色资料，统一选择操作对象。",
  },
  {
    id: "settings",
    label: "公告与下载源",
    icon: Megaphone,
    title: "公告与下载源",
    sub: "维护公告、更新资源地址与游戏连接。",
  },
  { id: "system", label: "系统设置", icon: Settings2, title: "系统设置", sub: "配置 GM 工作台的全局行为。" },
  { id: "abyss", label: "深渊掉落", icon: Zap, title: "深渊掉落热更", sub: "调整深渊掉落倍率与史诗件数池，保存即生效。" },
  { id: "raidReward", label: "团本配置", icon: Coins, title: "团本配置", sub: "三个团本各自独立配置人数、翻牌次数、开放时间、阶段时间与翻牌奖励池，保存即热更新。" },
] as const;
const preferenceKey = "moke-gm-open90-glass-appearance-v1";
function readPreferences() {
  try {
    return {
      theme: "dark",
      opacity: 66,
      blur: 20,
      background: true,
      compact: false,
      ...JSON.parse(localStorage.getItem(preferenceKey) || "{}"),
    };
  } catch {
    return {
      theme: "dark",
      opacity: 66,
      blur: 20,
      background: true,
      compact: false,
    };
  }
}
function readSection(): Section {
  const hash = location.hash.replace("#", "");
  const id = hash === "dashboard" ? "query" : hash;
  return navigation.some((n) => n.id === id) ? (id as Section) : "query";
}

export function App() {
  const [state, setState] = useState(emptyState),
    [section, setSection] = useState<Section>(readSection),
    [characterId, setCharacterId] = useState(""),
    [selection, setSelection] = useState<Selection>({
      accounts: [],
      characters: [],
    }),
    [preferences, setPreferences] = useState(readPreferences),
    [appearance, setAppearance] = useState(false),
    [pickCharacter, setPickCharacter] = useState(false),
    [manageAccount, setManageAccount] = useState<{ id: string; name?: string } | null>(null),
    [fromAntiCheat, setFromAntiCheat] = useState(false),
    [mailComposeTick, setMailComposeTick] = useState(0),
    [mobileNav, setMobileNav] = useState(false);
  const [tokenPanel, setTokenPanel] = useState(false);
  // 「重新生成访问 Token」的模态分三步：idle（现状）→ confirm（二次确认）→ issued（一次性明文）。
  const [tokenStep, setTokenStep] = useState<"idle" | "confirm" | "issued">(
    "idle",
  );
  const [newToken, setNewToken] = useState("");
  const [tokenBusy, setTokenBusy] = useState(false);
  const [tokenError, setTokenError] = useState("");
  const [tokenReconnectError, setTokenReconnectError] = useState("");
  const [tokenCopied, setTokenCopied] = useState(false);
  const [receiptPanel, setReceiptPanel] = useState(false);
  const [toast, setToast] = useState<{ text: string; error: boolean } | null>(
      null,
    ),
    [pending, setPending] = useState<{
      command: Command;
      requestId: string;
      summary: string;
      target: string;
    } | null>(null);
  const live = useMemo(() => new ConsoleAPI(setState), []);
  const character = state.characters.find((c) => c.id === characterId) ||
      {
        id: "",
        accountId: "",
        name: "选择角色",
        job: "",
        level: 0,
        online: null,
        gold: NaN,
        sp: NaN,
        tp: NaN,
      },
    nav = navigation.find((n) => n.id === section)!;
  useEffect(() => {
    document.title = "墨客 GM 控制台";
    const onHash = () => { live?.navigate(readSection()); setSection(readSection()); };
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, []);
  useEffect(() => {
    let lastVisibilityRefreshAt = Date.now();
    const visible = () => {
      if (!document.hidden && live?.meta.authenticated) {
        const now = Date.now();
        if (!shouldRefreshOnVisibility(now, lastVisibilityRefreshAt, live.http.lastReadAt)) {
          return;
        }
        lastVisibilityRefreshAt = now;
        live.http.invalidate(["players", "directory", "presence"]);
        void live.guard(async () => {
          if (live.sectionId === "inventory") await live.inventory(live.meta.inventory.tab as import("./domain").InventoryTab);
          else if (live.sectionId === "accounts") {
            const d = live.meta.directory;
            await live.directory(d.mode, d.q, false, d.accountId || "", d.online);
          }
        });
      }
    };
    document.addEventListener("visibilitychange", visible);
    return () => document.removeEventListener("visibilitychange", visible);
  }, [live]);
  useEffect(() => {
    const root = document.documentElement;
    root.dataset.theme = preferences.theme;
    root.dataset.line = "90";
    root.dataset.background = preferences.background ? "on" : "off";
    root.dataset.density = preferences.compact ? "compact" : "normal";
    root.style.setProperty(
      "--glass-opacity",
      String(preferences.opacity / 100),
    );
    root.style.setProperty("--blur-glass", `${preferences.blur}px`);
    localStorage.setItem(preferenceKey, JSON.stringify(preferences));
  }, [preferences]);
  useEffect(() => {
    if (!live) return;
    live.onToast = (text) => setToast({ text, error: false });
    return () => {
      live.onToast = undefined;
    };
  }, [live]);
  useEffect(() => {
    if (!live) return;
    // 其它标签页重新生成访问 Token 后：本页清理旧凭据状态并同步一次会话，
    // 避免旧标签页继续拿着上一代凭证请求。
    return onAuthCleared((reason) => {
      live.externalCredentialsCleared(reason);
      setToast({
        text:
          reason === "rotated"
            ? "访问 Token 已在其它标签页更新，本页已同步重新连接"
            : "登录状态已更新，请重新输入访问 Token",
        error: false,
      });
    });
  }, [live]);
  useEffect(() => {
    if (live) void live.boot();
  }, [live]);
  useEffect(() => {
    if (live && live.current !== characterId) {
      setCharacterId(live.current);
    }
  }, [live, state]);
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
        if (live && !state.api?.authenticated) return;
        e.preventDefault();
        setPickCharacter((v) => !v);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [live, state.api?.authenticated]);
  useEffect(() => {
    if (live?.meta.authenticated) void live.guard(() => live.enter(section));
  }, [live, section, state.api?.authenticated, characterId, character.id]);
  useEffect(() => {
    if (!toast) return;
    const timer = setTimeout(() => setToast(null), 4500);
    return () => clearTimeout(timer);
  }, [toast]);
  function go(id: Section) {
    if (section === "anti-cheat" && (id === "inventory" || id === "gm" || id === "accounts")) {
      setFromAntiCheat(true);
    } else if (id === "anti-cheat" || (id !== "inventory" && id !== "gm" && id !== "accounts")) {
      setFromAntiCheat(false);
    }
    live?.navigate(id);
    setSection(id);
    location.hash = id;
    setMobileNav(false);
  }
  function selectCharacter(id: string) {
    if (live) live.navigate(live.sectionId, true);
    if (live)
      void live.guard(async () => {
        await live.select(id);
      });
    setCharacterId(id);
    setPickCharacter(false);
  }
  function openTokenPanel() {
    setTokenStep("idle");
    setNewToken("");
    setTokenError("");
    setTokenReconnectError("");
    setTokenCopied(false);
    setTokenBusy(false);
    setTokenPanel(true);
  }
  function closeTokenPanel() {
    // 明文 Token 只留在本次模态内：关闭即从内存/界面清除，无法再次查看。
    setTokenPanel(false);
    setTokenStep("idle");
    setNewToken("");
    setTokenError("");
    setTokenReconnectError("");
    setTokenCopied(false);
    setTokenBusy(false);
  }
  async function rotateAccessToken() {
    if (!live || tokenBusy) return;
    setTokenBusy(true);
    setTokenError("");
    setTokenReconnectError("");
    try {
      const rotated = await live.rotateToken();
      setNewToken(rotated.token);
      setTokenStep("issued");
      setTokenCopied(false);
      if (rotated.reconnectError) {
        setTokenReconnectError(rotated.reconnectError);
        setToast({
          text: `新 Token 已生成，但自动重连失败：${rotated.reconnectError}。请保存新 Token 后重新登录。`,
          error: true,
        });
      } else {
        setToast({
          text: `访问 Token 已重新生成（尾号 ${rotated.fingerprint}），旧 Token 已失效；本机旧缓存已清理，其它标签页已同步`,
          error: false,
        });
      }
    } catch (e) {
      setTokenError((e as Error).message || "重新生成访问 Token 失败");
    } finally {
      setTokenBusy(false);
    }
  }
  async function copyNewToken() {
    if (!newToken) return;
    try {
      await navigator.clipboard.writeText(newToken);
      setTokenCopied(true);
      setToast({ text: "新 Token 已复制，请立即保存", error: false });
    } catch {
      setTokenError("复制失败，请手动选中并复制下方 Token");
    }
  }
  function request(command: Command) {
    if (isDirectCommand(command, state, selection)) {
      if (live) {
        void live.guard(() => live.runDirect(command, selection));
      } else {
        try {
          const next = applyCommand(state, command, undefined, crypto.randomUUID());
          setState(next);
          setToast({ text: next.receipts[0].summary, error: false });
        } catch (e) {
          setToast({ text: (e as Error).message, error: true });
        }
      }
      return;
    }
    if (live) {
      void live.guard(() => live.prepare(command, selection));
      return;
    }
    try {
      const requestId = crypto.randomUUID(),
        preview = applyCommand(state, command, undefined, requestId)
          .receipts[0];
      setPending({
        command,
        requestId,
        summary: preview.summary,
        target: preview.target,
      });
    } catch (e) {
      setToast({ text: (e as Error).message, error: true });
    }
  }
  function confirm() {
    if (!pending) return;
    try {
      const next = applyCommand(
        state,
        pending.command,
        undefined,
        pending.requestId,
      );
      setState(next);
      setToast({ text: next.receipts[0].summary, error: false });
      setPending(null);
    } catch (e) {
      setToast({ text: (e as Error).message, error: true });
    }
  }
  function chooseSelection(value: Selection) {
    setSelection(value);
    if (live)
      void live.guard(async () => {
        await live.resolveSelection(value);
      });
  }
  const openAccount = (id: string, name?: string) => setManageAccount({ id, name });
  const props: PageProps = {
    state,
    character,
    selection,
    setSelection: chooseSelection,
    selectCharacter,
    go,
    request,
    notify: (text) => setToast({ text, error: false }),
    openAccount,
    openCharacterPicker: () => setPickCharacter(true),
    mailComposeTick,
  };
  const batchRecipients = resolveRecipients(state, selection);
  const hasBatchSelection = selection.accounts.length > 0 || selection.characters.length > 0;
  const currentRecipients =
    pending?.command.kind === "mail"
      ? state.characters.filter(
          (c) =>
            pending.command.kind === "mail" &&
            pending.command.recipients.includes(c.id),
        )
      : [];
  const noIdentity = ["query", "accounts", "settings", "system", "benefits", "activities", "anti-cheat", "abyss", "raidReward"].includes(section);
  if (live && !state.api?.authenticated) {
    return <LiveContext.Provider value={live}>
      <div className="app-shell auth-shell">
      <main className="auth-screen">
        <div className="auth-appearance"><IconButton label={preferences.theme === "dark" ? "切换浅色主题" : "切换深色主题"} onClick={() => setPreferences({ ...preferences, theme: preferences.theme === "dark" ? "light" : "dark" })}>
          {preferences.theme === "dark" ? <Sun size={19} /> : <Moon size={19} />}
        </IconButton></div>
        {tokenPanel && (tokenBusy || (tokenStep === "issued" && !!newToken)) ? (
          <section className="glass login-panel auth-card" aria-label="新的访问 Token">
            {tokenBusy ? <p role="status">正在重新连接工作台…</p> : <>
              <h2>请保存新的访问 Token</h2>
              <p className="inline-error" role="alert">自动重连失败。保存后请使用新 Token 登录。</p>
              <input readOnly value={newToken} aria-label="新 Token" onFocus={event => event.target.select()} />
              <button className="secondary" type="button" onClick={() => void copyNewToken()}>
                <Copy size={15} />{tokenCopied ? "已复制" : "复制 Token"}
              </button>
              <button className="primary" type="button" onClick={closeTokenPanel}>我已保存，返回登录</button>
              {tokenError && <p role="alert">{tokenError}</p>}
            </>}
          </section>
        ) : state.api?.authReady ? <LoginPanel /> : <div className="auth-restoring" role="status"><LoaderCircle size={23} className="is-spinning" /><span>正在连接工作台</span></div>}
        {state.api?.error && <p className="auth-service-error inline-error" role="alert">{state.api.error}</p>}
        <small className="auth-caption">让每一次管理更从容</small>
      </main>
      </div>
    </LiveContext.Provider>;
  }
  return (
    <LiveContext.Provider value={live}>
      <div className="app-shell">
        {mobileNav && (
          <button
            className="nav-backdrop"
            aria-label="关闭导航"
            onClick={() => setMobileNav(false)}
          />
        )}
        <aside className={`sidebar ${mobileNav ? "open" : ""}`}>
          <a
            href="#inventory"
            className="brand"
            onClick={() => go("inventory")}
          >
            <img className="brand-image" src="./brand/moke-avatar.png" alt="" width="36" height="36" />
            <div>
              <strong>
                Moke<span>GM</span>
              </strong>
              <small>阿拉德 · GM 工作台</small>
            </div>
          </a>
          <div className="sidebar-label">玩家管理</div>
          <nav aria-label="主要功能">
            {navigation.filter((n) => n.id !== "settings" && n.id !== "system").map((n) => (
              <a
                href={`#${n.id}`}
                aria-current={section === n.id ? "page" : undefined}
                key={n.id}
                className={section === n.id ? "active" : ""}
                onClick={() => go(n.id)}
              >
                <n.icon size={18} />
                {n.label}
                {section === n.id && (
                  <ChevronRight size={14} className="nav-indicator" />
                )}
              </a>
            ))}
          </nav>
          <div className="sidebar-label">系统配置</div>
          <nav aria-label="系统配置">
            <a
              href="#settings"
              className={section === "settings" ? "active" : ""}
              onClick={() => go("settings")}
            >
              <Megaphone size={18} />
              公告与下载源
            </a>
            <a href="#system" className={section === "system" ? "active" : ""} aria-current={section === "system" ? "page" : undefined} onClick={() => go("system")}>
              <Settings2 size={18} />系统设置
            </a>
          </nav>
          <div className="sidebar-bottom">
            <div className="source-state">
              <span className="status online">
                <i />
                {state.api?.authenticated ? "管理服务已连接" : "等待登录"}
              </span>
            </div>
            <button
              className="appearance-entry"
              onClick={() => setAppearance(true)}
            >
              <Palette size={17} />
              <span>外观设置</span>
              <Settings2 size={15} />
            </button>
            {live && state.api?.authenticated && (
              <div className="token-entry-row">
                <button
                  className="token-entry"
                  aria-label="管理访问 Token"
                  onClick={openTokenPanel}
                >
                  <KeyRound size={18} />
                  <span><strong>Token 已连接</strong><small>访问凭证</small></span>
                  <ArrowRightLeft size={15} />
                </button>
                <button
                  className="token-rotate"
                  type="button"
                  aria-label="重新生成访问 Token"
                  title="重新生成访问 Token（旧 Token 立即失效）"
                  onClick={() => {
                    openTokenPanel();
                    setTokenStep("confirm");
                  }}
                >
                  <RefreshCw size={15} />
                </button>
              </div>
            )}
            <small className="sidebar-copyright">让每一次管理更从容</small>
          </div>
        </aside>
        <div className="app-right">
          <header className="topbar">
            <div className="topbar-left">
              <IconButton
                label="打开导航"
                onClick={() => setMobileNav(!mobileNav)}
              >
                <PanelLeft size={18} />
              </IconButton>
              <span className="topbar-root">GM 工作台</span>
              <ChevronRight size={13} />
              <strong>{nav.label}</strong>
            </div>
            <div className="topbar-actions">
              {live && state.api?.systemSettings?.carbonMode && (
                <button
                  type="button"
                  className="carbon-pill"
                  title="点击关闭在线写入（碳铀模式）"
                  disabled={!!state.api.busy}
                  onClick={() =>
                    void live.guard(async () => {
                      await live.systemSettings(false);
                      setToast({ text: "已关闭在线写入（碳铀模式）", error: false });
                    })
                  }
                >
                  <Zap size={14} />
                  <span>在线写入已开启</span>
                </button>
              )}
              {!["abyss", "raidReward"].includes(section) && (
                <button
                  type="button"
                  className="topbar-target-pill"
                  title="快速搜索并切换角色或账号 (Ctrl+K)"
                  onClick={() => setPickCharacter(true)}
                >
                  <Users size={14} />
                  <span>{character.id ? character.name : "选择角色"}</span>
                  <kbd className="kbd-hint">Ctrl+K</kbd>
                </button>
              )}
              {live && live.operationReceipts().length > 0 && (
                <button className="secondary" onClick={() => setReceiptPanel(true)}>
                  操作回执 · {live.operationReceipts().length}
                </button>
              )}
              {hasBatchSelection && (
                <span className="topbar-selected-pill">
                  <span>已勾选 {batchRecipients.length} 个收件角色</span>
                  <button
                    type="button"
                    aria-label="清空批量勾选"
                    title="清空批量勾选"
                    onClick={() => chooseSelection({ accounts: [], characters: [] })}
                  >
                    <X size={13} />
                  </button>
                </span>
              )}
              <IconButton
                label={
                  preferences.theme === "dark" ? "切换浅色主题" : "切换深色主题"
                }
                onClick={() =>
                  setPreferences({
                    ...preferences,
                    theme: preferences.theme === "dark" ? "light" : "dark",
                  })
                }
              >
                {preferences.theme === "dark" ? (
                  <Sun size={18} />
                ) : (
                  <Moon size={18} />
                )}
              </IconButton>
              <IconButton label="外观设置" onClick={() => setAppearance(true)}>
                <Settings2 size={18} />
              </IconButton>
              <button
                className="primary"
                onClick={() => {
                  if (!hasBatchSelection && character.id) {
                    chooseSelection({ accounts: [], characters: [character.id] });
                  }
                  setMailComposeTick((v) => v + 1);
                  go("mail");
                }}
              >
                <Mail size={15} />
                {hasBatchSelection ? `发邮件 (${batchRecipients.length})` : "发邮件"}
              </button>
            </div>
          </header>
          <main id="main-content">
            <div className="page-head">
              <div>
                <p className="eyebrow">MOKEGM / {section === "query" ? "DASHBOARD" : section.toUpperCase()}</p>
                <div className="page-title-row">
                  <h1>{nav.title}</h1>
                  <span
                    className="page-loading"
                    data-loading={!!(state.api?.busy || !!state.api?.reading || !!state.api?.inventory.loading)}
                    role="status"
                    aria-label={(state.api?.busy || !!state.api?.reading || !!state.api?.inventory.loading) ? "正在读取" : undefined}
                    aria-hidden={!(state.api?.busy || !!state.api?.reading || !!state.api?.inventory.loading)}
                  >
                    <DelayedSpinner size={20} active={!!(state.api?.busy || state.api?.reading || state.api?.inventory.loading)} />
                  </span>
                </div>
                <p>{nav.sub}</p>
              </div>
              <div className="page-head-actions">
                {fromAntiCheat && (section === "inventory" || section === "gm" || section === "accounts") && (
                  <button
                    type="button"
                    className="secondary back-to-anticheat"
                    onClick={() => go("anti-cheat")}
                  >
                    <ArrowLeft size={14} />
                    返回反作弊
                  </button>
                )}
                {!["query", "benefits", "activities", "anti-cheat", "abyss", "raidReward"].includes(section) && (
                  <button
                    className="secondary current-target"
                    onClick={() => setPickCharacter(true)}
                  >
                    <Users size={15} />
                    {character.name}
                    <ChevronRight size={14} />
                  </button>
                )}
              </div>
            </div>
            {!noIdentity &&
              character.id &&
              state.api?.authenticated !== false && (
                <Identity
                  state={state}
                  character={character}
                  onChoose={() => setPickCharacter(true)}
                  onSelectCharacter={selectCharacter}
                  onManageAccount={openAccount}
                  onQuickMail={() => {
                    if (character.id) {
                      chooseSelection({ accounts: [], characters: [character.id] });
                    }
                    setMailComposeTick((v) => v + 1);
                    go("mail");
                  }}
                />
              )}
            {state.api?.error && (
              <div className="glass live-status" role="alert">
                <span className="inline-error">{state.api.error}</span>
                {live?.canEnableCarbonAndRetry() && (
                  <button
                    type="button"
                    className="amber-action-button"
                    disabled={!!state.api.busy}
                    onClick={() => void live.guard(() => live.enableCarbonAndRetry())}
                  >
                    ⚡ 开启在线写入并重试
                  </button>
                )}
                {live?.repreviewableDungeonQuotaPending() ? (
                  <button
                    className="primary"
                    disabled={!!state.api.busy}
                    onClick={() => {
                      const target = live.repreviewableDungeonQuotaPending();
                      if (target) void live.guard(() => live.repreviewDungeonQuotas(target.id));
                    }}
                  >
                    刷新并重新预览
                  </button>
                ) : (
                  <button
                    className="secondary"
                    onClick={() =>
                      void live?.guard(async () => {
                        await live.retry();
                      })
                    }
                  >
                    重试
                  </button>
                )}
              </div>
            )}
            <div key={section} className="page-content">
              {live && !state.api?.authenticated ? (
                <LoginPanel />
              ) : live &&
                !live.current &&
                !["query", "accounts", "settings", "system", "quests", "mail", "benefits", "activities", "anti-cheat", "abyss", "raidReward"].includes(section) ? (
                <div className="glass content-panel empty-character-panel">
                  <Empty
                    title="选择一位角色开始管理"
                    detail="选定后将直接留在当前功能页继续操作"
                  />
                  <div className="empty-character-actions">
                    <button className="primary" onClick={() => setPickCharacter(true)}>
                      <Search size={15} />
                      搜索并选择角色 (Ctrl+K)
                    </button>
                    <button className="secondary" onClick={() => go("accounts")}>
                      前往账号与角色目录
                    </button>
                  </div>
                  {!!state.api?.recentCharacters.length && (
                    <div className="recent-character-section">
                      <span className="muted">最近访问角色</span>
                      <div className="recent-character-grid">
                        {state.api.recentCharacters.map((rc) => (
                          <button
                            key={rc.id}
                            type="button"
                            className="recent-character-card"
                            onClick={() => selectCharacter(rc.id)}
                          >
                            <strong>{rc.name}</strong>
                            <small>
                              Lv.{rc.level} · {rc.job}
                            </small>
                            <small className="muted">
                              {rc.accountName ? `账号 ${rc.accountName}` : `ID ${rc.id}`}
                            </small>
                          </button>
                        ))}
                      </div>
                    </div>
                  )}
                </div>
              ) : (
                <>
                  {section === "inventory" ? (
                    <Inventory {...props} />
                  ) : section === "query" ? (
                    <Dashboard {...props} />
                  ) : section === "accounts" ? (
                    <Players {...props} accountMode />
                  ) : section === "mail" ? (
                    <MailPage {...props} />
                  ) : section === "quests" ? (
                    <QuestPage {...props} />
                  ) : section === "anti-cheat" ? (
                    <AntiCheatPage {...props} />
                  ) : section === "activities" ? (
                    <ActivitiesPage {...props} />
                  ) : section === "benefits" ? (
                    <BenefitsPage {...props} />
                  ) : section === "abyss" ? (
                    <AbyssDropPage />
                  ) : section === "raidReward" ? (
                    <RaidRewardPage />
                  ) : section === "system" ? (
                    <SystemSettings {...props} />
                  ) : section === "gm" ? (
                    <GmPage {...props} />
                  ) : (
                    <Settings {...props} />
                  )}
                </>
              )}
            </div>
            <footer className="page-footer">
              <span>MokeGM</span>
              <span>外部 GM · 玩家管理工作台</span>
            </footer>
          </main>
        </div>
        {toast && (
          <div
            className={`toast ${toast.error ? "error" : ""}`}
            role={toast.error ? "alert" : "status"}
          >
            {toast.error ? (
              <AlertCircle size={18} />
            ) : (
              <CheckCircle2 size={18} />
            )}
            <span>{toast.text}</span>
            <button aria-label="关闭提示" onClick={() => setToast(null)}>
              <X size={15} />
            </button>
          </div>
        )}
        {pickCharacter && (
          <Modal
            title="快速搜索角色或账号"
            wide
            onClose={() => setPickCharacter(false)}
          >
            <PlayerPicker
              state={state}
              selection={selection}
              setSelection={chooseSelection}
              pickOnly
              onChoose={selectCharacter}
              onManageAccount={(id, name) => {
                setPickCharacter(false);
                setManageAccount({ id, name });
              }}
            />
          </Modal>
        )}
        {manageAccount && (
          <AccountManagerModal
            accountId={manageAccount.id}
            accountName={manageAccount.name}
            state={state}
            request={request}
            onClose={() => setManageAccount(null)}
            onSelectCharacter={selectCharacter}
            go={go}
          />
        )}
        {state.api?.pending && !state.api.pending.hidden && <LiveConfirmation pending={state.api.pending} />}
        {receiptPanel && live && <OperationHistory onClose={() => setReceiptPanel(false)} />}
        {tokenPanel && live && (
          <Modal
            title={tokenStep === "issued" ? "新的访问 Token" : "访问 Token"}
            wide={tokenStep === "confirm"}
            dismissOnBackdrop={tokenStep !== "issued" && !tokenBusy}
            onClose={() => {
              if (tokenBusy) return; // 生成过程中不允许关闭，避免错过一次性明文
              closeTokenPanel();
            }}
            footer={
              tokenStep === "issued" ? (
                <>
                  <button className="secondary" onClick={() => void copyNewToken()}>
                    <Copy size={15} />{tokenCopied ? "已复制" : "复制 Token"}
                  </button>
                  <button className="primary" onClick={closeTokenPanel}>我已保存</button>
                </>
              ) : tokenStep === "confirm" ? (
                <>
                  <button className="secondary" disabled={tokenBusy} onClick={() => setTokenStep("idle")}>取消</button>
                  <button className="danger-button" disabled={tokenBusy} onClick={() => void rotateAccessToken()}>
                    {tokenBusy ? <LoaderCircle size={15} className="is-spinning" /> : <ShieldAlert size={15} />}
                    {tokenBusy ? "正在生成…" : "确认重新生成"}
                  </button>
                </>
              ) : (
                <>
                  <button className="secondary" onClick={closeTokenPanel}>保持连接</button>
                  <button className="secondary" onClick={() => setTokenStep("confirm")}>
                    <RefreshCw size={15} />重新生成
                  </button>
                  <button className="primary" onClick={() => void live.guard(async () => {
                    await live.logout(); closeTokenPanel(); setCharacterId(""); setSelection({ accounts: [], characters: [] });
                  })}><ArrowRightLeft size={15} />更换 Token</button>
                </>
              )
            }
          >
            {tokenStep === "issued" ? (
              <div className="token-issued">
                <p className="token-warning" role="alert">
                  <ShieldAlert size={16} />
                  请立即保存下面的新 Token。关闭窗口后将无法再次查看，只能重新生成。
                </p>
                <code className="token-reveal" aria-label="新的访问 Token">{newToken}</code>
                <p className="muted">
                  旧 Token 已立即失效，其它设备上的登录会话已被强制退出；本机已自动用新 Token 重新连接。
                </p>
                {tokenReconnectError && (
                  <p role="alert" className="inline-error">
                    自动重连失败：{tokenReconnectError}。请保存新 Token 后在登录面板重新登录。
                  </p>
                )}
                {tokenError && <p role="alert" className="inline-error">{tokenError}</p>}
              </div>
            ) : tokenStep === "confirm" ? (
              <div className="token-confirm">
                <p><strong>确定要重新生成访问 Token 吗？</strong></p>
                <ul className="token-confirm-list">
                  <li>旧 Token 会立即失效，所有其它已登录会话将被强制退出。</li>
                  <li>新 Token 只在生成后显示一次，关闭窗口后无法再查看。</li>
                  <li>生成完成后，本机会自动用新 Token 重新连接管理工作台。</li>
                </ul>
                {tokenError && <p role="alert" className="inline-error">{tokenError}</p>}
              </div>
            ) : (
              <>
                <p>当前浏览器已用访问 Token 连接管理工作台。</p>
                <p className="muted">「重新生成」会签发一个新 Token，旧 Token 立即失效；新 Token 只显示一次，请及时保存。</p>
                {tokenError && <p role="alert" className="inline-error">{tokenError}</p>}
              </>
            )}
          </Modal>
        )}
        {pending && (
          <Modal
            title={
              pending.command.kind === "mail" ? "确认发送邮件" : "确认本次修改"
            }
            onClose={() => setPending(null)}
            footer={
              <>
                <button className="secondary" onClick={() => setPending(null)}>
                  取消
                </button>
                <button className="primary" onClick={confirm}>
                  {pending.command.kind === "mail" ? "确认发送" : "确认执行"}
                </button>
              </>
            }
          >
            <p className="confirm-target">{pending.target}</p>
            <p>
              {pending.summary
                .replace(/^已/, "")
                .replace("已自动发放", "自动发放")
                .replace("已自动检查", "自动检查")}
            </p>
            {pending.command.kind === "item" && (
              <dl className="detail-list">
                {Object.entries(pending.command.patch).map(([k, v]) => (
                  <div key={k}>
                    <dt>
                      {
                        {
                          count: "数量",
                          enhance: "强化",
                          amplify: "增幅",
                          forge: "锻造",
                          bound: "绑定",
                        }[k]
                      }
                    </dt>
                    <dd>{typeof v === "boolean" ? (v ? "是" : "否") : v}</dd>
                  </div>
                ))}
              </dl>
            )}
            {pending.command.kind === "mail" && (
              <>
                <dl className="detail-list">
                  <div>
                    <dt>标题</dt>
                    <dd>{pending.command.title}</dd>
                  </div>
                  <div>
                    <dt>每角色金币</dt>
                    <dd>{number(pending.command.gold)}</dd>
                  </div>
                  {pending.command.items.map((i) => (
                    <div key={i.id}>
                      <dt>{i.name}</dt>
                      <dd>× {number(i.count)}</dd>
                    </div>
                  ))}
                </dl>
                <h3>最终收件名单 · {currentRecipients.length} 人</h3>
                <ul className="confirmation-recipients">
                  {currentRecipients.map((c) => (
                    <li key={c.id}>
                      <strong>{c.name}</strong>
                      <span>
                        Lv.{c.level} ·{" "}
                        {state.accounts.find((a) => a.id === c.accountId)?.name}
                      </span>
                    </li>
                  ))}
                </ul>
              </>
            )}
            {pending.command.kind === "growth" && (
              <p className="confirm-values">
                Lv.{pending.command.level} · {pending.command.job} · SP{" "}
                {pending.command.sp} · TP {pending.command.tp}
              </p>
            )}
            {(pending.command.kind === "rename-character" || pending.command.kind === "rename-adventure") && (
              <p className="confirm-values">{pending.command.expectedName} → {pending.command.newName}</p>
            )}
            {pending.command.kind === "currency" && (
              <dl className="detail-list">
                <div>
                  <dt>金币</dt>
                  <dd>{number(pending.command.gold)}</dd>
                </div>
                <div>
                  <dt>点券</dt>
                  <dd>{number(pending.command.points)}</dd>
                </div>
                <div>
                  <dt>代币券</dt>
                  <dd>{number(pending.command.tokens)}</dd>
                </div>
              </dl>
            )}
            {pending.command.kind === "delete-items" && (
              <ul className="confirmation-recipients">
                {state.items
                  .filter(
                    (i) =>
                      pending.command.kind === "delete-items" &&
                      pending.command.keys.includes(i.key),
                  )
                  .map((i) => (
                    <li key={i.key}>
                      {i.name}
                      <span>× {number(i.count)}</span>
                    </li>
                  ))}
              </ul>
            )}
          </Modal>
        )}
        {appearance && (
          <Modal
            title="外观设置"
            onClose={() => setAppearance(false)}
            footer={
              <button className="primary" onClick={() => setAppearance(false)}>
                完成
              </button>
            }
          >
            <div className="theme-choices">
              <button
                className={preferences.theme === "dark" ? "active" : ""}
                onClick={() =>
                  setPreferences({ ...preferences, theme: "dark" })
                }
              >
                <Moon size={22} />
                <strong>兰紫夜幕</strong>
                <span>深色 · 粉紫微光</span>
              </button>
              <button
                className={preferences.theme === "light" ? "active" : ""}
                onClick={() =>
                  setPreferences({ ...preferences, theme: "light" })
                }
              >
                <Sun size={22} />
                <strong>兰紫晨光</strong>
                <span>浅色 · 淡紫通透</span>
              </button>
            </div>
            <Field label={`面板不透明度 · ${preferences.opacity}%`}>
              <input
                aria-label="面板不透明度"
                type="range"
                min="50"
                max="95"
                value={preferences.opacity}
                onChange={(e) =>
                  setPreferences({
                    ...preferences,
                    opacity: Number(e.target.value),
                  })
                }
              />
            </Field>
            <Field label={`毛玻璃模糊 · ${preferences.blur}px`}>
              <input
                aria-label="毛玻璃模糊"
                type="range"
                min="0"
                max="32"
                value={preferences.blur}
                onChange={(e) =>
                  setPreferences({
                    ...preferences,
                    blur: Number(e.target.value),
                  })
                }
              />
            </Field>
            <label className="checkline">
              <CheckBox
                label="显示背景氛围"
                checked={preferences.background}
                onChange={() =>
                  setPreferences({
                    ...preferences,
                    background: !preferences.background,
                  })
                }
              />
              显示背景氛围
            </label>
            <label className="checkline">
              <CheckBox
                label="紧凑列表"
                checked={preferences.compact}
                onChange={() =>
                  setPreferences({
                    ...preferences,
                    compact: !preferences.compact,
                  })
                }
              />
              紧凑列表
            </label>
          </Modal>
        )}
      </div>
    </LiveContext.Provider>
  );
}
