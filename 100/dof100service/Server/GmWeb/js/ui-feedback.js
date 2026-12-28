const feedback=document.createElement("aside");feedback.className="gm-feedback",feedback.hidden=!0,feedback.innerHTML='<div class="gm-feedback-copy" role="status" aria-live="polite" aria-atomic="true"><strong></strong><p></p></div><div class="gm-feedback-actions"><button type="button" class="secondary" hidden>查看邮件</button><button type="button" class="secondary" aria-label="关闭操作提示">关闭</button></div>',document.body.append(feedback);let feedbackTimer;const feedbackAction=feedback.querySelector("button");feedback.querySelector('[aria-label="关闭操作提示"]').onclick=()=>{clearTimeout(feedbackTimer),feedback.hidden=!0};function notifyMessage(e,t="success",a,i){e&&(clearTimeout(feedbackTimer),feedback.hidden=!1,feedback.dataset.tone=t,feedback.classList.toggle("gm-inline-added",a==="已加入清单"),feedback.querySelector("strong").textContent=a||(t==="error"?"操作未完成":t==="warning"?"请注意":"操作完成"),feedback.querySelector("p").textContent=e,feedbackAction.textContent=i?.label||"查看邮件",feedbackAction.hidden=!i,feedbackAction.onclick=i||null,(t==="success"||a==="等待投递")&&(feedbackTimer=setTimeout(()=>{feedback.hidden=!0},a==="等待投递"?6000:3500)))}async function openMailForRecipient(e){const t=rows.find(a=>a.id===e.id);if(!t)return message("角色列表已变化，请刷新后查看邮件。","warning");selected?.id!==t.id&&await select(t),document.querySelector('[data-tab="mail"]').click(),await loadMail()}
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
