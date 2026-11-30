using System.Reflection;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopIsland;

internal static class KaraokeDrawingTests
{
    internal static void Run(Action<string,bool,string> check)
    {
        bool reduced=Motion.Reduced;
        try
        {
            Motion.Reduced=true;
            foreach(bool compact in new[]{false,true})
            {
                var source=new TextBlock{Text="Сначала играет музыка, затем продолжается строка текста",FontSize=compact?13:16,
                    FontWeight=FontWeights.SemiBold,FontFamily=new FontFamily("Segoe UI"),LineHeight=24,VerticalAlignment=VerticalAlignment.Top,TextWrapping=compact?TextWrapping.NoWrap:TextWrapping.Wrap};
                var line=new KaraokeLine(source,compact){ReadAlong=true,TimingFrame=new(16,6,16,.5,true),WordPosition=21.99};
                var panel=new Grid{Width=compact?490:380};panel.Children.Add(source);panel.Children.Add(line);
                panel.Measure(new Size(panel.Width,100));panel.Arrange(new Rect(0,0,panel.Width,100));panel.UpdateLayout();
                var draw=(Action<DrawingContext>)typeof(KaraokeLine).GetMethod("OnRender",BindingFlags.Instance|BindingFlags.NonPublic)!.CreateDelegate(typeof(Action<DrawingContext>),line);
                var output=new DrawingGroup();
                for(int i=0;i<20;i++){using var dc=output.Open();draw(dc);}
                int geometry=line.GeometryBuildCount;
                long before=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<100;i++){using var dc=output.Open();draw(dc);}
                long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                check("cached lyric drawing avoids reshaping glyphs in "+(compact?"compact":"expanded")+" frames",bytes<1_200_000&&line.GeometryBuildCount==geometry,$"bytes={bytes}, renders=100");
                var old=Pixels(output,(int)panel.Width);
                source.Text="Новая строка: другие слова";
                source.FontStyle=FontStyles.Italic;
                panel.Measure(new Size(panel.Width,100));panel.Arrange(new Rect(0,0,panel.Width,100));panel.UpdateLayout();
                using(var dc=output.Open())draw(dc);
                check("cached lyric drawing follows text and font changes in "+(compact?"compact":"expanded")+" mode",!old.AsSpan().SequenceEqual(Pixels(output,(int)panel.Width)),"");
                line.ReadAlong=false;line.Progress=.5;
                using(var dc=output.Open())draw(dc);
                check("ordinary lyric fill retains a visible cached text layer",Pixels(output,(int)panel.Width).Any(value=>value!=0),"");
                geometry=line.GeometryBuildCount;before=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<100;i++){line.Progress=.5+(i%2)*.001;using var dc=output.Open();draw(dc);}
                bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                check("ordinary fill reuses only the current character geometry in "+(compact?"compact":"expanded")+" frames",bytes<1_200_000&&line.GeometryBuildCount==geometry,$"bytes={bytes}, renders=100");
                old=Pixels(output,(int)panel.Width);line.Progress=.8;
                using(var dc=output.Open())draw(dc);
                check("ordinary fill advances its mask when another character starts",line.GeometryBuildCount>geometry&&!old.AsSpan().SequenceEqual(Pixels(output,(int)panel.Width)),"");
            }
        }
        finally{Motion.Reduced=reduced;}
    }
    private static byte[] Pixels(DrawingGroup drawing,int width)
    {
        var image=new System.Windows.Media.Imaging.RenderTargetBitmap(width,100,96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();using(var dc=visual.RenderOpen())dc.DrawDrawing(drawing);image.Render(visual);
        var pixels=new byte[width*100*4];image.CopyPixels(pixels,width*4,0);return pixels;
    }
}
