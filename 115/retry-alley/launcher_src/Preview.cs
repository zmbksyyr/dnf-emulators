#if UI_PREVIEW
using System.Diagnostics;
namespace Arad;
public partial class Shell{
    static IEnumerable<T> Elements<T>(DependencyObject target) where T:DependencyObject{if(target is T match)yield return match;for(int i=0;i<VisualTreeHelper.GetChildrenCount(target);i++)foreach(var node in Elements<T>(VisualTreeHelper.GetChild(target,i)))yield return node;}
    async Task Preview(){
        var dir=Environment.GetEnvironmentVariable("WPF_TEST")!;var log=Path.Combine(dir,"checks.txt");File.WriteAllText(log,"WPF GET-only rendering check\n");
        void Note(string s)=>File.AppendAllText(log,s+"\n");
        async Task Snap(string name,bool shot=true){await Dispatcher.InvokeAsync(()=>UpdateLayout(),DispatcherPriority.ApplicationIdle);await Task.Delay(130);UpdateLayout();var nodes=Elements<FrameworkElement>(Frame).ToArray();var controls=nodes.OfType<Button>().Count();var tables=nodes.OfType<DataGrid>().Count();var fields=nodes.OfType<ComboBox>().Count();if(controls<4)throw new Exception("No controls");Note(name+" buttons="+controls+" tables="+tables+" selectors="+fields);
            if(!shot)return;var bmp=new RenderTargetBitmap((int)Frame.ActualWidth,(int)Frame.ActualHeight,96,96,PixelFormats.Pbgra32);bmp.Render(Frame);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using var fs=File.Create(Path.Combine(dir,name+".png"));enc.Save(fs);}
        async Task Click(string label){var button=Elements<Button>(Frame).First(x=>x.Content?.ToString()==label);button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));while(busy)await Task.Delay(15);}
        try{ShowInTaskbar=false;Left=-3000;base.Top=10;Width=1280;Height=804;Lobby();await Ping(false);await Snap("login");await Click("注册账号");if(!registered)throw new Exception("register button");await Snap("register",false);await Click("返回登录");Settings();await Snap("settings",false);Dismiss();
            user="Adventurer";credentials=new Credentials(user,"");Lobby();await Snap("home");await Click("双账号启动");await Snap("pair");Dismiss();
            Header(true);acct=(await Api("accounts")).Rows().First();await OpenGm();if(C<=0)throw new Exception("No fixture character");
            for(int i=0;i<pages.Length;i++){
                await Page(pages[i].title);currentName.Text="Adventurer   /   冒险家";currentSub.Text="Lv. 90    ·    鬼剑士    ·    #1";
                if(content.Children.Count==0)throw new Exception("No page "+i);
                if(i==1){UpdateLayout();foreach(var t in Elements<TextBox>(content))if(t.Text==character.V("name"))t.Text="冒险家";}
                await Snap("gm"+i,i is 0 or 1 or 7 or 8 or 11 or 12);if(i==1){var combo=Elements<ComboBox>(content).First();combo.IsDropDownOpen=true;await Task.Delay(150);if(combo.ItemContainerGenerator.ContainerFromIndex(0) is not ComboBoxItem)throw new Exception("dropdown");combo.IsDropDownOpen=false;Note("combo ok");}
                if(i==0){await Targets();await Snap("targets",false);var names=Elements<ComboBox>(Layer).First();names.SelectedIndex=0;await Task.Delay(240);if(Elements<DataGrid>(Layer).First().Items.Count==0)throw new Exception("roles");Dismiss();Lobby();await OpenGm();await OpenGm();await Snap("gm-reentry",false);}
                if(i==7){var query=Elements<TextBox>(content).First();query.Text="490720336";await Click("搜索");var grid=Elements<DataGrid>(content).First();grid.SelectedIndex=0;if(Pick(grid).N("id")!=490720336)throw new Exception("search");await Click("预览");if(!Layer.IsVisible)throw new Exception("preview");await Snap("item");Dismiss();await Click("邮件发放");if(!Layer.IsVisible)throw new Exception("give");await Snap("mail-form",false);Dismiss();}
                if(i==8){Elements<ComboBox>(content).First().SelectedIndex=1;await Snap("odd",false);}
                if(i==11){Width=956;Height=642;await Snap("compact");Width=1280;Height=804;}
                if(i==13){await Click("新增规则");await Snap("new-rule");await Click("应用到待保存规则");if(Elements<DataGrid>(content).First().Items.Count<1)throw new Exception("rule draft");}
            }
            var thumb=await Art(15);if(thumb==null)throw new Exception("icon");Note("item=15 icon ok");
            var fake=new Dictionary<string,uint>();var pair=await LocalPairPlan.Open("One","Two",s=>fake.TryGetValue(s,out var pid)?pid:null,()=>fake.Count,second=>Task.FromResult(fake[second?"Two":"One"]=second?2u:1u),()=>Task.CompletedTask,p=>fake.Values.Contains(p));if(pair.Main!=1||pair.Guest!=2)throw new Exception("pair");Note("dual plan simulated");
            var modules=Process.GetCurrentProcess().Modules.OfType<ProcessModule>().Select(m=>m.ModuleName).ToArray();if(modules.Any(m=>m.Contains("WebView",StringComparison.OrdinalIgnoreCase)))throw new Exception("Embedded browser");Note("PASS");
        }catch(Exception ex){Note(ex.ToString());Environment.ExitCode=1;}
        finally{Close();}
    }
}
#endif
