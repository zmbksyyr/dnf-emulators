#if CHECK
using Microsoft.Web.WebView2.Core;
namespace Star;
sealed partial class Launcher
{
    async Task CheckUi()
    {
        var home=Settings.Home;
        if(!File.Exists(Path.Combine(home,"sandbox.flag")))return;
        string trace=Path.Combine(home,"check.log");
        async Task Test(string code)
        {
            if(await view.ExecuteScriptAsync(code)!="true")throw new Exception("check failed");
        }
        async Task Until(string code)
        {
            for(int i=0;i<100;i++){if(await view.ExecuteScriptAsync(code)=="true")return;await Task.Delay(150);}
            throw new Exception("timeout: "+code);
        }
        async Task Capture(string name)
        {
            await Task.Delay(300);
            using var file=File.Create(Path.Combine(home,name+".png"));
            await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }
        try
        {
            await Task.Delay(500);
            await Capture("home");
            await Test("document.images[0].naturalWidth>0");
            if(selected!="127.0.0.2")
            {
                await Test("el('change').click();ip.value='256.0.1.1';dlg.querySelector('form').requestSubmit();dlg.open&&el('msg').textContent.includes('IPv4')");
                await view.ExecuteScriptAsync("ip.value='127.0.0.2';dlg.querySelector('form').requestSubmit()");
                await Until("!dlg.open&&selectedHost==='127.0.0.2'");
                File.AppendAllText(trace,"PASS address saved\n");
            }
            else
            {
                await Test("el('change').click();ip.value==='127.0.0.2'");
                await Test("ip.value='127.0.0.5';el('cancel').click();selectedHost==='127.0.0.2'");
                if(Settings.Address(Settings.Read()).Port!=7099 || Settings.Read()["other"]!.GetValue<int>()!=42)throw new Exception("settings");
                File.AppendAllText(trace,"PASS restart, cancel, port and unrelated configuration\n");
                if(!File.Exists(Path.Combine(home,"auth.flag")))return;
                await Test("el('join').click();reg.open");
                await Capture("register");
                await Test("el('newuser').value='testStar';el('newpass').value='StarFixture123';el('repeat').value='x';el('create').click();!busy&&el('regmsg').textContent.includes('不一致')");
                await view.ExecuteScriptAsync("el('repeat').value=el('newpass').value;el('create').click()");
                await Until("!busy&&!reg.open&&el('user').value==='testStar'");
                File.AppendAllText(trace,"PASS register\n");
                await Test("el('pwd').value='wrong';el('play').click();busy");
                await Until("!busy&&el('status').textContent.includes('密码')");
                await Test("el('pwd').value='StarFixture123';el('remember').checked=true;el('play').click();el('play').click();busy");
                if(File.Exists(Path.Combine(Bridge.Root,"normal.flag")))
                {
                    await Until("busy&&el('status').textContent==='游戏已启动'&&el('pwd').value===''");
                    await Until("!busy&&el('status').textContent==='游戏已退出'");
                    File.AppendAllText(trace,"PASS visible window and clean exit\n");
                    return;
                }
                await Until("!busy&&el('status').textContent.includes('0xC0000005')");
                await Capture("early");
                if(File.ReadAllLines(Path.Combine(Bridge.Root,"calls")).Length!=1)throw new Exception("duplicate");
                File.AppendAllText(trace,"PASS wrong password, login, double click guard, early exit and retry enabled\n");
            }
        }
        catch(Exception ex){File.AppendAllText(trace,ex.Message+" "+await view.ExecuteScriptAsync("el('regmsg').textContent+' / '+el('status').textContent"));}
        finally{Close();}
    }
}
#endif
