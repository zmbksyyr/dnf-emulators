window.DNF110GMContext={
 getStatus:()=>({connected:running,mailReady:onlineMailReady,adminReady:onlineAdminReady,busy:busy||Boolean(window.GmOperationActivity?.pending())}),
 getCharacters:()=>rows.slice(),
 selectCharacter:id=>{const c=rows.find(row=>String(row.id)===String(id));return c?select(c):Promise.resolve();},
 getCharacter:()=>selected?{...selected,character_id:selected.id}:null,
 getCareer:()=>selected?{job:selected.classId,profession_name:characterJob(selected)} :null,
 toast:message,
 afterMailDelivery,
 openMail:openMailForRecipient,
 api:async (path,body)=>{if(path.endsWith('/inventory')){const items=await api(path.replace('/api/',''));return {items:items.map(i=>({...i,item_id:i.itemId,container:i.listType===3?'equipment':'inventory'}))};}return api(path.replace('/api/',''),body);},
 itemIconUrl:item=>item.extra?.avatar_set?`/api/avatar-sets/${item.item_id}/icon`:`/api/items/${item.item_id}/icon`,
 bindItemIcon:(img,url)=>{img.onload=()=>img.classList.add('loaded');img.onerror=()=>{img.style.display='none';};img.src=url;}
};
