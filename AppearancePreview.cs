using System.Text.Json;
using System.Windows.Media;

namespace DesktopIsland;

public partial class MainWindow
{
    private string appearanceSettings="";
    private bool appearanceAudioMirrored;
    internal bool AppearancePreviewIsolated=>WelcomeExampleIsIsolated;
    internal bool AppearancePreviewExpanded=>expanded;
    internal double AppearancePreviewWidth=>Width;
    internal double AppearancePreviewHeight=>Height;
    internal void RefreshAppearancePreview(MainWindow original)
    {
        if(!demonstration)return;
        string json=JsonSerializer.Serialize(original.settings);
        if(json!=appearanceSettings)
        {
            appearanceSettings=json;
            var copy=JsonSerializer.Deserialize<AppSettings>(json)!;
            foreach(var property in typeof(AppSettings).GetProperties().Where(x=>x.CanRead&&x.CanWrite))property.SetValue(settings,property.GetValue(copy));
            ApplyTabVisibility();ApplyShellAppearance();
        }
        media.CopyPreviewState(original.media);pausePresentation.CopyFrom(original.pausePresentation);
        forecast=original.forecast;yandexPlayback=original.yandexPlayback;yandexStateAt=Environment.TickCount64;
        monitor.Refresh();UpdateMedia();
        if(!ReferenceEquals(lyricsResult,original.lyricsResult))ShowLyrics(original.lyricsResult,original.lyricsResult?.Status??"");
        Clock.Text=original.Clock.Text;KeyboardText.Text=original.KeyboardText.Text;
        AudioDeviceText.Text=original.AudioDeviceText.Text;
        updatingVolume=true;Volume.Value=original.Volume.Value;VolumeText.Text=original.VolumeText.Text;updatingVolume=false;
        RefreshIdleContent();
        UpdateLyricPosition(media.Position);
        paletteArtwork=original.paletteArtwork;artworkColor=original.artworkColor;paletteActive=original.paletteActive;paletteEnabled=original.paletteEnabled;
        if(!expanded&&!shellMoving){Width=CompactPresentationWidth;Height=CompactPresentationHeight;}
        ApplyShellAppearance();
        if(expanded==original.expanded)Shell.Background=original.Shell.Background;
        UpdateLayout();
    }
    internal void ExpandAppearancePreview(bool value)
    {if(demonstration){Navigation.SelectedIndex=0;SetExpanded(value);}}
    internal void AdvanceAppearancePreview(MainWindow original)
    {
        if(!demonstration||closing)return;
        if(media.Title!=original.media.Title||media.Artist!=original.media.Artist||media.Playing!=original.media.Playing||!ReferenceEquals(media.Artwork,original.media.Artwork)||!ReferenceEquals(lyricsResult,original.lyricsResult))RefreshAppearancePreview(original);
        RenderCompactLyrics(null,EventArgs.Empty);
        if(expanded&&media.Available)
        {
            double position=media.Position;Timeline.Value=Math.Min(Timeline.Maximum,position);
            string elapsed=FormatTime(position);if(Elapsed.Text!=elapsed)Elapsed.Text=elapsed;
        }
        if(!expanded&&original.CompactPlaybackBars.IsVisible)
        {
            int count=Math.Min(CompactPlaybackBars.Children.Count,original.CompactPlaybackBars.Children.Count);
            for(int index=0;index<count;index++)
            {
                if(CompactPlaybackBars.Children[index] is not System.Windows.Shapes.Rectangle bar||original.CompactPlaybackBars.Children[index] is not System.Windows.Shapes.Rectangle source)continue;
                var transform=(ScaleTransform)bar.RenderTransform;
                if(!appearanceAudioMirrored)transform.BeginAnimation(ScaleTransform.ScaleYProperty,null);
                transform.ScaleY=((ScaleTransform)source.RenderTransform).ScaleY;
            }
            appearanceAudioMirrored=true;
        }
        else if(appearanceAudioMirrored){appearanceAudioMirrored=false;equalizerAnimating=false;UpdateCompactEqualizer();}
    }
    internal bool AppearancePreviewMatches(MainWindow original)=>media.Title==original.media.Title&&media.Artist==original.media.Artist&&ReferenceEquals(media.Artwork,original.media.Artwork)&&settings.InterfaceFont==original.settings.InterfaceFont&&CompactWidth==original.CompactWidth&&CompactMaterialColors()==original.CompactMaterialColors()&&KeyboardText.Text==original.KeyboardText.Text;
}
