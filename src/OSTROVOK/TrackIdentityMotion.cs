namespace DesktopIsland;

public partial class MainWindow
{
    private string identityOwner="",identityNext="",identityPrevious="",lastIdentityOwner="";
    private bool WaitingForTrackIdentity=>media.Available&&!media.ArtworkReady&&identityOwner.Length>0&&identityOwner!=media.TrackPageUrl;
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
                    var sourceCaption=direction<0?NextCoverTitle:PreviousCoverTitle;
                    var exitCaption=direction<0?PreviousCoverTitle:NextCoverTitle;
                    var incoming=sourceCaption.TranslatePoint(new System.Windows.Point(sourceCaption.ActualWidth/2,0),TrackIdentity);
                    var outgoing=exitCaption.TranslatePoint(new System.Windows.Point(exitCaption.ActualWidth/2,0),TrackIdentity);
                    if(!sourceButton.IsVisible)incoming=new System.Windows.Point(direction<0?TrackIdentity.ActualWidth-52:52,TrackDetails.TranslatePoint(new System.Windows.Point(),TrackIdentity).Y);
                    if(!(direction<0?PreviousCoverButton:NextCoverButton).IsVisible)outgoing=new System.Windows.Point(direction<0?52:TrackIdentity.ActualWidth-52,incoming.Y);
                    PolishedMotion.SlideTrack(TrackDetails,commit,direction,incoming,outgoing);
                    RollCoverCarousel(direction,previousArtwork,previousTitle,previousArtist,sourceOrigin);
                }
                else PolishedMotion.SlideTrack(TrackIdentity,commit,direction);
            }
            else if(PolishedMotion.IsTrackSliding(TrackIdentity)||PolishedMotion.IsTrackSliding(TrackDetails))commit();
            else if(TrackTitle.Text==media.Title&&TrackArtist.Text==media.Artist)
                PolishedMotion.Swap(ArtworkViewport,commit,240,0);
            else PolishedMotion.Swap(TrackDetails,commit,300,0);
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
