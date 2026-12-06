using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
class Installer {
 static string root=AppDomain.CurrentDomain.BaseDirectory,log="",target="";
 static string Hash(string p) { using(FileStream f=File.OpenRead(p)) using(SHA256 s=SHA256.Create()) return BitConverter.ToString(s.ComputeHash(f)).Replace("-","").ToLowerInvariant(); }
 static void Say(string s) { Console.WriteLine(s); if(log!="") File.AppendAllText(log,s+Environment.NewLine,Encoding.UTF8); }
 static string[] Lines() { return File.ReadAllLines(Path.Combine(root,"payload.sha256"),Encoding.UTF8); }
 static string Local(string r) { string p=Path.GetFullPath(Path.Combine(target,r.Replace('/',Path.DirectorySeparatorChar))); if(!p.StartsWith(target+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("非法文件路径"); return p; }
 static void Payload() { foreach(string line in Lines()) { if(line.Trim()=="")continue;string rel=line.Substring(66);if(rel.Contains("..")||Path.IsPathRooted(rel))throw new Exception("非法清单路径");string p=Path.Combine(Path.Combine(root,"client"),rel.Replace('/',Path.DirectorySeparatorChar));if(!File.Exists(p)||Hash(p)!=line.Substring(0,64))throw new Exception("包内文件损坏："+rel); } }
 static void Baseline() { string exe=Local("ARAD.exe"),host=Local("95JP.dll"),pvf=Local("Script.pvf");if(!File.Exists(exe)||Hash(exe)!="26c0e1db8a0f9be569c116ad4bec6419b075126c9dc68df0bd17dd5185af037f")throw new Exception("EXE不是本包适用基线，已停止，不能跨版本覆盖。");if(!File.Exists(host)||Hash(host)!="8186fa30479b45e9bdd7d9ff7d56d7b63ffcde9655c1ec521f6004c9ab5d590d")throw new Exception("95JP宿主不是适用基线，已停止。");string h=File.Exists(pvf)?Hash(pvf):"";if(h!="764146674377c82dd808a92d49e15c5dd2799c0856f6373081945cb92ab7f2fe"&&h!=Hash(Path.Combine(Path.Combine(root,"client"),"Script.pvf")))throw new Exception("PVF不是本包适用基线，不能覆盖其他服内容；请研发按pvf-overlay合并。"); }
 static void Idle() { if(Process.GetProcessesByName("ARAD").Length>0)throw new Exception("请先退出游戏，再安装或回滚。"); }
 static void Rollback() { Idle();string home=Local("RSFeatures-backup"),marker=Path.Combine(home,"latest.txt");if(!File.Exists(marker))throw new Exception("没有本工具的备份。");string name=File.ReadAllText(marker).Trim();if(name.Contains("..")||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new Exception("备份记录无效");string dir=Path.Combine(home,name);string[] entries=File.ReadAllLines(Path.Combine(dir,"restore.txt"),Encoding.UTF8);foreach(string l in entries) {string rel=l.Substring(2);string p=Local(rel),bak=Path.Combine(dir,rel.Replace('/',Path.DirectorySeparatorChar));if(l.StartsWith("1 ")&&!File.Exists(bak))throw new Exception("备份不完整："+rel);}
 foreach(string l in entries){string rel=l.Substring(2),p=Local(rel);if(l.StartsWith("1 ")){Directory.CreateDirectory(Path.GetDirectoryName(p));File.Copy(Path.Combine(dir,rel.Replace('/',Path.DirectorySeparatorChar)),p,true);}else if(File.Exists(p))File.Delete(p);}File.Delete(marker);Say("【已回滚】已恢复安装前文件。服务器地址和个人按键未改动。"); }
 static int Main(string[] args) { Console.OutputEncoding=Encoding.UTF8;string mode=args.Length>0?args[0]:"--check";try {
 target=args.Length>1?args[1].Trim('"'):"";if(target==""){string p=root;while(p!=null){if(File.Exists(Path.Combine(p,"ARAD.exe"))){target=p;break;}DirectoryInfo d=Directory.GetParent(p);p=d==null?null:d.FullName;}}
 if(target=="")throw new Exception("未找到客户端。请把客户端文件夹拖到Install.cmd或Check.cmd上。");target=Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar);if(!Directory.Exists(target))throw new Exception("客户端目录不存在。");
 if(mode!="--check"&&mode!="--install"&&mode!="--rollback")throw new Exception("未知操作");
 // 检查模式只读取；安装和回滚才生成客户端日志。
 if(mode!="--check"){string logs=Local(".tmp/logs");Directory.CreateDirectory(logs);log=Path.Combine(logs,"rsfeatures-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt");}
 Console.Title="RSFeatures - 检查中";Say("第1步：核对运行包与客户端基线。");if(mode=="--rollback"){Rollback();return 0;}Payload();Baseline();Say("【通过】包内摘要、EXE、95JP、PVF基线匹配。");
 if(mode=="--check"){int different=0;foreach(string l in Lines()){if(l.Trim()=="")continue;string rel=l.Substring(66),p=Local(rel);if(!File.Exists(p)||Hash(p)!=l.Substring(0,64)){Say("待安装："+rel);different++;}}Say("【检查结束】待安装文件："+different+"。此检查未修改任何文件。");Say("服务端协议、游戏内显示和Win7兼容性需要另行验收，文件检查不代表业务成功。");return 0;}
 Idle();List<string> changes=new List<string>();foreach(string l in Lines()){if(l.Trim()=="")continue;string rel=l.Substring(66),p=Local(rel);if(!File.Exists(p)||Hash(p)!=l.Substring(0,64))changes.Add(rel);}if(changes.Count==0){Say("【好了】文件已经一致，无需重复安装。");return 0;}
 Say("第2步：先完整备份全部将改动文件。");string home=Local("RSFeatures-backup"),stamp=DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"),backup=Path.Combine(home,stamp);Directory.CreateDirectory(backup);List<string> restore=new List<string>();foreach(string rel in changes){string p=Local(rel);bool exists=File.Exists(p);restore.Add((exists?"1 ":"0 ")+rel);if(exists){string b=Path.Combine(backup,rel.Replace('/',Path.DirectorySeparatorChar));Directory.CreateDirectory(Path.GetDirectoryName(b));File.Copy(p,b,false);if(Hash(p)!=Hash(b))throw new Exception("备份验哈失败："+rel);}}
 File.WriteAllLines(Path.Combine(backup,"restore.txt"),restore.ToArray(),Encoding.UTF8);File.WriteAllText(Path.Combine(home,"latest.txt"),stamp,Encoding.UTF8);
 Say("第3步：安装并逐文件验哈，中途不要关闭窗口。");foreach(string rel in changes){string p=Local(rel),src=Path.Combine(Path.Combine(root,"client"),rel.Replace('/',Path.DirectorySeparatorChar));Directory.CreateDirectory(Path.GetDirectoryName(p));File.Copy(src,p,true);if(Hash(p)!=Hash(src))throw new Exception("安装后验哈失败："+rel+"，请使用Rollback.cmd恢复。");}
 Console.Title="RSFeatures - 安装好了";Say("【好了】安装并验哈通过。请保留原登录器和服务器配置启动游戏。");Say("统计和活跃度要求服务端已接入配套协议；本工具不部署服务端。");Say("需要恢复时双击Rollback.cmd，或把客户端目录拖到该入口。");return 0;
 }catch(Exception e){Console.Title="RSFeatures - 未完成";Say("【未完成】"+e.Message);if(log!=""){string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);try{string copy=Path.Combine(desktop,Path.GetFileName(log));File.Copy(log,copy,true);Console.WriteLine("请把桌面日志发给维护者："+Path.GetFileName(copy));}catch{Console.WriteLine("日志："+log);}}return 1;} }
}
