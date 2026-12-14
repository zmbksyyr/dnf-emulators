using System.Text.Json;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 调试用“黄金回放”：把参照录制里的 S&gt;C 明文原样回给真实客户端，用来判断卡点是不是出在我们的包内容上。
/// 开关：存在 runtime/golden-replay.jsonl（每行一个 JSON 帧）即开启，或者用环境变量 SERVE100_GOLDEN_REPLAY 指定路径。默认关闭。
/// 1/1554 握手、1/1 登录、心跳（1928/1270/1930/1715）仍走我们自己的路由，因为会话密钥和心跳时间戳必须是本连接的。
/// 其他请求：在录制时间线里往后找同一个 (class,op) 的 C&gt;S，发出它后面紧跟的全部 S&gt;C。
/// 被跳过的片段里只补发 class0 推送；class1 是对客户端没发过的请求的回包，丢弃。
/// 唯一的改写：0/2 Mode0/Mode1/Mode3 头部的服务器号、频道号换成本连接的值（服务器号必须和启动器票据一致）。
/// </summary>
public sealed class GoldenReplay
{
    private sealed record Row(bool C2S,byte Class,ushort Opcode,byte[] Body);
    private static readonly Lazy<Row[]?> Script=new(Load);
    private static readonly HashSet<ushort> Heartbeats=[1928,1270,1930,1715];
    // 二分用：runtime/golden-drop.txt，每行写“1/4”表示这个请求触发的 class0 推送全部不发；
    // 写“1/143 0/362”表示只删这个请求后面的 0/362。class1 回包始终照发。
    private static readonly Lazy<HashSet<(byte,ushort)>> Drop=new(()=>LoadDrop().Whole);
    private static readonly Lazy<HashSet<(byte,ushort,ushort)>> DropOne=new(()=>LoadDrop().One);
    // 单变量验证：runtime/golden-patch.txt，每行“1/4 227 03011E1F00”表示把发出的 1/4 从偏移 227 起改成这些字节。
    private static readonly Lazy<List<(byte Class,ushort Opcode,int Offset,byte[] Bytes)>> Patches=new(LoadPatches);
    // 换入式二分：runtime/golden-replace.txt，每行“0/2@01 <整包hex>”表示把参照录制里的这个包整包换成给定内容（我们服务端的输出）。
    // @ 后面是可选的 body 前缀，用来区分同一个 op 的不同子类型（0/2 的 Mode0/Mode1）。
    private static readonly Lazy<List<(byte Class,ushort Opcode,byte[] Prefix,byte[] Body)>> Replacements=new(LoadReplacements);
    // 最多跳过几个客户端请求去找匹配。客户端会在不同时机发 1/2 这类请求，放宽了会一下跳到很远，把中间的整段推送提前发出去。
    private const int SearchWindow=5;
    private int _cursor;

    public static string? ScriptPath
    {
        get
        {
            var env=Environment.GetEnvironmentVariable("SERVE100_GOLDEN_REPLAY");
            if(!string.IsNullOrWhiteSpace(env))return File.Exists(env)?env:null;
            var path=Path.Combine(Environment.CurrentDirectory,"runtime","golden-replay.jsonl");
            return File.Exists(path)?path:null;
        }
    }

    public static GoldenReplay? TryCreate()
    {
        var script=Script.Value;
        if(script==null)return null;
        int start=Array.FindIndex(script,row=>!row.C2S&&row.Class==1&&row.Opcode==1);
        return new GoldenReplay{_cursor=start<0?0:start+1};
    }

    public static bool PassThrough(WirePacket packet)=>
        packet.Class==1&&(packet.Opcode is 1554 or 1||Heartbeats.Contains(packet.Opcode));

    public async ValueTask<string> HandleAsync(WirePacket packet,byte serverGroup,byte channel,
        Func<byte[],CancellationToken,ValueTask> send,CancellationToken token)
    {
        var script=Script.Value!;
        int match=-1;
        for(int i=_cursor,seen=0;i<script.Length&&seen<SearchWindow;i++)
        {
            var row=script[i];
            if(!row.C2S||Heartbeats.Contains(row.Opcode))continue;
            seen++;
            if(row.Class==packet.Class&&row.Opcode==packet.Opcode){match=i;break;}
        }
        if(match<0)
        {
            // 附近没有：只回该请求在脚本里第一次出现时的直接回包（同 op 的 class1），不推别的包，指针不动。
            for(int i=0;i<script.Length;i++)
            {
                if(!script[i].C2S||script[i].Class!=packet.Class||script[i].Opcode!=packet.Opcode)continue;
                for(int j=i+1;j<script.Length&&!(script[j].C2S&&!Heartbeats.Contains(script[j].Opcode)&&j>i+40);j++)
                    if(!script[j].C2S&&script[j].Class==1&&script[j].Opcode==packet.Opcode)
                    {await send(Frame(script[j],packet.Sequence,serverGroup,channel),token);return $"no match near row {_cursor}; direct reply from row {j}";}
                break;
            }
            return $"no match near row {_cursor}; no reply";
        }
        int skipped=0,sent=0,dropped=0;
        for(int i=_cursor;i<match;i++)
        {
            var row=script[i];
            if(row.C2S||row.Class!=0||row.Opcode==1715)continue;
            await send(Frame(row,packet.Sequence,serverGroup,channel),token);skipped++;
        }
        int next=match+1;
        for(;next<script.Length;next++)
        {
            var row=script[next];
            if(row.C2S){if(Heartbeats.Contains(row.Opcode))continue;break;}
            if(row.Class==1&&row.Opcode==1715)continue;
            if(row.Class==0&&(Drop.Value.Contains((packet.Class,packet.Opcode))||DropOne.Value.Contains((packet.Class,packet.Opcode,row.Opcode)))){dropped++;continue;}
            await send(Frame(row,packet.Sequence,serverGroup,channel),token);sent++;
        }
        _cursor=next;
        return $"matched row {match}; sent {sent}; dropped {dropped}; skipped-region class0 {skipped}; cursor {next}";
    }

    private static byte[] Frame(Row row,ushort sequence,byte serverGroup,byte channel)
    {
        byte[] body=row.Body;
        foreach(var r in Replacements.Value)
            if(r.Class==row.Class&&r.Opcode==row.Opcode&&body.AsSpan().StartsWith(r.Prefix)){body=r.Body;break;}
        foreach(var patch in Patches.Value)
            if(patch.Class==row.Class&&patch.Opcode==row.Opcode&&patch.Offset+patch.Bytes.Length<=body.Length)
            {body=(byte[])body.Clone();patch.Bytes.CopyTo(body,patch.Offset);}
        if(row.Class==0&&row.Opcode==2&&body.Length>=5&&body[0] is 0 or 1 or 3)
        {body=(byte[])body.Clone();body[3]=serverGroup;body[4]=channel;}
        return PacketCodec.EncodeGame(PacketDirection.ServerToClient,row.Class,row.Opcode,sequence,body);
    }

    private static (HashSet<(byte,ushort)> Whole,HashSet<(byte,ushort,ushort)> One) LoadDrop()
    {
        var whole=new HashSet<(byte,ushort)>();var one=new HashSet<(byte,ushort,ushort)>();
        var script=ScriptPath;if(script==null)return (whole,one);
        var path=Path.Combine(Path.GetDirectoryName(script)!,"golden-drop.txt");
        if(!File.Exists(path))return (whole,one);
        foreach(var line in File.ReadLines(path))
        {
            var parts=line.Split('#')[0].Split((char[])[' ','	'],StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length==0)continue;
            var req=parts[0].Split('/');byte c=byte.Parse(req[0]);ushort o=ushort.Parse(req[1]);
            if(parts.Length==1){whole.Add((c,o));continue;}
            for(int i=1;i<parts.Length;i++){var push=parts[i].Split('/');one.Add((c,o,ushort.Parse(push[1])));}
        }
        return (whole,one);
    }

    private static List<(byte,ushort,int,byte[])> LoadPatches()
    {
        var list=new List<(byte,ushort,int,byte[])>();
        var script=ScriptPath;if(script==null)return list;
        var path=Path.Combine(Path.GetDirectoryName(script)!,"golden-patch.txt");
        if(!File.Exists(path))return list;
        foreach(var line in File.ReadLines(path))
        {
            var parts=line.Split('#')[0].Split((char[])[' ','	'],StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length!=3)continue;
            var key=parts[0].Split('/');
            list.Add((byte.Parse(key[0]),ushort.Parse(key[1]),int.Parse(parts[1]),Convert.FromHexString(parts[2])));
        }
        return list;
    }

    private static List<(byte,ushort,byte[],byte[])> LoadReplacements()
    {
        var list=new List<(byte,ushort,byte[],byte[])>();
        var script=ScriptPath;if(script==null)return list;
        var path=Path.Combine(Path.GetDirectoryName(script)!,"golden-replace.txt");
        if(!File.Exists(path))return list;
        foreach(var line in File.ReadLines(path))
        {
            var parts=line.Split('#')[0].Split((char[])[' ','	'],StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length!=2)continue;
            var at=parts[0].Split('@');var key=at[0].Split('/');
            list.Add((byte.Parse(key[0]),ushort.Parse(key[1]),at.Length>1?Convert.FromHexString(at[1]):[],Convert.FromHexString(parts[1])));
        }
        return list;
    }

    private static Row[]? Load()
    {
        var path=ScriptPath;
        if(path==null)return null;
        var rows=new List<Row>();
        foreach(var line in File.ReadLines(path))
        {
            if(string.IsNullOrWhiteSpace(line))continue;
            using var doc=JsonDocument.Parse(line);
            var root=doc.RootElement;
            if(!root.TryGetProperty("dir",out var dir))continue;
            rows.Add(new(dir.GetString()=="c2s",root.GetProperty("cls").GetByte(),root.GetProperty("op").GetUInt16(),
                Convert.FromHexString(root.GetProperty("hex").GetString()??"")));
        }
        return [..rows];
    }
}
