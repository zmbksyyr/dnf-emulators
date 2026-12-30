"use strict";
const byId = id => document.getElementById(id);
let requestId = null;
const identity = () => ({ accountId: Number(byId("account").value), characterId: Number(byId("character").value) });
const base = () => `/gm/characters/${identity().characterId}/avatar-policy`;
const resetRequest = () => { requestId = null; byId("target").replaceChildren(); };
async function call(url, body) {
  const response = await fetch(url, { method: body ? "POST" : "GET", headers: body ? { "Content-Type": "application/json" } : {}, body: body ? JSON.stringify(body) : undefined, cache: "no-store" });
  const value = await response.json();
  if (!response.ok) throw new Error(value.error || `HTTP ${response.status}`);
  byId("result").textContent = JSON.stringify(value, null, 2);
  return value;
}
async function load() {
  const value = await call(`${base()}?accountId=${identity().accountId}`);
  byId("policy").textContent = value.policy;
  byId("source").replaceChildren(...value.avatars.map(row => new Option(`实例 ${row.instance} · 物品 ${row.item} · 槽 ${row.address.slot}`, row.instance)));
  resetRequest();
}
async function run(operation) {
  for (const button of document.querySelectorAll("button")) button.disabled = true;
  try { await operation(); byId("status").textContent = "操作完成。"; }
  catch (error) { byId("status").textContent = error.message; }
  finally { for (const button of document.querySelectorAll("button")) button.disabled = false; }
}
byId("load").addEventListener("click", () => run(load));
byId("candidates").addEventListener("click", () => run(async () => {
  resetRequest();
  const rows = await call(`${base()}/candidates?accountId=${identity().accountId}&instance=${byId("source").value}&mode=${byId("mode").value}`);
  byId("target").replaceChildren(...rows.map(row => new Option(`${row.item} · ${row.type} · 品质 ${row.grade}`, row.item)));
}));
byId("convert").addEventListener("click", () => run(async () => {
  if (!byId("source").value || !byId("target").value) throw new Error("请先选择源装扮并读取可用产物。");
  if (!window.confirm("将消耗源装扮与材料并生成全新产物，确认转换？")) return;
  requestId ||= crypto.randomUUID();
  await call(base(), { accountId: identity().accountId, instance: Number(byId("source").value), targetItem: Number(byId("target").value), mode: byId("mode").value, requestId });
  await load();
}));
for (const id of ["source", "mode", "account", "character"]) byId(id).addEventListener("change", resetRequest);
byId("target").addEventListener("change", () => { requestId = null; });
