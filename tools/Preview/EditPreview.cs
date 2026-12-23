using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using DotDock;

internal static partial class Preview
{
    static void EditPreview(bool video)
    {
        var state=new Motion { Pinned=true };
        var art=new DockPainter();
        var bg=MakeBackdrop(1920,800);
        var glass=new Glass();
        var filter=new GlassFilter();
        var paths=DockEntry.FromPaths([Environment.SystemDirectory,
            Path.Combine(Environment.SystemDirectory,"notepad.exe"),Path.GetFullPath("README.md")]);
        var icons=paths.Select(e=>ShellIcons.LoadAsync(e.Path!).GetAwaiter().GetResult()).ToArray();
        var ff=new ProcessStartInfo("ffmpeg","-v error -y -f rawvideo -pixel_format bgra -video_size 1920x800 -framerate 60 -i pipe:0 -an -vf scale=1440:600 -c:v libx264 -preset veryfast -crf 15 -pix_fmt yuv420p -movflags +faststart dist/DotDock-drag.mp4")
            { UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true };
        Directory.CreateDirectory("dist");
        using var encoder=video?Process.Start(ff):null;
        byte[] pixels=new byte[1920*800*4];
        double width=0,offset=0;
        for(int i=0;i<480;i++)
        {
            double t=i/60d;
            var p=Blend(new Point(-336,-174),new Point(-65,2),.12,1.12,t);
            p=Blend(p,new Point(137,1),1.23,2.06,t);
            p=Blend(p,new Point(-58,0),2.76,3.45,t);
            p=Blend(p,new Point(-315,0),3.72,4.66,t);
            p=Blend(p,new Point(-315,-130),5.48,6.33,t);
            p=Blend(p,new Point(-430,-190),6.95,7.55,t);
            if(i==51) state.BeginReceive(paths,p);
            if(i==141)
            {
                state.DropFiles();
                foreach(var tile in state.Items)
                {
                    int j=Array.IndexOf(paths,tile.Entry);
                    if(j>=0) tile.Icon=icons[j];
                }
            }
            if(i==220 || i==328) state.BeginSort(state.Hit(p),p);
            if(state.Editing) state.SetTarget(p);
            if(i==291 || i==403) state.DropSort(p);
            state.Step(1d/60,p);
            if(!video && i is not (77 or 126 or 152 or 232 or 266 or 310 or 380 or 409 or 465)) continue;
            if(width!=state.SampleWidth || offset!=state.SampleX)
            {
                width=state.SampleWidth; offset=state.SampleX;
                int w=(int)(width*2);
                var buffer=new int[w*Glass.Height*2];
                bg.CopyPixels(new Int32Rect(960+(int)(2*offset)-w/2,400-Glass.Height,w,Glass.Height*2),
                              buffer,w*4,0);
                glass.Present(filter.Develop(buffer,w,Glass.Height*2));
            }
            var frame=Frame(art,glass,state,bg,true);
            if(encoder!=null)
            {
                frame.CopyPixels(pixels,1920*4,0);
                encoder.StandardInput.BaseStream.Write(pixels);
            }
            else Save(frame,$"artifacts/drag{i}.png");
        }
        if(encoder!=null)
        {
            encoder.StandardInput.Close();
            encoder.WaitForExit();
            if(encoder.ExitCode!=0) throw new Exception("Encoding failed");
        }
    }
}
