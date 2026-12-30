import { LoaderCircle, RefreshCw, Save } from "lucide-react";
import type { ReactNode } from "react";
import type { Revision, useHotConfig } from "../api/hot-update";
import { Field } from "../ui";

export function inRange(n: number, min: number, max: number) {
  return Number.isSafeInteger(n) && n >= min && n <= max;
}

export function Numeric({ label, value, min = 0, max, step = 1, hint, onChange }: {
  label: string; value: number; min?: number; max: number; step?: number | "any";
  hint?: string; onChange: (value: number) => void;
}) {
  return <Field label={label} hint={hint}>
    <input type="number" inputMode={step === 1 ? "numeric" : "decimal"} min={min} max={max}
      step={step} required value={Number.isFinite(value) ? value : ""}
      onChange={event => onChange(event.currentTarget.valueAsNumber)} />
  </Field>;
}

export function HotEditor<T extends Revision>({ title, editor, children }: {
  title: ReactNode;
  editor: ReturnType<typeof useHotConfig<T>>;
  children?: ReactNode;
}) {
  const { draft, saved, reading, writing, conflict, dirty, invalid, message, error } = editor;
  const stamp = saved?.config.updatedAt;
  return <div className="hot-editor">
    <section className="glass content-panel hot-toolbar" aria-busy={reading || writing}>
      <div>
        <h2>{title}</h2>
        <p className="muted" role="status">
          {reading ? "正在读取配置…" : writing ? "正在保存…" : dirty ? "有未保存的修改" : message || (draft ? "已读取当前配置" : "尚未读取配置")}
          {stamp && <> · {stamp}</>}
          {saved?.config.updatedBy && <> · {saved.config.updatedBy}</>}
        </p>
      </div>
      <div className="hot-actions">
        <button className="secondary" type="button" disabled={reading || writing} onClick={() => void editor.reload()}>
          <RefreshCw size={15} className={reading ? "is-spinning" : ""}/>{dirty ? "放弃修改并刷新" : "刷新"}
        </button>
        <button className="primary" type="button" disabled={!dirty || reading || writing || !!invalid || conflict}
          onClick={() => void editor.save()}>
          {writing ? <LoaderCircle size={15} className="is-spinning"/> : <Save size={15}/>}保存并生效
        </button>
      </div>
      {(error || invalid) && <p className="inline-error hot-alert" role="alert">{error || invalid}</p>}
    </section>
    {draft && <fieldset className="hot-fields" disabled={reading || writing}>{children}</fieldset>}
  </div>;
}
