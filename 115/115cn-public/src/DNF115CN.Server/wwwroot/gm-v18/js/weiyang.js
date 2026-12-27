(() => {
  'use strict';
  const context=window.DNF110GMContext, panel=document.querySelector('[data-panel="weiyang"]');
  const $=id=>document.getElementById('wy-'+id);
  const tickets={single:'普通 · 单人',party:'普通 · 组队',trial:'试炼',damaged:'损坏'};
  const trades={trade:'可交易',seal:'已封装',unseal:'未封装'};
  const colors={real:'辟邪玉',red:'红色',blue:'蓝色',green:'绿色'};
  let catalog=null,loading=null,kind='compass',sending=false,current=null;
  const requests=new Map();
  function option(select,value,label){const e=document.createElement('option');e.value=String(value);e.textContent=label;select.append(e);}
  function node(tag,text,className){const e=document.createElement(tag);if(text)e.textContent=text;if(className)e.className=className;return e;}
  function fill(select,rows,value,label){select.replaceChildren();for(const row of rows)option(select,value(row),label(row));}
  const compassLabel=id=>catalog.compassOptions.find(o=>o.id===Number(id))?.label??('属性 '+id);
  function candidates(){
    if(kind==='compass')return catalog.compasses.filter(c=>c.floor===Number($('floor').value)&&c.ticket===$('ticket').value);
    return catalog.odds.filter(o=>o.kind===kind&&o.rarity===$('rarity').value&&o.trade===$('trade').value);
  }
  function controls(){
    const state=context.getStatus();
    $('send').disabled=!catalog||!current||!context.getCharacter()||!state.mailReady||state.busy||sending;
    $('recipient').textContent=context.getCharacter()?'收件角色：'+context.getCharacter().name:'请先选择角色';
    panel.querySelectorAll('input,select,[data-wy-kind],#wy-max').forEach(e=>e.disabled=sending);
  }
  function payload(){
    if(!current)throw Error('当前条件下没有可用物品，请调整选择。');
    const r={kind,item:current.item,trade:kind==='compass'?'':current.trade,count:Number($('count').value)};
    if(kind==='compass'){
      const picked=[...$('options').querySelectorAll('select')].map(e=>Number(e.value));
      r.compassOptions=picked.filter(id=>!current.additional.includes(id));
      r.additionalOptions=picked.filter(id=>current.additional.includes(id))
        .concat([...$('extras').querySelectorAll('select')].map(e=>Number(e.value)).filter(Boolean));
    }else r.oddOptions=[...$('options').children].map(row=>({id:Number(row.querySelector('select').value),value:Number(row.querySelector('input').value)}));
    return r;
  }
  function preview(){
    $('preview').replaceChildren();if(!current){$('preview').textContent='请选择物品。';controls();return;}
    $('preview').append(node('h3',current.name),node('p',kind==='compass'?`${current.floor}阶 · ${tickets[current.ticket]} · 玉荣力要求 ${current.requiredPower}`:`${current.rarity} · ${trades[current.trade]}`,'hint'));
    const list=node('ul');
    if(kind==='compass'){
      for(const select of [...$('options').querySelectorAll('select'),...$('extras').querySelectorAll('select')])if(Number(select.value))list.append(node('li',compassLabel(select.value)));
    }else for(const row of $('options').children){const select=row.querySelector('select');list.append(node('li',(select.selectedOptions[0]?.textContent??'')+'：'+row.querySelector('input').value));}
    $('preview').append(list,node('p',`发放 ${$('count').value} 件，每件单独一封邮件。`,'hint'));controls();
  }
  function compassRow(index,choices,extra=false){
    const row=node('label',null,'wy-option');row.append(node('span',(extra?'追加属性 ':'词条 ')+(index+1)));
    const select=node('select');if(extra)option(select,0,'不添加');
    for(const id of choices)option(select,id,compassLabel(id));
    if(!extra)select.value=String(current.groups[index]?.[0]??choices[0]);
    select.onchange=preview;row.append(select);return row;
  }
  function oddRow(index,color){
    const row=node('div',null,'wy-option');row.append(node('label',`词条 ${index+1} · ${colors[color]}`));
    const select=node('select');select.setAttribute('aria-label',`词条 ${index+1}`);
    const pool=catalog.oddOptions.filter(o=>o.color===color);
    fill(select,pool,o=>o.id,o=>o.label);
    const field=node('label','数值档位'),input=node('input');input.type='number';input.step=1;input.required=true;input.setAttribute('aria-label',`词条 ${index+1} 数值档位`);
    const hint=node('small',null,'hint');field.append(input);
    function range(){const rule=pool.find(o=>o.id===Number(select.value));input.min=rule.minimum;input.max=rule.maximum;input.value=rule.maximum;hint.textContent=`可选范围：${rule.minimum}～${rule.maximum}（整数）`;preview();}
    select.onchange=range;input.oninput=preview;row.append(select,field,hint);$('options').append(row);range();
  }
  function selectItem(){
    current=candidates()[Number($('item').value)]??null;
    $('options').replaceChildren();$('extras').replaceChildren();$('extra-box').hidden=true;
    if(current){
      if(kind==='compass'){
        const choices=[...new Set([...current.groups.flat(),...current.additional])];
        for(let i=0;i<current.optionCount;i++)$('options').append(compassRow(i,choices));
        if(current.additional.length&&current.optionCount<8){$('extra-box').hidden=false;for(let i=0;i<8-current.optionCount;i++)$('extras').append(compassRow(i,current.additional,true));}
      }else current.colors.forEach((color,i)=>oddRow(i,color));
    }
    $('max').hidden=kind==='compass';preview();
  }
  // Array indices are presentation keys; requests always contain the server-authored item and trade.
  function updateItems(){
    $('item').replaceChildren();candidates().forEach((o,i)=>option($('item'),i,o.name+' · #'+o.item));selectItem();
  }
  function oddTrades(){fill($('trade'),[...new Set(catalog.odds.filter(o=>o.kind===kind&&o.rarity===$('rarity').value).map(o=>o.trade))],x=>x,x=>trades[x]);updateItems();}
  function floorTickets(){fill($('ticket'),[...new Set(catalog.compasses.filter(o=>o.floor===Number($('floor').value)).map(o=>o.ticket))],x=>x,x=>tickets[x]);updateItems();}
  function chooseKind(value){
    kind=value;panel.querySelectorAll('[data-wy-kind]').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.wyKind===kind)));
    $('compass-filters').hidden=kind!=='compass';$('odd-filters').hidden=kind==='compass';
    $('value-note').hidden=kind==='compass';
    if(kind==='compass'){fill($('floor'),[...new Set(catalog.compasses.map(o=>o.floor))],x=>x,x=>x+'阶');floorTickets();}
    else{fill($('rarity'),[...new Set(catalog.odds.filter(o=>o.kind===kind).map(o=>o.rarity))],x=>x,x=>x);oddTrades();}
  }
  async function load(){
    if(catalog){controls();return;}
    if(loading)return loading;
    $('state').textContent='正在读取未央定制选项…';
    loading=context.api('/api/weiyang/catalog').then(data=>{catalog=data;$('count').max=data.maximumCount;$('state').textContent='选择物品和属性，确认后发送到游戏邮箱。';chooseKind(kind);})
      .catch(e=>{$('state').textContent=e.message;context.toast(e.message,true);}).finally(()=>{loading=null;controls();});
    return loading;
  }
  $('form').onsubmit=async e=>{
    e.preventDefault();if(sending||context.getStatus().busy||!context.getStatus().mailReady||!context.getCharacter()||!$('form').reportValidity())return;
    const recipient=context.getCharacter(),item=payload(),name=current.name,key=JSON.stringify([recipient.id,item]);
    if(!confirm(`向「${recipient.name}」发送定制 ${name} × ${item.count}？`))return;
    if(!requests.has(key))requests.set(key,crypto.randomUUID());
    sending=true;controls();
    try{await context.api(`/api/characters/${recipient.id}/weiyang-mail`,{requestId:requests.get(key),item});requests.delete(key);await context.afterMailDelivery(recipient,name,item.count);}
    catch(error){context.toast(error.message,true);}finally{sending=false;controls();}
  };
  $('reload').onclick=()=>{catalog=null;load();};
  $('floor').onchange=floorTickets;$('ticket').onchange=updateItems;$('rarity').onchange=oddTrades;$('trade').onchange=updateItems;$('item').onchange=selectItem;$('count').oninput=preview;
  $('max').onclick=()=>{$('options').querySelectorAll('input').forEach(e=>e.value=e.max);preview();};
  panel.querySelectorAll('[data-wy-kind]').forEach(b=>b.onclick=()=>catalog&&chooseKind(b.dataset.wyKind));
  document.querySelector('[data-tab="weiyang"]').addEventListener('click',load);
  document.addEventListener('dnf110:character-selected',controls);document.addEventListener('dnf110:state-changed',controls);
  controls();
})();
