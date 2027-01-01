import { useState } from "react";
import { Plus, Trash2, Zap } from "lucide-react";
import { useHotConfig, type Revision } from "../api/hot-update";
import { Field } from "../ui";
import { HotEditor, inRange, Numeric } from "./HotEditor";

type Pool = {
  epicPoolEnabled: boolean;
  epicTotalChancePpm: number;
  epicCountWeights: Record<string, number>;
};
type Abyss = Pool & Revision & {
  enabled: boolean;
  multiplier: number;
  epicMultiplier: number;
  chanceMultiplier: number;
  epicOnly: boolean;
  epicRoadMultiplier: number;
  fragmentAmounts: Record<string, number>;
  perDungeon: Record<string, Pool>;
};
const counts = [1, 2, 3, 4];
const difficulties = [0, 1, 2, 3, 4];
const names: Record<string, string> = { "6065": "欲望之森中心区", "7539": "时空裂缝" };
const ppm = 1_000_000;
const validId = (id: string) => /^[1-9]\d*$/.test(id) && inRange(Number(id), 1, 2 ** 40);

function pool(value: Pool): Pool {
  const weights = value.epicCountWeights;
  return {
    epicPoolEnabled: value.epicPoolEnabled ?? false,
    epicTotalChancePpm: value.epicTotalChancePpm ?? 400000,
    epicCountWeights: weights && Object.keys(weights).length
      ? Object.fromEntries(counts.map(n => [n, weights[n] ?? 0]))
      : { 1: 500000, 2: 300000, 3: 150000, 4: 100000 },
  };
}
function unpack(c: Abyss): Abyss {
  return {
    updatedAt: c.updatedAt, updatedBy: c.updatedBy,
    enabled: c.enabled ?? false, epicOnly: c.epicOnly ?? false,
    multiplier: c.multiplier ?? 1, epicMultiplier: c.epicMultiplier ?? 1,
    chanceMultiplier: c.chanceMultiplier ?? 1, epicRoadMultiplier: c.epicRoadMultiplier ?? 1,
    fragmentAmounts: { ...c.fragmentAmounts },
    ...pool(c),
    perDungeon: Object.fromEntries(Object.entries(c.perDungeon ?? {}).map(([id, p]) => [id, pool(p)])),
  };
}
function validatePool(p: Pool, title: string) {
  if (!inRange(p.epicTotalChancePpm, 0, ppm)) return title + "的总概率应为 0 到 1000000 的整数。";
  const values = counts.map(n => p.epicCountWeights[n]);
  if (values.some(n => !inRange(n, 0, ppm))) return title + "的每档权重应为 0 到 1000000 的整数。";
  if (values.every(n => !n)) return title + "至少需要一档正权重。";
  return "";
}
function validate(c: Abyss) {
  if ([c.multiplier, c.epicMultiplier, c.chanceMultiplier].some(v => !Number.isFinite(v) || v < 0 || v > 20))
    return "三项掉落倍率应在 0 到 20 之间。";
  if (!inRange(c.epicRoadMultiplier, 1, 10)) return "史诗之路判定次数应为 1 到 10 的整数。";
  for (const [key, value] of Object.entries(c.fragmentAmounts))
    if (!/^[0-4]$/.test(key) || !inRange(value, 0, 50)) return "难度 0 到 4 的碎片数量应为 0 到 50 的整数，留空表示沿用原值。";
  const issue = validatePool(c, "全局史诗件数池");
  if (issue) return issue;
  if (Object.keys(c.perDungeon).length > 512) return "副本独立配置最多可保存 512 项。";
  for (const [id, p] of Object.entries(c.perDungeon)) {
    if (!validId(id)) return "副本 ID 应为 1 到 1099511627776 的整数。";
    const error = validatePool(p, "副本 " + id);
    if (error) return error;
  }
  return "";
}

function PoolEditor({ value, onChange, local = false }: {
  value: Pool; onChange: (p: Pool) => void; local?: boolean;
}) {
  const total = counts.reduce((sum, n) => sum + value.epicCountWeights[n], 0);
  const chance = value.epicTotalChancePpm;
  return <div className="hot-stack">
    <label className="checkline">
      <input type="checkbox" className="checkbox" checked={value.epicPoolEnabled}
        onChange={e => onChange({ ...value, epicPoolEnabled: e.target.checked })} />
      启用{local ? "此副本的" : "全局"}史诗件数池
    </label>
    <div className="hot-grid hot-pool">
      <Numeric label="总概率（百万分比）" max={ppm} value={chance}
        hint={inRange(chance, 0, ppm) ? `出史诗概率 ${Number((chance / 10000).toFixed(4))}%` : "请输入整数"}
        onChange={v => onChange({ ...value, epicTotalChancePpm: v })}/>
      {counts.map(n => {
        const weight = value.epicCountWeights[n];
        return <Numeric key={n} label={n + " 件权重"} max={ppm} value={weight}
          hint={total > 0 && weight >= 0 ? `命中后占 ${(weight * 100 / total).toFixed(2)}%` : "—"}
          onChange={v => onChange({ ...value, epicCountWeights: { ...value.epicCountWeights, [n]: v } })}/>;
      })}
    </div>
  </div>;
}

export function AbyssDropPage() {
  const editor = useHotConfig<Abyss>("/api/v1/hot-update/abyss-drop", unpack, validate);
  const [input, setInput] = useState("");
  const [selected, setSelected] = useState("");
  const c = editor.draft;
  const ids = Object.keys(c?.perDungeon ?? {}).sort((a, b) => Number(a) - Number(b));
  const current = ids.includes(selected) ? selected : ids[0];
  const id = input.trim();
  const addable = validId(id) && !ids.includes(id) && ids.length < 512;
  function patch(next: Partial<Abyss>) { if (c) editor.change({ ...c, ...next }); }
  function add() {
    if (!c || !addable) return;
    patch({ perDungeon: { ...c.perDungeon, [id]: pool(c) } });
    setSelected(id);
    setInput("");
  }
  function remove() {
    if (!c || !current) return;
    const next = { ...c.perDungeon };
    delete next[current];
    patch({ perDungeon: next });
    setSelected("");
  }
  return <HotEditor title={<><Zap size={18}/>深渊掉落</>} editor={editor}>
    {c && <>
      <section className="glass content-panel hot-stack">
        <div className="panel-heading">
          <h2>掉落倍率</h2>
          <label className="checkline"><input type="checkbox" className="checkbox" checked={c.enabled}
            onChange={e => patch({ enabled: e.target.checked })}/>启用倍率配置</label>
        </div>
        <div className="hot-grid">
          <Numeric label="全局倍率" value={c.multiplier} max={20} step="any" hint="判定次数和碎片数量"
            onChange={v => patch({ multiplier: v })}/>
          <Numeric label="史诗倍率" value={c.epicMultiplier} max={20} step="any" hint="调整史诗档相对概率"
            onChange={v => patch({ epicMultiplier: v })}/>
          <Numeric label="命中率倍率" value={c.chanceMultiplier} max={20} step="any" hint="已达 100% 时不再增加"
            onChange={v => patch({ chanceMultiplier: v })}/>
          <Numeric label="史诗之路判定次数" value={c.epicRoadMultiplier} min={1} max={10}
            hint="仅作用于史诗之路" onChange={v => patch({ epicRoadMultiplier: v })}/>
        </div>
        <label className="checkline"><input type="checkbox" className="checkbox" checked={c.epicOnly}
          onChange={e => patch({ epicOnly: e.target.checked })}/>装备只掉落史诗</label>
        <p className="muted">三个倍率填 0 时按 1 倍处理。配置对全服生效，保存后从下一次深渊结算开始使用。</p>
        <h3>保底碎片</h3>
        <div className="hot-grid hot-pool">
          {difficulties.map(n => <Field key={n} label={"难度 " + n}>
            <input type="number" inputMode="numeric" min={0} max={50} step={1} placeholder="沿用默认"
              value={c.fragmentAmounts[n] ?? ""} onChange={e => {
                const next = { ...c.fragmentAmounts };
                if (e.target.value === "") delete next[n]; else next[n] = e.target.valueAsNumber;
                patch({ fragmentAmounts: next });
              }}/>
          </Field>)}
        </div>
        <p className="muted">每个难度可填 0 到 50。清空输入框后，该难度沿用默认碎片数。</p>
      </section>
      <section className="glass content-panel hot-stack">
        <h2>全局史诗件数池</h2>
        <p className="muted">每个房间先按总概率判定是否掉落史诗。命中后按四档相对权重抽取件数。</p>
        <PoolEditor value={pool(c)} onChange={patch}/>
      </section>
      <section className="glass content-panel hot-stack">
        <h2>副本独立配置</h2>
        <p className="muted">新建时复制当前全局件数池。副本有独立配置时优先使用此处设置，删除后恢复全局配置。</p>
        <div className="hot-actions">
          {ids.length > 0 && <select aria-label="选择副本" value={current} onChange={e => setSelected(e.target.value)}>
            {ids.map(key => <option key={key} value={key}>{key} {names[key] || ""}</option>)}
          </select>}
          <input aria-label="新副本 ID" inputMode="numeric" placeholder="副本 ID，例如 6065 或 7539" value={input}
            onChange={e => setInput(e.target.value)}/>
          <button type="button" className="secondary" disabled={!addable} onClick={add}><Plus size={15}/>添加副本</button>
          {current && <button className="secondary" type="button" onClick={remove}><Trash2 size={15}/>删除 {current} 配置</button>}
        </div>
        {id && !addable && <p className="muted">{ids.includes(id) ? "该副本已有独立配置，请从列表选择。" : ids.length >= 512 ? "最多可保存 512 个副本。" : "请填写 1 到 1099511627776 的整数副本 ID。"}</p>}
        {current && <PoolEditor key={current} local value={c.perDungeon[current]}
          onChange={p => patch({ perDungeon: { ...c.perDungeon, [current]: p } })}/>}
      </section>
    </>}
  </HotEditor>;
}
