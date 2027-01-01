import { useState } from "react";
import { Coins, Plus, Trash2 } from "lucide-react";
import { useHotConfig, type Revision } from "../api/hot-update";
import { Field, Tabs } from "../ui";
import { HotEditor, inRange, Numeric } from "./HotEditor";

const raids = [
  { id: "anton", label: "安图恩", max: 20 },
  { id: "luke", label: "卢克", max: 8 },
  { id: "fiendwar", label: "超时空之战", max: 8 },
] as const;
const pools = [
  { id: "teamReward1", label: "一阶段小队翻牌" },
  { id: "raidReward1", label: "一阶段团本翻牌" },
  { id: "teamReward2", label: "二阶段小队翻牌" },
  { id: "raidReward2", label: "二阶段团本翻牌" },
  { id: "appendReward", label: "金牌追加" },
] as const;
type RaidId = typeof raids[number]["id"];
type PoolId = typeof pools[number]["id"];
type Row = { itemId: number; count: number; weight: number; kind?: number };
type Raid = Record<PoolId, Row[]> & {
  memberMin: number;
  rewardDay: number;
  rewardWeek: number;
  openTime: string;
  openDay: number[];
  needTime: [number, number, number];
};
type Config = Revision & { version: number; raids: Record<RaidId, Raid> };
const days = ["周一", "周二", "周三", "周四", "周五", "周六", "周日"];
const total = 100_000;
const maxRows = 100;
const maxItem = 2147483647;
const maxCount = 32767;
const visiblePools = (id: RaidId) => pools.filter(p => id !== "fiendwar" || !p.id.endsWith("2"));

function unpack(config: Config) {
  const copy = structuredClone(config);
  for (const { id, label } of raids) {
    const raid = copy.raids?.[id];
    if (!raid || !Array.isArray(raid.needTime) || !Array.isArray(raid.openDay) || typeof raid.openTime !== "string")
      throw new Error(label + "配置不完整，请重新读取。");
    if (id === "fiendwar") raid.needTime = [raid.needTime[0], 0, 0];
    for (const p of pools) {
      const rows = raid[p.id] ?? [];
      if (!Array.isArray(rows)) throw new Error(label + p.label + "数据格式不正确。");
      raid[p.id] = rows.map(({ itemId, count, weight, kind }) => p.id === "appendReward"
        ? { itemId, count, weight }
        : { itemId, count, weight, kind: kind ?? 0 });
    }
  }
  return copy;
}
function weights(rows: Row[]) {
  const used = rows.reduce((n, r) => n + (r.weight > 0 ? r.weight : 0), 0);
  const auto = rows.filter(r => r.weight === -1).length;
  return { used, auto, left: total - used };
}
function poolProblem(rows: Row[], append: boolean) {
  if (!rows.length) return "";
  if (rows.length > maxRows) return "每个奖池最多填写 100 行。";
  for (const [index, row] of rows.entries()) {
    const line = `第 ${index + 1} 行`;
    if (!inRange(row.itemId, 1, maxItem)) return line + "道具 ID 应为 1 到 2147483647 的整数。";
    if (!inRange(row.count, 1, maxCount)) return line + "数量应为 1 到 32767 的整数。";
    if (row.weight !== -1 && !inRange(row.weight, 1, total)) return line + "权重应为 1 到 100000 的整数，自动补足请填 -1。";
    if (!append && row.kind !== 0 && row.kind !== 1) return line + "请选择普通牌或金牌。";
  }
  const { auto, left } = weights(rows);
  if (auto > 1) return "每个奖池仅允许一行权重为 -1。";
  if (auto && left <= 0) return "权重为 -1 的行需要正数剩余权重。";
  if (!auto && left !== 0) return "权重合计需为 100000，或将一行设为 -1 自动补足。";
  return "";
}
function validate(config: Config) {
  for (const { id, label, max } of raids) {
    const raid = config.raids[id];
    if (!inRange(raid.memberMin, 1, max)) return label + `最少开团人数应为 1 到 ${max} 的整数。`;
    if (![raid.rewardDay, raid.rewardWeek].every(n => inRange(n, 0, 9999)))
      return label + "每日和每周翻牌次数应为 0 到 9999 的整数。";
    if (!raid.openDay.length || raid.openDay.some(n => !inRange(n, 1, 7))) return label + "至少选择一个开放日。";
    const [start, end] = raid.openTime.split("-");
    const clock = /^(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9]$/;
    if (!clock.test(start) || !clock.test(end) || start >= end) return label + "请在同一天内设置开放时间，开始时间要早于结束时间。";
    if (raid.needTime.length !== 3 || !raid.needTime.every((n, i) =>
      id === "fiendwar" && i > 0 ? n === 0 : inRange(n, 1, 86400)))
      return label + "各有效阶段的时长应为 1 到 86400 秒。";
    for (const p of visiblePools(id)) {
      const issue = poolProblem(raid[p.id], p.id === "appendReward");
      if (issue) return label + " · " + p.label + " · " + issue;
    }
  }
  return "";
}

function PrizeTable({ rows, append, onChange }: { rows: Row[]; append: boolean; onChange: (next: Row[]) => void }) {
  const { used, auto, left } = weights(rows);
  function patch(index: number, value: Partial<Row>) {
    onChange(rows.map((row, i) => i === index ? { ...row, ...value } : row));
  }
  function add() {
    if (rows.length >= maxRows) return;
    const row: Row = { itemId: Number.NaN, count: 1, weight: auto ? 1 : -1 };
    if (!append) row.kind = 0;
    onChange([...rows, row]);
  }
  const issue = poolProblem(rows, append);
  return <div className="hot-stack">
    <div className="hot-summary">
      <span>{rows.length} / {maxRows} 行</span>
      {rows.length > 0 && <span>已指定 {used} / {total}{auto === 1 && left > 0 ? ` · 自动补足 ${left}` : ""}</span>}
      <button type="button" className="secondary" disabled={rows.length >= maxRows} onClick={add}><Plus size={15}/>添加道具</button>
    </div>
    {rows.length ? <div className="hot-table"><table>
      <thead><tr><th>道具 ID</th><th>数量</th><th>权重</th>{!append && <th>牌型</th>}<th>实际占比</th><th>操作</th></tr></thead>
      <tbody>{rows.map((row, i) => {
        const effective = row.weight === -1 ? left : row.weight;
        return <tr key={i}>
          <td><input type="number" aria-label={`第 ${i + 1} 行道具 ID`} min={1} max={maxItem} required value={Number.isFinite(row.itemId) ? row.itemId : ""}
            placeholder="填写道具 ID" onChange={e => patch(i, { itemId: e.target.valueAsNumber })}/></td>
          <td><input type="number" aria-label={`第 ${i + 1} 行数量`} min={1} max={maxCount} required value={Number.isFinite(row.count) ? row.count : ""}
            onChange={e => patch(i, { count: e.target.valueAsNumber })}/></td>
          <td><input type="number" aria-label={`第 ${i + 1} 行权重`} min={-1} max={total} required value={Number.isFinite(row.weight) ? row.weight : ""}
            onChange={e => patch(i, { weight: e.target.valueAsNumber })}/></td>
          {!append && <td><select aria-label={`第 ${i + 1} 行牌型`} value={row.kind} onChange={e => patch(i, { kind: Number(e.target.value) })}>
            <option value={0}>普通牌</option><option value={1}>金牌</option>
          </select></td>}
          <td>{issue ? "—" : (100 * effective / total).toFixed(3) + "%"}</td>
          <td><button type="button" className="icon-button" aria-label={`删除第 ${i + 1} 行`}
            onClick={() => onChange(rows.filter((_, idx) => idx !== i))}><Trash2 size={16}/></button></td>
        </tr>;
      })}</tbody>
    </table></div> : <p className="muted">当前使用该团本的默认奖池。添加道具后可自定义奖池，清空后恢复默认。</p>}
    <p className="muted">每个奖池的总权重为 100000。可将一行权重设为 -1，自动补足剩余权重。自定义数量按填写值发放。金牌和追加奖励在同次翻牌结算。</p>
  </div>;
}

export function RaidRewardPage() {
  const editor = useHotConfig<Config>("/api/v1/hot-update/raid-config", unpack, validate);
  const [id, setId] = useState<RaidId>("anton");
  const [poolId, setPoolId] = useState<PoolId>("teamReward1");
  const config = editor.draft;
  const raid = config?.raids[id];
  const meta = raids.find(row => row.id === id)!;
  const visible = visiblePools(id);
  const [start, end] = (raid?.openTime ?? "-").split("-");
  function patch(next: Partial<Raid>) {
    if (config && raid) editor.change({ ...config, raids: { ...config.raids, [id]: { ...raid, ...next } } });
  }
  function setTime(edge: "start" | "end", input: string) {
    const time = input.length === 5 ? input + ":00" : input;
    patch({ openTime: edge === "start" ? time + "-" + end : start + "-" + time });
  }
  function toggle(n: number) {
    if (!raid) return;
    patch({ openDay: raid.openDay.includes(n) ? raid.openDay.filter(day => day !== n) : [...raid.openDay, n].sort((a, b) => a - b) });
  }
  return <HotEditor title={<><Coins size={18}/>团本配置</>} editor={editor}>
    {raid && <>
      <section className="glass content-panel hot-stack">
        <Tabs<RaidId> label="选择团本" items={[...raids]} value={id} onChange={next => { setId(next); setPoolId("teamReward1"); }}/>
        <h2>{meta.label} · 开团和翻牌</h2>
        <div className="hot-grid">
          <Numeric label="最少开团人数" min={1} max={meta.max} value={raid.memberMin} onChange={memberMin => patch({memberMin})}/>
          <Numeric label="每日翻牌次数" max={9999} value={raid.rewardDay} onChange={rewardDay => patch({rewardDay})}/>
          <Numeric label="每周翻牌次数" max={9999} value={raid.rewardWeek} onChange={rewardWeek => patch({rewardWeek})}/>
        </div>
        <p className="muted">每个角色在同一次团本内的翻牌只计一次。填 0 表示没有可用次数，达到上限会在开团前提示。原有入场限制仍然有效。</p>
        <h3>开放时间</h3>
        <div className="hot-grid">
          <Field label="每天开始"><input type="time" value={start} step={1} onChange={e => setTime("start", e.target.value)}/></Field>
          <Field label="每天结束"><input type="time" value={end} step={1} onChange={e => setTime("end", e.target.value)}/></Field>
        </div>
        <div className="hot-actions hot-days" role="group" aria-label="每周开放日">
          {days.map((day, i) => <label key={day} className="checkline">
            <input className="checkbox" type="checkbox" checked={raid.openDay.includes(i + 1)} onChange={() => toggle(i + 1)}/>{day}
          </label>)}
        </div>
        <h3>阶段时间</h3>
        <div className="hot-grid">
          {(id === "fiendwar" ? ["一阶段"] : ["一阶段", "中场休息", "二阶段"]).map((name, i) =>
            <Numeric key={name} label={name + "（秒）"} min={1} max={86400} value={raid.needTime[i]}
              onChange={value => { const times: Raid["needTime"] = [...raid.needTime]; times[i] = value; patch({needTime: times}); }}/>) }
        </div>
      </section>
      <section className="glass content-panel hot-stack">
        <h2>{meta.label} · 翻牌奖励</h2>
        <Tabs<PoolId> label="选择奖池" items={visible} value={poolId} onChange={setPoolId}/>
        <PrizeTable key={id + poolId} rows={raid[poolId]} append={poolId === "appendReward"} onChange={rows => patch({[poolId]: rows})}/>
      </section>
      <p className="muted">不同团本分别配置。切换团本保留当前页草稿，保存时同时提交三个团本。</p>
    </>}
  </HotEditor>;
}
