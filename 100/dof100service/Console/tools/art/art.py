"""用客户端三觉立绘合成 1920x1042 底图（窗口 1447x785 的比例）。用法：python art.py <ImagePacks2 目录> <输出目录>
名字.jpg 给控制台，L_名字.jpg 给玩家登录器（人物靠左，让开公告卡）。
立绘放在侧栏右边、卡片左边的空处；背景取立绘自己的颜色，加暗角和光。"""
import sys,pathlib;sys.path.insert(0,str(pathlib.Path(__file__).parent));import npk
from PIL import Image,ImageFilter,ImageEnhance,ImageChops,ImageDraw
P,O=sys.argv[1:3];W,H=1920,1042
im=npk.Img(npk.raw(P+'/sprite_interface2_awakening3_awakening3_cha.NPK','sprite/interface2/awakening3/awakening3_cha/awakening3_cha.img'))
J={'jianhun':0,'kuangzhan':2,'axiuluo':3,'xuefa':42,'liulang':50,'andian':48,'juezhan':58,'shengqi':62,'wunv':64}
for name,x0,left in [(k,225,60) for k in J]+[('L_'+k,-130,0) for k in J]:
    i=J[name.replace('L_','')];c=im(i).convert('RGBA');k=H*1.02/c.height;c=c.resize((round(c.width*k),round(c.height*k)),Image.LANCZOS)
    # 右缘柔化，让立绘融进背景
    m=Image.new('L',c.size,255);d=ImageDraw.Draw(m)
    for x in range(260): d.line([(c.width-1-x,0),(c.width-1-x,c.height)],fill=round(255*(x/260)**1.2))
    for x in range(left): d.line([(x,0),(x,c.height)],fill=round(255*x/left))
    c.putalpha(ImageChops.multiply(c.getchannel('A'),m))
    base=Image.new('RGB',(W,H),'#07080c')
    big=c.resize((round(W*1.5),round(W*1.5*c.height/c.width)));glow=Image.new('RGB',(W,H),'#07080c')
    glow.paste(big,(-round(W*.12),(H-big.height)//2),big);glow=glow.filter(ImageFilter.GaussianBlur(110))
    glow=ImageEnhance.Color(ImageEnhance.Brightness(glow).enhance(.8)).enhance(1.35)
    v=Image.radial_gradient('L').resize((W*2,H*2)).crop((W-round(W*.42),H-round(H*.45),W*2-round(W*.42),H*2-round(H*.45)))
    base=Image.composite(base,glow,v.point(lambda q:min(255,int(q*1.25))))
    base.paste(c,(x0,H-c.height+10),c);base.save(f'{O}/{name}.jpg',quality=92)
