using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OSTROVOK;

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]private struct DragPoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]private struct DragBounds{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll",EntryPoint="GetCursorPos")]private static extern bool ReadDragCursor(out DragPoint point);
    [DllImport("user32.dll",EntryPoint="ClientToScreen")]private static extern bool DragClientToScreen(IntPtr window,ref DragPoint point);
    [DllImport("user32.dll",EntryPoint="GetWindowRect")]private static extern bool ReadDragBounds(IntPtr window,out DragBounds bounds);
    [DllImport("user32.dll",EntryPoint="SetWindowPos")]private static extern bool MoveDragWindow(IntPtr window,IntPtr after,int left,int top,int width,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="SetForegroundWindow")]private static extern bool ActivateDragWindow(IntPtr window);
    [DllImport("user32.dll",EntryPoint="GetAsyncKeyState")]private static extern short DragKeyState(int key);
    [DllImport("user32.dll",EntryPoint="PostMessageW")]private static extern bool CancelNativeMove(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
    private bool pressedUpdateSuccess;
    private bool moveGesture,moveChanged,moveWasCompact,dragMediaPending,nativeMove,moveWasNotice,movePausedTimers;
    private DragPoint movePointer;
    private DragPoint pressPointer;
    private DragBounds pressBounds;
    private long pressAt;
    private bool pressKnown;
    private DragBounds moveBounds;
    private long moveStarted;
    private CacheMode? moveCache;
    private Cursor? moveCursor;
    private Services.NativeIslandMove? nativeMoveSurface;

    private void RememberIslandPress(IntPtr window,IntPtr coordinates)
    {
        long point=coordinates.ToInt64();
        pressPointer=new DragPoint{X=(short)(point&0xFFFF),Y=(short)((point>>16)&0xFFFF)};
        pressKnown=DragClientToScreen(window,ref pressPointer)&&ReadDragBounds(window,out pressBounds);
        pressAt=Environment.TickCount64;
    }

    private void NoticePress(object sender, MouseButtonEventArgs e)
    {
        if (!HasCompactNotification && !ClipboardNotice.IsVisible && !TelegramNotice.IsVisible) return;
        bool notice = !expanded && HasCompactNotification;
        for (var item=e.OriginalSource as DependencyObject; item!=null && item!=Shell;
             item=item is Visual ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item))
        {
            if (item is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.ScrollBar
                or System.Windows.Controls.Primitives.Thumb) return;
            if (item==CompactCard || item==ClipboardNotice || item==TelegramNotice) notice=true;
        }
        if(notice) BeginIslandMove(e);
    }

    private void BeginIslandMove(MouseButtonEventArgs e)
    {
        if(moveGesture||e.ChangedButton!=MouseButton.Left||Mouse.LeftButton!=MouseButtonState.Pressed)return;
        leaveTimer.Stop();if(shellMoving)StopShellMotion(true);
        if(!ReadDragBounds(handle,out moveBounds)||!ReadDragCursor(out movePointer))return;
        // Read the original mouse-down packet, not the live cursor: it may
        // already be several pixels ahead when WPF dispatches the event.
        if(pressKnown&&Environment.TickCount64-pressAt<1000){movePointer=pressPointer;moveBounds=pressBounds;}
        moveGesture=draggingWindow=true;moveChanged=false;moveWasCompact=!expanded;moveStarted=Environment.TickCount64;
        pressedUpdateSuccess = updateSuccessNoticeActive && CompactCard.IsVisible;
        moveWasNotice = pressedUpdateSuccess || moveWasCompact && HasCompactNotification;
        movePausedTimers = moveWasNotice;
        if(movePausedTimers)PauseCompactNotificationTimers();
        moveCursor=Cursor;moveCache=Shell.CacheMode;e.Handled=true;
        idleGlow?.Hide();surfaceAudio.SetActive(false);StopCompactTextTransition();
        if (!fullscreenOverlayActive) ActivateDragWindow(handle);
        PreviewMouseMove+=StartNativeIslandMove;PreviewMouseLeftButtonUp+=ReleaseIslandMove;LostMouseCapture+=LostIslandMove;
        if(!Mouse.Capture(this,CaptureMode.SubTree))FinishIslandMove(true);
    }

    private async void StartNativeIslandMove(object sender,MouseEventArgs e)
    {
        if(!moveGesture||nativeMove||Mouse.LeftButton!=MouseButtonState.Pressed||!ReadDragCursor(out var pointer))return;
        int dx=pointer.X-movePointer.X,dy=pointer.Y-movePointer.Y;
        if(Math.Abs(dx)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(dy)<SystemParameters.MinimumVerticalDragDistance)return;
        nativeMove=true;moveChanged=true;
        if(!movePausedTimers){PauseCompactNotificationTimers();movePausedTimers=true;}
        PreviewMouseMove-=StartNativeIslandMove;
        if(IsMouseCaptured)ReleaseMouseCapture();
        e.Handled=true;
        double opacity=Opacity;
        Services.NativeIslandMove? surface=null;
        var snapshotWatch=System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var dpi=VisualTreeHelper.GetDpi(this);
            int width=moveBounds.Right-moveBounds.Left,height=moveBounds.Bottom-moveBounds.Top;
            var image=new RenderTargetBitmap(width,height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
            image.Render((Visual)Content);
            var pixels=new byte[checked(width*height*4)];image.CopyPixels(pixels,width*4,0);
            App.Diagnostics?.Event(Services.DiagnosticEvent.IslandMoveSnapshot,code:(int)snapshotWatch.ElapsedMilliseconds);
            surface=new Services.NativeIslandMove(pixels,width,height,moveBounds.Left,moveBounds.Top,movePointer.X,movePointer.Y,
                ()=>Dispatcher.Invoke(()=>{if(!closing){SyncGlass();Opacity=0;IsHitTestVisible=false;}}));
            nativeMoveSurface=surface;
            var refresh = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
                { Interval=TimeSpan.FromMilliseconds(33) };
            void RefreshMoveFrame(object? _, EventArgs args)
            {
                if(closing || !nativeMove || !media.Playing || !settings.LyricsOnCompact || lyricsResult?.Synced!=true) return;
                var frame=surface.TakeBuffer(pixels.Length);
                if(frame==null)return;
                try
                {
                    UpdateLyricPosition(media.Position);
                    RenderCompactLyrics(null,EventArgs.Empty);
                    image.Clear();
                    image.Render((Visual)Content);
                    image.CopyPixels(frame,width*4,0);
                    surface.Submit(frame);
                }
                catch(Exception error) when(error is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
                {
                    refresh.Stop();
                    App.Diagnostics?.Error(Services.DiagnosticArea.Application,error);
                }
            }
            refresh.Tick+=RefreshMoveFrame;
            if(moveWasCompact && !moveWasNotice && compactMusicActive)refresh.Start();
            Services.NativeIslandMove.Result result;
            try { result=await surface.Completion; }
            finally { refresh.Stop();refresh.Tick-=RefreshMoveFrame; }
            App.Diagnostics?.Event(Services.DiagnosticEvent.IslandMoveSurfaceReady,code:result.PrepareMs);
            App.Diagnostics?.Event(Services.DiagnosticEvent.IslandMoveFrames,code:result.Frames);
            MoveDragWindow(handle,IntPtr.Zero,result.Left,result.Top,0,0,0x215);
            nativeMove=false;FinishIslandMove(result.Canceled);
        }
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or OutOfMemoryException or OperationCanceledException)
        {App.Diagnostics?.Error(Services.DiagnosticArea.Application,ex);nativeMove=false;FinishIslandMove(true);}
        finally
        {
            if(!closing)
            {
                SyncGlass();Opacity=opacity;IsHitTestVisible=true;UpdateLayout();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
                await Task.Delay(32);
            }
            surface?.Dispose();if(ReferenceEquals(nativeMoveSurface,surface))nativeMoveSurface=null;
            if(!closing)UpdateIdleGlow();
        }
    }
    private void ReleaseIslandMove(object sender,MouseButtonEventArgs e)
    {
        if(moveGesture&&!nativeMove&&e.ChangedButton==MouseButton.Left){FinishIslandMove(false);e.Handled=true;}
    }
    private void LostIslandMove(object sender,MouseEventArgs e){if(moveGesture&&!nativeMove)FinishIslandMove(true);}

    private void FinishIslandMove(bool cancel)
    {
        if(!moveGesture)return;
        moveGesture=false;pressKnown=false;
        PreviewMouseMove-=StartNativeIslandMove;PreviewMouseLeftButtonUp-=ReleaseIslandMove;LostMouseCapture-=LostIslandMove;
        if(IsMouseCaptured)ReleaseMouseCapture();
        var final=ReadDragBounds(handle,out var current)?current:moveBounds;
        if(cancel)
        {
            nativeMoveSurface?.Cancel();
            if(nativeMove)CancelNativeMove(handle,0x001F,IntPtr.Zero,IntPtr.Zero);
            MoveDragWindow(handle,IntPtr.Zero,moveBounds.Left,moveBounds.Top,0,0,0x215);
            final=moveBounds;
        }
        bool crossedDragThreshold=moveChanged;
        moveChanged=final.Left!=moveBounds.Left||final.Top!=moveBounds.Top;
        draggingWindow=false;Cursor=moveCursor;Shell.CacheMode=moveCache;
        if(closing)return;
        if(movePausedTimers){ResumeCompactNotificationTimers();movePausedTimers=false;}
        if(moveChanged)
        {
            var dpi=VisualTreeHelper.GetDpi(this);
            Left=final.Left/dpi.DpiScaleX;Top=final.Top/dpi.DpiScaleY;
        }
        if(moveChanged&&!cancel){settings.Detached=true;ApplyShellAppearance();ClampToMonitor();SaveSettings();}
        else if (!cancel && !crossedDragThreshold && moveWasNotice && HasCompactNotification)
        {
            // A timer may have replaced the card between mouse down and mouse up.
            if (pressedUpdateSuccess == updateSuccessNoticeActive &&
                (pressedUpdateSuccess || Environment.TickCount64 - moveStarted < 450))
                ActivateNotificationBody();
        }
        else if(!cancel&&!crossedDragThreshold&&!moveWasNotice&&moveWasCompact&&settings.ExpandOnClick&&Environment.TickCount64-moveStarted<450){SelectOpeningTab();SetExpanded(true);}
        if(dragMediaPending){dragMediaPending=false;UpdateMedia();}
        UpdateLyricPosition(media.Position);UpdateIdleGlow();
    }
}
