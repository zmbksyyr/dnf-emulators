// 窗口内的操作提示挂在当前对话框里，避免落到遮罩下或无法点击。
const toastHost = document.createElement("div");
toastHost.className = "gm-toast-host";
let toastSequence = 0;
function placeToastHost() {
    const modal = GmUI.activeModal();
    const parent = modal || document.body;
    if (toastHost.parentNode !== parent) {
        parent.append(toastHost);
        modal?.addEventListener("close", () => {
            if (toastHost.parentNode === modal && !modal.open) placeToastHost();
        }, {once:true});
    }
}
function notifyMessage(text, tone = "success", title, action) {
    if (!text) return;
    placeToastHost();
    const handlers = Array.isArray(action) ? action : [action];
    const actions = handlers.map(run => ({label:run?.label || "查看邮件", run}));
    GmUI.widget("toast", toastHost, {
        key:++toastSequence, text:String(text), tone, actions,
        title:title || (tone === "error" ? "操作未完成" : tone === "warning" ? "请注意" : "操作完成")
    });
}
async function openMailForRecipient(recipient) {
    const target = rows.find(row => row.id === recipient.id);
    if (!target) return message("角色列表已变化，请刷新后查看邮件。","warning");
    if (selected?.id !== target.id) await select(target);
    document.querySelector('[data-tab="mail"]').click();
    await loadMail();
}
async function afterMailDelivery(recipient,itemName,count,reply,note=""){
    const target=`「${recipient.name}」的 ${itemName} × ${count}`;
    if(reply?.queued===true||reply?.status==="Queued"){
        message(`${note}${target} 已排队。${reply.message||"等待投递，请勿重复发送。"}`,"warning","等待投递");
        return;
    }
    const title=reply?.status==="Replay"?"已确认之前的发放":"邮件已发送";
    message(`${note}${target}。${reply?.message||"请在游戏邮箱领取。"}`,"success",title,()=>openMailForRecipient(recipient));
    // 目录只依赖静态物品数据。回执已触发名单刷新，无需重新选角和拉取详情。
    if(selected?.id!==recipient.id||!$("[data-panel=stackables]").hidden)return;
    await refresh();
    if(selected?.id===recipient.id&&(mailView.error||inventoryView.error))
        message(`邮件已发送给「${recipient.name}」，但列表刷新失败。请点击刷新核对，无需重复发送。`,"warning","已发送，刷新待重试");
}
