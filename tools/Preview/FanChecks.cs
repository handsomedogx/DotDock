using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DotDock;

internal static partial class Preview
{
    private static void FanChecks()
    {
        void Test(bool ok,string msg) { if(!ok) throw new Exception("Fan: "+msg); }
        var work=new System.Drawing.Rectangle(0,0,1920,1032);
        var far=new Point(-3000,-2000);
        foreach(int sx in new[]{1,-1})
        foreach(int sy in new[]{1,-1})
        {
            Point Near(int distance)=>new(sx==1?distance:work.Right-distance,sy==1?distance:work.Bottom-distance);
            Test(Placement.PreferFan(work,Near(104),1,false),"enter");
            Test(Placement.PreferFan(work,Near(124),1,true) && !Placement.PreferFan(work,Near(124),1,false),"hysteresis");
            Test(!Placement.PreferFan(work,Near(180),1,true),"exit");
            foreach(int n in new[]{0,1,2,3,4,5,6,7,8,9,24})
            {
                var entries=DockEntry.FromPaths(Enumerable.Range(0,n).Select(i=>Path.GetFullPath($"example-{i}.txt")));
                var s=new Motion(entries) {CornerSign=new Vector(sx,sy)};
                void Advance(int frames,Point p){for(int j=0;j<frames;j++) s.Step(1d/120,p);}
                Advance(24,new Point());
                if(n>=2) Test(s.FanPhase(0)>s.FanPhase(s.VisibleCount-1),"stagger");
                Advance(90,new Point());
                Test(s.Open==1 && s.Hit(new Point())==Motion.Core,"core");
                Test(s.VisibleCount==Math.Min(8,n),"capacity");
                for(int i=0;i<s.VisibleCount;i++)
                {
                    var pos=s.FanSlot(i);
                    Test(pos.X*sx>=-.01 && pos.Y*sy>=-.01,"orientation");
                    Test(Math.Abs((pos-new Point()).Length-s.FanRadius)<.01,"radius");
                    for(int step=0;step<=12;step++) Advance(5,new Point(pos.X*step/12,pos.Y*step/12));
                    Test(s.Open==1 && s.Hit(pos)==i,"hover "+i);
                    var box=s.IconRect(i);
                    Test(Math.Abs(box.X+box.Width/2)+box.Width/2<394 && Math.Abs(box.Y+box.Height/2)+box.Height/2<394,"bounds");
                }
                if(n>1)
                {
                    var a=s.FanSlot(0)-new Point();
                    var b=s.FanSlot(s.VisibleCount-1)-new Point();
                    Test(Math.Abs(Vector.Multiply(a,b))<.01,"quarter turn");
                    var tile=s.Items[0];
                    s.BeginSort(0,s.FanSlot(0));
                    var target=s.FanSlot(s.VisibleCount-1);
                    s.SetTarget(target);
                    Advance(12,target);
                    s.DropSort(target);
                    Test(s.Items[s.VisibleCount-1]==tile,"reorder");
                }
                if(n>8)
                {
                    Test(s.Hit(s.FanArrow(Motion.Next))==Motion.Next,"scroll control");
                    s.Scroll(2);Advance(42,new Point());
                    Test(s.First>0 && s.Hit(s.FanSlot(s.First))==s.First,"scroll");
                }
                s.Fold();Advance(36,far);
                Test(s.Open>0 && s.Open<1,"return flight");
                Advance(100,far);
                Test(s.Open==0 && !s.Contains(s.FanSlot(s.First)),"closed");
                s.CornerSign=default;Advance(150,new Point());
                Test(!s.Fan && s.Open==1 && s.First+s.VisibleCount<=s.Items.Count,"back to strip");
            }
        }
        Console.WriteLine("Four corners, fan sweep, hover corridor, ordering, overflow and retraction passed.");
    }

    private static void FanPreview(bool video)
    {
        const int side=660,fps=60;
        var s=new Motion([new("files",null),new("web",null),new("photos",null),new("music",null)])
            {CornerSign=new Vector(-1,1)};
        var origin=new Point(272,58);
        var art=new DockPainter();
        var glass=new Glass();
        var bg=MakeBackdrop(1200,800);
        int size=Glass.FanSpan*2;
        var source=new int[1200*800];
        var buf=new int[size*size];
        bg.CopyPixels(source,1200*4,0);
        int left=(int)((origin.X+s.FanSample.X)*2)-size/2;
        int top=(int)((origin.Y+s.FanSample.Y)*2)-size/2;
        for(int j=0;j<size;j++)
        for(int i=0;i<size;i++) buf[j*size+i]=source[Math.Clamp(j+top,0,799)*1200+Math.Clamp(i+left+300,0,1199)];
        glass.Present(new GlassFilter().DevelopFan(buf,size));
        var encode=new ProcessStartInfo("ffmpeg","-v error -y -f rawvideo -pixel_format bgra -video_size 660x660 -framerate 60 -i pipe:0 -an -c:v libx264 -preset veryfast -crf 14 -pix_fmt yuv420p -movflags +faststart dist/DotDock-fan.mp4")
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};
        Directory.CreateDirectory("dist");
        using var encoder=video?Process.Start(encode):null;
        var result=new byte[side*side*4];
        var cursor=Geometry.Parse("M0 0 L.4 19.3 5.1 14.7 8.7 22.2 12.2 20.5 8.7 13.1 15.3 12.8 Z");
        var line=new Pen(Brushes.White,1.4){LineJoin=PenLineJoin.Round};
        for(int i=0;i<fps*5;i++)
        {
            double t=(double)i/fps;
            var p=Blend(new Point(-290,210),new Point(-3,4),.18,1.05,t);
            p=Blend(p,s.FanSlot(0),1.53,2.05,t);
            p=Blend(p,s.FanSlot(1),2.46,2.86,t);
            p=Blend(p,s.FanSlot(2),3,3.32,t);
            p=Blend(p,new Point(-296,271),3.64,4.13,t);
            s.Step(1d/fps,p);
            if(!video && i is not (23 or 65 or 72 or 79 or 86 or 103 or 141 or 214 or 259 or 268 or 285)) continue;
            var drawing=new DrawingVisual();
            using(var dc=drawing.RenderOpen())
            {
                dc.DrawImage(bg,new Rect(-300,0,1200,800));
                dc.PushTransform(new ScaleTransform(2,2));
                dc.PushTransform(new TranslateTransform(origin.X-Motion.Cx,origin.Y-Motion.Cy));
                art.Paint(dc,s,glass,2);
                dc.Pop();
                dc.PushTransform(new TranslateTransform(origin.X+p.X,origin.Y+p.Y));
                dc.DrawGeometry(Brushes.Black,line,cursor);
                dc.Pop();dc.Pop();
            }
            var frame=new RenderTargetBitmap(side,side,96,96,PixelFormats.Pbgra32);
            frame.Render(drawing);
            if(encoder==null) Save(frame,$"artifacts/fan-{i:D3}.png");
            else
            {
                frame.CopyPixels(result,side*4,0);
                encoder.StandardInput.BaseStream.Write(result);
            }
        }
        if(encoder!=null)
        {
            encoder.StandardInput.Close();
            encoder.WaitForExit();
            if(encoder.ExitCode!=0) throw new Exception("Video encoding failed.");
        }
    }
}
