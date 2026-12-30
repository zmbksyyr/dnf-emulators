using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    // 角色资料、移动、队伍列表和临时 N86 都走同一条连接的 FIFO。
    // 正常情况下 send 直接进入 TCP 的有界队列。出现背压时，后续批次挂在本连接的
    // 上一批之后，绝不在世界锁内等待可写。计数包含尚未完成的第一批。
    internal const int MaxPendingWorldFrames=1024;
    private sealed class PeerOutbox(GameSession session,Func<byte[],CancellationToken,ValueTask> send,ILogger log)
    {
        private readonly object _enqueue=new();
        private Task<bool> _tail=Task.FromResult(true);
        private int _pending;
        private int _failed;

        // N29 走本连接自己的路由，不能越过已经排队的队友资料。只在世界锁外调用。
        public async ValueTask DrainAsync(CancellationToken token)
        {
            Task tail;
            lock(_enqueue)tail=_tail;
            await tail.WaitAsync(token);
            if(Volatile.Read(ref _failed)!=0)throw new IOException("World send queue failed");
        }

        public Task<bool> Post(byte[][] packets,Func<bool>? current=null)
        {
            if(packets.Length==0)return Task.FromResult(true);
            // 公会和同屏广播也能从世界锁外入队，只在本连接上排序。
            lock(_enqueue)
            {
                if(Volatile.Read(ref _failed)!=0)return Task.FromResult(false);
                if(Interlocked.Add(ref _pending,packets.Length)>MaxPendingWorldFrames)
                {
                    Interlocked.Add(ref _pending,-packets.Length);
                    Fail(new IOException("World send queue full"));
                    return Task.FromResult(false);
                }
                return _tail=DeliverAsync(_tail,packets,current);
            }
        }

        private async Task<bool> DeliverAsync(Task previous,byte[][] packets,Func<bool>? current)
        {
            try
            {
                await previous;
                if(Volatile.Read(ref _failed)!=0||current?.Invoke()==false)return false;
                // 入队后由接收者承担超时，不能因为发送者下线而漏掉后续移除包。
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                foreach(var packet in packets)await send(packet,timeout.Token);
                return true;
            }
            catch(Exception error)
            {
                Fail(error);
                return false;
            }
            finally{Interlocked.Add(ref _pending,-packets.Length);}
        }

        private void Fail(Exception error)
        {
            if(Interlocked.Exchange(ref _failed,1)!=0)return;
            // 不能在已缺帧的连接继续投影角色或奖励。TcpServer 观察会话结束并回收连接。
            _=Task.Run(()=>
            {
                session.Cancel();
                log.LogWarning(error,"PartySendFailed Session={Session} Pending={Pending}",session.Id,Volatile.Read(ref _pending));
            });
        }
    }
}
