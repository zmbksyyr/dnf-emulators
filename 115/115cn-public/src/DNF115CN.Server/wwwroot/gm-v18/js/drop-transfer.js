(() => {
  'use strict';
  const format = 'dof-global-drops', version = 1, maximumBytes = 2 * 1024 * 1024;
  function exportSettings(settings, metadata = {}) {
    validate(settings);
    const copy = structuredClone(settings);
    delete copy.revision;
    const result = { format, version, exportedAt: new Date().toISOString(), metadata, settings: copy };
    if(new TextEncoder().encode(JSON.stringify(result,null,2)).length>maximumBytes) throw Error('导出文件超过2MB，请减少配置条目。');
    return result;
  }
  function importSettings(text, revision) {
    if (new TextEncoder().encode(text).length > maximumBytes) throw Error('配置文件不能超过2MB。');
    let document;
    try { document = JSON.parse(text.replace(/^\uFEFF/, '')); }
    catch { throw Error('配置文件不是有效的JSON。'); }
    if (document?.format !== format || document.version !== version)
      throw Error('不支持的配置格式或版本，请使用“全局掉落”导出的文件。');
    const value = document.settings;
    if (!value || typeof value !== 'object' || Array.isArray(value) ||
        !value.defaults || !Array.isArray(value.overrides) || !value.wisdom)
      throw Error('配置缺少必要字段。');
    validate(value);
    return { ...structuredClone(value), revision };
  }
  function validate(value) {
    const object = v => v && typeof v === 'object' && !Array.isArray(v);
    const number = (n, min, max, optional = false) => optional && n == null || typeof n === 'number' && Number.isFinite(n) && n >= min && n <= max;
    const rarity = ['common','uncommon','rare','unique','epic','chronicle','legendary','mythic','primeval'];
    function rates(v) {
      if (!object(v) || [...rarity,'equipment','material','card'].some(k => !number(v[k],0,100,true))) throw Error('概率必须是 0 到 100 的数字或空值。');
      const present = rarity.filter(k => v[k] != null), sum = present.reduce((s,k) => s + v[k],0);
      if(sum > 100 + 1e-8 || present.length === rarity.length && Math.abs(sum - 100) > 1e-8) throw Error('品阶概率合计无效。');
    }
    function materials(rows) {
      if(!Array.isArray(rows) || rows.length > 200) throw Error('材料规则无效或过多。');
      let total=0;
      for(const r of rows) {
        if(!object(r) || !Number.isInteger(r.itemId) || r.itemId <= 0 || !Number.isInteger(r.rolls) || !number(r.rolls,1,100) ||
          !number(r.chancePercent,0,100) || !Number.isInteger(r.countMin) || !Number.isInteger(r.countMax) || !number(r.countMin,1,100) || !number(r.countMax,r.countMin,100)) throw Error('材料 ID、概率或数量无效。');
        total += r.rolls * r.countMax;
      }
      if(total>200) throw Error('每张材料表最多生成 200 个物品。');
    }
    function special(v,cosmo=false) {
      if(!object(v)) throw Error('专属配置缺失。');
      const a=cosmo?'harlemPercent':'epicPercent',b=cosmo?'tayberrsPercent':'mythicPercent';
      if(!number(v[a],0,100)||!number(v[b],0,100)||v[a]+v[b]>100||!cosmo&&!number(v.wishEpicPercent,0,100,true)) throw Error('专属装备概率无效。');
      materials(v.materials);
    }
    if(!object(value) || !Array.isArray(value.overrides)||value.overrides.length>512 || value.profiles != null&&!Array.isArray(value.profiles)) throw Error('掉落配置格式无效。');
    rates(value.defaults); special(value.wisdom); if(value.cosmo) special(value.cosmo,true);
    if(value.access != null && !object(value.access)) throw Error('全局开关格式无效。');
    if(value.traditionalHell)rates(value.traditionalHell);if(value.normal105)rates(value.normal105);
    for(const k of ['ignoreDailyEntryLimits','ignoreWeeklyEntryLimits','ignoreRewardLimits','freeEntryMaterials','infiniteFatigue','ignoreOdysseyMonthlyCreationLimits','ignoreItemPeriodLimits','earlySkillCustomization']) if(value.access?.[k] != null && typeof value.access[k] !== 'boolean') throw Error('全局开关必须为布尔值。');
    for(const [rows,legacy] of [[value.profiles||[],false],[value.overrides,true]]) {
      if(rows.length>8192)throw Error('副本配置过多。'); const seen=new Set();
      for(const p of rows) {
        if(!object(p)||!Number.isInteger(p.dungeonId)||p.dungeonId<=0||p.difficulty!=null&&(!Number.isInteger(p.difficulty)||!number(p.difficulty,0,4)))throw Error('副本 ID 或难度无效。');
        const key=p.dungeonId+':'+(p.difficulty??'all');if(seen.has(key))throw Error('副本/难度配置重复。');seen.add(key);
        if(legacy) {rates(p.rates);continue;}
        if(typeof p.custom !== 'boolean')throw Error('副本配置来源无效。'); rates(p.ground);rates(p.cards);
        if(p.wisdom)special(p.wisdom);if(p.cosmo)special(p.cosmo,true);
        if(p.gaebolgSecurityWeights!=null) {
          const w=p.gaebolgSecurityWeights, entries=Object.entries(w);
          if(!object(w)||entries.length<1||entries.length>256||entries.some(([id,n])=>!/^\d+$/.test(id)||!Number.isSafeInteger(Number(id))||Number(id)>2147483647||!Number.isInteger(n)||n<0||n>1000000)||!entries.some(([,n])=>n>0))
            throw Error('安全装置权重必须为0到1000000的整数，且至少保留一种正权重装置；有效ID及难度数量由服务端按PVF校验。');
        }
        if(p.arbitrator!=null) {
          const a=p.arbitrator;
          for(const k of ['energyType','safetyTwoType','safetyThreeType','safetyFourType']) if(a[k]!==undefined && (!Number.isInteger(a[k]) || a[k]<1 || a[k]>255))throw Error('仲裁者表现编号无效；具体范围由当前DOF 115 台改 PVF校验。');
          if(!object(a)||!['equipmentPercent','materialPercent'].every(k=>typeof a[k]==='number'&&Number.isFinite(a[k])&&number(a[k],0,100)))throw Error('仲裁者装备或材料概率无效。');
          if(a.energyEquipmentCount!==undefined && (!Number.isInteger(a.energyEquipmentCount)||a.energyEquipmentCount<0||a.energyEquipmentCount>4))throw Error('仲裁者能量保底数量必须为0到4。');
          const weights=['safetyTwoPercent','safetyThreePercent','safetyFourPercent'].map((k,i)=>a[k]===undefined?(i===0?100:0):a[k]);
          const total=weights.reduce((s,w)=>s+w,0);
          if(weights.some(w=>typeof w!=='number'||!Number.isFinite(w)||w<0||w>100)||total!==0&&Math.abs(total-100)>1e-8)throw Error('仲裁者完全均衡权重合计必须为100%或全部为0。');
          if(a.materials!=null)materials(a.materials);
        }
        for(const key of ['groundEquipmentItems','cardEquipmentItems']) if(p[key]!=null) {
          const entries=Object.entries(p[key]);
          if(!object(p[key])||entries.length>2048||entries.some(([id,n])=>!/^\d+$/.test(id)||!Number.isSafeInteger(Number(id))||Number(id)<=0||!number(n,0,100))||entries.length>0&&Math.abs(entries.reduce((sum,[,n])=>sum+n,0)-100)>1e-8)throw Error('装备物品概率须在0到100之间，非空物品池合计100%。');
        }
        if(p.specialGroundMaterials!=null)materials(p.specialGroundMaterials);if(p.specialClearMaterials!=null)materials(p.specialClearMaterials);
        if(p.specialClearMaterials && new Set(p.specialClearMaterials.map(r=>r.itemId)).size>8)throw Error('结算材料最多8种，以符合客户端奖励展示容量。');
      }
    }
    return value;
  }
  globalThis.GmDropTransfer = Object.freeze({ exportSettings, importSettings, validate, maximumBytes });
})();
