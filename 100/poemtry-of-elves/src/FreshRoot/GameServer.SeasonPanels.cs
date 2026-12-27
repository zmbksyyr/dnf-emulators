using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;

public static partial class Packets {
 static void PutPanel(byte[] b,int offset,int n)=>BitConverter.TryWriteBytes(b.AsSpan(offset),n);
 public static byte[] WorldTreeState(CharStore.SeasonState st){
    var b=new byte[238];
    for(int i=0;i<18;i++){
       int goal=SeasonCatalog.Data.Tree[i][0];
       PutPanel(b,i*13,Math.Clamp(st.Tree[i],0,goal));
       // Advance has already delivered the reward or queued it for the next login.
       b[i*13+12]=(byte)(st.Tree[i]>=goal?1:0);
    }
    PutPanel(b,234,st.TreePoints);return b;
 }
 public static byte[] ForestState(CharStore.SeasonState st){
    var b=new byte[24];Array.Fill(b,(byte)1,0,Math.Clamp(st.ForestStage,0,20));
    PutPanel(b,20,Math.Clamp(st.ForestRewards,0,3));return b;
 }
 public static byte[] DefenseState(CharStore.SeasonState st){
    var b=new byte[981];PutPanel(b,0,st.Research);
    b[4]=(byte)Math.Clamp(SeasonCatalog.Data.DefenseTries+st.Counts.GetValueOrDefault("d/extra")-st.Counts.GetValueOrDefault("d/defense"),0,255);
    b[6]=(byte)Math.Clamp(st.MaxDefense,0,30);
    for(int i=0;i<100;i++){
        int at=7+7*i;b[at]=255;b[at+1]=255;PutPanel(b,at+3,1);
    }
    int n=0;
    foreach(int id in SeasonCatalog.Data.Research.Keys.Order()){
        if(!st.Counts.ContainsKey("tech/"+id)||n>=100)continue;
        int at=7+7*n++;BitConverter.TryWriteBytes(b.AsSpan(at),(short)id);b[at+2]=1;
    }
    return b;
 }
 public static byte[] DestinyState(CharStore.SeasonState st){
    var b=new byte[178];PutPanel(b,1,DestinyRules.Earned(st));
    for(int i=0;i<7;i++){
        PutPanel(b,17+i*8,i+1);PutPanel(b,21+i*8,st.Counts.GetValueOrDefault("angel/"+(i+1)));
        PutPanel(b,77+i*8,i+1);PutPanel(b,81+i*8,st.Counts.GetValueOrDefault("sin/"+(i+1)));
    }
    for(int slot=0;slot<3;slot++)PutPanel(b,134+slot*4,st.Counts.GetValueOrDefault("destiny/equip/"+slot));
    PutPanel(b,73,DestinyRules.Sins(st));
    b[150]=(byte)st.Counts.GetValueOrDefault("all/destiny-intro");
    b[151]=(byte)st.Counts.GetValueOrDefault("all/destiny-hint");
    if(st.Counts.ContainsKey("all/destiny-book"))PutPanel(b,170,1);
    return b;
 }
}
public sealed partial class GameServer {
 private async Task PublishPanelsAsync(Stream stream,GameSession s){
    if(!CurrentPlayer(s))return;
    var st=_store.GetSeason(s.Account);st.Reset(DateTimeOffset.UtcNow);
    await PublishFestivalPanelsAsync(stream,s,st);
    if(Activities.Active(4182))await SendAsync(stream,s,0,2163,Packets.WorldTreeState(st),"worldtree2163");
    if(Activities.Active(4188))await SendAsync(stream,s,0,2162,Packets.ForestState(st),"forest2162");
    if(Activities.Active(4180))await SendAsync(stream,s,0,2149,Packets.DefenseState(st),"defense2149");
    if(Activities.Active(4171))await SendAsync(stream,s,0,2055,Packets.DestinyState(st),"destiny2055");
 }
 private async Task AngelAsync(Stream stream,GameSession s,byte[] body){
    bool ok=false;
    int action=body.Length>=8?BitConverter.ToInt32(body,4):-1;
    int id=body.Length==12?BitConverter.ToInt32(body,8):0;
    if(action is 7 or 8 or 9){
        await DestinyPanelActionAsync(stream,s,body,action);
        return;
    }
    if(CurrentPlayer(s)&&s.Phase=="Town"&&s.Town==135&&Activities.Active(4171)&&CharStore.GetCompletedQuests(s.Selected).Contains(8884u)){
       var st=_store.GetSeason(s.Account);st.Reset(DateTimeOffset.UtcNow);
       if(body.Length is 8 or 12 && DestinyRules.Change(st,action,id))
          ok=await CommitSeasonAsync(stream,s,st);
       else if(action==0 && id==0)ok=true;
    }
    _log.Write($"destiny681 action={action} id={id} ok={ok}");
    await SendBladeSongReplyAsync(stream,s,681,ok,eventId:4171);
    await PublishPanelsAsync(stream,s);
 }
}
