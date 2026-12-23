using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DotDock;

internal static class AxisChecks
{
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint h,int m,nint w,nint l);
    private static void Check(bool test,string what)
    {
        if(!test) throw new Exception(what);
    }
    public static void Logic()
    {
        foreach(double dpi in new[]{1,1.25,1.5,2})
        foreach(int offset in new[]{0,-1920})
        foreach(bool left in new[]{false,true})
        foreach(bool top in new[]{true,false})
        {
            var area=new System.Drawing.Rectangle(offset,-100,1920,1032);
            bool Vertical(int x,int y,bool last) =>Placement.PreferVertical(area,
                new Point(left?area.Left+x*dpi:area.Right-x*dpi,top?area.Top+y*dpi:area.Bottom-y*dpi),dpi,last);
            Check(Vertical(46,130,false),"side");
            Check(!Vertical(130,46,true),"end");
            Check(Vertical(50,53,true) && !Vertical(50,53,false),"corner stay");
            Check(Vertical(111,200,true) && !Vertical(111,200,false),"release");
            Check(!Vertical(154,221,true),"inland");
        }
        var opts=new DockOptions{GlassOpacity=0,Reflections=true,ReflectionGap=8,ReflectionLength=60,Direction=2};
        Check(opts.Normalized()==opts,"limits");
        Check((opts with {Direction=9}).Normalized().Direction==0,"bad direction");
        Console.WriteLine("All four corners, edge hysteresis and orientation options passed.");
    }

    public static void Run()
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        using var shell=new DesktopShell();
        var prefs=new Preferences {Options=new DockOptions{ReflectionOpacity=60,Reflections=true,HoverDesktop=false}};
        var work=SystemParameters.WorkArea;
        prefs.X=(int)work.Left+60;
        prefs.Y=(int)(work.Top+work.Height*.5);
        Point cursor=new(-3000,-3000);
        var w=new DockWindow(shell,prefs){ReadCursor=()=>cursor,DetectFullscreen=(_,_)=>false};
        app.MainWindow=w;
        w.ContentRendered+=async(_,_)=>{
            try
            {
                var surface=w.Surface;
                var s=surface.State;
                var hwnd=new WindowInteropHelper(w).Handle;
                var root=System.IO.Path.GetFullPath("artifacts");
                Directory.CreateDirectory(root);
                Point Screen(double x,double y)
                {
                    var p=s.Axes(new Point(x,y));
                    var dpi=VisualTreeHelper.GetDpi(surface).DpiScaleX;
                    return surface.PointToScreen(new Point(surface.ActualWidth*.5+p.X*surface.PixelScale/dpi,
                        surface.ActualHeight*.5+p.Y*surface.PixelScale/dpi));
                }
                int Code(Point p)=>((int)Math.Round(p.X)&65535)|((int)Math.Round(p.Y)<<16);
                int Client(double x,double y)
                {
                    var pos=Screen(x,y);
                    var origin=surface.PointToScreen(new Point());
                    return Code(new Point(pos.X-origin.X,pos.Y-origin.Y));
                }
                void Capture(string name)
                {
                    var bmp=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bmp.Render(surface);
                    var enc=new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    using var output=File.Create(System.IO.Path.Combine(root,name+".png"));
                    enc.Save(output);
                }
                await Task.Delay(400);
                Check(s.Vertical && s.Flip && surface.ActualHeight>surface.ActualWidth,"auto left axis");
                cursor=Screen(s.Anchor.X,s.Anchor.Y);
                await Task.Delay(700);
                Check(s.Open==1 && (!w.CanRefract || surface.Glass.Image!=null),"vertical hover and sample");
                cursor=Screen(s.X+s.Slot(0),0);
                await Task.Delay(310);
                Check(s.Hover==0 && s.LabelFade>.5,"upright left hover");
                Capture("vertical-left");
                s.Pinned=true;
                cursor=new Point(-3000,-3000);
                w.ApplyAppearance(prefs.Options with{GlassOpacity=0},true);
                await Task.Delay(350);
                Check(surface.Glass.Image==null,"zero opacity stops glass");
                Point gap=Screen(s.X-91,0);
                Check(SendMessageW(hwnd,0x84,0,Code(gap))==1,"gap hit");
                Check(await DropProbe.DropAsync(gap,[Environment.ProcessPath!]),"vertical OLE gap drop");
                await Task.Delay(490);
                Check(s.Items.Count==8,"drop count");
                int index=s.Items.FindIndex(t=>t.Entry.Path!=null);
                var first=s.Items[index];
                SendMessageW(hwnd,0x201,1,Client(s.X+s.Slot(index),0));
                int dest=Client(s.X+s.Slot(0),0);
                SendMessageW(hwnd,0x200,1,dest);
                Check(s.Sorting,"vertical lift");
                SendMessageW(hwnd,0x202,0,dest);
                Check(s.Items[0]==first,"vertical reorder");
                await Task.Delay(600);
                Capture("vertical-clear");
                var more=Directory.GetFiles(System.IO.Path.GetFullPath("Art")).Take(7).ToArray();
                Check(await DropProbe.DropAsync(Screen(s.X,0),more),"overflow insert");
                await Task.Delay(350);
                Check(s.Overflow,"overflow");
                int before=s.First;
                SendMessageW(hwnd,0x20a,-120<<16,Code(Screen(s.X,0)));
                Check(s.First==before+1,"vertical wheel");
                prefs.X=(int)(work.Width-48);
                w.ApplyAppearance(prefs.Options with{Direction=2},true);
                await Task.Delay(550);
                Check(s.Vertical && !s.Flip,"right orientation");
                cursor=Screen(s.X+s.Slot(s.First+2),0);
                await Task.Delay(370);
                Capture("vertical-right");
                w.ApplyAppearance(prefs.Options with{Direction=1},true);
                await Task.Delay(350);
                Check(!s.Vertical && surface.ActualWidth>surface.ActualHeight,"forced horizontal");
                cursor=new Point(-2000,-2000);
                prefs.X=(int)work.Left+52;
                prefs.Y=(int)work.Top+52;
                w.ApplyAppearance(prefs.Options,true);
                await Task.Delay(600);
                Check(s.Fan && s.CornerSign==new Vector(1,1) && !s.Vertical,"top left fan");
                Check(!w.CanRefract || surface.Glass.Image?.PixelWidth==Glass.FanSize,"fan backdrop");
                var core=Screen(0,0);
                Check(Hit(core)==1,"fan core hit test");
                nint Hit(Point pos)=>SendMessageW(hwnd,0x84,0,Code(pos));
                var start=s.FanSlot(s.First);
                var end=s.FanSlot(s.First+3);
                var tile=s.Items[s.First];
                cursor=Screen(start.X,start.Y);
                await Task.Delay(230);
                Check(s.Hover==s.First && Hit(cursor)==1,"fan hover");
                SendMessageW(hwnd,0x201,1,Client(start.X,start.Y));
                SendMessageW(hwnd,0x200,1,Client(end.X,end.Y));
                Check(s.Sorting,"fan drag");
                SendMessageW(hwnd,0x202,0,Client(end.X,end.Y));
                Check(s.Items[s.First+3]==tile,"fan reorder");
                await Task.Delay(540);
                int count=s.Items.Count;
                Check(await DropProbe.DropAsync(core,[Path.GetFullPath("Program.cs")]) && s.Items.Count==count+1,"fan file drop");
                s.Pinned=false;
                cursor=new Point(-2000,-2000);
                await Task.Delay(1580);
                Check(s.Open==0 && Hit(core)==1,"return to orb");
                w.ApplyAppearance(prefs.Options with{CornerFan=false},true);
                Check(!s.Fan,"corner opt out");
                Console.WriteLine("Native corner placement, sampling, hit testing, reordering, OLE, collapse and opt-out passed.");
                Console.WriteLine("Native side placement, transparent gap OLE, upright reorder, wheel, glass and direction passed.");
            }
            catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}
            finally {w.Close();}
        };
        app.Run(w);
    }
}
