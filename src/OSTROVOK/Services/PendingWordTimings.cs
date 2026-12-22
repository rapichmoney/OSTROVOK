namespace OSTROVOK.Services;

// A completed background result is committed at a future lyric boundary.
// Until then the renderer keeps both its current line and its animation state.
internal sealed class PendingWordTimings
{
    internal static bool IsPrefix(LyricsResult current,LyricsResult result)=>result.Lines.Length>=current.Lines.Length&&current.Lines.Select((line,i)=>Math.Abs(line.Seconds-result.Lines[i].Seconds)<=.02&&line.Text==result.Lines[i].Text).All(x=>x);
    private static bool ContainsPreviousText(LyricsResult current,LyricsResult result)
    {
        string[] Words(LyricsResult source)=>System.Text.RegularExpressions.Regex.Matches(string.Join("\n",source.Lines.Select(line=>line.Text)).Normalize(System.Text.NormalizationForm.FormKC),@"[\p{L}\p{N}]+").Select(match=>match.Value.ToUpperInvariant()).ToArray();
        var old=Words(current);var replacement=Words(result);int position=0;
        if(old.Length<2||replacement.Length<old.Length)return false;
        foreach(string word in replacement)if(position<old.Length&&word==old[position])position++;
        return position==old.Length;
    }
    private string owner="";
    private LyricsResult? baseline,replacement;
    private double boundary;
    internal bool HasPending=>replacement!=null;
    internal void Clear(){owner="";baseline=replacement=null;boundary=0;}
    internal bool Stage(string trackKey,LyricsResult? current,LyricsResult result,double position)
    {
        // A faster fragment must not keep moving an already scheduled boundary.
        double? scheduled=owner==trackKey&&ReferenceEquals(baseline,current)&&replacement!=null?boundary:null;
        Clear();
        if(string.IsNullOrEmpty(trackKey)||!double.IsFinite(position)||!result.Synced||!result.Lines.Any(x=>x.Words?.Length>0))return false;
        if (LyricsIntegrity.CanRepair(current,result))
        {
            owner=trackKey; baseline=current; replacement=result; boundary=0;
            return true;
        }
        LyricsResult candidate=result;
        if(current?.Synced==true&&current.ServerGrowingGrid&&result.ServerGrowingGrid)
        {
            if(!IsPrefix(current,result))
            {
                if(!ContainsPreviousText(current,result))return false;
                // A segmentation repair uses its new boundary, never an old
                // scheduled timestamp that may now fall in the middle of a word.
                scheduled=null;
            }
        }
        else if(current?.Synced==true)
        {
            var mapped=new Dictionary<int,LyricLine>();
            foreach(var remote in result.Lines)
            {
                if(remote.Words?.Length is not >0)continue;
                int match=Array.FindIndex(current.Lines,x=>Math.Abs(x.Seconds-remote.Seconds)<.25&&string.Equals(x.Text.Trim(),remote.Text.Trim(),StringComparison.Ordinal));
                if(match<0)return false;
                int shift=current.Lines[match].Text.Length-current.Lines[match].Text.TrimStart().Length-(remote.Text.Length-remote.Text.TrimStart().Length);
                var adjusted=remote with{Words=remote.Words?.Select(word=>word with{Start=word.Start+shift}).ToArray()};
                if(adjusted.Words?.Any(word=>word.Start<0||word.Start>current.Lines[match].Text.Length-word.Length)==true||!mapped.TryAdd(match,adjusted))return false;
            }
            // Keep the source line grid; new acoustic word times replace estimates.
            candidate=current with{Status=result.Status,ServerWordsComplete=result.ServerWordsComplete,Lines=current.Lines.Select((line,index)=>mapped.TryGetValue(index,out var remote)?line with{Words=remote.Words??line.Words}:line).ToArray()};
        }
        // There is no visible line to preserve during the intro or after rejecting a bad edition.
        if (current == null && result.ServerWordsComplete)
        {
            owner=trackKey; baseline=null; replacement=candidate; boundary=0;
            return true;
        }
        var next=candidate.Lines.FirstOrDefault(x=>x.Seconds>position+.05);
        if(next==null)return false;
        owner=trackKey;baseline=current;replacement=candidate;boundary=scheduled??next.Seconds;
        return true;
    }
    internal LyricsResult? Take(string trackKey,LyricsResult? current,double position)
    {
        if(replacement==null)return null;
        if(owner!=trackKey||!ReferenceEquals(baseline,current)){Clear();return null;}
        if(position<boundary)return null;
        var ready=replacement;Clear();return ready;
    }
}
