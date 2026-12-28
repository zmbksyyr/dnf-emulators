using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Star;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(true,@"Local\StarLauncher_"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(AppContext.BaseDirectory.ToUpperInvariant())))[..16],out bool own);
        if(!own){MessageBox.Show("登录器已打开，请从任务栏切换。");return;}
        try {Application.Run(new Launcher());}
        catch(Exception ex){MessageBox.Show(ex.GetBaseException().Message,"登录器启动失败");}
    }
}

static class Settings
{
    public static readonly string Home=AppContext.BaseDirectory;
    public static readonly string PathName=Path.Combine(Home,"Config","launcher.json");
    public static JsonObject Read()=>File.Exists(PathName)
        ?JsonNode.Parse(File.ReadAllText(PathName))!.AsObject():new JsonObject();
    public static (string Host,int Port) Address(JsonObject cfg)
    {
        string host=cfg["server"]?["host"]?.GetValue<string>()??"127.0.0.1";
        int port=cfg["server"]?["port"]?.GetValue<int>()??7001;
        if(cfg["serverAddress"]?.GetValue<string>().Split(':') is [var name,var value] && int.TryParse(value,out var p))
            (host,port)=(name,p);
        if(cfg["mode"]?.GetValue<string>()=="local")host="127.0.0.1";
        if(port is <1 or >65535)throw new InvalidDataException("请检查频道端口。");
        return (host,port);
    }
    public static void Save(string? ip=null,string? account=null)
    {
        var cfg=Read();
        if(ip!=null)
        {
            if(!IPAddress.TryParse(ip,out var addr)||addr.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||addr.ToString()!=ip||addr.Equals(IPAddress.Any)||addr.Equals(IPAddress.Broadcast))
                throw new InvalidDataException("请输入有效的服务器 IPv4 地址");
            int port=Address(cfg).Port;
            cfg["mode"]="online";
            cfg["serverAddress"]=$"{ip}:{port}";
            cfg["server"]??=new JsonObject();
            cfg["server"]!["host"]=ip;
            cfg["server"]!["port"]=port;
        }
        if(account!=null)cfg["account"]=account;
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        var temp=PathName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,cfg.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
            File.Move(temp,PathName,true);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
}

// Load the installed bridge in this process. Auth and DNF share the same launcher PID.
// No extra TCP listener or persistent copy of the password.
static class Bridge
{
    static readonly Assembly Lib=Assembly.LoadFrom(Path.Combine(Settings.Home,"DnfBridge.dll"));
    static Type TypeOf(string t)=>Lib.GetType("DnfLauncher."+t,true)!;
    static object? Call(string t,string name,params object[] args)=>
        (TypeOf(t).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public)
         ??throw new MissingMethodException(t,name)).Invoke(null,args);
    public static string Root=>Path.GetFullPath(Path.Combine(Settings.Home,".."));
    internal static void RequireClosed()
    {
        if(!File.Exists(Path.Combine(Root,"DNF.exe")))throw new FileNotFoundException("客户端目录缺少 DNF.exe");
        foreach(var p in Process.GetProcessesByName("DNF"))
        {
            using(p)
            {
                if(p.HasExited)continue;
                string? path;
                try{path=p.MainModule?.FileName;}catch{path=null;}
                if(path==null||string.Equals(path,Path.Combine(Root,"DNF.exe"),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("客户端正在运行或加载中，请勿重复启动。");
            }
        }
    }
    public static void Prepare()
    {
        RequireClosed();
        // Guard may take several seconds. Run before the short verified-login window.
        Call("V34Cache","Guard",Root);
    }
    public static string? Authenticate(bool register,string user,string pass,string expectedHost)
    {
        var auth=TypeOf("AuthClient");
        if(!string.Equals((string?)auth.GetProperty("AuthHost")!.GetValue(null),expectedHost,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("服务器地址不一致，请重新选择大区。");
        var result=Call("AuthClient",register?"Register":"Login",user,pass)!;
        var type=result.GetType();
        return (bool)type.GetProperty("Ok")!.GetValue(result)!?null:(string?)type.GetProperty("DisplayText")!.GetValue(result)??"验证失败";
    }
    public static Process Launch(string host,int port,string user)=>
        (Process)Call("ClientLauncher","Launch",Root,host,port,user)!;
}

sealed partial class Launcher:Form
{
    const string Origin="https://star.invalid/";
    readonly WebView2 view=new(){Dock=DockStyle.Fill,DefaultBackgroundColor=Color.FromArgb(11,9,26)};
    bool busy;
    string selected="";
    static void Log(string text)
    {
        try {var dir=Directory.CreateDirectory(Path.Combine(Settings.Home,"Logs"));File.AppendAllText(Path.Combine(dir.FullName,"star.log"),$"{DateTimeOffset.Now:O} {text}\r\n");}catch{}
    }
    public Launcher()
    {
        Text="地下城与勇士 · 星空登录器";
#if CHECK
        if(File.Exists(Path.Combine(Settings.Home,"sandbox.flag"))){Opacity=0;ShowInTaskbar=false;}
#endif
        FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.CenterScreen;
        BackColor=view.DefaultBackgroundColor;AutoScaleMode=AutoScaleMode.None;
        var scr=Screen.PrimaryScreen!.WorkingArea;
        double scale=Math.Min(1,Math.Min(scr.Width/1200d,scr.Height/690d));
        ClientSize=new Size((int)(1200*scale),(int)(690*scale));
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Controls.Add(view);
        Shown+=async (_,_)=>{try{await Init();}catch(Exception e){Log("init "+e.ToString());MessageBox.Show(e.GetBaseException().Message,"登录器启动失败");Close();}};
    }
    async Task Init()
    {
        Log("init");var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DNF100","StarWeb");
#if CHECK
        if(File.Exists(Path.Combine(Settings.Home,"sandbox.flag")))folder=Path.Combine(Settings.Home,"TestWebView");
#endif
        var env=await CoreWebView2Environment.CreateAsync(null,folder);
        await view.EnsureCoreWebView2Async(env);
        var core=view.CoreWebView2;
        core.Settings.AreDevToolsEnabled=false;
        core.Settings.AreDefaultContextMenusEnabled=false;
        core.Settings.AreBrowserAcceleratorKeysEnabled=false;
        core.Settings.IsZoomControlEnabled=false;
        core.Settings.IsPasswordAutosaveEnabled=false;
        core.Settings.IsGeneralAutofillEnabled=false;
        core.Settings.AreHostObjectsAllowed=false;
        core.NewWindowRequested+=(_,e)=>e.Handled=true;
        core.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=Origin;
        core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        var assembly=typeof(Launcher).Assembly;
        var files=assembly.GetManifestResourceNames().ToDictionary(x=>x.Replace('\\','/'));
        core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        core.WebResourceRequested+=(_,e)=>{
            var url=e.Request.Uri;
            string file=url==Origin?"index.html":url.StartsWith(Origin,StringComparison.Ordinal)?url[Origin.Length..]:"";
            if(!files.TryGetValue(file,out var key)){e.Response=env.CreateWebResourceResponse(null,404,"Not found","");return;}
            string type=file=="index.html"?"text/html; charset=utf-8":"image/png";
            var ms=new MemoryStream();using(var src=assembly.GetManifestResourceStream(key)!)src.CopyTo(ms);ms.Position=0;
            e.Response=env.CreateWebResourceResponse(ms,200,"OK","Content-Type: "+type+"\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; form-action 'none'; base-uri 'none'");
        };
        core.WebMessageReceived+=async (_,e)=>{
            if(e.Source!=Origin)return;
            try{await Dispatch(JsonNode.Parse(e.WebMessageAsJson)!.AsObject());}
            catch(Exception ex){Log("failure "+ex.GetBaseException().GetType().Name);Reply("error",ex.GetBaseException().Message);}
        };
        core.Navigate(Origin);
    }
    void Reply(string action,string text="",string account="")
    {
        if(!IsDisposed&&!Disposing)view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{action,text,account}));
    }
    [DllImport("user32.dll")]static extern bool ReleaseCapture();
    [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr h,int m,IntPtr w,IntPtr l);
    async Task Dispatch(JsonObject cmd)
    {
        string Get(string key)=>cmd[key]?.GetValue<string>()??"";
        string action=Get("action");
        switch(action)
        {
            case "min":WindowState=FormWindowState.Minimized;return;
            case "close":Close();return;
            case "drag":ReleaseCapture();SendMessage(Handle,0xA1,2,0);return;
            case "ready":
                var cfg=Settings.Read();selected=Settings.Address(cfg).Host;
                Reply("init",selected,cfg["account"]?.GetValue<string>()??"");
                Log("ready");
#if CHECK
                await CheckUi();
#endif
                return;
        }
        if(action is "plugins" or "savePlugins")
        {
            if(busy){Reply("pluginError","请先退出游戏，等待登录器空闲");return;}
            busy=true;
            try
            {
                if(action=="plugins")Reply("pluginList",JsonSerializer.Serialize(PluginSettings.Read()));
                else
                {
                    PluginSettings.Save(cmd["edits"]?.AsObject()??throw new InvalidDataException("没有要保存的设置"));
                    Log("plugin-settings saved");
                    Reply("pluginsSaved","插件设置已保存，下次启动游戏生效");
                }
            }
            catch(Exception ex)
            {
                Log("plugin-settings failed "+ex.GetType().Name);
                Reply("pluginError",ex is IOException or UnauthorizedAccessException?"文件被占用或不可写，请退出游戏后重试":ex.Message);
            }
            finally{busy=false;}
            return;
        }
        if(busy)return;
        if(action=="ip")
        {
            var value=Get("ip").Trim();
            Settings.Save(ip:value);selected=value;
            Reply("saved",value);return;
        }
        if(action is not ("register" or "login"))return;
        busy=true;
        try
        {
            bool reg=action=="register";
            string account=Get("account").Trim(),pass=Get("password");
            if(account.Length is <1 or >30||account.Any(c=>c<'!'||c>'~')||pass.Length is <1 or >64)
                throw new InvalidDataException("账号限 1–30 个可见英文字符，密码限 1–64 个字符");
            var (host,port)=Settings.Address(Settings.Read());
            if(host!=selected)throw new InvalidOperationException("大区已变更，请重新选择服务器。");
            Reply("status",reg?"正在注册…":"正在检查客户端…");
            if(!reg)await Task.Run(Bridge.Prepare);
            if(IsDisposed)return;
            Reply("status",reg?"正在注册…":"正在验证账号…");
            var failure=await Task.Run(()=>Bridge.Authenticate(reg,account,pass,host));
            pass="";
            if(IsDisposed)return;
            if(failure!=null){Reply("error",failure);return;}
            if(reg){Reply("registered","注册成功，请登录",account);return;}
            Reply("status","正在启动游戏，请稍候…");
            using var process=await Task.Run(()=>Bridge.Launch(host,port,account));
            try{Settings.Save(account:cmd["remember"]?.GetValue<bool>()==true?account:"");}catch{Log("account-save-failed");}
            await MonitorGame(process);
        }
        finally{busy=false;}
    }
    async Task MonitorGame(Process game)
    {
        var clock=Stopwatch.StartNew();bool visible=false;
        Log($"started pid={game.Id}");
        var startup=new StartupTrace();
        while(!game.HasExited&&!IsDisposed)
        {
            game.Refresh();
            if(clock.ElapsedMilliseconds<2000)await Task.Run(()=>startup.Sample(game));
            if(IsDisposed)return;
            if(!visible && game.MainWindowHandle!=IntPtr.Zero && clock.Elapsed.TotalSeconds>=5)
            {
                visible=true;Log($"window pid={game.Id} ms={clock.ElapsedMilliseconds}");
                Reply("running","游戏已启动");
                WindowState=FormWindowState.Minimized;
            }
            if(!visible&&clock.Elapsed.TotalSeconds>15)Reply("status",$"客户端加载中 · {(int)clock.Elapsed.TotalSeconds} 秒");
            await Task.Delay(clock.ElapsedMilliseconds<500?50:600);
        }
        if(IsDisposed)return;
        string code=$"0x{unchecked((uint)game.ExitCode):X8}";
        Log($"exit pid={game.Id} code={code} ms={clock.ElapsedMilliseconds} window={visible}");
        if(unchecked((uint)game.ExitCode)==0xC0000005 && clock.Elapsed.TotalSeconds<10)
            Log($"startup-exception pid={game.Id} "+startup.Describe(Path.Combine(Bridge.Root,"runtime","Logs"),game.Id));
        if(!visible||game.ExitCode!=0)
        {
            WindowState=FormWindowState.Normal;
            Reply("error",(visible?"游戏异常退出 ":"客户端启动后退出 ")+code);
        }
        else Reply("idle","游戏已退出");
    }
}
