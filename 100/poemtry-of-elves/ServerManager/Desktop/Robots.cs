using FreshRoot;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

partial class Glass {
 Action<JsonNode,bool,bool,long> robotRefresh;
 bool robotSaving;

 static string Street(RobotZone z)=>(z.Town,z.Area) switch{
  (38,0)=>"艾尔文防线",(39,0)=>"赫顿玛尔",(40,0)=>"西海岸",(80,0)=>"切斯特小镇",
  (92,0)=>"夏特利",(54,1)=>"黑市",(42,0)=>"暗黑城北部",_=>"城镇区域"
 };

 static string[] Lines(TextBox t)=>t.Text.Split(['\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
 static async Task<(string Revision,string Note)> SaveRobots(string path,RobotConfig cfg,string revision){
  cfg.Validate();
  return await Task.Run(()=>{
   var proc=Running();
   if(proc==0){Offline();return(cfg.Save(path,revision),"已保存，下次启动服务时生效。");}
   var status=Call("status");
   if(status?["robotManagement"]?.GetValue<bool>()!=true)
    return(cfg.Save(path,revision),"当前服务是旧版本。配置已保存，重启新版后生效。");
   var result=Call("town-robots-update",new {config=cfg,revision});
   return(result["revision"].ToString(),cfg.Enabled?"设置已生效，城镇假人已刷新。":"假人已关闭，跟随和发言已停止。");
  });
 }

 void Robots(){
  string path=FileAt("town-robots.json");
  RobotConfig cfg;string revision;
  try{(cfg,revision)=RobotConfig.Read(path);if(cfg.Zones==null || cfg.Names==null || cfg.Messages==null || cfg.Zones.Any(z=>z==null))throw new InvalidDataException("配置缺少区域、名字或发言。");}
  catch(Exception e){
   var box=Card(body);Head(box,"无法读取假人配置",e.Message);
   Act(box,"打开服务目录",()=>Open(Root));Act(box,"重新读取",()=>ShowPage(5));return;
  }
  var metrics=Columns(body,1,1,1,1.14);
  TextBlock Metric(int i,string label,string color){
   var box=Card(metrics,i,15,i==3?0:10);
   T(box,label,13,muted,false,5);
   return T(box,"—",22,color,true);
  }
  var active=Metric(0,"在场假人",blue);var channels=Metric(1,"活跃频道",navy);
  var following=Metric(2,"跟随中","#07796E");var memory=Metric(3,"服务端内存",navy);
  var main=Columns(body,1,1.08);
  var settings=Card(main,0,18,12);
  T(settings,"运行设置",18,navy,true,7);
  var live=T(settings,"正在读取运行状态…",13,muted,false,15);
  CheckBox Switch(string text,bool value)=>Put(settings,new CheckBox{Content=text,IsChecked=value,FontSize=14,Margin=new Thickness(0,0,0,12)});
  var enabled=Switch("启用城镇假人",cfg.Enabled);
  var followBots=Switch("允许玩家邀请假人跟随",cfg.AllowFollow);
  var row=Stack(settings,true);
  var interval=Input(row,"发言间隔（秒）",cfg.ShoutSeconds.ToString(),108);
  T(row,"填 0 关闭发言",13,muted);
  var total=T(settings,"",14,blue,true,8);
  T(settings,"只在有玩家的街区生成，离开后自动释放。跟随中的假人随玩家移动，不占组队名额。",13,muted,false,12).TextWrapping=TextWrapping.Wrap;
  var presets=Put(settings,new WrapPanel());
  var areas=Card(main,1,17);
  var head=Columns(areas,2.3,1,1);
  T(head,"区域分布",18,navy,true,9);Col(T(head,"每频道",13,muted,false,9),1);Col(T(head,"在场",13,muted,false,9),2);
  var counts=new List<TextBox>();var actual=new List<TextBlock>();
  foreach(var zone in cfg.Zones){
   var line=Columns(areas,2.3,1,1);line.Margin=new Thickness(0,0,0,5);
   var label=T(line,Street(zone),14);label.ToolTip=$"城镇 {zone.Town}    区域 {zone.Area}";
   counts.Add(Col(Put(line,new TextBox{Text=zone.Count.ToString(),FontSize=14,Height=30,Width=54,
    HorizontalAlignment=HorizontalAlignment.Left,HorizontalContentAlignment=HorizontalAlignment.Center,
    VerticalContentAlignment=VerticalAlignment.Center,Background=B("#DFFFFFFF"),MaxLength=2}),1));
   actual.Add(Col(T(line,"—",14,blue,true),2));
  }
  T(areas,"每区 0 至 24 人，填 0 停用该区。",12,muted);
  var actions=Card(body,0,15);
  var bar=Put(actions,new DockPanel());
  var buttons=Stack(bar,true);DockPanel.SetDock(buttons,Dock.Left);
  var note=T(bar,"保存后立即应用，停服时写入下次启动配置。",13,muted);
  note.TextWrapping=TextWrapping.Wrap;note.Margin=new Thickness(6,0,0,0);
  var edit=Card(body,0,17);
  T(edit,"名字与发言",17,navy,true,10);
  var both=Columns(edit,1,1.5);
  TextBox Multi(int col,string label,string[] data){
   var pane=Col(Stack(both),col);pane.Margin=new Thickness(0,0,col==0?14:0,0);
   T(pane,label,13,muted,false,6);
   return Put(pane,new TextBox{Text=string.Join(Environment.NewLine,data),Height=140,AcceptsReturn=true,
    Padding=new Thickness(9),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,TextWrapping=TextWrapping.Wrap,
    Background=B("#CDFFFFFF"),FontSize=14});
  }
  var namesBox=Multi(0,"每行一个名字，最多 8 字",cfg.Names);
  var speech=Multi(1,"每行一句话，最多 60 字",cfg.Messages);
  void Recount(){
   bool ok=counts.All(t=>int.TryParse(t.Text,out int n)&&n is >=0 and <=24);
   int sum=ok?counts.Sum(t=>int.Parse(t.Text)):0;
   int available=Lines(namesBox).Distinct(StringComparer.OrdinalIgnoreCase).Count();
   total.Text=ok?$"每频道 {sum} 人    /    名字 {available} 个":"请检查各区人数";
   total.Foreground=B(ok && sum<=Math.Min(128,available)?blue:"#AD4827");
  }
  void Dirty(){Recount();note.Text="设置尚未保存。";}
  foreach(var t in counts.Append(namesBox).Append(speech).Append(interval))t.TextChanged+=(_,_)=>Dirty();
  enabled.Click+=(_,_)=>Dirty();followBots.Click+=(_,_)=>Dirty();
  Act(presets,"轻量预设",()=>{
   for(int i=0;i<counts.Count;i++)counts[i].Text=cfg.Zones[i].Count>0?"1":"0";
   interval.Text="0";followBots.IsChecked=false;enabled.IsChecked=true;Dirty();
  });
  Act(presets,"全部停用",()=>{enabled.IsChecked=false;Dirty();});
  Btn(buttons,"保存并应用",async()=>{
   if(robotSaving)return;
   var next=cfg with {Enabled=enabled.IsChecked==true,AllowFollow=followBots.IsChecked==true,
    ShoutSeconds=Number(interval,0,86400),Names=Lines(namesBox),Messages=Lines(speech),
    Zones=cfg.Zones.Select((z,i)=>z with {Count=Number(counts[i],0,24)}).ToArray()};
   robotSaving=true;body.IsEnabled=false;
   try{
    var saved=await SaveRobots(path,next,revision);revision=saved.Revision;cfg=next;note.Text=saved.Note;
   }finally{robotSaving=false;body.IsEnabled=true;}
   await Refresh();
  },true);
  Act(buttons,"重新读取",()=>ShowPage(5));
  Recount();
  robotRefresh=(state,up,ready,mb)=>{
   active.Text=state?["active"]?.ToString()??(up?"—":"0");
   channels.Text=state?["channels"]?.ToString()??(up?"—":"0");
   following.Text=state?["following"]?.ToString()??(up?"—":"0");
   memory.Text=mb>0?$"{mb:N0} MB":"—";
   live.Text=state==null ? (!up?"服务已停止，可离线配置":ready?"当前服务未返回假人状态":"正在连接本机服务…") :
    state["error"]?.ToString()??(revision!=state["revision"]?.ToString()?"文件与运行版本不同，请重新读取":
    state["enabled"]?.GetValue<bool>()==true?$"运行中   ·   每频道上限 {state["profiles"]} 人":"假人已停用");
   live.ToolTip=live.Text;
   for(int i=0;i<actual.Count;i++){
    var z=cfg.Zones[i];
    var value=state?["streets"]?.AsArray().FirstOrDefault(n=>(uint)n["town"]==z.Town&&(uint)n["area"]==z.Area);
    actual[i].Text=state==null && up?"—":value?["count"]?.ToString()??"0";
   }
  };
  _=Refresh();
 }
}
