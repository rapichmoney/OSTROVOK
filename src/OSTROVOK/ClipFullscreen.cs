using System.Windows.Controls;
using System.Windows.Input;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private bool clipFullscreen,clipFullscreenSeeking;
    private Rect clipWindowBounds;
    private double clipWindowMaxHeight;
    private void ToggleClipFullscreen(object sender,RoutedEventArgs e)
    {
        e.Handled=true;SetClipFullscreen(!clipFullscreen);
    }
    private void SetClipFullscreen(bool value)
    {
        if(value==clipFullscreen||value&&(!clipMode||clipLoading||clipClosing))return;
        FinishClipLayoutMotion();
        if(value)
        {
            StopShellMotion(false);CancelTrackVisualHold();StopPageTransition();
            clipWindowBounds=new Rect(Left,Top,Width,Height);
            clipWindowMaxHeight=MaxHeight;MaxHeight=double.PositiveInfinity;
            clipFullscreen=true;SyncGlass();idleGlow?.Hide();
            ClipPanel.Children.Remove(ClipViewport);Grid.SetRow(ClipViewport,0);ClipFullscreenViewport.Children.Add(ClipViewport);
            ClipFullscreenHost.Visibility=Visibility.Visible;Shell.Visibility=Visibility.Hidden;
            var monitor=WindowInterop.MonitorArea(handle);
            Left=monitor.Left;Top=monitor.Top;Width=monitor.Width;Height=monitor.Height;
            Opacity=1;IsHitTestVisible=true;Activate();ClipFullscreenHost.Focus();
        }
        else
        {
            clipFullscreen=false;clipFullscreenSeeking=false;
            ClipFullscreenViewport.Children.Remove(ClipViewport);Grid.SetRow(ClipViewport,1);ClipPanel.Children.Add(ClipViewport);
            ClipFullscreenHost.Visibility=Visibility.Collapsed;Shell.Visibility=Visibility.Visible;
            Left=clipWindowBounds.Left;Top=clipWindowBounds.Top;Width=clipWindowBounds.Width;Height=clipWindowBounds.Height;
            MaxHeight=clipWindowMaxHeight;SyncGlass();
        }
    }
    private void InitializeClipFullscreen()
    {
        ClipFullscreenTimeline.AddHandler(PreviewMouseLeftButtonDownEvent,new MouseButtonEventHandler((_,_)=>clipFullscreenSeeking=true),true);
        ClipFullscreenTimeline.AddHandler(PreviewMouseLeftButtonUpEvent,new MouseButtonEventHandler(async (_,_)=>
        {
            if(!clipFullscreenSeeking)return;
            double target=ClipFullscreenTimeline.Value;
            try{await ClipCommandAsync("seek",target);}finally{clipFullscreenSeeking=false;}
        }),true);
    }
}
