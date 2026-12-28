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
            if(File.Exists(Path.Combine(home,"plugins.flag")))
            {
                string path=Path.Combine(Bridge.Root,"100Plugins");
                var dll=Path.Combine(path,"100CNPlugins.dll");
                var ini=Path.Combine(path,"AutoFire","AutoFire.ini");
                byte[] Read(string file)=>File.ReadAllBytes(file);
                void Check(bool pass,string name){if(!pass) throw new Exception(name);File.AppendAllText(trace,"PASS "+name+"\n");}
                async Task Panel(){
                    await Test("document.querySelector('[aria-label=\"自助服务\"]').click();plugins.open");
                    await Until("pluginList.children.length===6&&!el('optAutoFire').disabled");
                }
                async Task Save(){
                    await Test("!pluginSave.disabled");
                    await view.ExecuteScriptAsync("pluginSave.click()");
                    await Until("!plugins.open&&el('status').textContent.includes('已保存')");
                }
                var orig=Read(dll);var config=Read(ini);
                var items=Directory.GetFiles(path,"*.ini",SearchOption.AllDirectories).ToDictionary(s=>s,Read);
                var off=Read(Path.Combine(home,"PluginProfiles","AutoFireOff.bin"));
                if(File.Exists(Path.Combine(home,"off.flag"))){
                    await Panel();
                    await Test("!el('optAutoFire').checked&&el('optDpsMeter').checked&&!el('optCombatPower').checked");
                    await Capture("off");
                    Check(Read(dll).SequenceEqual(off),"startup sees AutoFire off");
                    await Test("pluginCancel.click();!plugins.open");
                    string profile=Path.Combine(home,"PluginProfiles","AutoFireOn.bin");
                    File.Move(profile,profile+".test");
                    try{
                        await Test("document.querySelector('[aria-label=\"自助服务\"]').click();plugins.open");
                        await Until("pluginList.children.length===6");
                        await Test("el('optAutoFire').disabled&&!el('optDpsMeter').disabled&&pluginSave.disabled");
                        await Test("pluginCancel.click();!plugins.open");
                        Check(Read(dll).SequenceEqual(off),"missing profile cannot replace plugin");
                    }finally{File.Move(profile+".test",profile);}
                    await Panel();
                    var dps=Path.Combine(path,"DpsMeter","DpsMeter.ini");
                    var old=Read(dps);
                    try{
                        File.WriteAllBytes(dps,[..old,13,0,10,0]);
                        await Test("el('optDpsMeter').click();pluginSave.click();pluginPending");
                        await Until("!pluginPending&&plugins.open&&el('pluginMsg').textContent.includes('已变更')");
                        Check(Read(dps).Length==old.Length+4,"concurrent edit preserved");
                    }finally{File.WriteAllBytes(dps,old);}
                    return;
                }
                await Panel();
                await Capture("plugin-on");
                await Test("el('optAutoFire').checked&&el('optDpsMeter').checked&&!el('optCombatPower').checked&&pluginSave.disabled");
                await Test("el('optDpsMeter').click();pluginCancel.click();!plugins.open");
                await Panel();
                await Test("el('optDpsMeter').checked&&pluginSave.disabled");
                Check(Read(dll).SequenceEqual(orig)&&items.All(pair=>Read(pair.Key).SequenceEqual(pair.Value)),"cancel keeps files");
                await Test("pluginList.querySelectorAll('input').forEach(x=>x.click());!pluginSave.disabled");
                await Save();
                await Panel();
                await Test("!el('optAutoFire').checked&&!el('optDpsMeter').checked&&el('optCombatPower').checked&&!el('optEquipmentSwap').checked&&!el('optPreventMinimize').checked&&!el('optMultiInstance').checked");
                Check(items.All(pair=>!Read(pair.Key).SequenceEqual(pair.Value))&&Read(dll).SequenceEqual(off),"toggle six, verify disabled DLL");
                await Test("pluginList.querySelectorAll('input').forEach(x=>x.click());!pluginSave.disabled");
                await Save();
                Check(items.All(pair=>Read(pair.Key).SequenceEqual(pair.Value))&&Read(dll).SequenceEqual(orig),"exact round trip");
                await Panel();
                await Test("el('optAutoFire').click();!pluginSave.disabled");
                await Save();
                Check(Read(dll).SequenceEqual(off)&&items.Where(pair=>pair.Key!=ini).All(pair=>Read(pair.Key).SequenceEqual(pair.Value))&&config.Zip(Read(ini)).Count(x=>x.First!=x.Second)==1,"only AutoFire changed, ini preserves other sections");
                await Panel();
                await Capture("plugin-off");
                await Test("!el('optAutoFire').checked&&el('optDpsMeter').checked&&pluginSave.disabled");
                await Test("pluginCancel.click();el('help').click();info.open");
                await Test("info.close();!plugins.open");
                File.WriteAllText(Path.Combine(home,"off.flag"),"test");
                return;
            }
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
