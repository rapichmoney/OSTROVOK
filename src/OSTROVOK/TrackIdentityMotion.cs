namespace OSTROVOK;

public partial class MainWindow
{
    private string identityOwner="",identityNext="",identityPrevious="";
    private bool WaitingForTrackIdentity=>media.Available&&!media.ArtworkReady&&identityOwner.Length>0&&identityOwner!=media.TrackPageUrl;
    internal static int TrackSlideDirection(string next,string previous,string selected) =>
        selected.Length == 0 || next == previous ? 0 : selected == next ? -1 : selected == previous ? 1 : 0;
    private void PresentTrackIdentity(Action commit,bool changed,bool previouslyAvailable)
    {
        string owner=media.TrackPageUrl;
        bool newTrack=owner.Length>0&&identityOwner.Length>0&&owner!=identityOwner;
        string selected=owner.Split('/').Last().Split('=').Last();
        if (owner != identityOwner && CoverRollActive)
        {
            ResetCoverRoll();
            PolishedMotion.CancelSwap(TrackDetails);
        }
        if(changed&&expanded&&previouslyAvailable)
        {
            if(newTrack)
            {
                var state = CurrentCarouselState;
                int direction = state != null ? TrackSlideDirection(identityNext, identityPrevious, selected) : 0;
                if(direction!=0&&MusicCarousel)
                {
                    var outgoingTrack = direction < 0 ? state?.Previous : state?.Next;
                    var previousArtwork = outgoingTrack?.Id == identityOwner.Split('/').Last() ? Artwork.Source : null;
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
                    RollCoverCarousel(direction,previousArtwork,sourceOrigin);
                }
                else PolishedMotion.SlideTrack(TrackIdentity,commit,direction);
            }
            else if(PolishedMotion.IsTrackSliding(TrackIdentity)||PolishedMotion.IsTrackSliding(TrackDetails))commit();
            else if(TrackTitle.Text==media.Title&&TrackArtist.Text==media.Artist)
                PolishedMotion.Swap(ArtworkViewport,commit,240,0);
            else PolishedMotion.Swap(TrackDetails,commit,300,0);
        }
        else commit();
        if (owner != identityOwner) identityNext = identityPrevious = "";
        identityOwner=owner;
        CaptureTrackNeighbors();
    }
    private void CaptureTrackNeighbors()
    {
        var state = CurrentCarouselState;
        if (state == null || state.TrackId != identityOwner.Split('/').Last()) return;
        identityNext = state.Next?.Id ?? "";
        identityPrevious = state.Previous?.Id ?? "";
    }
}
