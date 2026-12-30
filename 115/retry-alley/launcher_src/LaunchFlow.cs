using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
namespace NativeLauncher;
public interface IPendingClient:IDisposable {uint Pid{get;} void Resume();}
public interface IClientFactory {IPendingClient Start(string directory,Session session);}
public static class LaunchFlow
{
 public static async Task<uint> Run(AccountClient api,Credentials credentials,string directory,IClientFactory factory,CancellationToken ct=default)
 {
  LaunchAudit.Write($"begin client={Path.GetFullPath(directory)} api={api.Endpoint}");
  try {
   var session=await api.Login(credentials,ct);
   LaunchAudit.Write($"login=ok channel={session.Host}:{session.ChannelPort}");
   using var pending=factory.Start(directory,session);
   LaunchAudit.Write($"created=suspended pid={pending.Pid}");
   await api.Report(session,pending.Pid,ct);
   LaunchAudit.Write($"bind=confirmed pid={pending.Pid}");
   pending.Resume();LaunchAudit.Write($"resumed pid={pending.Pid}");return pending.Pid;
  } catch(Exception ex) {LaunchAudit.Write($"failed type={ex.GetType().Name} message={ex.Message}");throw;}
 }
}
public sealed class NativeClientFactory:IClientFactory
{
 public IPendingClient Start(string directory,Session session)
 {
  var dir=Path.GetFullPath(directory);
  if(!dir.StartsWith(@"D:\",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("客户端必须位于 D 盘");
  var exe=Path.Combine(dir,"DNF.exe");if(!File.Exists(exe)||!File.Exists(Path.Combine(dir,"Script.pvf"))||!File.Exists(Path.Combine(dir,"sk.dat")))throw new IOException("客户端 DNF.exe / Script.pvf / sk.dat 不完整");
        PinnedClientFiles.Validate(dir);
  // Keep the already observed 56.2.17 argument shape; do not invent token flags or downgrade protocol/PVF.
  return SuspendedProcess.Create(exe,dir,[" ","-Mock","--host-ip="+session.Host,"--host-port="+session.ChannelPort,"--server_type=43","--cmd_option=99","--disable-helper=1","--thin=1","--d3d9=1"]);
 }
}
public sealed class SuspendedProcess:IPendingClient
{
 IntPtr process,thread;bool resumed;public uint Pid{get;}
 SuspendedProcess(PROCESS_INFORMATION p){process=p.hProcess;thread=p.hThread;Pid=p.dwProcessId;}
 public static SuspendedProcess Create(string exe,string directory,string[] arguments)
 {
  var command=new StringBuilder(BuildCommandLine(exe,arguments));
  var environment=Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().Where(x=>!new[]{"DOTNET_STARTUP_HOOKS","DNF5617_ACCOUNT","DNF5617_PASSWORD","DNF115CN_PVF_CACHE"}.Contains((string)x.Key,StringComparer.OrdinalIgnoreCase)).OrderBy(x=>(string)x.Key,StringComparer.OrdinalIgnoreCase).Select(x=>x.Key+"="+x.Value);
  var env=Marshal.StringToHGlobalUni(string.Join('\0',environment)+"\0\0");
  try {var startup=new STARTUPINFO{cb=Marshal.SizeOf<STARTUPINFO>()};if(!CreateProcessW(exe,command,IntPtr.Zero,IntPtr.Zero,false,0x4|0x400,env,directory,ref startup,out var info))throw new Win32Exception(Marshal.GetLastWin32Error());return new(info);}finally{Marshal.FreeHGlobal(env);}
 }
 public static string BuildCommandLine(string exe,IEnumerable<string> arguments) => Quote(exe)+" "+string.Join(" ",arguments.Select(Quote));
 public static string Quote(string value)
 {
  // This client splits the raw command line on whitespace, retaining quote characters.
  // Leave simple switches bare; quote only arguments that Windows requires quoting.
  if(value.Length>0 && !value.Any(c=>char.IsWhiteSpace(c)||c=='"'))return value;
  var b=new StringBuilder("\"");int slashes=0;foreach(var c in value){if(c=='\\'){slashes++;continue;}if(c=='"'){b.Append('\\',slashes*2+1);b.Append(c);slashes=0;continue;}b.Append('\\',slashes);slashes=0;b.Append(c);}b.Append('\\',slashes*2);return b.Append('"').ToString();
 }
 public void Resume(){if(resumed)throw new InvalidOperationException("客户端已恢复");if(ResumeThread(thread)==uint.MaxValue)throw new Win32Exception(Marshal.GetLastWin32Error());resumed=true;}
 public void Dispose(){if(process==IntPtr.Zero)return;if(!resumed){TerminateProcess(process,1);WaitForSingleObject(process,5000);}CloseHandle(thread);CloseHandle(process);thread=process=IntPtr.Zero;}
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct STARTUPINFO {public int cb;public string? lpReserved,lpDesktop,lpTitle;public uint dwX,dwY,dwXSize,dwYSize,dwXCountChars,dwYCountChars,dwFillAttribute,dwFlags;public ushort wShowWindow,cbReserved2;public IntPtr lpReserved2,hStdInput,hStdOutput,hStdError;}
 [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION {public IntPtr hProcess,hThread;public uint dwProcessId,dwThreadId;}
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcessW(string application,StringBuilder command,IntPtr pa,IntPtr ta,bool inherit,uint flags,IntPtr environment,string directory,ref STARTUPINFO startup,out PROCESS_INFORMATION info);
 [DllImport("kernel32.dll",SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
 [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process,uint code);
 [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle,uint ms);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
}

public static class LaunchAudit
{
 public static string LogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AradUnified","launcher-runtime.log");
 public static void Write(string message) {try {File.AppendAllText(LogPath,$"[{DateTimeOffset.Now:O}] launcher={Environment.ProcessId} {message}{Environment.NewLine}");}catch(IOException){}catch(UnauthorizedAccessException){}}
}