using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopIsland;

public partial class MainWindow
{
    private bool clipAboveTransport;
    private int clipLayoutRevision;
    private TaskCompletionSource? clipLayoutFinished;
    private Task MoveClipBlocksAsync(bool videoFirst,bool animate=true)
    {
        if(clipAboveTransport==videoFirst)return Task.CompletedTask;
        UpdateLayout();
        // Read rendered positions before canceling an interrupted movement.
        double transportY=PlayerTransport.TranslatePoint(new Point(),PlayerPlaybackArea).Y;
        double videoY=ClipPanel.TranslatePoint(new Point(),PlayerPlaybackArea).Y;
        FinishClipLayoutMotion();
        clipAboveTransport=videoFirst;
        Grid.SetRow(PlayerTransport,videoFirst?1:0);Grid.SetRow(ClipPanel,videoFirst?0:1);
        PlayerPlaybackArea.RowDefinitions[0].Height=videoFirst?new GridLength(1,GridUnitType.Star):GridLength.Auto;
        PlayerPlaybackArea.RowDefinitions[1].Height=videoFirst?GridLength.Auto:new GridLength(1,GridUnitType.Star);
        UpdateLayout();
        if(!animate||!Motion.Enabled||!expanded||!ClipPanel.IsVisible)return Task.CompletedTask;
        var controls=new TranslateTransform(0,transportY-PlayerTransport.TranslatePoint(new Point(),PlayerPlaybackArea).Y);
        var video=new TranslateTransform(0,videoY-ClipPanel.TranslatePoint(new Point(),PlayerPlaybackArea).Y);
        PlayerTransport.RenderTransform=controls;ClipPanel.RenderTransform=video;
        UpdateLayout();
        Panel.SetZIndex(PlayerTransport,2);Panel.SetZIndex(ClipPanel,1);
        int revision=++clipLayoutRevision;
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);clipLayoutFinished=finished;
        var ease=new CubicBezierEase(.22,1,.36,1);
        Motion.Tween(controls,TranslateTransform.YProperty,0,680,easingOverride:ease);
        Motion.Tween(video,TranslateTransform.YProperty,0,680,completed:()=>{if(revision==clipLayoutRevision)FinishClipLayoutMotion();},easingOverride:ease);
        return finished.Task;
    }
    private void FinishClipLayoutMotion()
    {
        ++clipLayoutRevision;
        if(PlayerTransport.RenderTransform is TranslateTransform controls)controls.BeginAnimation(TranslateTransform.YProperty,null);
        if(ClipPanel.RenderTransform is TranslateTransform video)video.BeginAnimation(TranslateTransform.YProperty,null);
        PlayerTransport.RenderTransform=ClipPanel.RenderTransform=Transform.Identity;
        clipLayoutFinished?.TrySetResult();clipLayoutFinished=null;
    }
}
