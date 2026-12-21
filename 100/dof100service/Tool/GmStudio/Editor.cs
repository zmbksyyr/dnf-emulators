using System.Diagnostics;

namespace S9A1.GmStudio;

internal sealed class Editor : Form
{
    readonly Session session;
    readonly TextBox history=new(){Multiline=true,ReadOnly=true,BorderStyle=BorderStyle.None,ScrollBars=ScrollBars.Vertical};
    readonly Button launch=new(){Text="打开 GM 网页"},save=new(){Text="只保存副本并退出"},apply=new(){Text="写回本服并退出"},files=new(){Text="查看存档和记录"};
    bool busy=true,done,started;
    Uri? url;
    public Editor(string dist)
    {
        Text="S9A1  ·  GM 完整版";Font=new Font("Microsoft YaHei UI",10);
        BackColor=Color.FromArgb(28,28,35);ForeColor=Color.FromArgb(230,227,219);
        ClientSize=new Size(710,330);StartPosition=FormStartPosition.CenterScreen;
        MinimumSize=Size;MaximizeBox=false;FormBorderStyle=FormBorderStyle.FixedSingle;
        var title=new Label{Text="存档副本  /  GM 编辑",Font=new Font(Font.FontFamily,16,FontStyle.Bold),
            AutoSize=true,ForeColor=Color.FromArgb(232,200,145),Location=new(20,14)};
        var note=new Label{Text="关闭浏览器不会自动写回。写回前请停止 S9A1，编辑期间原档如有变化，程序会拒绝覆盖。",AutoSize=true,Location=new(22,58)};
        history.SetBounds(24,95,660,151);history.BackColor=BackColor;history.ForeColor=ForeColor;
        Controls.AddRange([title,note,history]);
        int left=22;
        foreach(var b in new[]{launch,files,save,apply})
        {
            b.SetBounds(left,264,157,42);left+=169;b.FlatStyle=FlatStyle.Flat;
            b.FlatAppearance.BorderColor=Color.FromArgb(113,98,73);b.Enabled=false;Controls.Add(b);
        }
        apply.BackColor=Color.FromArgb(102,69,37);
        void Log(string line)=>BeginInvoke(()=>history.AppendText(line+Environment.NewLine));
        session=new Session(dist,Log);
        launch.Click+=(_,_)=>Open();
        files.Click+=(_,_)=>Process.Start(new ProcessStartInfo(session.Archive){UseShellExecute=true});
        save.Click+=async(_,_)=>await Finish(false);
        apply.Click+=async(_,_)=>await Finish(true);
        FormClosing+=async(_,e)=>{if(done)return;e.Cancel=true;if(!busy)await Finish(false);};
        Shown+=async(_,_)=>{
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6));
                url=await Task.Run(()=>session.StartAsync(timeout.Token));
                started=true;
                launch.Enabled=apply.Enabled=true;
                Open();
            }
            catch(Exception error){Log("无法启动或打开网页。"+error.Message);}
            finally
            {
                files.Enabled=Directory.Exists(session.Archive);save.Enabled=true;busy=false;
                if(!started)save.Text="关闭";
            }
        };
    }
    void Open()
    {
        try{if(url!=null)Process.Start(new ProcessStartInfo(url.ToString()){UseShellExecute=true});}
        catch{history.AppendText("请在浏览器打开 "+url+Environment.NewLine);}
    }
    async Task Finish(bool publish)
    {
        if(busy)return;
        if(publish&&MessageBox.Show("将编辑后的整份副本保存到 S9A1。校验通过后会替换本服全部账号与角色，保留编辑前备份。确定继续吗？",
            Text,MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        busy=true;
        save.Enabled=apply.Enabled=launch.Enabled=false;
        try
        {
            if(started)await Task.Run(()=>session.FinishAsync(publish));
            await session.DisposeAsync();
            if(publish)MessageBox.Show("已保存到 S9A1，编辑前备份和操作记录保存在\r\n"+session.Archive,Text);
            done=true;Close();
        }
        catch(Exception ex)
        {
            history.AppendText("保存未确认。"+ex.Message+Environment.NewLine);
            MessageBox.Show(ex.Message+"\r\n工作区保留在 "+session.Archive,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            save.Enabled=true;apply.Enabled=started;busy=false;
        }
    }
}
