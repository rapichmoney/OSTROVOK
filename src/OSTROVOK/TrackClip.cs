using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Windows.Input;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private YandexClip? availableClip;
    private ClipVideoView? clipView;
    private string clipRequest="";
    private long clipRetryAt,clipResolvedAt;
    private bool clipMode,clipLoading,clipPlaying,clipResumeAudio,clipClosing;
    private Task<YandexLyricsBridge.PlaybackState?>? clipAudioPause;
    private double clipPosition,clipDuration,clipVolume=.5,clipLastVolume=.5;
    private int clipRevision;
    private string ClipTrackId=>clipMode?yandexPlayback?.TrackId??availableClip?.TrackId??"":IsYandexSelected?yandexPlayback?.TrackId??"":"";
    private void RefreshTrackClip()
    {
        string id=ClipTrackId;
        if(clipMode&&(availableClip?.TrackId!=id||!clipLoading&&yandexPlayback?.Playing==true))_ = CloseClipAsync(false);
        bool ready=availableClip?.TrackId==id;
        ClipAvailableMark.Visibility=ready?Visibility.Visible:Visibility.Collapsed;
        ArtworkViewport.Cursor=ready?Cursors.Hand:Cursors.Arrow;ArtworkViewport.ToolTip=ready?"Открыть видеоклип":null;
        if(ready&&Environment.TickCount64-clipResolvedAt<240000)return;
        if(IsolatedMode||closing||id.Length==0)return;
        if(clipRequest==id&&Environment.TickCount64<clipRetryAt)return;
        clipRequest=id;clipRetryAt=Environment.TickCount64+60000;
        _=FindTrackClipAsync(id);
    }
    private async Task FindTrackClipAsync(string id)
    {
        try
        {
            var result=await yandexLyrics.FindClipAsync(id,CancellationToken.None);
            if(closing||ClipTrackId!=id||clipRequest!=id)return;
            availableClip=result;
            clipResolvedAt=Environment.TickCount64;
            ClipAvailableMark.Visibility=result==null?Visibility.Collapsed:Visibility.Visible;
            ArtworkViewport.Cursor=result==null?Cursors.Arrow:Cursors.Hand;
            ArtworkViewport.ToolTip=result==null?null:"Открыть видеоклип";
        }
        catch(Exception e)when(e is OperationCanceledException or HttpRequestException or WebSocketException or JsonException or InvalidOperationException or KeyNotFoundException){ }
    }
    private async void OpenTrackClip(object sender,MouseButtonEventArgs e)
    {
        if(artistOwner!=null && TrackArtist.IsMouseOver)return;
        if(availableClip==null||clipMode||clipClosing||draggingWindow)return;
        e.Handled=true;await OpenClipAsync(availableClip);
    }
    private async void OpenClipButton(object sender,RoutedEventArgs e)
    {
        e.Handled=true;
        if(clipClosing){ClipAvailableMark.IsChecked=true;return;}
        if(clipMode){ClipAvailableMark.IsChecked=true;await CloseClipAsync(true);return;}
        if(availableClip!=null)await OpenClipAsync(availableClip);
        ClipAvailableMark.IsChecked=clipMode;
    }
    private async Task OpenClipAsync(YandexClip clip)
    {
        if(clip.TrackId!=ClipTrackId)return;
        int revision=++clipRevision;
        EnterClipPresentation(clip);
        var view=new ClipVideoView();clipView=view;ClipViewport.Children.Add(view);
        view.StateChanged+=(position,duration,playing,volume)=>
        {
            if(!clipMode||clipView!=view)return;
            clipPosition=position;if(duration>0)clipDuration=duration;clipPlaying=playing;clipVolume=volume;
            RefreshClipPresentation();
        };
        view.ToggleRequested+=()=>_ = ClipCommandAsync("toggle");
        view.FullscreenRequested+=toggle=>SetClipFullscreen(toggle?!clipFullscreen:false);
        view.PlaybackFailed+=()=>{if(clipMode&&clipView==view){ClipStatus.Visibility=Visibility.Visible;ClipStatus.Text="Не удалось воспроизвести клип. Вернитесь к песне и повторите попытку.";}};
        try
        {
            await view.LoadAsync(clip,store.Root,clipVolume);
            if(closing||revision!=clipRevision||ClipTrackId!=clip.TrackId)return;
            // Stop the audio recording only after the video has decoded its first frame.
            bool wasPlaying=yandexPlayback?.Playing==true;
            if(wasPlaying)
            {
                clipResumeAudio=true;
                yandexCommandRevision++;
                var pauseTask=yandexLyrics.PlaybackAsync("pause",expectedTrackId:clip.TrackId);clipAudioPause=pauseTask;
                var paused=await pauseTask;
                if(ReferenceEquals(clipAudioPause,pauseTask))clipAudioPause=null;
                if(revision!=clipRevision)return;
                if(paused==null||paused.Playing)throw new InvalidOperationException("Audio did not pause");
                yandexPlayback=paused;media.UpdateNativePlayback(paused);clipResumeAudio=true;
            }
            if(revision!=clipRevision)return;
            clipLoading=false;
            ClipStatus.Text="";ClipStatus.Visibility=Visibility.Collapsed;
            _=MoveClipBlocksAsync(true);
            await view.CommandAsync("play");RefreshClipPresentation();
        }
        catch(Exception e)when(e is OperationCanceledException or TimeoutException or InvalidOperationException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
        {
            if(revision!=clipRevision)return;
            view.Dispose();ClipViewport.Children.Clear();
            ClipStatus.Visibility=Visibility.Visible;
            ClipStatus.Text=e is Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException?"Для просмотра клипов установите Microsoft Edge WebView2 Runtime.":"Клип не загрузился. Нажмите «К песне» и повторите попытку.";
        }
    }
    private void EnterClipPresentation(YandexClip clip)
    {
        clipMode=clipLoading=true;RefreshPlaybackWork();clipPlaying=false;clipPosition=0;clipDuration=clip.Duration;
        RefreshVideoPresentation();
        ClipAvailableMark.IsChecked=true;
        media.ClipOwnerTrackId=clip.TrackId;
        clipResumeAudio=false;clipVolume=yandexPlayback?.Volume??.5;
        PlayerLyricsArea.Visibility=Visibility.Collapsed;ClipPanel.Visibility=Visibility.Visible;
        ClipStatus.Visibility=Visibility.Visible;ClipStatus.Text="Загружаем клип…";UpdateWordTimingIndicator();AnimateExpansion(true);RefreshClipPresentation();
    }
    private async void CloseTrackClip(object sender,RoutedEventArgs e)=>await CloseClipAsync(true);
    private async Task CloseClipAsync(bool resume)
    {
        if(!clipMode||clipClosing)return;
        SetClipFullscreen(false);
        clipClosing=true;
        ++clipRevision;bool restore=resume&&clipResumeAudio&&ClipTrackId==availableClip?.TrackId;
        string? owner=availableClip?.TrackId;var pendingPause=clipAudioPause;
        await MoveClipBlocksAsync(false,resume&&!closing&&expanded);
        if(clipView!=null)await clipView.CommandAsync("pause");
        clipMode=clipLoading=clipPlaying=clipResumeAudio=false;RefreshPlaybackWork();
        RefreshVideoPresentation();
        ClipAvailableMark.IsChecked=false;
        media.ClipOwnerTrackId=null;
        bool reveal=resume&&!closing&&expanded&&Navigation.SelectedIndex==0&&Motion.Enabled;
        PlayerLyricsArea.Visibility=Visibility.Visible;PlayerLyricsArea.ClipToBounds=true;
        if(reveal){PlayerLyricsArea.Opacity=0;System.Windows.Controls.Panel.SetZIndex(PlayerLyricsArea,3);}
        else {clipView?.Dispose();clipView=null;ClipViewport.Children.Clear();ClipPanel.Visibility=Visibility.Collapsed;}
        UpdateLyricPosition(media.Position);
        UpdateWordTimingIndicator();if(expanded)AnimateExpansion(true);
        if(pendingPause!=null)await pendingPause;
        if(restore&&owner!=null&&!closing)
        {
            yandexCommandRevision++;
            var state=await yandexLyrics.PlaybackAsync("play",expectedTrackId:owner);
            if(state!=null){yandexPlayback=state;media.UpdateNativePlayback(state);}
        }
        if(reveal)
        {
            Motion.Enter(PlayerLyricsArea,-24,480);
            var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Motion.Tween(ClipPanel,OpacityProperty,0,320,completed:()=>finished.TrySetResult());
            await finished.Task;
            clipView?.Dispose();clipView=null;ClipViewport.Children.Clear();ClipPanel.Visibility=Visibility.Collapsed;
            ClipPanel.Opacity=1;Motion.ClearContentMotion(PlayerLyricsArea);
        }
        clipClosing=false;
        if(!closing)UpdateMedia();
    }
    private async Task ClipCommandAsync(string command,double value=0)
    {
        if(!clipMode||clipClosing||clipLoading||clipView==null)return;
        await clipView.CommandAsync(command,value);
    }
    private void RefreshClipPresentation()
    {
        if(!clipMode)return;
        ClipFullscreenButton.IsEnabled=!clipLoading;
        ClipFullscreenPlay.IsEnabled=ClipFullscreenTimeline.IsEnabled=!clipLoading;
        ClipFullscreenPlayGlyph.Text=clipPlaying?"\uE769":"\uE768";
        System.Windows.Automation.AutomationProperties.SetName(ClipFullscreenPlay,clipPlaying?"Пауза":"Воспроизвести");
        if(!clipFullscreenSeeking){ClipFullscreenTimeline.Maximum=Math.Max(1,clipDuration);ClipFullscreenTimeline.Value=Math.Clamp(clipPosition,0,clipDuration);}
        ClipFullscreenTime.Text=FormatTime(clipPosition)+" / "+FormatTime(clipDuration);
        PlayButton.IsEnabled=Timeline.IsEnabled=!clipLoading;
        PreviousButton.IsEnabled=NextButton.IsEnabled=false;
        UpdatePlaybackButton(clipPlaying);
        if(!seeking){Timeline.Maximum=Math.Max(1,clipDuration);Timeline.Value=Math.Min(clipDuration,clipPosition);Elapsed.Text=FormatTime(clipPosition);}
        DurationText.Text=FormatTime(clipDuration);
        updatingVolume=true;Volume.Value=clipVolume*100;VolumeText.Text=$"{clipVolume*100:0}%";Volume.ToolTip="Громкость клипа";Volume.IsEnabled=MuteButton.IsEnabled=!clipLoading;updatingVolume=false;
        AudioIconMorph.Set(VolumeGlyph,clipVolume<=.001);
        VolumeText.ToolTip="Громкость клипа";
        MuteButton.ToolTip=clipVolume<=.001?"Включить звук клипа":"Выключить звук клипа";
        System.Windows.Automation.AutomationProperties.SetName(MuteButton,(string)MuteButton.ToolTip);
    }
}
