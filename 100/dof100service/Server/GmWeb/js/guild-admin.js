"use strict";
(() => {
    const el = id => document.getElementById("gh-" + id);
    const nav = el("nav"), member = el("member"), facility = el("facility-npc"), contract = el("contract");
    const names = ["守护石","公会守护者","强化机","锻造炉","训练教官","炼金术师","魔法师","工程师"];
    let hall, editing = false, slots = [];
    const role = () => window.DNF100GMContext.getCharacter();
    const person = () => hall.members.find(m => m.characterId === Number(member.value));
    const npc = () => hall.npcs.find(n => n.npcId === Number(facility.value));
    const when = time => time ? new Date(time * 1000).toLocaleString("zh-CN",{hour12:false,timeZone:"Asia/Shanghai"}) : "无";
    function show(name) {
        for (const b of nav.children) b.setAttribute("aria-pressed",String(b.dataset.gh === name));
        for (const pane of el("body").querySelectorAll("[data-gh-pane]")) pane.hidden = pane.dataset.ghPane !== name;
    }
    nav.onclick = e => { if (e.target.dataset.gh) show(e.target.dataset.gh); };
    function controls() {
        const status = window.DNF100GMContext.getStatus();
        for (const id of ["facility","trainer","contribution"])
            el(id).querySelector("button[type=submit]").disabled = !hall || editing || !status.adminReady || !!status.busy;
    }
    function facilityChanged() {
        const n = npc();
        el("facility-lv").replaceChildren(...Array.from({length:n.maxLevel},(_,i)=>new Option("Lv."+(i+1), i+1)));
        el("facility-lv").value = n.level;
        el("contract-label").hidden = !n.isContract;
        contract.value = "-1";
        el("facility-note").textContent = n.upgrading ? "升级中，请先完成升级再改等级。" :
            n.isContract ? "当前到期："+when(n.contractEndUnix)+"。设置期限不扣公会资金。" : "常驻设施，无需签约。";
    }
    function memberChanged() {
        const m = person();
        if (!m) return;
        el("total").value = m.contribution;
        el("week").value = m.weeklyContribution;
        el("month").value = m.monthlyContribution;
        el("member-info").textContent = "本页仅编辑所选成员 · 冒险团 Lv." + m.adventureLevel +
            " · 个人福利：" + ((m.benefits||[]).map(e=>"#"+e.benefitId+" 至 "+when(e.expireAt)).join("、") || "无");
        const trainer = hall.npcs.find(n=>n.npcId===400001064);
        const level = trainer.contractEndUnix > Date.now()/1000 ? trainer.level : 0;
        el("trainer-note").textContent = level ? "Lv."+level+" · 契约至 "+when(trainer.contractEndUnix)+"。已购状态按角色保存。" :
            "教官未签约或契约已过期。请先到「设施与契约」签约，原有记录会保留。";
        el("slots").replaceChildren();
        slots = [];
        const columns = ["攻击力","暴击率","速度","四维强化"];
        for (const title of columns) {
            const col = document.createElement("div"), head = document.createElement("strong");
            head.textContent = title;
            col.append(head);
            for(let i=1;i<=4;i++) {
                const label = document.createElement("label"), box = document.createElement("select");
                const saved=m.trainerStates[slots.length];
                box.setAttribute("aria-label",title+" Lv."+i);
                box.append(new Option(level<i?"未开放":"未购买",0),new Option("已购买",2),new Option("已启用",3));
                box.value=String(saved); box.disabled=level<i;
                label.append("Lv."+i,box); col.append(label); slots.push(box);
            }
            el("slots").append(col);
        }
        el("trainer-unlock").disabled = !level;
    }
    function records() {
        const root=el("records");
        root.replaceChildren();
        function line(title, value) {
            const p=document.createElement("p"), strong=document.createElement("strong");
            strong.textContent=title+"　"; p.append(strong,value || "无"); root.append(p);
        }
        line("创建时间",when(hall.createdAt));
        line("公告",hall.notice);
        line("宣传语",hall.promotion);
        line("申请与仓库",hall.applicationCount+" 条申请 · 仓库 "+hall.cargoUsed+" / "+hall.storageCapacity+" 格");
        line("公共福利",hall.commonBenefits.map(b=>"#"+b.benefitId+" 至 "+when(b.expireAt)).join("、"));
        line("公会小组",hall.smallGroups.length+" / 10");
        for(const g of hall.smallGroups) line((g.isPrivate?"私密 · ":"公开 · ")+g.name,"组长 "+g.leaderName+" · 组员 "+g.members.join("、")+(g.text?" · "+g.text:""));
        line("公会红包",hall.hongbaos.length+" 条");
        for(const h of hall.hongbaos) line("#"+h.id+" · "+h.sender,h.total+" 点券 · 剩余 "+h.remaining+" / "+h.shares+" 份 · "+when(h.expiresAt)+" 到期");
    }
    function load(g) {
        const same=hall?.guildId===g.guildId, oldMember=same?Number(member.value):role()?.id, oldNpc=same?facility.value:"400001064";
        hall=g;
        el("scope").textContent=g.name+" · ID "+g.guildId+"　"+g.memberCount+" 名成员　｜　本月排名 "+g.ranking.currentTotal+" 点　上月 "+g.ranking.lastTotal+" 点";
        member.replaceChildren(...g.members.map(m=>new Option(m.name+" · Lv."+m.level,m.characterId)));
        if(g.members.some(m=>m.characterId===oldMember)) member.value=String(oldMember);
        facility.replaceChildren(...g.npcs.map(n=>new Option(names[n.npcId-400001060]+" · Lv."+n.level,n.npcId)));
        facility.value=oldNpc;
        facilityChanged();memberChanged();records();controls();
    }
    async function send(path,body,summary) {
        if (!hall||editing||!window.DNF100GMContext.getStatus().adminReady) return;
        const target=hall;
        if(!confirm("公会「"+target.name+"」："+summary+"？"))return;
        editing=true; controls();
        try {
            const result=await api("guild-hall/"+path,{guildId:target.guildId,...body});
            if (hall!==target) return;
            document.dispatchEvent(new CustomEvent("dnf100:guild-edited",{detail:result.hall}));
            message(result.message);
        } catch(e) {message(e.message,"error");}
        finally { editing=false; controls(); }
    }
    facility.onchange=facilityChanged;member.onchange=memberChanged;
    el("facility").onsubmit=e=>{
        e.preventDefault();
        const n=npc(), level=+el("facility-lv").value, days=Number(contract.value);
        const daysText=days<0?"":days===0?"，结束契约":"，契约从现在起 "+days+" 天";
        send("facility",{npcId:n.npcId,level,expectedLevel:n.level,expectedContractEndUnix:n.contractEndUnix,
            contractDays:days<0?null:days},names[n.npcId-400001060]+" 设为 Lv."+level+daysText);
    };
    el("contribution").onsubmit=e=>{
        e.preventDefault();
        const m=person();
        send("contribution",{characterId:m.characterId,contribution:+el("total").value,weeklyContribution:+el("week").value,
            monthlyContribution:+el("month").value,expectedContribution:m.contribution,expectedWeeklyContribution:m.weeklyContribution,
            expectedMonthlyContribution:m.monthlyContribution},"保存「"+m.name+"」的总、周、月贡献");
    };
    el("trainer-unlock").onclick=()=>{for(const b of slots)if(!b.disabled&&b.value==="0")b.value="2";};
    el("trainer").onsubmit=e=>{
        e.preventDefault();
        const m=person(), states=slots.map(s=>Number(s.value));
        if(states.filter(s=>s===3).length>12)return message("最多启用 12 项。","error");
        send("trainer",{characterId:m.characterId,states,expectedStates:m.trainerStates},"保存「"+m.name+"」的教官 Buff（含启用 "+states.filter(s=>s===3).length+" 项）");
    };
    document.addEventListener("dnf100:guild-loading",()=>{hall=null;el("scope").textContent="";controls();});
    document.addEventListener("dnf100:guild-loaded",e=>load(e.detail));
    document.addEventListener("dnf100:state-changed",controls);
    show("supply");
})();
