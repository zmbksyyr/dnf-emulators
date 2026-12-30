import { useCallback, useEffect, useRef, useState } from "react";
import { useLive } from "./context";
import { ApiError } from "./http";

type Path = "/api/v1/hot-update/abyss-drop" | "/api/v1/hot-update/raid-config";
export type Revision = { updatedAt?: string; updatedBy?: string };
type Snapshot<T> = { revision: string; config: T };

// 版本号由服务端签发。读取和保存使用同一份数据结构，成功后以回执为准。
export function useHotConfig<T extends Revision>(
  path: Path, unpack: (config: T) => T, problem: (config: T) => string,
) {
  const api = useLive();
  const [saved, setSaved] = useState<Snapshot<T> | null>(null);
  const [draft, setDraft] = useState<T | null>(null);
  const [reading, setReading] = useState(true);
  const [writing, setWriting] = useState(false);
  const [conflict, setConflict] = useState(false);
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const read = useRef<AbortController | null>(null);
  const pending = useRef<{ key: string; body: string } | null>(null);
  const saving = useRef(false);
  const active = useRef(false);
  const dirty = !!draft && JSON.stringify(draft) !== JSON.stringify(saved?.config);
  const invalid = draft ? problem(draft) : "";

  const accept = useCallback((snapshot: Snapshot<T>) => {
    if (!snapshot?.config || typeof snapshot.revision !== "string" || !snapshot.revision)
      throw new Error("服务端未返回完整配置和版本，请重新读取。");
    const config = unpack(snapshot.config);
    setSaved({ revision: snapshot.revision, config });
    setDraft(config);
    setConflict(false);
    pending.current = null;
  }, [unpack]);

  const fail = useCallback((e: unknown) => {
    if (e instanceof ApiError && e.status === 401) {
      api?.error(e);
      return;
    }
    if (e instanceof ApiError && (e.status === 409 || e.status === 412)) {
      setConflict(true);
      setError("这份配置已在其他地方更新。请保留需要的改动，重新读取后再编辑。");
      return;
    }
    setError((e as Error)?.message || "请求未完成，请重新读取配置。");
  }, [api]);

  const reload = useCallback(async () => {
    if (!api || saving.current) return;
    read.current?.abort();
    const current = new AbortController();
    read.current = current;
    setReading(true);
    setError("");
    setMessage("");
    try {
      const response = await api.http.fresh<Snapshot<T>>(path, current.signal);
      if (!current.signal.aborted) accept(response.data);
    } catch (e) {
      if (!current.signal.aborted && (e as Error).name !== "AbortError") fail(e);
    } finally {
      if (read.current === current && !current.signal.aborted) setReading(false);
    }
  }, [api, path, accept, fail]);

  useEffect(() => {
    active.current = true;
    void reload();
    return () => { active.current = false; read.current?.abort(); };
  }, [reload]);

  function change(next: T) {
    if (saving.current || reading) return;
    setDraft(next);
    setMessage("");
    if (!conflict) setError("");
  }

  async function save() {
    if (!api || !saved || !draft || !dirty || invalid || reading || saving.current || conflict) return;
    // 操作时间和操作者来自服务端，不能由客户端指定。
    const { updatedAt: _time, updatedBy: _actor, ...config } = draft;
    const payload = { revision: saved.revision, config };
    const body = JSON.stringify(payload);
    if (pending.current?.body !== body) pending.current = { key: crypto.randomUUID(), body };
    saving.current = true;
    setWriting(true);
    setMessage("");
    setError("");
    try {
      const reply = await api.http.post<Snapshot<T>>(path, payload, pending.current.key);
      if (active.current) {
        accept(reply);
        setMessage("配置已保存");
      }
    } catch (e) {
      if (active.current) fail(e);
    } finally {
      saving.current = false;
      if (active.current) setWriting(false);
    }
  }
  return { draft, saved, reading, writing, conflict, dirty, invalid, message, error, change, reload, save };
}
