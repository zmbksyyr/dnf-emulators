using System.Runtime.CompilerServices;
using Serve100.Game;

namespace Serve100.Host;

// 调试用对照闸（默认关闭）：
//   SERVE100_GOLDEN_DIR=<目录>  按阶段注入成品服抓包：select.txt（选角后）、loading.txt（1/143 加载）、ready.txt（1/120 就绪），每行 "cls op hex"。
//   SERVE100_GOLDEN_SUPPRESS=1  选角之后拦下本服自己生成的 class0 推送，只放行注入的包，用于判定差异在哪个包。
public static class GoldenGate
{
    public static readonly AsyncLocal<bool> Injecting=new();
    private static readonly ConditionalWeakTable<GameSession,object> Selected=new();
    public static string? Directory=>Environment.GetEnvironmentVariable("SERVE100_GOLDEN_DIR");
    public static bool SuppressEnabled=>Environment.GetEnvironmentVariable("SERVE100_GOLDEN_SUPPRESS")=="1";
    private static readonly ConditionalWeakTable<GameSession,object> Released=new();
    public static void MarkSelected(GameSession session)=>Selected.AddOrUpdate(session,new object());
    // ready.txt 注入完后停止压制：之后的城镇交互（如 1/36 切区回包）走本服自己的实现。
    public static void Release(GameSession session){if(SuppressEnabled)Released.AddOrUpdate(session,new object());}
    public static bool Suppress(GameSession session,byte[] raw)
    {
        if(!SuppressEnabled||Injecting.Value||raw.Length<3||raw[0]!=0)return false;
        if(!Selected.TryGetValue(session,out _)||Released.TryGetValue(session,out _))return false;
        var keep=Environment.GetEnvironmentVariable("SERVE100_GOLDEN_KEEP");
        if(!string.IsNullOrEmpty(keep))
        {
            ushort op=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1));
            if(keep.Split(',').Contains(op.ToString()))return false;
        }
        return true;
    }
    public static async ValueTask InjectAsync(string name,Func<byte,ushort,byte[],ValueTask> send)
    {
        var dir=Directory;string? file=null;
        if(!string.IsNullOrEmpty(dir))file=Path.Combine(dir,name);
        else if(name=="ready.txt")file=Environment.GetEnvironmentVariable("SERVE100_GOLDEN_INJECT");
        if(string.IsNullOrEmpty(file)||!File.Exists(file))return;
        Injecting.Value=true;
        try
        {
            foreach(var line in File.ReadAllLines(file))
            {
                var parts=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if(parts.Length<2||parts[0].StartsWith('#'))continue;
                await send(byte.Parse(parts[0]),ushort.Parse(parts[1]),parts.Length>2?Convert.FromHexString(parts[2]):[]);
            }
        }
        finally{Injecting.Value=false;}
    }
}
