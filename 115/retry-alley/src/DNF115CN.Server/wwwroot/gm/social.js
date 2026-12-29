"use strict";
const element = id => document.getElementById(id);
let processId;
function identity() {
  const accountId = Number(element("account").value);
  const characterId = Number(element("character").value);
  if (!Number.isSafeInteger(accountId) || accountId < 1 || !Number.isSafeInteger(characterId) || characterId < 1) throw new Error("请填写有效的账号与角色 ID。");
  return { accountId, characterId };
}
async function api(path, method = "GET", body) {
  const headers = {};
  if (processId) headers["X-GM-Process-Id"] = String(processId);
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch(path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body), cache: "no-store" });
  const text = await response.text();
  let value;
  try { value = JSON.parse(text); } catch { throw new Error(`服务返回 HTTP ${response.status}`); }
  if (!response.ok) throw new Error(value.error || value.status || `HTTP ${response.status}`);
  return value;
}
async function load() {
  const { accountId, characterId } = identity();
  const value = await api(`/gm/characters/${characterId}/social?accountId=${accountId}`);
  element("mood").value = String(value.mood.mood);
  element("shortcuts").value = value.shortcuts.map(row => row.text).join("\n");
  element("result").textContent = JSON.stringify(value, null, 2);
  element("status").textContent = "已读取存档。";
}
async function action(name, body) {
  const { accountId, characterId } = identity();
  const result = await api(`/gm/characters/${characterId}/${name}`, "PUT", { accountId, ...body });
  await load();
  element("status").textContent = `已保存，结果为 ${result.status}。`;
}
function bind(id, handler) {
  element(id).addEventListener("click", async () => {
    const button = element(id); button.disabled = true;
    try { await handler(); } catch (error) { element("status").textContent = error.message; }
    finally { button.disabled = false; }
  });
}
bind("load", load);
bind("saveMood", () => action("mood", { mood: Number(element("mood").value) }));
bind("saveShortcuts", () => action("chat-shortcuts", { entries: element("shortcuts").value.split(/\r?\n/).filter(line => line.trim()).map((text, slot) => ({ slot, text })) }));
for (const [id, blocked] of [["block", true], ["unblock", false]]) bind(id, () => {
  const peerAccountId = Number(element("peer").value);
  if (!Number.isSafeInteger(peerAccountId) || peerAccountId < 1) throw new Error("请填写有效的目标账号 ID。");
  return action("blacklist", { peerAccountId, blocked });
});
(async () => {
  try {
    const capabilities = await api("/gm/capabilities"); processId = capabilities.processId;
    const catalog = await api("/gm/social/catalog"); element("policy").textContent = catalog.policy;
    for (const mood of catalog.moods) {
      const option = document.createElement("option"); option.value = String(mood.id); option.textContent = `${mood.id} ${mood.key}`; element("mood").appendChild(option);
    }
  } catch (error) { element("status").textContent = error.message; }
})();