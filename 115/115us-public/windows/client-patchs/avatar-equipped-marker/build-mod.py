from pathlib import Path
import hashlib,json,zipfile,sys,argparse
sys.dont_write_bytecode=True
R=Path(__file__).parent
sys.path.insert(0,str(R/'src'))
from beast_hud_assets import build
asset=build(R/'dist/ImagePacks2/z_115us_beast_controls.NPK')
parser=argparse.ArgumentParser()
parser.add_argument('--dll',type=Path,default=R/'dist/dinput8.dll')
dll=parser.parse_args().dll
digest=hashlib.sha256(dll.read_bytes()).hexdigest()
manifest={'schema':2,'id':'qol.avatar-equipped-marker','version':'1.1.4-beast-host-merged-candidate',
 'name':'神兽图片与穿戴校验及宿主加载合并（候选v3）','author':'本地整合',
 'description':'保留中文插件宿主加载链；补齐按钮NPK原生索引校验，修复红叉；城镇/副本按当前实际穿戴的完整八件判断，禁止外观快照或默认装扮补足空槽。保留已验收的原生层级、光标与点击。待实机复验。',
 'permissions':['client.file.write'],'layers':{'client':{'ops':[{
 'kind':'file.replace','target':'dinput8.dll','source':'client/dinput8.dll',
 'size':dll.stat().st_size,'sha256':digest,'note':'Existing combined DLL; native beast UI controls replace the topmost HWND overlay. Backup and exact uninstall supported.'},
 {'kind':'file.add','target':'ImagePacks2/'+asset.name,'source':'client/ImagePacks2/'+asset.name,
 'size':asset.stat().st_size,'sha256':hashlib.sha256(asset.read_bytes()).hexdigest(),
 'note':'Original button artwork in an isolated native NPK; required with this DLL.'}]}}}
out=R/'dist/avatar-equipped-marker.mod.zip'
with zipfile.ZipFile(out,'w',zipfile.ZIP_DEFLATED) as z:
 z.writestr('mod.json',json.dumps(manifest,ensure_ascii=False,indent=2)+'\n')
 z.write(dll,'client/dinput8.dll');z.write(asset,'client/ImagePacks2/'+asset.name);z.write(R/'README.md','README.md')
print(json.dumps({'package':str(out),'dll_sha256':digest,'bytes':dll.stat().st_size},ensure_ascii=False))
