using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Pipes;
using System.Security.Cryptography;
using P = System.IO.Path;
partial class Glass
{

    static TextBox Report(Panel p, int h) => Put(p, new TextBox { Height = h, IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = B("#89FFFFFF"), FontSize = 14, Padding = new Thickness(12), Margin = new Thickness(0, 12, 0, 0) });
    static string Pretty(JsonNode data) => data?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "操作完成";
 static string LookupQuest(string term){
  const string type="quests";var f=FileAt($"GmWeb/bin/Release/net10.0/{type}.json");
  using var fs=File.OpenRead(f);using var doc=JsonDocument.Parse(fs);
  return string.Join("\n",doc.RootElement.GetProperty(type).EnumerateArray().Where(x=>x.GetProperty("name").ToString().Contains(term,StringComparison.OrdinalIgnoreCase)||x.GetProperty("id").ToString()==term).Take(80).Select(x=>x.GetProperty("id")+"     "+x.GetProperty("name")));
 }
 void Players(){
  var c=Card(body);Head(c,"角色操作","从运行中的服务端读取角色。金币、点券、等级和任务修改需先退出角色。");
  var line=Stack(c,true);var select=Pick(line,"选择角色",340);var op=Pick(line,"管理项目",190,"查看余额与疲劳","增加金币","设置金币","增加点券","设置点券","设置等级","恢复疲劳","回满疲劳","发送物品邮件","查看邮箱","查询任务","完成任务","撤销任务");
  var fields=Stack(c,true);var value=Input(fields,"数值 / 物品 ID / 任务 ID","",220);var qty=Input(fields,"邮件数量","1",100);var gold=Input(fields,"附加金币","0",130);
  var actions=Put(c,new DockPanel());
  var buttons=Stack(actions,true);DockPanel.SetDock(buttons,Dock.Left);
  var preview=Put(actions,new ContentControl{ContentTemplate=PreviewTemplate.Value,Visibility=Visibility.Collapsed,Margin=new Thickness(12,0,0,0)});
  int version=0;
  async Task<ProductView> MailProduct(int id){
   try{
    var catalog=await Products.Value;
    return await Task.Run(()=>catalog.ById.GetValueOrDefault(id)?.Preview());
   }catch(Exception){return null;} // The pipe also accepts IDs outside the local index.
  }
  void ShowMail(ProductView item){
   preview.Content=item;
   preview.Visibility=item==null?Visibility.Collapsed:Visibility.Visible;
  }
  async Task RefreshMail(){
   int ticket=++version;
   ShowMail(null);
   if(op.SelectedIndex!=8 || !int.TryParse(value.Text.Trim(),out int id) || id<=0)return;
   await Task.Delay(160);
   if(ticket!=version)return;
   var product=await MailProduct(id);
   if(ticket==version)ShowMail(product??new ProductView(id,"索引未收录，请核对编号","手动输入",null));
  }
  value.TextChanged+=async(_,_)=>await RefreshMail();
  TextBox result=null;JsonArray list=null;
  async Task Load(){
   try{
    var a=(await Task.Run(()=>Call("characters"))).AsArray();list=a;select.Items.Clear();
    foreach(var row in a)select.Items.Add($"{row["name"]}    Lv.{row["level"]}    ·    {row["accountId"]}    {(row["online"].GetValue<bool>()?"在线":"离线")}");
    if(a.Count>0)select.SelectedIndex=0;result.Text=a.Count==0?"当前还没有角色。创建角色后点击刷新。":$"共 {a.Count} 个角色";
   }catch(Exception ex){result.Text="连接失败，请确认服务已启动。"+ex.Message;}
  }
  Btn(buttons,"执行操作",async()=>{
   if(select.SelectedIndex<0)throw new Exception("请先选择角色。");
   var who=list[select.SelectedIndex];int id=(int)who["characterId"],k=op.SelectedIndex;
   string operation=new[]{"gold-status","gold","gold","cera","cera","level","fatigue","fatigue","mail","inbox","quests","quest-complete","quest-uncomplete"}[k];
   var payload=new JsonObject{["characterId"]=id};
   if(k is 1 or 2 or 3 or 4 or 6){payload["set"]=k is 2 or 4;payload["amount"]=Number(value,k is 2 or 4?0:1);}
   if(k==5)payload["level"]=Number(value,1,100);
   if(k==7)payload["full"]=true;
   if(k==8){payload["itemId"]=Number(value);payload["count"]=Number(qty);payload["gold"]=Number(gold,0);}
   if(k>10)payload["questId"]=Number(value,1,65535);
   if(k==8){
    int item=(int)payload["itemId"];
    var product=preview.Content as ProductView;
    if(product?.Id!=item){
     int ticket=version;
     product=await MailProduct(item);
     if(ticket!=version || select.SelectedIndex<0 || list[select.SelectedIndex]!=who ||
        !int.TryParse(qty.Text,out var n) || n!=(int)payload["count"] ||
        !int.TryParse(gold.Text,out var g) || g!=(int)payload["gold"])return;
    }
    if(!ConfirmProduct(product,item,"确认发送",$"收件角色  {who["name"]}    ·    {who["accountId"]}",$"数量  {payload["count"]}    附加金币  {payload["gold"]}"))return;
   }
   else if(k is not (0 or 9 or 10)&&!Yes($"{who["name"]}  ·  {op.Text}\n{Pretty(payload)}"))return;
   result.Text=await Task.Run(()=>k==0?string.Join("\n",new[]{"gold-status","cera-status","fatigue-status"}.Select(code=>Pretty(Call(code,payload)))):Pretty(Call(operation,payload)));
  },true);Btn(buttons,"刷新角色",Load);result=Report(c,111);
  var find=Card(body);var search=Stack(find,true);
  var keyword=Input(search,"名称或 ID","",250);var kind=Pick(search,"查询索引",130,"物品","任务");
  int revision=0;
  var hint=T(find,"选择物品后自动填入邮件，确认发送前不会发放。",13,muted,false,8);
  var hits=Report(find,102);hits.Visibility=Visibility.Collapsed;
  var matches=Put(find,new ListBox{Height=160,ItemTemplate=ChoiceTemplate.Value,FontSize=14,
   BorderThickness=new Thickness(0),Background=B("#89FFFFFF"),Visibility=Visibility.Collapsed});
  ScrollViewer.SetHorizontalScrollBarVisibility(matches,ScrollBarVisibility.Disabled);
  void ResetLookup(){
   revision++;
   matches.ItemsSource=null;
   hits.Visibility=matches.Visibility=Visibility.Collapsed;
   hint.Text=kind.SelectedIndex==1?"按名称或编号查询任务。":"选择物品后自动填入邮件，确认发送前不会发放。";
  }
  kind.SelectionChanged+=(_,_)=>ResetLookup();
  keyword.TextChanged+=(_,_)=>ResetLookup();
  var searchButton=Btn(search,"查找",async()=>{
   ResetLookup();int request=revision;
   var word=keyword.Text.Trim();
   if(word.Length==0){hint.Text="请输入名称或 ID。";return;}
   if(kind.SelectedIndex==1){
    var text=await Task.Run(()=>LookupQuest(word));
    if(request!=revision)return;
    hits.Text=text==""?"未找到匹配条目":text;
    hits.Visibility=Visibility.Visible;return;
   }
   var catalog=await Products.Value;
   var found=await Task.Run(()=>SearchProducts(catalog.All,word));
   if(request!=revision)return;
   var rows=await Task.Run(()=>found.Take(80).Select(p=>p.Preview()).ToArray());
   if(request!=revision)return;
   matches.ItemsSource=rows;
   matches.Visibility=rows.Length>0?Visibility.Visible:Visibility.Collapsed;
   hint.Text=rows.Length==0?"未找到匹配物品":(found.Length>80?"显示前 80 项":$"找到 {rows.Length} 项")+"，选择后填入邮件。";
  });
  keyword.KeyDown+=(_,e)=>{
   if(e.Key==System.Windows.Input.Key.Enter && searchButton.IsEnabled){
    e.Handled=true;searchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   }
  };
  bool mailMode=false;
  op.SelectionChanged+=async(_,_)=>{
   if(mailMode && op.SelectedIndex!=8){value.Clear();matches.SelectedIndex=-1;}
   mailMode=op.SelectedIndex==8;
   await RefreshMail();
  };
  value.TextChanged+=(_,_)=>{
   if(matches.SelectedItem is ProductView p && (p.ReferenceOnly ? value.Text.Length!=0 : value.Text.Trim()!=p.Id.ToString()))matches.SelectedIndex=-1;
  };
  matches.SelectionChanged+=(_,_)=>{
   if(matches.SelectedItem is not ProductView p)return;
   op.SelectedIndex=8;
   value.Text=p.ReferenceOnly?"":p.Id.ToString();
   version++;ShowMail(p);
   hint.Text=p.ReferenceOnly?"此项仅供查看，请按名称选择对应装备或道具。":"已填入邮件，请核对角色和数量。";
  };
  _=Load();
 }
    void Events()
    {
        var c = Card(body); Head(c, "活动开关", "保存时核对版本号，保留原有开放日期和未修改的活动。");
        var top = Stack(c, true); var master = Put(top, new CheckBox { Content = "全服活动总开关", Margin = new Thickness(0, 0, 30, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 15 });
        var items = new StackPanel(); var toggles = new List<(JsonNode item, CheckBox box)>(); JsonObject doc = null;
        async Task Load()
        {
            try
            {
                doc = (await Task.Run(() => Call("events-status"))).AsObject(); master.IsChecked = (bool)doc["masterEnabled"]; items.Children.Clear(); toggles.Clear();
                foreach (var e in doc["events"].AsArray())
                {
                    var cb = Put(items, new CheckBox { IsChecked = (bool)e["enabled"], Content = $"{e["id"],6}       {e["name"]}      {e["startUtc"]}   {e["endUtc"]}", FontSize = 15, Padding = new Thickness(8, 0, 0, 0), Margin = new Thickness(6, 9, 0, 9) }); toggles.Add((e, cb));
                }
            }
            catch (Exception e) { items.Children.Clear(); T(items, "请先启动服务端，再刷新活动。" + e.Message); }
        }
        Btn(top, "保存开关", async () =>
        {
            if (doc == null) return; var changes = new JsonArray();
            foreach (var (e, cb) in toggles) { if ((bool)e["enabled"] == cb.IsChecked) continue; var clone = e.DeepClone(); clone["enabled"] = cb.IsChecked == true; changes.Add(clone); }
            if (!Yes($"保存 {changes.Count} 项活动变更，总开关{(master.IsChecked == true ? "开启" : "关闭")}？")) return;
            var request = new { revision = (long)doc["revision"], masterEnabled = master.IsChecked == true, changes }; await Task.Run(() => Call("events-update", request)); await Load(); Info("已更新活动。");
        }, true); Btn(top, "重新读取", Load); Put(c, new ScrollViewer { Content = items, Height = 435, Margin = new Thickness(0, 15, 0, 0) }); _ = Load();
    }
    bool editing;
    async Task EditState(string file, Func<JsonObject, string> edit)
    {
        if (editing || busy) throw new Exception("正在处理其他操作。"); editing = true; busy = true;
        try
        {
            var msg = await Task.Run(() =>
            {
                Offline(); var f = FileAt(file); var m = File.GetLastWriteTimeUtc(f); var doc = Read(file); var text = edit(doc);
                if (File.GetLastWriteTimeUtc(f) != m) throw new Exception("数据已发生变化，请重新读取。"); Save(file, doc, true); return text;
            });
            Info(msg + "，原文件已备份。");
        }
        finally { busy = false; editing = false; }
    }
 void Auction(){
   var c=Card(body);
   Head(c,"拍卖行管理","停服后允许上架和撤回 GM 挂单。玩家挂单及已有出价的挂单受到保护。");
   var lookup=Columns(c,1,2);
   lookup.ColumnDefinitions[1].MinWidth=437;
   var keyword=Input(Stack(lookup),"物品名称或 ID","",160);
   keyword.Width=double.NaN;keyword.HorizontalAlignment=HorizontalAlignment.Stretch;keyword.Height=42;
   var choices=Pick(Col(Stack(lookup),1),"匹配物品 · 选择后自动填入 ID",425);
   choices.Width=double.NaN;choices.Height=42;choices.HorizontalAlignment=HorizontalAlignment.Stretch;
   var hint=T(c,"输入名称或编号搜索，按回车展开匹配物品。",13,muted,false,12);
   TextBox Field(Grid grid,int col,string label,string value=""){
    var field=Input(Col(Stack(grid),col),label,value);
    field.Width=double.NaN;field.HorizontalAlignment=HorizontalAlignment.Stretch;
    return field;
   }
   var row=Columns(c,1.35,.82,1.2,1);
   var id=Field(row,0,"物品 ID");var count=Field(row,1,"数量","1");
   var price=Field(row,2,"单价（金币）");var hours=Field(row,3,"时长（小时）","24");
   var row2=Columns(c,1,1,4,1);
   row2.ColumnDefinitions[3].Width=new GridLength(116);
   var lv=Field(row2,0,"等级","100");var rare=Field(row2,1,"稀有度","2");
   var preview=Col(Put(row2,new ContentControl{Margin=new Thickness(10,0,14,10),VerticalAlignment=VerticalAlignment.Center,
    HorizontalContentAlignment=HorizontalAlignment.Stretch}),2);
   var selected=WireSearch(keyword,choices,id,hint,preview);
   const string file="state/auction.json";
   var actions=Col(Stack(row2,true),3);
   actions.VerticalAlignment=VerticalAlignment.Center;
   actions.HorizontalAlignment=HorizontalAlignment.Right;
   Btn(actions,"上架物品",async()=>{
   int item=Number(id),n=Number(count),unit=Number(price),duration=Number(hours,1,720),level=Number(lv,1,100),rarity=Number(rare,0,10);
   if(item is 400410174 or 400410181 or 400410194 or 400410198 && n!=1)throw new Exception("辟邪玉只能单个上架。");
   int total=checked(n*unit);
   var product=selected();
   if(product==null){
    // A click immediately after pasting an ID can beat the debounced preview.
    try{
     var catalog=await Products.Value;
     product=await Task.Run(()=>catalog.ById.GetValueOrDefault(item)?.Preview());
    }catch(IOException){}catch(JsonException){}catch(UnauthorizedAccessException){}
    if(!int.TryParse(id.Text.Trim(),out var current)||current!=item||!c.IsLoaded)return;
   }
   if(!ConfirmOffer(product,item,n,unit,total,duration))return;
   await EditState(file,doc=>{long next=(long)doc["NextId"],now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var entries=doc["Listings"].AsArray();if(entries.Any(x=>(long)x["Id"]==next))throw new Exception("挂单编号已存在。");
    entries.Add(JsonSerializer.SerializeToNode(new{Id=next,SellerCharId=0,SellerAccount="",SellerName="GM手动上架",ItemId=item,Count=n,UnitPrice=unit,TotalPrice=total,Level=level,Rarity=rarity,IsBot=false,ListedAt=now,ExpiresAt=now+duration*3600}));doc["NextId"]=next+1;return $"挂单 {next} 已上架";});
  },true);
  var q=Card(body);var search=Stack(q,true);
  var refId=Input(search,"挂单编号（撤回时填写）","",195);
  var label=T(q,"按物品 ID 或挂单编号查询。两项留空时仅显示 GM 手动上架的物品。",13,muted,false,10);
  var table=AuctionTable(q);
  Btn(search,"查询挂单",()=>QueryOffers(table,label,FileAt(file),id.Text.Trim(),refId.Text.Trim()));
  Btn(search,"撤回挂单",async()=>{
   long entry=long.Parse(refId.Text);if(!Yes($"撤回 GM 挂单 {entry}？"))return;
   await EditState(file,doc=>{var list=doc["Listings"].AsArray();var e=list.FirstOrDefault(x=>(long)x["Id"]==entry);
    if(e==null||e["SellerName"]?.ToString()!="GM手动上架"||(int)e["SellerCharId"]!=0||(long?)e["TopBidPrice"]>0||(int?)e["TopBidderCharId"]>0)throw new Exception("仅允许撤回未出价的 GM 挂单。");list.Remove(e);return "挂单已撤回";});
  });
 }
    void Counts()
    {
        var p = Card(body); Head(p, "全服副本次数", "仅修改勾选项目的已用次数，保留任务、奖励和门票。请先停服。");
        var keys = "oculus_daily oculus_weekly oculus_reward_weekly fiend_daily fiend_weekly exile_daily exile_weekly exile_boss_reward_weekly blackcrow_daily blackcrow_weekly blackcrow_reward_weekly blackcrow_final_daily blackcrow_daily_522 blackcrow_daily_523 blackcrow_daily_524 blackcrow_daily_525".Split();
        var labels = "洞察之眼·每日 洞察之眼·每周 洞察之眼·周奖励 魔界大战·每日 魔界大战·每周 流放者山脉·每日 流放者山脉·每周 流放者山脉·首领奖励 黑鸦之境·每日 黑鸦之境·每周 黑鸦之境·周奖励 黑鸦之境·最终奖励 黑鸦每日·522 黑鸦每日·523 黑鸦每日·524 黑鸦每日·525".Split();
        var area = Put(p, new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 });
        var boxes = labels.Select(l => Put(area, new CheckBox { Content = l, FontSize = 14, Margin = new Thickness(0, 8, 0, 10) })).ToArray();
        var row = Stack(p, true); row.Margin = new Thickness(0, 24, 0, 6); var action = Pick(row, "操作", 185, "重置已用次数", "增加可用次数"); var amount = Input(row, "增加次数", "1", 110);
        Btn(row, "应用到全服", async () =>
        {
            var sel = Enumerable.Range(0, keys.Length).Where(i => boxes[i].IsChecked == true).ToList(); if (sel.Count == 0) throw new Exception("请先勾选副本项目。");
            int delta = action.SelectedIndex == 0 ? int.MaxValue : Number(amount);
            if (!Yes($"将对所有角色执行「{action.Text}」\n{string.Join("、", sel.Select(i => labels[i]))}")) return;
            await EditState("state/store.json", doc =>
            {
                int n = 0; var now = DateTime.UtcNow.AddHours(2); string day = now.ToString("yyyyMMdd"), week = now.AddDays(-((int)now.DayOfWeek + 3) % 7).ToString("yyyyMMdd");
                foreach (var c in doc["Characters"].AsArray())
                {
                    var s = JsonNode.Parse((string)c["StateJson"]); bool changed = false;
                    foreach (var i in sel)
                    {
                        var key = keys[i]; bool weekly = key.Contains("weekly"); if (s[weekly ? "dungeon_counts_week" : "dungeon_counts_day"]?.ToString() != (weekly ? week : day)) continue;
                        if ((int?)s[key] > 0) { s[key] = Math.Max(0, (int)s[key] - delta); changed = true; }
                    }
                    if (changed) { n++; c["StateJson"] = s.ToJsonString(); }
                }
                if (n == 0) throw new Exception("没有符合条件的已用次数，数据保持不变。"); return $"已更新 {n} 个角色";
            });
        }, true);
        T(p, "日次数在北京时间 06:00 更新，周次数在周四 06:00 更新。", 13, muted);
    }
}
