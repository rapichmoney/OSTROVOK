namespace DesktopIsland;

public partial class MainWindow
{
    private string identityOwner="",identityNext="",identityPrevious="",lastIdentityOwner="";
    internal static int TrackSlideDirection(string next,string previous,string selected)=>selected.Length>0&&selected==next?-1:selected.Length>0&&selected==previous?1:0;
    private void PresentTrackIdentity(Action commit,bool changed,bool previouslyAvailable)
    {
        string owner=media.TrackPageUrl;
        bool newTrack=owner.Length>0&&identityOwner.Length>0&&owner!=identityOwner;
        string selected=owner.Split('/').Last().Split('=').Last();
        if(changed&&expanded&&previouslyAvailable)
        {
            if(newTrack)
            {
                int direction=TrackSlideDirection(identityNext,identityPrevious,selected);
                if(direction!=0&&MusicCarousel)
                {
                    var previousArtwork=Artwork.Source;
                    string previousTitle=TrackTitle.Text,previousArtist=TrackArtist.Text;
                    var sourceImage=direction<0?NextCoverImage:PreviousCoverImage;
                    var sourceButton=direction<0?NextCoverButton:PreviousCoverButton;
                    System.Windows.Point? sourceOrigin=sourceButton.IsVisible?sourceImage.TranslatePoint(new System.Windows.Point(32,32),TrackIdentity):null;
                    PolishedMotion.SlideTrack(TrackDetails,commit,direction);
                    RefreshCarouselNeighbors();RollCoverCarousel(direction,previousArtwork,previousTitle,previousArtist,sourceOrigin);
                }
                else PolishedMotion.SlideTrack(TrackIdentity,commit,direction);
            }
            else if(PolishedMotion.IsTrackSliding(TrackIdentity)||PolishedMotion.IsTrackSliding(TrackDetails))commit();
            else PolishedMotion.Swap(TrackIdentity,commit,420,6);
        }
        else commit();
        if(newTrack){lastIdentityOwner=identityOwner.Split('/').Last().Split('=').Last();identityNext=identityPrevious="";}
        identityOwner=owner;
        CaptureTrackNeighbors();
    }
    private void CaptureTrackNeighbors()
    {
        if(!IsYandexSelected||yandexLyrics.NextOwner!=identityOwner.Split('/').Last())return;
        identityNext=yandexLyrics.NextTrackId;
        identityPrevious=yandexLyrics.PreviousTrackId.Length>0?yandexLyrics.PreviousTrackId:lastIdentityOwner;
    }
}
