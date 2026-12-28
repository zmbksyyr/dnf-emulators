using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace SshManager;

sealed class LocalDesk : Form
{
    static readonly string root=Path.Combine(AppContext.BaseDirectory,"单机");
    static string At(string rel)=>Path.Combine(root,rel);
    readonly Label state=new(){Dock=DockStyle.Top,Height=42,Padding=new Padding(14,10,0,0),AutoEllipsis=true,Text="正在准备单机服务…",ForeColor=Color.FromArgb(23,41,75)};
    readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Style=ProgressBarStyle.Continuous,AccessibleName="单机启动总进度"};
    readonly Label percent=new(){Dock=DockStyle.Right,Width=64,TextAlign=ContentAlignment.MiddleRight,Text="0%"};
    readonly List<Button> actions=[];
    readonly Button stop=DeskButton("停止单机服务",Color.FromArgb(255,239,235),Color.FromArgb(161,54,44));
    static Button DeskButton(string title,Color fill,Color ink)
    {
        var b=new Button{Text=title,AutoSize=true,Padding=new Padding(10,4,10,4),FlatStyle=FlatStyle.Flat,
            UseVisualStyleBackColor=false,ForeColor=ink,BackColor=fill,Cursor=Cursors.Hand};
        b.FlatAppearance.BorderSize=0;
        b.EnabledChanged+=(_,_)=>b.BackColor=b.Enabled?fill:Color.FromArgb(216,222,231);
        b.Enabled=false;
        return b;
    }
    bool ready,closing;
    int gmProgress;
    string gmStage="准备资源";
    internal static (int points,string title) ResourceStage(string line)
    {
        var match=System.Text.RegularExpressions.Regex.Match(line,@"首次准备 (\d+)/(\d+)：([^…，]+)");
        if(match.Success && int.TryParse(match.Groups[1].Value,out int i) &&
           int.TryParse(match.Groups[2].Value,out int total) && total is >0 and <=100 && i>=1 && i<=total)
            return (2+21*i/total,$"{match.Groups[3].Value} {i}/{total}");
        if(line.Contains("正在建立物品检索索引"))return (28,"建立物品索引");
        if(line.Contains("正在加载物品目录"))return (25,"加载物品目录");
        if(line.Contains("缓存已命中"))return (18,"载入资源缓存");
        return (0,"");
    }
    internal void ShowStage(int value,string text,bool complete=false)
    {
        ready=complete;
        progress.Value=complete?100:Math.Clamp(value,0,99);
        percent.Text=progress.Value+"%";
        state.Text=text;
        foreach(var button in actions)button.Enabled=complete;
        stop.Enabled=complete || !busy;
        stop.Text=jobs.Any(p=>!p.HasExited) || busy ? "停止单机服务":"关闭窗口";
    }
    void Step(int value,string text)
    {
        if(progress.Value==value && state.Text==text)return;
        ShowStage(value,text);
        PlayerLink.Publish(channel,"starting",value,text);
    }
    void Failed(string text)
    {
        busy=false;
        ShowStage(0,text);
        state.ForeColor=Color.Firebrick;
        try{PlayerLink.Publish(channel,"failed",0,text);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    readonly ListBox log=new(){Dock=DockStyle.Fill,HorizontalScrollbar=true};
    readonly List<Process> jobs=[];
    readonly string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    string admin="";
    bool busy=true;
    int channel=7001;
    public static int Run()
    {
        using var mutex=new Mutex(true,@"Local\DFO115.Portable.Local",out bool first);
        if(first){
            using var desk=new LocalDesk();
            desk.Shown+=desk.StartOnShown;
            Application.Run(desk);
        }
        return 0;
    }
    internal LocalDesk()
    {
        Text="115US  ·  本地单机工作台     127.0.0.1";
        Size=new Size(850,510);MinimumSize=new Size(720,360);BackColor=Color.White;StartPosition=FormStartPosition.CenterScreen;Font=new Font("Microsoft YaHei UI",10);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=60,Padding=new Padding(10,8,10,8)};
        void Add(string title,Action action){
            bool primary=title=="打开登录器";
            var b=DeskButton(title,primary?Color.FromArgb(36,94,211):SinglePage.Canvas,primary?Color.White:Color.FromArgb(36,77,154));
            actions.Add(b);
            b.Click+=(_,_)=>{if(!ready || jobs.Any(p=>p.HasExited))return;try{action();}catch(Exception e){MessageBox.Show(this,e.Message);}};
            bar.Controls.Add(b);
        }
        Add("本机 GM 后台",()=>Process.Start(new ProcessStartInfo("http://127.0.0.1:5051/"){UseShellExecute=true}));
        Add("查看本机 GM 账号",()=>MessageBox.Show(this,admin==""?"尚未初始化":"账号  admin\n密码  "+admin,"仅供本机使用"));
        Add("打开登录器",()=>PlayerLink.Launch(PlayerLink.Locate()));
        stop.Click+=(_,_)=>Close();bar.Controls.Add(stop);
        var track=new Panel{Dock=DockStyle.Top,Height=38,Padding=new Padding(16,4,18,12)};
        track.Controls.Add(progress);track.Controls.Add(percent);
        Controls.Add(log);Controls.Add(bar);Controls.Add(track);Controls.Add(state);
        FormClosing+=(_,e)=>{
            if(busy){e.Cancel=true;return;}
            if(jobs.Any(p=>!p.HasExited)){
                if(Process.GetProcessesByName("DFO").Length>0){MessageBox.Show("请先退出游戏，等待存档写入。");e.Cancel=true;return;}
                if(MessageBox.Show("仅结束本窗口启动的单机进程。请确认已退出游戏并完成存档。","停止单机",MessageBoxButtons.OKCancel)!=DialogResult.OK){e.Cancel=true;return;}
            }
            closing=true;
            try{PlayerLink.Publish(channel,"stopped");}catch(IOException){}catch(UnauthorizedAccessException){}
            StopOwned();
        };
    }
    async void StartOnShown(object? sender,EventArgs args)
    {
        try{await StartStack();}
        catch(Exception e){
            StopOwned();
            Failed("启动失败 · "+e.Message);
            log.Items.Add(e.Message);
            try{File.WriteAllLines(At("runtime/logs/startup-failure.txt"),log.Items.Cast<string>().TakeLast(32));}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        finally{busy=false;}
    }
    void StopOwned(){
        foreach(var p in jobs.AsEnumerable().Reverse()){
            try{if(!p.HasExited){p.Kill();p.WaitForExit(5000);}}catch(Exception e){log.Items.Add(e.Message);}
        }
    }
    void StartJob(string name,params string[] args){
        var info=new ProcessStartInfo(At("bin/"+name+".exe")){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,StandardErrorEncoding=Encoding.UTF8,StandardOutputEncoding=Encoding.UTF8};
        foreach(var a in args)info.ArgumentList.Add(a);
        if(name=="gmtool"){
            info.Environment["GM_TOOL_PASSWORD"]=admin;
            info.Environment["DFO_LOCAL_GAME_HOST"]=PlayerLink.GameHost;
            info.Environment["DFO_GAME_PORT_BASE"]=PlayerLink.FirstGame.ToString();
        }
        if(name!="wireprobe")info.Environment["GM_BRIDGE_TOKEN"]=token;
        if(name=="wireprobe"){
            using var doc=JsonDocument.Parse(File.ReadAllText(At("configs/pvf-default.json")));
            foreach(var p in doc.RootElement.GetProperty("environment").EnumerateObject())info.Environment[p.Name]=p.Value.ToString();
            info.Environment["DFO_PVF_ARCHIVE"]=At("data/Script.inner.pvf");
            info.Environment["DFO_ATTENDANCE_CALENDAR"]=At("configs/attendance-calendar.json");
            info.Environment["DFO_WIRE_TEXT_UTF8"]="1";
            info.Environment["DFO_ADVERTISE_HOST"]=PlayerLink.GameHost;
            info.Environment["DFO_EQUIPMENT_CATALOG"]="pvf";
        }
        var proc=new Process{StartInfo=info,EnableRaisingEvents=true};
        void Notice(string msg){
            if(IsDisposed||!IsHandleCreated)return;
            try{
                BeginInvoke(()=>{
                    if(log.Items.Count>500)log.Items.RemoveAt(0);
                    log.Items.Add(name+"   "+msg);log.TopIndex=log.Items.Count-1;
                    if(name=="gmbridge" && busy && msg.Contains("GM_PROGRESS:")){
                        var stage=ResourceStage(msg);
                        if(stage.points>gmProgress)(gmProgress,gmStage)=stage;
                    }
                    if(proc.HasExited && ready && !closing)Failed(name+" 已退出，请停止其余服务后重试。");
                });
            }catch(InvalidOperationException){}
        }
        void Line(object _,DataReceivedEventArgs e){
            if(e.Data is string line && !System.Text.RegularExpressions.Regex.IsMatch(line,"(?i)token|password|密码|ticket|secret"))Notice(line.Replace(admin,"***").Replace(token,"***"));
        }
        proc.OutputDataReceived+=Line;proc.ErrorDataReceived+=Line;proc.Exited+=(_,_)=>Notice("进程退出");
        proc.Start();jobs.Add(proc);proc.BeginErrorReadLine();proc.BeginOutputReadLine();
    }
    void EnsureRunning()
    {
        foreach(var job in jobs)
            if(job.HasExited)throw new IOException(Path.GetFileNameWithoutExtension(job.StartInfo.FileName)+" 已退出，请检查日志。");
    }
    async Task WaitFor(params int[] ports)
    {
        var until=DateTime.UtcNow.AddMinutes(6);
        while(DateTime.UtcNow<until){
            EnsureRunning();
            var listeners=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            bool Up(int p)=>PlayerLink.HasPort(listeners,p);
            if(ports.All(Up))return;
            if(ports.Length>1){
                bool gm=Up(5052),directory=Up(channel);
                int count=Enumerable.Range(PlayerLink.FirstGame,PlayerLink.GameCount).Count(Up);
                int percent=30+(gm?30:gmProgress)+(directory?5:0)+count*20/PlayerLink.GameCount;
                Step(percent,$"GM {(gm?"已就绪":gmStage)}    ·    频道 {count}/{PlayerLink.GameCount}    ·    首次加载可能需要几分钟");
            }
            await Task.Delay(500);
        }
        var last=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
        throw new IOException("等待端口超时 "+string.Join(", ",ports.Where(p=>!PlayerLink.HasPort(last,p)).Take(6)));
    }
    internal static bool ValidGateway(JsonElement json,int pid)
    {
        string endpoint=PlayerLink.GameHost+":"+PlayerLink.FirstGame;
        return json.GetProperty("pid").GetInt32()==pid &&
            json.GetProperty("address").GetString()==endpoint && json.GetProperty("advertise").GetString()==endpoint &&
            json.GetProperty("channels").GetInt32()==PlayerLink.GameCount;
    }
    async Task VerifyGateway(int pid)
    {
        for(int i=0;;i++){
            EnsureRunning();
            try{
                using var data=JsonDocument.Parse(File.ReadAllBytes(At("runtime/logs/ready.json")));
                if(ValidGateway(data.RootElement,pid))break;
            }catch(Exception e) when(e is IOException or JsonException){}
            if(i>=24)throw new IOException("网关就绪记录不匹配，请检查本次进程、频道数量和游戏地址。");
            await Task.Delay(200);
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct=timeout.Token;
        using(var tcp=new TcpClient(AddressFamily.InterNetwork)){
            await tcp.ConnectAsync(IPAddress.Loopback,channel,ct);
            var stream=tcp.GetStream();
            foreach(var (request,response) in new[]{(11,12),(9,10),(1,3)}){
                var frame=new byte[request==11?43:11];
                frame[1]=(byte)request; frame[2]=(byte)frame.Length; frame[10]=1;
                if(request==11)RandomNumberGenerator.Fill(frame.AsSpan(11));
                await stream.WriteAsync(frame,ct);
                byte[] header=new byte[11];
                await stream.ReadExactlyAsync(header,ct);
                int len=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(2));
                if(header[0]!=1 || header[1]!=response || header[10]!=1 || len<=11 || len>1024*1024 || request==11 && len!=47)
                    throw new IOException("频道目录响应异常，请核对单机网关与频道配置。");
                await stream.ReadExactlyAsync(new byte[len-11],ct);
            }
        }
        Step(93,"核对游戏频道首帧和登录服务…");
        var expected=File.ReadAllBytes(At("configs/fixtures/channelinfo.bin"));
        using(var tcp=new TcpClient(AddressFamily.InterNetwork)){
            await tcp.ConnectAsync(PlayerLink.GameAddress,PlayerLink.FirstGame,ct);
            var actual=new byte[expected.Length];
            await tcp.GetStream().ReadExactlyAsync(actual,ct);
            if(expected.Length==0 || !actual.SequenceEqual(expected))throw new IOException("游戏首帧与本机配置不一致。");
        }
        using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false});
        using var api=JsonDocument.Parse(await http.GetByteArrayAsync("http://127.0.0.1:5051/api/launcher",ct));
        if(api.RootElement.GetProperty("status").GetString()!="online")
            throw new IOException("登录服务未识别游戏网关，请配套更新单机 bin 下的 gmtool.exe。");
        EnsureRunning();
    }
    async Task StartStack(){
        Step(3,"正在检查本机端口…");
        channel=PlayerLink.ChooseChannel(PlayerLink.Available);
        Step(7,"正在检查登录、GM 和游戏端口…");
        if(channel!=7001)log.Items.Add($"7001 已占用，单机频道自动改用 {channel}，登录器将同步使用该端口。");
        foreach(int port in PlayerLink.Ports(channel)){
            if(!PlayerLink.Available(port))throw new IOException($"本机端口 {port} 已占用或被系统保留，请检查占用后关闭本窗口重试。");
        }
        foreach(string path in new[]{"runtime/storage","runtime/logs","runtime/gm-resources","resource-cache"})Directory.CreateDirectory(At(path));
        Step(12,"正在准备单机存档…");
        string db=At("runtime/storage/dfolan.sqlite3"), storage=At("runtime/storage/local.json");
        string vault=At("runtime/storage/admin.dpapi");
        if(!File.Exists(vault)){
            var bytes=Encoding.UTF8.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(12)));
            using var stream=new FileStream(vault,FileMode.CreateNew);
            stream.Write(ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
        }
        admin=Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(vault),null,DataProtectionScope.CurrentUser));
        File.WriteAllText(storage,JsonSerializer.Serialize(new{driver="sqlite",sqlite_path=db,max_connections=4,sqlite_busy_timeout_ms=5000,durable_writes=true}));
        var channels=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(At("configs/channel.local35.json")))!;
        channels["Listen"]="127.0.0.1:"+channel;File.WriteAllText(At("runtime/channel.json"),channels.ToJsonString());
        Step(20,"正在启动登录服务和 GM 后台…");
        StartJob("gmtool","-root",root,"-storage",storage,"-bag-rules","configs/inventory.next29.json","-listen","127.0.0.1:5051","-launcher-api","-launcher-items=false","-open=false","-gmbridge-target","http://127.0.0.1:5052");
        await WaitFor(5051);
        Step(30,"正在启动游戏网关和 GM 资源服务…");
        StartJob("wireprobe","-fixture","configs/fixtures/channelinfo.bin","-responses","configs/responses.linux.json",
        "-game-listen",PlayerLink.GameHost+":"+PlayerLink.FirstGame,"-advertise-host",PlayerLink.GameHost,"-output","runtime/logs",
        "-character-storage",storage,"-channel-refresh-config","runtime/channel.json","-channel-identity",
        "-select-probe-config","configs/select-world-probe.json","-entry-basic-probe","-entry-addition-probe",
        "-town-entry-probe","configs/town-entry-probe.json","-solo-party-bootstrap","-loot-catalog","pvf",
        "-equipment-catalog","pvf","-quest-equipment-catalog","pvf",
        "-character-rules","configs/character-rules.odyssey-release.json","-progression-rules","configs/experience.compat90.json",
        "-loot-rules","configs/drop.compat90.json","-bag-rules","configs/inventory.next29.json",
        "-equipment-wear-rules","configs/equipment-wear.current35.json","-card-rules","configs/cards.compat90.json",
        "-vault-rules","configs/vault.generated.json","-account-options","configs/account-options.current35.json",
        "-tutorial-routes","configs/tutorial-routes.current35.json","-tutorial-dungeons","configs/tutorial-dungeons.current36.json");
        int gatewayPid=jobs[^1].Id;
        StartJob("gmbridge","-root",root,"-storage",storage,"-client-dir",At("data"),"-client-pvf",At("data/Script.pvf"),"-bag-rules","configs/inventory.next29.json","-resource-seeds",At("gm-seeds"),"-listen","127.0.0.1:5052","-open=false","-no-icons=true");
        await WaitFor(PlayerLink.Ports(channel).ToArray());
        Step(88,"核对本次网关和频道目录响应…");
        await VerifyGateway(gatewayPid);
        var summary=$"单机服务已就绪    ·    登录 5051    ·    频道 {channel}    ·    游戏 {PlayerLink.GameHost}:7101–7146";
        PlayerLink.Publish(channel,"ready",100,summary);
        ShowStage(100,summary,true);
    }
}