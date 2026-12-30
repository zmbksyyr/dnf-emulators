namespace NativeLauncher;
public static class ServerReadiness {
 public static async Task Wait(string endpoint,Func<int?> exitCode,Func<TimeSpan,Task> progress,TimeSpan timeout,CancellationToken ct=default){
  var watch=System.Diagnostics.Stopwatch.StartNew();
  using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(timeout);
  try{
   using var api=new AccountClient(endpoint);
   while(true){
    ct.ThrowIfCancellationRequested();
    if(exitCode() is int code)throw new InvalidOperationException($"服务进程已退出，退出码 {code}；请查看 server/logs 当日日志。");
    await progress(watch.Elapsed);
    try{await api.EnsureNative(deadline.Token);return;}
    catch(HttpRequestException){}
    catch(TaskCanceledException)when(!deadline.IsCancellationRequested){}
    await Task.Delay(TimeSpan.FromSeconds(2),deadline.Token);
   }
  }catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new TimeoutException($"服务初始化等待已达 {timeout.TotalMinutes:F1} 分钟；未重复启动或终止服务，请查看 server/logs 后再检查连接。");}
 }
}