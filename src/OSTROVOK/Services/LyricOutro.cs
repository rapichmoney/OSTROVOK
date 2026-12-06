using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace DesktopIsland.Services;

internal static class LyricOutro
{
    private sealed record Bound(int Last,double End,double EstimatedDuration);
    private static readonly ConditionalWeakTable<IReadOnlyList<LyricLine>,Bound> bounds=new();
    private static double Weight(string text)=>Regex.Matches(text,@"\S+").Cast<Match>().Where(word=>word.Value.Any(char.IsLetterOrDigit)).Sum(word=>
        Math.Max(.45,word.Value.Count(ch=>"аеёиоуыэюяaeiouyАЕЁИОУЫЭЮЯAEIOUY".Contains(ch))+Math.Min(10,word.Value.Count(char.IsLetterOrDigit))*.12));
    private static Bound Build(IReadOnlyList<LyricLine> lines)
    {
        int last=lines.Count-1;while(last>=0&&string.IsNullOrWhiteSpace(lines[last].Text))last--;
        if(last<0)return new(-1,double.PositiveInfinity,0);
        var line=lines[last];
        var finalWord=line.Words?.LastOrDefault(word=>!word.Estimated&&word.EndSeconds is double end&&double.IsFinite(end)&&end>word.Seconds&&word.Start+word.Length>=line.Text.TrimEnd().Length);
        if(finalWord?.EndSeconds is double finish)return new(last,finish+.25,0);
        var rates=new List<double>();
        for(int i=Math.Max(0,last-8);i<last;i++)
        {
            var words=lines[i].Words;
            if(words is not {Length:>0}||words.Any(word=>word.Estimated)||words[^1].EndSeconds is not double end||words[^1].Start+words[^1].Length<lines[i].Text.TrimEnd().Length)continue;
            double rate=(end-words[0].Seconds)/Math.Max(1,Weight(lines[i].Text));
            if(double.IsFinite(rate)&&rate is >=.08 and <=1.5)rates.Add(rate);
        }
        rates.Sort();double pace=rates.Count>0?rates[rates.Count/2]:.35;
        double estimate=Math.Clamp(Weight(line.Text)*pace+.5,2.5,20);
        return new(last,double.PositiveInfinity,estimate);
    }
    internal static double End(IReadOnlyList<LyricLine> lines,int index,double fallback)
    {
        var line=lines[index];double end=line.EndSeconds??(index+1<lines.Count?lines[index+1].Seconds:fallback);
        var bound=bounds.GetValue(lines,Build);
        if(index!=bound.Last)return end;
        if(double.IsFinite(bound.End))return Math.Min(end,bound.End);
        // A final line ending at the recording boundary is not a measured vocal interval.
        // Only trim conspicuously long tails; ordinary line timings remain unchanged.
        return end-line.Seconds>Math.Max(10,bound.EstimatedDuration*2)?Math.Min(end,line.Seconds+bound.EstimatedDuration):end;
    }
}
