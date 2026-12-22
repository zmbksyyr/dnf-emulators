using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 组队 TCP 中继，与台服官方 df_relay_r（RelayServiceApp::TCPUser/TCPHandlerRelay）同语法。
/// 客户端组队后向游戏端口发起独立 TCP 连接，首包为 12B 头 <c>U16 type, U16 size, U32 @4, U32 @8</c>：
/// type0 以 @4 登记本连接中继 ID（不回包）；type1 须已登记，type 改为 3 后按 @8 目标 ID 原样整包转发。
/// 目标 ID 为 0 的 34B 包是组队后的首次发现包，按队伍广播并把目标改写成各队友自己的 ID。
/// type2 为客户端空闲心跳，原样回送。游戏连接首包永远是 class1 帧，因此新连接头两字节为 00 00 即为中继连接。
/// </summary>
public sealed class LocalTcpRelay
{
    private readonly ILogger log;
    private readonly LocalRelayDirectory? directory;
    // 目录为空（未启用组队世界或固定路由键）时沿用旧的“谁登记就转给谁”。
    public LocalTcpRelay(ILogger log,LocalRelayDirectory? directory=null)
    {
        this.log=log;this.directory=directory;
        if(directory is not null)directory.Released=key=>
        {
            if(_members.TryGetValue(key,out var member))try{member.Socket.Close();}catch(ObjectDisposedException){}
        };
    }
    private const int DiscoveryBytes=34;
    private const int HeaderBytes=12, MaximumPacket=0xFFFF;
    private static readonly TimeSpan LoginTimeout=TimeSpan.FromSeconds(5), IdleTimeout=TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<uint,Member> _members=new();

    private sealed class Member(Socket socket)
    {
        public Socket Socket {get;}=socket;
        public SemaphoreSlim Gate {get;}=new(1,1);
        public uint Id;
        public bool Solo;
        public HashSet<uint> Missing {get;}=[];
    }

    /// <summary>新连接已到达的数据以 00 00 开头时属于中继。</summary>
    public static bool IsRelayPrefix(ReadOnlySpan<byte> first2)=>first2.Length>=2&&first2[0]==0&&first2[1]==0;

    public async Task RunAsync(Socket socket,CancellationToken stop)
    {
        var member=new Member(socket);
        var remote=socket.RemoteEndPoint;
        byte[] buffer=new byte[MaximumPacket*2];int filled=0;
        try
        {
            while(!stop.IsCancellationRequested)
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(member.Id==0?LoginTimeout:IdleTimeout);
                int read=await socket.ReceiveAsync(buffer.AsMemory(filled),SocketFlags.None,timeout.Token);
                if(read==0)return;
                filled+=read;
                int offset=0;
                while(filled-offset>=HeaderBytes)
                {
                    ushort type=BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset));
                    ushort size=BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset+2));
                    if(type>2||size<HeaderBytes){log.LogWarning("PartyTcpRelayRejected Remote={Remote} Type={Type} Size={Size}",remote,type,size);return;}
                    if(filled-offset<size)break;
                    var packet=buffer.AsMemory(offset,size);offset+=size;
                    if(type==2)
                    {
                        // 客户端空闲约 10 秒发一次 type2（13B）；按心跳原样回送并保持连接，
                        // 断开会让客户端每 10 秒重连一次中继。
                        if(member.Id==0)return;
                        await SendAsync(member,packet.ToArray(),stop);
                    }
                    else if(type==0)
                    {
                        if(member.Id!=0)continue;
                        uint id=BinaryPrimitives.ReadUInt32LittleEndian(packet.Span[4..]);
                        if(id==0)return;
                        if(directory is not null)
                        {
                            // 固定键的连接（没有组队身份）只维持心跳，不登记也不转发。
                            if(id==LocalEntryPackets.DefaultRoutingKey){member.Id=id;member.Solo=true;continue;}
                            if(!directory.Admits(id,(remote as IPEndPoint)?.Address))
                            {
                                log.LogWarning("PartyTcpRelayLoginRejected Id={Id:X8} Remote={Remote}",id,remote);
                                return;
                            }
                        }
                        member.Id=id;
                        if(_members.TryGetValue(id,out var old)&&old!=member)try{old.Socket.Close();}catch(ObjectDisposedException){}
                        _members[id]=member;
                        log.LogInformation("PartyTcpRelayLogin Id={Id:X8} Remote={Remote}",id,remote);
                    }
                    else
                    {
                        if(member.Id==0)return;
                        byte[] forward=packet.ToArray();
                        BinaryPrimitives.WriteUInt16LittleEndian(forward,3);
                        uint target=BinaryPrimitives.ReadUInt32LittleEndian(forward.AsSpan(8));
                        if(directory is not null)
                        {
                            if(member.Solo)continue;
                            if(target==0&&size==DiscoveryBytes)
                            {
                                foreach(uint mate in directory.MatesOf(member.Id))
                                {
                                    if(!_members.TryGetValue(mate,out var receiver))continue;
                                    byte[] copy=(byte[])forward.Clone();
                                    BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(8),mate);
                                    await SendAsync(receiver,copy,stop);
                                }
                                continue;
                            }
                            if(!directory.Mates(member.Id,target))
                            {
                                if(member.Missing.Add(target))
                                    log.LogWarning("PartyTcpRelayTargetForeign From={From:X8} Target={Target:X8} Size={Size}",member.Id,target,size);
                                continue;
                            }
                        }
                        if(_members.TryGetValue(target,out var peer))await SendAsync(peer,forward,stop);
                        else if(member.Missing.Add(target))
                            log.LogWarning("PartyTcpRelayTargetAbsent From={From:X8} Target={Target:X8} Size={Size}",member.Id,target,size);
                    }
                }
                if(offset>0){Buffer.BlockCopy(buffer,offset,buffer,0,filled-offset);filled-=offset;}
            }
        }
        catch(Exception e) when(e is OperationCanceledException or SocketException or ObjectDisposedException){}
        finally
        {
            if(member.Id!=0&&_members.TryRemove(new KeyValuePair<uint,Member>(member.Id,member)))
                log.LogInformation("PartyTcpRelayLogout Id={Id:X8} Remote={Remote}",member.Id,remote);
            try{socket.Shutdown(SocketShutdown.Both);}catch(Exception){}
            socket.Dispose();member.Gate.Dispose();
        }
    }

    private static async ValueTask SendAsync(Member peer,byte[] packet,CancellationToken stop)
    {
        try
        {
            await peer.Gate.WaitAsync(stop);
            try
            {
                int sent=0;
                while(sent<packet.Length)sent+=await peer.Socket.SendAsync(packet.AsMemory(sent),SocketFlags.None,stop);
            }
            finally{peer.Gate.Release();}
        }
        catch(Exception e) when(e is SocketException or ObjectDisposedException)
        {
            try{peer.Socket.Close();}catch(Exception){}
        }
    }
}
