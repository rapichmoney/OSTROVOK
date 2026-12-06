using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopIsland;

public partial class MainWindow
{
    private string previousCoverUrl="",followingCoverUrl="";
    private static void SetNeighborCover(Button button,Image image,string url,string title,ref string shown,bool enabled)
    {
        if(url!=shown)
        {
            shown=url;image.Source=null;
            if(Uri.TryCreate(url,UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.Host.EndsWith(".yandex.net",StringComparison.OrdinalIgnoreCase))
                image.Source=new BitmapImage(uri);
        }
        button.Visibility=enabled&&image.Source!=null?Visibility.Visible:Visibility.Collapsed;
        button.ToolTip=title;
    }
    private void RefreshCarouselNeighbors()
    {
        bool valid=MusicCarousel&&IsYandexSelected&&yandexPlayback?.TrackId==yandexLyrics.NextOwner&&Environment.TickCount64-yandexStateAt<8000;
        SetNeighborCover(PreviousCoverButton,PreviousCoverImage,valid?yandexLyrics.PreviousArtwork:"",yandexLyrics.PreviousTitle,ref previousCoverUrl,valid);
        SetNeighborCover(NextCoverButton,NextCoverImage,valid?yandexLyrics.NextArtwork:"",yandexLyrics.NextTitle,ref followingCoverUrl,valid);
    }
    private void RollCoverCarousel(int direction)
    {
        if(direction==0||!MusicCarousel||!Motion.Enabled)return;
        TrackIdentity.UpdateLayout();
        double center=ArtworkFrame.TranslatePoint(new Point(ArtworkFrame.ActualWidth/2,0),TrackIdentity).X;
        var source=direction<0?NextCoverButton:PreviousCoverButton;
        double side=source.TranslatePoint(new Point(source.ActualWidth/2,0),TrackIdentity).X;
        if(source.Visibility!=Visibility.Visible)side=center-direction*Math.Min(140,TrackIdentity.ActualWidth/3);
        double from=side-center;
        AnimateCover(ArtworkFrame,from,64/Math.Max(1,ArtworkFrame.ActualWidth),1);
        var outgoing=direction<0?PreviousCoverButton:NextCoverButton;
        if(outgoing.Visibility==Visibility.Visible)
        {
            double destination=outgoing.TranslatePoint(new Point(outgoing.ActualWidth/2,0),TrackIdentity).X;
            AnimateCover(outgoing,center-destination,ArtworkFrame.ActualWidth/64,0.55);
        }
    }
    private static void AnimateCover(FrameworkElement element,double from,double scale,double opacity)
    {
        var move=new TranslateTransform(from,0);var size=new ScaleTransform(scale,scale);
        var group=new TransformGroup();group.Children.Add(size);group.Children.Add(move);
        element.RenderTransformOrigin=new Point(.5,.5);element.RenderTransform=group;
        var easing=new System.Windows.Media.Animation.SineEase{EasingMode=System.Windows.Media.Animation.EasingMode.EaseInOut};
        Motion.Tween(move,TranslateTransform.XProperty,0,660,easingOverride:easing);
        Motion.Tween(size,ScaleTransform.ScaleXProperty,1,660,easingOverride:easing);
        Motion.Tween(size,ScaleTransform.ScaleYProperty,1,660,easingOverride:easing);
        Motion.Tween(element,OpacityProperty,opacity,240);
    }
}
