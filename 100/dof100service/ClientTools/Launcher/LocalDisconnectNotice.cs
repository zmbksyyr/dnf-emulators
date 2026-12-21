internal static partial class Program
{
 // Pinned client: CNGameSocket::Proc handles WSAECONNABORTED/WSAECONNRESET
 // (10053/10054) with localized text 0x91, "network unstable; game will end".
 // Suppress only that popup for the loopback profile validated by LoadConfiguration.
 // The original error logging, socket close and temporary-string destruction still
 // run. A lost TCP connection is never treated as a successful game connection.
 const int DisconnectNoticeContext = 0x4FB078D;
 const int DisconnectNoticeCall = 0x4FB079C;
 const string DisconnectNoticeOriginal = "4533C9BA03050000488B0D4C682805E82F989CFF488B842420010000";
 static void PatchLocalDisconnectNotice(Target target)
 {
  Suspend(target);
  try {
   var expected=Convert.FromHexString(DisconnectNoticeOriginal);
   if(Read(target.Handle,target.Base+DisconnectNoticeContext,expected.Length)?.SequenceEqual(expected)!=true)
    throw new Exception("本地网络提示入口版本不匹配。");
   // The return value is overwritten by the next MOV. All owned strings are
   // freed by the unmodified caller, so omitting this call preserves its ABI.
   WriteCode(target.Handle,target.Base+DisconnectNoticeCall,Convert.FromHexString("9090909090"));
   target.LocalDisconnectNotice=true;
   Log("LOCAL_DISCONNECT_NOTICE_DISABLED message=0x91 errors=10053,10054; native socket error handling retained");
  } finally { Resume(target); }
 }
}
