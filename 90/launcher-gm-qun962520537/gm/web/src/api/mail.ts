import type { ConsoleAPI } from "./console";
import type { Command, Selection } from "../domain";
import type { DTO, Pending, Step } from "./model";
import { ApiError, segment } from "./http";
import { itemExpirationLabel } from "../item-expiration";
import { amplifyStatLabel, canAmplifyAttachment, canEnhanceAttachment, canForgeAttachment } from "../item-picker";

// Stop starting work after an error, but drain already-started requests before
// returning. Results keep attachment order regardless of response order.
export async function mapMailBatch<T, R>(rows: T[], run: (row: T, index: number) => Promise<R>): Promise<R[]> {
  const out = new Array<R>(rows.length);
  let cursor = 0, failed = false, error: unknown;
  await Promise.all(Array.from({ length: Math.min(4, rows.length) }, async () => {
    while (!failed && cursor < rows.length) {
      const index = cursor++;
      try { out[index] = await run(rows[index], index); }
      catch (e) { failed = true; error ??= e; }
    }
  }));
  if (failed) throw error;
  return out;
}

export async function prepareMail(api: ConsoleAPI, command: Extract<Command, {kind: "mail"}>, selection: Selection, p: Pending) {
  if (!command.title.trim()) throw new Error("请填写邮件标题");
  for (const a of command.items) {
    if (!/^[1-9][0-9]*$/.test(a.id) || !Number.isSafeInteger(a.count) || a.count < 1 || a.count > 2147483647)
      throw new Error("请核对物品 ID 与数量");
    if (canEnhanceAttachment(a) && a.enhance !== undefined && !Number.isNaN(a.enhance)) {
      if (!Number.isInteger(a.enhance) || a.enhance < 0 || a.enhance > 31)
        throw new Error("强化等级须为 0–31 的整数");
    }
    if (canForgeAttachment(a) && a.forge !== undefined && !Number.isNaN(a.forge)) {
      if (!Number.isInteger(a.forge) || a.forge < 0 || a.forge > 8)
        throw new Error("锻造等级须为 0–8 的整数");
    }
    const amplify = canAmplifyAttachment(a) ? a.amplify ?? 0 : 0;
    if (amplify !== 0 && (!Number.isInteger(amplify) || amplify < 1 || amplify > 4))
      throw new Error("增幅属性须为 力量 / 智力 / 体力 / 精神 之一");
    const amplifyLevel = amplify ? a.amplifyLevel ?? 0 : 0;
    if (amplify && (!Number.isInteger(amplifyLevel) || amplifyLevel < 0 || amplifyLevel > 31))
      throw new Error("增幅等级须为 0–31 的整数");
    // 强化与增幅共用同一个 +N 等级槽（客户端按红字类型显示「增幅 +N」或「强化 +N」），
    // 原版规则下不能同时设置，这里明确拒绝而不是让服务端静默写两组值。
    if (amplify && canEnhanceAttachment(a) && a.enhance > 0)
      throw new Error("同一件装备不能同时设置强化与增幅，请二选一");
  }
  const recipients = await api.resolveSelection(selection);
  if (!recipients.length) throw new Error("请先选择收件人");
  const targets = recipients.map(c => ({ accountId: c.accountId, characterId: c.id }));
  const owners = new Map(recipients.map(c => [c.id, c.accountId]));
  p.target = `${recipients.length} 个收件角色`;
  // All previews validate the item and its options on the server. One fresh
  // generation is sufficient for the whole batch; no per-item options lookup.
  const options: DTO = command.items.length
    ? (await api.http.get(`/api/v1/items/${segment(command.items[0].id)}/grant-options`)).data : {};
  const attachments = command.items.length ? command.items : [null];
  const prepared = await mapMailBatch(attachments, async (a, i) => {
    const reward: DTO = { title: command.title, body: command.body, gold: i === 0 ? command.gold : 0, recipients: targets };
    // 增幅：红字类型 + 增幅等级。等级走服务端的 reinforce option —— 它写的就是
    // 物品实例的同一个 +N 等级槽（0x77 行 0x0A / Extra ext_data0），客户端在
    // 红字类型非 0 时按「增幅 +N」渲染；红字数值由服务端按 PVF 稀有度初值算出。
    const amplifyType = a && canAmplifyAttachment(a) && Number.isInteger(a.amplify) && (a.amplify as number) >= 1 && (a.amplify as number) <= 4
      ? (a.amplify as number) : 0;
    const amplifyLevel = amplifyType && Number.isInteger(a?.amplifyLevel) ? Math.max(0, Math.min(31, a!.amplifyLevel as number)) : 0;
    const reinforce = amplifyType
      ? amplifyLevel
      : a && canEnhanceAttachment(a) && a.enhance !== undefined && !Number.isNaN(a.enhance) ? a.enhance : 0;
    const forgingLevel = a && canForgeAttachment(a) && a.forge !== undefined && !Number.isNaN(a.forge) ? a.forge : 0;
    if (a) Object.assign(reward, { itemId: a.id, count: a.count, pvfChecksum: options.pvfChecksum,
      options: { reinforce, amplifyType, forgingLevel, expireDays: 0, equipmentQuality: "default" } });
    const job = await api.http.post("/api/v1/mail/preview", reward, `${p.id}-preview-${i}`);
    const { data } = await api.http.get(`/api/v1/tasks/${job.id}/confirmation`);
    const names = (data.recipients || []).map((v: DTO) => ({ id: v.characterId, name: v.name, accountId: v.accountId }));
    if (names.length !== recipients.length || new Set(names.map((v: DTO) => v.id)).size !== recipients.length ||
      names.some((v: DTO) => owners.get(v.id) !== v.accountId)) throw new Error("收件名单已变更，请重新选择");
    let expiry = a?.expiration;
    const actual = job.reward?.attachments?.[0];
    if (a && actual && Object.hasOwn(actual, "expiresAt")) {
      const timestamp = actual.expiresAt ? Date.parse(actual.expiresAt) / 1000 : 0;
      if (Number.isFinite(timestamp)) expiry = { known: true, absoluteExpireTime: timestamp, usablePeriodDays: 0 };
    } else if (i === 0 && options.expiration) expiry = { known: true, absoluteExpireTime: options.expiration.defaultExpireTime || 0, usablePeriodDays: options.expiration.usablePeriodDays || 0 };
    const parts: string[] = [];
    if (amplifyType) parts.push(`增幅${amplifyStatLabel(amplifyType)}${amplifyLevel > 0 ? ` +${amplifyLevel}` : ""}`);
    else if (reinforce > 0) parts.push(`+${reinforce}`);
    if (forgingLevel > 0) parts.push(`锻造 ${forgingLevel}`);
    const upgradeSuffix = parts.length ? " · " + parts.join(" · ") : "";
    const step: Step = { id: `${p.id}-${i}`, label: `邮件 ${i + 1} / ${attachments.length}${a ? ` · ${a.name}（ID ${a.id}）× ${a.count}${upgradeSuffix} · ${itemExpirationLabel(expiry)}` : ""}`,
      path: `/api/v1/tasks/${job.id}/run`, body: { revision: job.revision, confirm: true, retry: false }, kind: "task", result: job };
    return { step, names };
  });
  p.steps.push(...prepared.map(v => v.step));
  p.recipients = prepared[0].names;
  p.summary = `${command.title}；每人金币 ${command.gold.toLocaleString()}；${attachments.length} 封邮件${attachments.length > 1 ? "（每种附件一封，金币仅随第一封）" : ""}`;
}

export async function scheduleMail(api: ConsoleAPI, step: Step) {
  const taskPath = step.path.replace(/\/(run|schedule)$/, "");
  // Persist intent first. Reloads and lost replies always reuse this task ID.
  if (step.attempted) {
    const task = (await api.http.get(taskPath)).data;
    if (task.schedule === "active" || task.schedule === "completed" || (task.pending === 0 && (!step.body.retry || task.failed === 0))) {
      step.result = task;
      return;
    }
    step.body.revision = task.revision;
  }
  step.attempted = true;
  api.persistPending();
  try { step.result = await api.http.post(taskPath + "/schedule", step.body, step.id); }
  catch (e) {
    if (!(e instanceof ApiError && e.status === 409)) throw e;
    const task = (await api.http.get(taskPath)).data;
    if (task.schedule !== "active" && task.schedule !== "completed") throw e;
    step.result = task;
  }
}
