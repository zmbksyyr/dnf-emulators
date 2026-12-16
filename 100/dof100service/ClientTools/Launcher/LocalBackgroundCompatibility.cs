// ACE validates its files during startup and the PBC module can load without a
// loader notification. The launcher keeps the file original before start, writes
// the compatible bytes once startup validation is over, and restores on exit.
internal static class LocalBackgroundCompatibility
{
 internal const string RelativePath = "AntiCheatExpert/InGame/x64/ACE-PBC-Game64.dll";
 internal const int FileOffset = 0x184B9; // .text RVA 0x190B9, raw section offset -0xC00.
 private static readonly byte[] Original = Convert.FromHexString("E9A2D00300");
 private static readonly byte[] Compatible = Convert.FromHexString("C390909090");

 internal static string Verify(string client)
 {
  string path=Path.Combine(client,RelativePath);
  if(!File.Exists(path)) return "absent"; // Do not restore a component removed by the user.
  byte[] data=File.ReadAllBytes(path);
  if(data.Length<FileOffset+Original.Length)
   throw new IOException("后台组件长度异常，未修改文件："+path);
  ReadOnlySpan<byte> at=data.AsSpan(FileOffset,Original.Length);
  if(at.SequenceEqual(Original)) return "original";
  if(at.SequenceEqual(Compatible)) return "compatible";
  throw new IOException("后台组件版本不匹配，未修改文件："+path);
 }

 internal static void Restore(string client,Action<string> log)=>Set(client,Original,"RESTORE",log);
 internal static void Patch(string client,Action<string> log)=>Set(client,Compatible,"PATCH",log);

 private static void Set(string client,byte[] desired,string action,Action<string> log)
 {
  string path=Path.Combine(client,RelativePath);
  if(!File.Exists(path)) return;
  int attempts=action=="RESTORE"?20:1;
  for(int attempt=0;attempt<attempts;attempt++){
   try{
    byte[] data=File.ReadAllBytes(path);
    if(data.Length<FileOffset+desired.Length) return;
    if(data.AsSpan(FileOffset,desired.Length).SequenceEqual(desired)) return;
    bool original=data.AsSpan(FileOffset,Original.Length).SequenceEqual(Original);
    bool compatible=data.AsSpan(FileOffset,Compatible.Length).SequenceEqual(Compatible);
    if(!original&&!compatible){
     log("LOCAL_BACKGROUND_CALLBACK_UNSUPPORTED "+Convert.ToHexString(data.AsSpan(FileOffset,Original.Length)));
     return;
    }
    FileAttributes attributes=File.GetAttributes(path);
    bool readOnly=(attributes&FileAttributes.ReadOnly)!=0;
    if(readOnly) File.SetAttributes(path,attributes&~FileAttributes.ReadOnly);
    try{desired.CopyTo(data,FileOffset);File.WriteAllBytes(path,data);}
    finally{if(readOnly) File.SetAttributes(path,attributes);}
    log("LOCAL_BACKGROUND_CALLBACK_"+action+" rva=190B9 bytes=5");
    return;
   }catch(Exception error) when(attempt+1<attempts&&(error is IOException or UnauthorizedAccessException)){
    Thread.Sleep(250);
   }catch(Exception error){
    log("LOCAL_BACKGROUND_CALLBACK_"+action+"_FAILED "+error.Message);
    return;
   }
  }
 }
}
