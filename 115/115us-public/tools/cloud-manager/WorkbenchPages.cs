using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace SshManager;

public sealed partial class MainForm
{
    internal SinglePage Home { get; } = new();
    readonly Panel external = new() { Dock = DockStyle.Fill, AutoScroll = true, Visible = false };
    readonly FolderTab localTab = new("单机", false), cloudTab = new("外网", true);
    bool loadedCloud;
    internal bool OnLocalPage => localTab.Selected;

    void BuildPages(TableLayoutPanel layout)
    {
        var strip = new Panel { Height = 68, Dock = DockStyle.Top, BackColor = Color.FromArgb(22,34,61) };
        strip.Controls.AddRange([localTab, cloudTab]);
        localTab.SetBounds(28,18,138,50);
        cloudTab.SetBounds(170,18,138,50);
        localTab.Click += (_,_) => SelectPage(false);
        cloudTab.Click += (_,_) => SelectPage(true);
        strip.Paint += (_,e) => {
            float scale=strip.DeviceDpi/96f;
            var g=e.Graphics;
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            float right=strip.ClientSize.Width/scale-30;
            using var brush=new SolidBrush(Color.FromArgb(114,221,244));
            using var font=new Font("Segoe UI",21,FontStyle.Bold,GraphicsUnit.Pixel);
            using var name=new Font("Microsoft YaHei UI",16,FontStyle.Bold,GraphicsUnit.Pixel);
            using var ver=new Font("Segoe UI",14,FontStyle.Regular,GraphicsUnit.Pixel);
            g.DrawString("115US",font,brush,right-193,18);
            g.DrawString("工作台",name,Brushes.White,right-115,22);
            g.DrawString("v2.2.2",ver,Brushes.LightSteelBlue,right-45,25);
        };
        Home.Dock=DockStyle.Fill;
        layout.Dock = DockStyle.Top;
        layout.MinimumSize = new Size(790,760);
        external.SizeChanged += (_,_) => layout.Height = Math.Max(layout.MinimumSize.Height, external.ClientSize.Height);
        external.Controls.Add(layout);
        Controls.AddRange([Home,external,strip]);
        SelectPage(false);
    }

    internal void SelectPage(bool cloud)
    {
        localTab.Selected=!cloud;
        cloudTab.Selected=cloud;
        Home.Visible=!cloud;
        external.Visible=cloud;
        if(cloud && !loadedCloud) { loadedCloud=true; LoadSettings(); }
        if(!cloud && Visible) Home.RefreshListeners();
        Text=cloud ? "115US 工作台  ·  外网" : "115US 工作台  ·  单机";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if(key is (Keys.Control | Keys.Tab) or (Keys.Control | Keys.Shift | Keys.Tab))
        {
            SelectPage(OnLocalPage);
            (OnLocalPage ? localTab : cloudTab).Focus();
            return true;
        }
        return base.ProcessCmdKey(ref msg,key);
    }
}

sealed class FolderTab : Button
{
    readonly bool globe;
    bool selected, hover;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Selected
    {
        get => selected;
        set { selected=value; AccessibleDescription=value?"当前页":"切换页面"; Invalidate(); }
    }
    public FolderTab(string title,bool cloud)
    {
        globe=cloud; Text=title; AccessibleName=title; AccessibleRole=AccessibleRole.PageTab;
        Cursor=Cursors.Hand; FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer,true);
    }
    protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Parent!.BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(Width/138f,Height/50f);
        using var path=new GraphicsPath();
        path.AddArc(0,0,20,20,180,90);path.AddLine(10,0,113,0);
        path.AddBezier(113,0,123,0,123,5,126,13);path.AddLine(126,13,138,51);path.AddLine(138,51,0,51);path.CloseFigure();
        using var fill=new SolidBrush(Selected ? SinglePage.Canvas : hover ? Color.FromArgb(55,80,123) : Color.FromArgb(39,56,89));
        g.FillPath(fill,path);
        Color ink=Selected ? Color.FromArgb(30,82,188) : Color.FromArgb(211,226,250);
        using var pen=new Pen(ink,1.8f);
        if(globe){
            g.DrawEllipse(pen,32,16,18,18);g.DrawEllipse(pen,37,16,8,18);g.DrawLine(pen,32,25,50,25);
        }else{
            g.DrawRectangle(pen,31,16,21,14);g.DrawLine(pen,41,30,41,34);g.DrawLine(pen,35,34,47,34);
        }
        using var font=new Font("Microsoft YaHei UI",17,FontStyle.Bold,GraphicsUnit.Pixel);
        using var text=new SolidBrush(ink);
        g.DrawString(Text,font,text,60,13);
        if(Focused && ShowFocusCues)g.DrawRectangle(pen,21,8,86,34);
    }
}

sealed class SinglePage : Panel
{
    internal const string GroupNumber="";
    internal static readonly Color Canvas=Color.FromArgb(239,244,251);
    static readonly Color Navy=Color.FromArgb(23,41,75), Muted=Color.FromArgb(91,112,144), Accent=Color.FromArgb(36,94,211);
    readonly System.Windows.Forms.Timer poll=new(){ Interval=1000 }, copied=new(){Interval=1800};
    readonly Bitmap qr,avatar;
    readonly PictureBox scan=new(){Cursor=Cursors.Hand,SizeMode=PictureBoxSizeMode.Zoom,AccessibleName="放大 QQ 群二维码",BackColor=Color.FromArgb(244,250,255)};
    readonly Button browse=ActionButton("选择客户端",Canvas,Accent);
    readonly TextBox client=new(){ReadOnly=true,BackColor=Color.White,BorderStyle=BorderStyle.FixedSingle,AccessibleName="客户端目录",Font=new Font("Microsoft YaHei UI",10)};
    readonly Button start=ActionButton("启动单机服务",Accent,Color.White);
    readonly Button launcher=ActionButton("打开登录器",Color.White,Navy);
    readonly Button gm=ActionButton("本机 GM 后台",Canvas,Accent);
    readonly Button saves=ActionButton("打开存档目录",Canvas,Accent);
    readonly Button copy=ActionButton("复制群号",Color.FromArgb(228,240,255),Accent);
    readonly int[] ports=[5051,5052,7001,7101];
    readonly string[] names=["登录服务","GM 资源","频道目录","游戏网关"];
    readonly bool[] listening=new bool[4];
    bool unavailable;
    string? localState;
    int progress;
    long openingUntil;
    internal void ApplyStatus(string? status,int value,bool healthy)
    {
        localState=status;
        bool waiting=status=="starting", ready=status=="ready" && healthy;
        progress=ready?100:waiting?Math.Clamp(value,0,99):0;
        foreach(var button in new[]{start,browse,saves,copy,launcher,gm}){
            button.Enabled=(button==launcher || button==gm)?ready:!waiting;
            button.BackColor=!button.Enabled?Color.FromArgb(209,216,226)
                :button==start?Accent:button==launcher?Color.White:button==copy?Color.FromArgb(228,240,255):Canvas;
        }
        scan.Enabled=client.Enabled=!waiting;
        start.Text=waiting?"启动中…":DeskOpen()?"打开单机管理":"启动单机服务";
        poll.Interval=waiting?400:1200;
        Invalidate();
    }
    float scale=1;
    Rectangle hero,details,group;
    internal Bitmap QrImage=>qr;
    internal SinglePage()
    {
        DoubleBuffered=true; ResizeRedraw=true; BackColor=Canvas;
        using var stream=typeof(SinglePage).Assembly.GetManifestResourceStream("GroupCard.png")!;
        using var card=new Bitmap(stream);
        qr=card.Clone(new Rectangle(7,74,236,222),card.PixelFormat);
        avatar=card.Clone(new Rectangle(25,20,40,40),card.PixelFormat);
        scan.Image=qr;
        client.Text=PlayerLink.Locate();
        client.PlaceholderText="选择含 DFO.exe 的文件夹";
        Controls.AddRange([browse,client,start,launcher,gm,saves,copy,scan]);
        ApplyStatus(null,0,false);
        bool Choose(){
            using var dlg=new FolderBrowserDialog{Description="选择包含 DFO.exe 和 Script.pvf 的文件夹",UseDescriptionForTitle=true,ShowNewFolderButton=false};
            if(Directory.Exists(client.Text))dlg.InitialDirectory=client.Text;
            if(dlg.ShowDialog(this)!=DialogResult.OK)return false;
            PlayerLink.Save(dlg.SelectedPath);
            client.Text=dlg.SelectedPath;
            client.SelectionStart=client.Text.Length;client.ScrollToCaret();
            return true;
        }
        bool HasClient()=>File.Exists(Path.Combine(client.Text,"DFO.exe"))&&File.Exists(Path.Combine(client.Text,"Script.pvf"));
        browse.Click+=(_,_)=>TryAction(()=>Choose());
        client.DoubleClick+=(_,_)=>browse.PerformClick();
        start.Click+=(_,_)=>TryAction(()=>{if(DeskOpen()||HasClient()||Choose())StartLocal();});
        launcher.Click+=(_,_)=>TryAction(()=>{
            RefreshListeners();if(!launcher.Enabled)return;
            if(!HasClient()&&!Choose())return;
            PlayerLink.Launch(client.Text);
        });
        gm.Click+=(_,_)=>TryAction(()=>{
            RefreshListeners();
            if(!gm.Enabled)throw new IOException("请先启动单机服务，并等待本机 GM 就绪。");
            Process.Start(new ProcessStartInfo("http://127.0.0.1:5051/"){UseShellExecute=true});
        });
        saves.Click+=(_,_)=>TryAction(()=>{
            string dir=Path.Combine(AppContext.BaseDirectory,"单机","runtime","storage");
            if(!Directory.Exists(dir))throw new IOException("首次启动单机服务后，工作台会自动生成存档目录。");
            Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
        });
        copy.Click+=(_,_)=>TryAction(()=>{
            Clipboard.SetText(GroupNumber);
            copy.Text="已复制群号"; copied.Stop();copied.Start();
        });
        copied.Tick+=(_,_)=>{copied.Stop();copy.Text="复制群号";};
        scan.Click+=(_,_)=>{
            using var zoom=new Form{Text="DFO-115  ·  QQ 群 "+GroupNumber,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(472,444),MaximizeBox=false,MinimizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog};
            zoom.Controls.Add(new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,Image=qr});
            zoom.ShowDialog(this);
        };
        poll.Tick+=(_,_)=>RefreshListeners();
        VisibleChanged+=(_,_)=>poll.Enabled=Visible;
        HandleCreated+=(_,_)=>poll.Enabled=Visible;
    }
    static Button ActionButton(string title, Color background, Color foreground)
    {
        var b=new Button{Text=title,FlatStyle=FlatStyle.Flat,ForeColor=foreground,BackColor=background,
            Cursor=Cursors.Hand,Font=new Font("Microsoft YaHei UI",10,FontStyle.Bold),UseVisualStyleBackColor=false};
        b.FlatAppearance.BorderSize=0;
        return b;
    }
    void TryAction(Action action){
        try {action();}catch(Exception e){MessageBox.Show(this,e.Message,"单机工作台",MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")]static extern bool ShowWindow(IntPtr handle,int cmd);
    static bool DeskOpen()
    {
        if(!Mutex.TryOpenExisting(@"Local\DFO115.Portable.Local",out var handle))return false;
        handle.Dispose();
        return true;
    }
    void StartLocal()
    {
        string exe=Application.ExecutablePath;
        foreach(var proc in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        using(proc){
            if(proc.MainWindowTitle.StartsWith("115US  ·  本地单机工作台",StringComparison.Ordinal)){
                ShowWindow(proc.MainWindowHandle,9);SetForegroundWindow(proc.MainWindowHandle);return;
            }
        }
        if(!File.Exists(Path.Combine(AppContext.BaseDirectory,"单机","bin","wireprobe.exe")))
            throw new IOException("未找到单机组件。请将更新包中的工作台程序放回原工作台目录。");
        using var launched=Process.Start(new ProcessStartInfo(exe,"--local"){UseShellExecute=false,WorkingDirectory=AppContext.BaseDirectory})
            ??throw new IOException("单机工作台未能打开。");
        openingUntil=Environment.TickCount64+10000;
        ApplyStatus("starting",0,false);
    }
    internal void RefreshListeners()
    {
        var current=PlayerLink.Current();
        if(current!=null)openingUntil=0;
        bool healthy=false;
        ports[2]=current?.channel??7001;
        try{
            var endpoints=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            for(int i=0;i<ports.Length;i++)listening[i]=PlayerLink.HasPort(endpoints,ports[i]);
            healthy=current?.state=="ready" && PlayerLink.Ports(current.channel).All(p=>PlayerLink.HasPort(endpoints,p));
            unavailable=false;
        }catch(NetworkInformationException){unavailable=true;Array.Clear(listening);}
        ApplyStatus(current?.state??(Environment.TickCount64<openingUntil?"starting":null),current?.progress??0,healthy);
    }
    protected override void Dispose(bool disposing){
        if(disposing){poll.Dispose();copied.Dispose();qr.Dispose();avatar.Dispose();}
        base.Dispose(disposing);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if(scan==null||ClientSize.Width<100||ClientSize.Height<100)return;
        scale=Math.Max(.75f,Math.Min(DeviceDpi/96f,Math.Min(ClientSize.Width/840f,ClientSize.Height/496f)));
        int width=Math.Min(1320,(int)(ClientSize.Width/scale)), height=Math.Min(782,(int)(ClientSize.Height/scale));
        int margin=width<950?18:28, gap=20, right=Math.Clamp(width/3,275,354);
        int x=((int)(ClientSize.Width/scale)-width)/2+margin, y=((int)(ClientSize.Height/scale)-height)/2+margin;
        int left=width-2*margin-right-gap, h=height-margin*2;
        int baseHeight=Math.Clamp(h/3,184,228);
        hero=new(x,y,left,h-baseHeight-gap);
        details=new(x,hero.Bottom+gap,left,baseHeight);
        group=new(hero.Right+gap,y,right,h);
        void Place(Control c,int a,int b,int w,int h){
            c.SetBounds((int)(a*scale),(int)(b*scale),(int)(w*scale),(int)(h*scale));
        }
        int inset=left<600?24:34, buttonHeight=h<540?40:46;
        int row=hero.Bottom-inset-buttonHeight;
        int fieldWidth=Math.Min(510,left-2*inset);
        Place(client,x+inset,row-48,fieldWidth-118,28);
        Place(browse,x+inset+fieldWidth-108,row-53,108,36);
        Place(start,x+inset,row,158,buttonHeight);Place(launcher,x+inset+172,row,134,buttonHeight);
        Place(gm,x+inset,details.Bottom-60,150,38);Place(saves,x+inset+162,details.Bottom-60,146,38);
        int qrWidth=Math.Min(right-34,Math.Min(292,h-218));
        int qrHeight=(int)Math.Round(qrWidth*222.0/236);
        Place(scan,group.X+(right-qrWidth)/2,group.Y+126+(h-226-qrHeight)/2,qrWidth,qrHeight);
        Place(copy,group.X+30,group.Bottom-66,right-60,42);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if(hero.Width<=0)return;
        Graphics g=e.Graphics;g.ScaleTransform(scale,scale);g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        void LabelAt(string text,float x,float y,float size,Color color,bool bold=false,bool center=false){
            using var f=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
            using var brush=new SolidBrush(color);
            if(center)x-=g.MeasureString(text,f).Width/2;
            g.DrawString(text,f,brush,x,y);
        }
        using var divider=new Pen(Color.FromArgb(224,232,243));
        foreach(var r in new[]{details,group}){
            g.FillRectangle(Brushes.White,r);g.DrawRectangle(divider,r);
        }
        Landscape.Draw(g,hero);
        int inset=hero.Width<600?24:34;
        int x=hero.X+inset, y=hero.Y+inset;
        LabelAt("127.0.0.1",x,y,16,Color.FromArgb(134,231,249),true);
        LabelAt("本地单机",x-3,y+32,hero.Height<295?32:40,Color.White,true);
        LabelAt("选择客户端，启动服务后点击「打开登录器」。",x,y+(hero.Height<295?87:102),15,Color.FromArgb(225,236,255));
        int top=details.Y+17;
        LabelAt("本机服务",x,top,19,Navy,true);
        string note=localState switch{
            "ready" when launcher.Enabled=>"已就绪，可以打开登录器",
            "starting"=>$"正在启动    {progress}%",
            "failed"=>"启动失败，请查看单机管理窗口",
            "ready"=>"服务中断，请检查单机窗口",
            _ when listening[2]=>"7001 已占用，启动时自动改用备用端口",
            _=>"端口监听状态"
        };
        LabelAt(note,x+100,top+5,13,Muted);
        if(localState=="starting" || launcher.Enabled){
            int barWidth=details.Width-2*inset;
            using var track=new SolidBrush(Canvas);
            using var fill=new SolidBrush(launcher.Enabled?Color.FromArgb(16,179,132):Accent);
            g.FillRectangle(track,x,top+31,barWidth,5);
            g.FillRectangle(fill,x,top+31,barWidth*progress/100f,5);
        }
        for(int i=0;i<ports.Length;i++){
            int xx=x+i*(details.Width-inset*2)/4, yy=details.Y+details.Height/2-33;
            if(i>0)g.DrawLine(divider,xx-12,yy,xx-12,yy+43);
            LabelAt(names[i],xx,yy-3,15,Navy,true);
            bool other=listening[i]&&(localState is null or "failed");
            using var dot=new SolidBrush(other?Color.FromArgb(229,144,35):listening[i]?Color.FromArgb(16,179,132):Color.FromArgb(177,192,213));
            g.FillEllipse(dot,xx+3,yy+29,8,8);
            LabelAt(ports[i]+(unavailable?" 未知":other?" 已占用":listening[i]?" 监听中":" 未监听"),xx+15,yy+23,details.Width<570?12:13,Muted);
        }
        int gx=group.X+26, gy=group.Y;
        LabelAt("群交流",gx,gy+19,21,Navy,true);
        g.DrawLine(divider,gx,gy+60,group.Right-26,gy+60);
        g.DrawImage(avatar,gx,gy+79,40,40);
        LabelAt("DFO-115",gx+52,gy+72,18,Navy,true);
        LabelAt("QQ 群号  "+GroupNumber,gx+52,gy+99,15,Muted);
        LabelAt("用 QQ 扫码入群，点击二维码可放大",group.X+group.Width/2,group.Bottom-101,13,Muted,false,true);
    }
}
