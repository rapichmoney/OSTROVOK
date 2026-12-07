using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OSTROVOK;

public partial class MainWindow
{
    private string previousCoverUrl="",followingCoverUrl="";
    private long coverRollUntil;
    private bool CoverRollActive=>Motion.Enabled&&Environment.TickCount64<coverRollUntil;
    private static readonly System.Net.Http.HttpClient neighborHttp=new(){Timeout=TimeSpan.FromSeconds(6)};
    private Func<Uri,Task<byte[]>> neighborFetch=address=>neighborHttp.GetByteArrayAsync(address);
    private readonly Dictionary<string,BitmapSource> neighborImages=[];
    private readonly HashSet<string> neighborPending=[];
    private readonly Dictionary<string,long> neighborRetry=[];
    private void SetNeighborCover(Button button,Image image,string url,string title,ref string shown,bool enabled,string artist="")
    {
        bool previous=ReferenceEquals(image,PreviousCoverImage);
        (previous?PreviousCoverTitle:NextCoverTitle).Text=title;
        (previous?PreviousCoverArtist:NextCoverArtist).Text=artist;
        if(url!=shown)
        {
            shown=url;image.Source=null;
            if(Uri.TryCreate(url,UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.Host.EndsWith(".yandex.net",StringComparison.OrdinalIgnoreCase))
            {
                if(neighborImages.TryGetValue(url,out var cached))image.Source=cached;
            }
        }
        image.Tag=url;
        if(enabled&&image.Source==null&&neighborImages.TryGetValue(url,out var ready))image.Source=ready;
        if(enabled&&image.Source==null&&Uri.TryCreate(url,UriKind.Absolute,out var address)&&address.Scheme=="https"&&address.Host.EndsWith(".yandex.net",StringComparison.OrdinalIgnoreCase)
            &&!neighborPending.Contains(url)&&(!neighborRetry.TryGetValue(url,out long retry)||Environment.TickCount64>=retry))_ = LoadNeighborCoverAsync(button,image,address);
        button.Visibility=enabled&&!string.IsNullOrWhiteSpace(title)?Visibility.Visible:Visibility.Collapsed;
        button.ToolTip=string.IsNullOrEmpty(artist)?title:title+"\n"+artist;
    }
    private async Task LoadNeighborCoverAsync(Button button,Image image,Uri address)
    {
        string url=address.AbsoluteUri;neighborPending.Add(url);
        try
        {
            byte[] bytes=await neighborFetch(address);
            using var stream=new MemoryStream(bytes);
            var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.DecodePixelWidth=96;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();
            if(neighborImages.Count>=32)neighborImages.Clear();neighborImages[url]=bitmap;
            if(!closing&&Equals(image.Tag,url)&&MusicCarousel)
            {
                image.Source=bitmap;
                bool entering=button.Visibility!=Visibility.Visible;
                button.Visibility=Visibility.Visible;
                if(entering){button.Opacity=0;Motion.Tween(button,OpacityProperty,.55,280);}
            }
        }
        catch(Exception error)when(error is System.Net.Http.HttpRequestException or TaskCanceledException or IOException or NotSupportedException or InvalidOperationException or ArgumentException)
        {neighborRetry[url]=Environment.TickCount64+10000;}
        finally{neighborPending.Remove(url);}
    }
    private void RefreshCarouselNeighbors()
    {
        if(MusicCarousel&&(CoverRollActive||WaitingForTrackIdentity))return;
        bool valid=MusicCarousel&&IsYandexSelected&&yandexPlayback?.TrackId==yandexLyrics.NextOwner&&Environment.TickCount64-yandexStateAt<8000;
        SetNeighborCover(PreviousCoverButton,PreviousCoverImage,valid?yandexLyrics.PreviousArtwork:"",yandexLyrics.PreviousTitle,ref previousCoverUrl,valid,yandexLyrics.PreviousArtist);
        SetNeighborCover(NextCoverButton,NextCoverImage,valid?yandexLyrics.NextArtwork:"",yandexLyrics.NextTitle,ref followingCoverUrl,valid,yandexLyrics.NextArtist);
    }
    private void RollCoverCarousel(int direction,ImageSource? previousArtwork=null,string previousTitle="",string previousArtist="",Point? sourceOrigin=null)
    {
        if(direction==0||!MusicCarousel||!Motion.Enabled)return;
        coverRollUntil=Environment.TickCount64+660;
        var outgoing=direction<0?PreviousCoverButton:NextCoverButton;
        if(previousArtwork!=null)
        {
            (direction<0?PreviousCoverImage:NextCoverImage).Source=previousArtwork;
            (direction<0?PreviousCoverTitle:NextCoverTitle).Text=previousTitle;
            (direction<0?PreviousCoverArtist:NextCoverArtist).Text=previousArtist;
            outgoing.ToolTip=previousTitle+"\n"+previousArtist;
            outgoing.Visibility=Visibility.Visible;
        }
        Motion.ClearContentMotion(ArtworkFrame);
        TrackIdentity.UpdateLayout();
        var center=ArtworkFrame.TranslatePoint(new Point(ArtworkFrame.ActualWidth/2,ArtworkFrame.ActualHeight/2),TrackIdentity);
        var source=direction<0?NextCoverButton:PreviousCoverButton;
        var sourceImage=direction<0?NextCoverImage:PreviousCoverImage;
        var side=sourceOrigin??sourceImage.TranslatePoint(new Point(32,32),TrackIdentity);
        if(sourceOrigin==null&&source.Visibility!=Visibility.Visible)side=new Point(direction<0?TrackIdentity.ActualWidth-52:52,center.Y);
        if(previousArtwork!=null)
        {
            source.Visibility=Visibility.Collapsed;sourceImage.Tag=null;sourceImage.Source=null;
            if(direction<0)followingCoverUrl="";else previousCoverUrl="";
            (direction<0?PreviousCoverImage:NextCoverImage).Tag=null;
        }
        AnimateCover(ArtworkFrame,side.X-center.X,64/Math.Max(1,ArtworkFrame.ActualWidth),1,side.Y-center.Y);
        if(outgoing.Visibility==Visibility.Visible)
        {
            var outgoingImage=direction<0?PreviousCoverImage:NextCoverImage;
            Motion.ClearContentMotion(outgoingImage);
            var destination=outgoingImage.TranslatePoint(new Point(32,32),TrackIdentity);
            AnimateCover(outgoingImage,center.X-destination.X,ArtworkFrame.ActualWidth/64,1,center.Y-destination.Y);
            foreach(var label in new[]{direction<0?PreviousCoverTitle:NextCoverTitle,direction<0?PreviousCoverArtist:NextCoverArtist})
            {label.Opacity=0;Motion.Tween(label,OpacityProperty,1,160,500);}
        }
    }
    private static void AnimateCover(FrameworkElement element,double from,double scale,double opacity,double fromY=0)
    {
        var move=new TranslateTransform(from,fromY);var size=new ScaleTransform(scale,scale);
        var group=new TransformGroup();group.Children.Add(size);group.Children.Add(move);
        element.RenderTransformOrigin=new Point(.5,.5);element.RenderTransform=group;
        var easing=new System.Windows.Media.Animation.SineEase{EasingMode=System.Windows.Media.Animation.EasingMode.EaseInOut};
        Motion.Tween(move,TranslateTransform.XProperty,0,660,easingOverride:easing);
        Motion.Tween(move,TranslateTransform.YProperty,0,660,easingOverride:easing);
        Motion.Tween(size,ScaleTransform.ScaleXProperty,1,660,easingOverride:easing);
        Motion.Tween(size,ScaleTransform.ScaleYProperty,1,660,easingOverride:easing);
        Motion.Tween(element,OpacityProperty,opacity,240);
    }
}
