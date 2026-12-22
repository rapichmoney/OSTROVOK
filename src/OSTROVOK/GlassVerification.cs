using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OSTROVOK;

public partial class MainWindow
{
    private async Task VerifyGlassAsync(string output)
    {
        var checks=new List<object>();
        var samples=new List<object>();
        int failures=0;
        void Check(string name,bool ok) { checks.Add(new {name,ok}); if(!ok) failures++; }
        try
        {
            timer.Stop(); lyricTimer.Stop(); leaveTimer.Stop();
            var legacy=JsonSerializer.Deserialize<AppSettings>("{\"Radius\":17,\"ReadAlong\":true}")!;
            Check("upgrade defaults",legacy.AdaptiveGlass && !legacy.MaterialIntroduced && legacy.ReadAlong && legacy.Radius==17);
            var fresh=new AppSettings();
            Check("fresh default",fresh.AdaptiveGlass && !InitializeMaterial(fresh,false) && !InitializeMaterial(fresh,true));
            Check("offer migration",InitializeMaterial(legacy,true));
            ChooseGlass(false);
            var saved=store.Load("settings.json",()=>new AppSettings());
            Check("explicit classic survives reload",!saved.AdaptiveGlass && saved.MaterialIntroduced);
            foreach(int scale in new[]{100,125,150,175,200})
                foreach(bool docked in new[]{false,true})
                    Check($"blur mask {scale}% docked={docked}",Services.GlassBackdrop.VerifyMask(scale,docked));
            var probe=new Services.GlassBackdrop();
            probe.Update(handle,true,(int)ActualWidth,(int)ActualHeight,44,false);
            var accepted=probe.Active;
            probe.Update(handle,false,0,0,0,false);
            Check("native teardown",!probe.Active);
            Motion.Reduced=true;
            SetExpanded(false);
            settings.AdaptiveGlass=true; settings.MaterialIntroduced=false;
            pendingMaterialOffer=InitializeMaterial(settings,true);
            TryMaterialOffer();
            UpdateLayout();
            Check("offer shown",GlassOffer.IsVisible && GlassOffer.ActualHeight>=72);
            Capture(Path.Combine(output,"offer.png"));
            CloseMaterialOffer();
            TryMaterialOffer();
            var persisted=store.Load("settings.json",()=>new AppSettings());
            Check("dismissed once",!materialOffer && !pendingMaterialOffer && persisted.MaterialIntroduced && !InitializeMaterial(persisted,true));
            HandleCopiedText(new ClipboardEntry { Text="558715" });
            await Task.Delay(450);
            UpdateLayout();
            Check("result uses sky blue text only",CompactCardText.Text=="558715" &&
                CompactCardText.Foreground is SolidColorBrush brush && brush.Color==Color.FromRgb(135,206,250) &&
                CompactCardText.Background==null && CompactCard.IsVisible);
            Capture(Path.Combine(output,"result.png"));
            var example=new MainWindow(true){Owner=this,ShowInTaskbar=false,ShowActivated=false,IsHitTestVisible=false};
            example.Show();
            var style=new AppSettings { ReadAlong=true,Detached=true,CompactWidthOverride=380 };
            example.WelcomeExampleInitialize(WelcomeBuiltInTrack("gta-vi",style) with {Position=18});
            example.UpdateLayout();
            await Task.Delay(350);
            foreach(bool open in new[]{false,true})
            {
                example.SetExpanded(open);
                await Task.Delay(250);
                example.UpdateLayout();
                foreach(bool glass in new[]{false,true})
                {
                    example.PreviewMaterial(glass,true);
                    example.UpdateLayout();
                    var body=(LinearGradientBrush)example.Shell.Background;
                    Check($"material {open} {glass}",body.GradientStops.All(s=>s.Color.A==(glass?175:255)));
                    foreach(int dpi in new[]{96,144,192})
                    {
                        var w=example.ActualWidth;
                        var h=example.ActualHeight;
                        var graphic=new DrawingVisual();
                        using(var dc=graphic.RenderOpen())
                        {
                            MaterialSamples.DrawSample(dc,new Rect(0,0,w+32,h+32),new Rect(16,16,w,h),glass);
                            dc.DrawRectangle(new VisualBrush(example.Shell){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,w,h)},null,new Rect(16,16,w,h));
                        }
                        var bitmap=new RenderTargetBitmap((int)Math.Ceiling((w+32)*dpi/96),(int)Math.Ceiling((h+32)*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
                        bitmap.Render(graphic);
                        if(dpi==96)
                        {
                            var encoder=new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using var file=File.Create(Path.Combine(output,(open?"open":"mini")+(glass?"-glass":"-classic")+".png"));
                            encoder.Save(file);
                        }
                    }
                    using var process=Process.GetCurrentProcess();
                    var cpu=process.TotalProcessorTime;
                    var watch=Stopwatch.StartNew();
                    var frames=new List<double>();
                    double last=0;
                    void Frame(object? s,EventArgs e)
                    {
                        var now=watch.Elapsed.TotalMilliseconds;
                        if(last>0)frames.Add(now-last);
                        last=now;
                        example.Background=(frames.Count/20)%2==0?Brushes.White:Brushes.Black;
                    }
                    CompositionTarget.Rendering+=Frame;
                    await Task.Delay(3000);
                    CompositionTarget.Rendering-=Frame;
                    frames.Sort();
                    samples.Add(new{open,glass,cpuPercent=(process.TotalProcessorTime-cpu).TotalMilliseconds/watch.Elapsed.TotalMilliseconds*100/Environment.ProcessorCount,
                        fps=frames.Count/watch.Elapsed.TotalSeconds,p95=frames.Count>0?frames[(int)(frames.Count*.95)]:0,accepted,tier=RenderCapability.Tier>>16});
                }
            }
            example.Background=Brushes.Transparent;
            Motion.Reduced=false;
            example.PreviewMaterial(false,true);
            await Task.Delay(300);
            var mid=((LinearGradientBrush)example.Shell.Background).GradientStops[0].Color.A;
            Check("interpolated switch",mid>175 && mid<255);
            example.PreviewMaterial(true,true);
            example.WelcomeExampleLoadTrack(WelcomeBuiltInTrack("revenge",style));
            await Task.Delay(950);
            Check("track change keeps glass",((LinearGradientBrush)example.Shell.Background).GradientStops[0].Color.A==175);
            example.PreviewMaterial(true,false);
            await Task.Delay(900);
            Check("opaque fallback",((LinearGradientBrush)example.Shell.Background).GradientStops.All(s=>s.Color.A==255));
            example.Close();
        }
        catch(Exception ex){Check(ex.ToString(),false);}
        File.WriteAllText(Path.Combine(output,"glass.json"),JsonSerializer.Serialize(new{checks,failures,samples}));
        Application.Current.Shutdown(failures==0?0:1);
    }
}
