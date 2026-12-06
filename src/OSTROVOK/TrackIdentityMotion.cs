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
            if(newTrack)PolishedMotion.SlideTrack(TrackIdentity,commit,TrackSlideDirection(identityNext,identityPrevious,selected));
            else if(PolishedMotion.IsTrackSliding(TrackIdentity))commit();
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
