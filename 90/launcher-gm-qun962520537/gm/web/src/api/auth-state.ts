// 访问 Token 的浏览器侧状态管理。
//
// 当前后端的登录凭据是 HttpOnly 会话 Cookie（dfo_gm_session），前端**不**把
// Token 写进 localStorage/sessionStorage。但历史版本/旧面板可能留下 Token 或
// “记住连接”标记，而且换 Token 后其它标签页还会拿着旧会话继续请求。这里集中
// 处理这两件事：
//
//   1. clearStoredCredentials()：清掉所有已知的历史 Token/记住标记键；
//   2. notifyAuthCleared()/onAuthCleared()：用 BroadcastChannel（并以
//      storage 事件兜底）通知所有标签页“旧凭据已作废”，让它们立刻回到登录
//      面板，停止用旧凭据重试。
//
// 注意：这里只清理凭据类键，界面偏好（主题、玻璃外观）与业务草稿不受影响。

export const AUTH_CHANNEL_NAME = "moke-gm-open90-auth-v1";

// storage 事件兜底用的标记键：BroadcastChannel 不可用时也能跨标签页通知。
const AUTH_MARKER_KEY = "moke-gm-open90-auth-cleared-v1";

// 历史版本/旧面板可能使用过的 Token 与“记住连接”键。宁可多清几个，
// 也不让失效的旧 Token 在任何一份本地缓存里继续存活。
const LEGACY_CREDENTIAL_KEYS = [
  "dfo_gm_session",
  "gm-token",
  "gm_token",
  "gmToken",
  "gm-access-token",
  "gm.access.token",
  "gm-password",
  "gmPassword",
  "gm-remember",
  "access-token",
  "access_token",
  "accessToken",
  "dfo-gm-token",
  "dfoGmToken",
  "dfogm_token",
  "moke-gm-open90-token",
  "moke-gm-open90.access-token",
  "moke-gm-open90-remember",
  "moke-token",
  "moke.access-token",
  "moke-remember",
  "remember-token",
  "remembered-token",
  "gm-remember-token",
  "gm-remembered-session",
];

export type AuthClearReason =
  | "login-failed"
  | "rate-limited"
  | "rotated"
  | "unauthorized";

function storageAvailable(kind: "localStorage" | "sessionStorage"): Storage | null {
  try {
    return typeof window === "undefined" ? null : window[kind];
  } catch {
    // 隐私模式/被策略禁用时访问会抛异常。
    return null;
  }
}

/**
 * 清掉所有已知的本地 Token/记住标记，返回真正被删除的键。
 * 幂等：失败（无权限、配额）时静默忽略，绝不因为清理失败而卡住登录。
 */
export function clearStoredCredentials(): string[] {
  const removed: string[] = [];
  for (const kind of ["localStorage", "sessionStorage"] as const) {
    const storage = storageAvailable(kind);
    if (!storage) continue;
    for (const key of [...LEGACY_CREDENTIAL_KEYS, AUTH_MARKER_KEY]) {
      try {
        if (storage.getItem(key) !== null) {
          storage.removeItem(key);
          removed.push(`${kind}:${key}`);
        }
      } catch {
        // 单键失败不影响其余清理。
      }
    }
  }
  return removed;
}

let channel: BroadcastChannel | null | undefined;
function authChannel(): BroadcastChannel | null {
  if (channel !== undefined) return channel;
  try {
    channel =
      typeof window !== "undefined" && typeof BroadcastChannel !== "undefined"
        ? new BroadcastChannel(AUTH_CHANNEL_NAME)
        : null;
  } catch {
    channel = null;
  }
  return channel;
}

/**
 * 通知所有标签页（含本页之外的同源窗口）旧凭据已作废。
 * 本页不会收到自己的广播；本页的清理由调用方显式完成。
 */
export function notifyAuthCleared(reason: AuthClearReason): void {
  const payload = { type: "auth-cleared", reason, at: Date.now() };
  try {
    authChannel()?.postMessage(payload);
  } catch {
    // 通道关闭等异常交给 storage 兜底。
  }
  const storage = storageAvailable("localStorage");
  try {
    storage?.setItem(AUTH_MARKER_KEY, JSON.stringify(payload));
  } catch {
    // 标记写不进去时至少 BroadcastChannel 已经尝试过。
  }
}

/**
 * 订阅其它标签页的“凭据已清理”通知，返回取消订阅函数。
 * 监听 storage 事件作为 BroadcastChannel 的兜底；同一原因不会重复触发。
 */
export function onAuthCleared(handler: (reason: string) => void): () => void {
  // BroadcastChannel 与 storage 兜底可能同时送达同一条通知，按 (reason, at) 去重。
  let lastSignature = "";
  const fire = (reason: string, at: number) => {
    const signature = `${reason}:${at}`;
    if (signature === lastSignature) return;
    lastSignature = signature;
    handler(reason);
  };
  const onMessage = (event: MessageEvent) => {
    const data = event.data as { type?: string; reason?: string; at?: number } | undefined;
    if (data?.type === "auth-cleared") fire(String(data.reason || "unauthorized"), Number(data.at) || 0);
  };
  const onStorage = (event: StorageEvent) => {
    if (event.key !== AUTH_MARKER_KEY || !event.newValue) return;
    try {
      const data = JSON.parse(event.newValue) as { type?: string; reason?: string; at?: number };
      if (data.type !== "auth-cleared") return;
      // 从另一个标签页删掉标记，避免它长期留在“凭据类”存储里。
      event.storageArea?.removeItem(AUTH_MARKER_KEY);
      fire(String(data.reason || "unauthorized"), Number(data.at) || 0);
    } catch {
      // 忽略无法解析的标记。
    }
  };
  const broadcast = authChannel();
  broadcast?.addEventListener("message", onMessage);
  if (typeof window !== "undefined") window.addEventListener("storage", onStorage);
  return () => {
    broadcast?.removeEventListener("message", onMessage);
    if (typeof window !== "undefined") window.removeEventListener("storage", onStorage);
  };
}
