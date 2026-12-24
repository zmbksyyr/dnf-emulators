using System.Drawing.Drawing2D;

namespace SshManager;

internal static class Landscape
{
    internal static void Draw(Graphics g, Rectangle bounds)
    {
        var state = g.Save();
        g.SetClip(bounds, CombineMode.Intersect);
        g.TranslateTransform(bounds.X,bounds.Y);
        int w=bounds.Width,h=bounds.Height;
        using var sky=new LinearGradientBrush(new Rectangle(0,0,w,h),Color.MidnightBlue,Color.LightSalmon,90f);
        sky.InterpolationColors=new ColorBlend{
            Positions=[0,.39f,.67f,.86f,1],
            Colors=[Color.FromArgb(20,37,87),Color.FromArgb(61,96,180),Color.FromArgb(160,145,220),Color.FromArgb(255,176,152),Color.FromArgb(255,224,163)]
        };
        g.FillRectangle(sky,0,0,w,h);
        var random=new Random(115);
        using var star=new SolidBrush(Color.FromArgb(190,225,248,255));
        for(int i=0;i<w/4;i++){
            int x=random.Next(w),y=random.Next(h*3/5);
            g.FillRectangle(star,x,y,1,1);
            if(i%13==0){g.FillRectangle(star,x-2,y,5,1);g.FillRectangle(star,x,y-2,1,5);}
        }
        float mx=w*.74f,my=h*.29f,r=Math.Min(w*.052f,h*.105f);
        for(int i=5;i>=1;i--){
            using var halo=new SolidBrush(Color.FromArgb(12,230,247,255));
            float a=r*(1+i*.29f);
            g.FillEllipse(halo,mx-a,my-a,a*2,a*2);
        }
        g.FillEllipse(Brushes.Ivory,mx-r,my-r,2*r,2*r);
        using var haze=new SolidBrush(Color.FromArgb(39,255,219,215));
        for(int i=0;i<32;i++){
            int x=random.Next(w),y=random.Next(h*2/5,h*4/5);
            g.FillRectangle(haze,x-60,y,random.Next(42,190),random.Next(1,5));
        }
        g.SmoothingMode=SmoothingMode.None;
        void Ridge(double level,int step, Color color){
            using var b=new SolidBrush(color);
            double rise=0;
            for(int x=0;x<w;x+=step){
                rise=.92*rise+(random.NextDouble()-.5)*h*.058;
                int y=(int)(h*(level+.063*Math.Cos(x*13.0/w)-.16*Math.Pow((double)x/w,4))+rise);
                g.FillRectangle(b,x,y,step,h);
            }
        }
        Ridge(.76,4,Color.FromArgb(106,107,186));
        Ridge(.84,3,Color.FromArgb(66,77,152));
        using var stone=new SolidBrush(Color.FromArgb(32,44,102));
        using var glow=new SolidBrush(Color.FromArgb(255,209,126));
        int baseY=(int)(h*.80);
        void Tower(int x,int top,int size){
            g.FillRectangle(stone,x-size,top,size*2,baseY-top+6);
            g.FillRectangle(stone,x-size-2,top+4,2*size+4,3);
            for(int i=0;i<=size+3;i++)
                g.FillRectangle(stone,x-i,top-(size+3-i)*3,2*i+1,4);
            g.FillRectangle(stone,x,top-size*3-21,1,18);
            g.FillRectangle(glow,x,top-size*3-21,8,3);
            for(int y=top+12;y<baseY;y+=15)
                for(int dx=-size+4;dx<size-1;dx+=6)if(random.Next(3)!=0)g.FillRectangle(glow,x+dx,y,2,5);
        }
        int keep=w*87/100, unit=Math.Max(6,Math.Min(w/55,h/24));
        g.FillRectangle(stone,keep-4*unit,baseY-3*unit,8*unit,4*unit);
        Tower(keep-unit,(int)(h*.56),unit);
        Tower(keep+unit,(int)(h*.43),unit);
        Tower(keep+3*unit,(int)(h*.61),unit*2/3);
        Tower(keep-4*unit,(int)(h*.67),unit*2/3);
        g.FillPolygon(stone,new Point[]{new(w/2,h),new(keep-6*unit,baseY),new(keep,baseY-unit),new(w,baseY),new(w,h)});
        Ridge(.96,4,Color.FromArgb(17,30,73));
        using var shade=new LinearGradientBrush(new Rectangle(-1,0,w+2,h),Color.Transparent,Color.Transparent,0f);
        shade.InterpolationColors=new ColorBlend{
            Positions=[0,.38f,.74f,1],
            Colors=[Color.FromArgb(245,13,30,70),Color.FromArgb(194,18,40,90),Color.FromArgb(0,18,40,90),Color.Transparent]
        };
        g.FillRectangle(shade,0,0,w,h);
        g.Restore(state);
    }
}
