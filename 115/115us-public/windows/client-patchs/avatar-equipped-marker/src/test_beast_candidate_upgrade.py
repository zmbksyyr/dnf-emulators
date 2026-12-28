"""Exercise the packaged PowerShell recovery using isolated copies only."""
from pathlib import Path
import argparse, hashlib, json, shutil, subprocess, tempfile, zipfile

def sha(data):
    return hashlib.sha256(data).hexdigest()

def main():
    p=argparse.ArgumentParser()
    p.add_argument('--candidate',type=Path,required=True)
    p.add_argument('--client',type=Path,required=True,help='Read-only interrupted client')
    p.add_argument('--temp',type=Path,required=True)
    a=p.parse_args()
    candidate=a.candidate.resolve()
    targets=['dinput8.dll','ImagePacks2/z_115us_beast_controls.NPK',
             '.launcher-mods/modkit/registry.json','.launcher-mods/modkit/audit.jsonl',
             '.launcher-mods/modkit/backups/qol.avatar-equipped-marker/dinput8.dll']
    baseline={name:(a.client/name).read_bytes() if (a.client/name).exists() else None for name in targets}
    assert sha(baseline['dinput8.dll'])=='efe1231c674e2c1b292c7d5faf6cb869fb7e7148d7cd146dcb48b68f0185b9ef'
    assert baseline[targets[1]] is None, 'Expected interrupted state without NPK'
    def snapshot(client):
        return {name:(client/name).read_bytes() if (client/name).exists() else None for name in targets}
    def fixture(root):
        client=root/'client';client.mkdir(parents=True)
        for name,data in baseline.items():
            if data is not None:
                dest=client/name;dest.parent.mkdir(parents=True,exist_ok=True);dest.write_bytes(data)
        (client/'DFO.exe').write_bytes(b'fixture only, never run')
        return client
    def run(bundle,client,action='install',ok=True):
        result=subprocess.run(['powershell.exe','-NoProfile','-ExecutionPolicy','Bypass','-File',
            str(bundle/'manage.ps1'),'-ClientPath',str(client),'-Action',action],capture_output=True)
        if (result.returncode==0)!=ok:
            raise AssertionError(result.stdout.decode('utf-8',errors='replace')+result.stderr.decode('utf-8',errors='replace'))
        return result
    a.temp.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='beast-upgrade-',dir=a.temp.resolve()) as tmp:
        root=Path(tmp)
        client=fixture(root/'roundtrip')
        run(candidate,client)
        with zipfile.ZipFile(candidate/'beast-native-ui.mod.zip') as z:
            for name in targets[:2]:assert (client/name).read_bytes()==z.read('client/'+name)
        run(candidate,client) # Idempotent retry.
        run(candidate,client,'uninstall')
        assert (client/'dinput8.dll').read_bytes()==baseline[targets[4]]
        assert not (client/targets[1]).exists()
        print('PASS interrupted EFE123 + absent NPK -> merged install -> retry -> exact original uninstall')
        unknown=fixture(root/'unknown')
        (unknown/'dinput8.dll').write_bytes(b'unknown third party modification')
        before=snapshot(unknown);run(candidate,unknown,ok=False);assert snapshot(unknown)==before
        print('PASS unknown DLL refused with every tracked file unchanged')
        corrupt=fixture(root/'badbackup')
        (corrupt/targets[4]).write_bytes(b'corrupt backup')
        before=snapshot(corrupt);run(candidate,corrupt,ok=False);assert snapshot(corrupt)==before
        print('PASS corrupt original backup refused before mutation')
        fake=root/'failing-tool';shutil.copytree(candidate,fake)
        (fake/'tools/modkit.exe').unlink()
        compiler=root/'compile-fixture.ps1'
        compiler.write_text('''param([string]$Output)
$source=@'
using System;
using System.IO;
class FailureFixture {
 static int Main(string[] args) {
  if(args[0]=="verify") return 0;
  int i=Array.IndexOf(args,"--client");
  string client=args[i+1];
  File.WriteAllText(Path.Combine(client,"dinput8.dll"),"partial replacement");
  File.WriteAllText(Path.Combine(client,".launcher-mods/modkit/registry.json"),"partial registry");
  File.WriteAllText(Path.Combine(client,".launcher-mods/modkit/backups/qol.avatar-equipped-marker/dinput8.dll"),"partial backup");
  Directory.CreateDirectory(Path.Combine(client,"ImagePacks2"));
  File.WriteAllText(Path.Combine(client,"ImagePacks2/z_115us_beast_controls.NPK"),"partial resource");
  return 31;
 }
}
'@
Add-Type -TypeDefinition $source -OutputAssembly $Output -OutputType ConsoleApplication
''',encoding='utf-8-sig')
        subprocess.run(['powershell.exe','-NoProfile','-ExecutionPolicy','Bypass','-File',str(compiler),
                        '-Output',str(fake/'tools/modkit.exe')],check=True,capture_output=True)
        failure=fixture(root/'failure');before=snapshot(failure)
        run(fake,failure,ok=False);assert snapshot(failure)==before
        print('PASS mid-install failure restores DLL, absent NPK, registry and original backup byte-for-byte')

if __name__=='__main__':main()
