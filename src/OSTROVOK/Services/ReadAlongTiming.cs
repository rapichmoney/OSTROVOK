using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace OSTROVOK.Services;

internal sealed record ReadAlongFrame(int Start, int Length, int ReadThrough, double Duration, bool FromSource)
{
    internal bool Active => Start >= 0 && Length > 0;
    internal double Position => Active ? Start + Math.Max(0, Length - .001) : -1;
}

internal static class ReadAlongTiming
{
    private sealed class Plan
    {
        internal double End{get;}
        internal LyricWord[] Words{get;}
        internal ReadAlongFrame[] ActiveFrames{get;}
        internal ReadAlongFrame[] GapFrames{get;}
        internal Plan(double end,LyricWord[] words,bool fromSource)
        {
            End=end;Words=words;
            ActiveFrames=words.Select(word=>new ReadAlongFrame(word.Start,word.Length,word.Start,Math.Max(.02,Math.Min(end,word.EndSeconds??end)-word.Seconds),fromSource&&!word.Estimated)).ToArray();
            GapFrames=new ReadAlongFrame[words.Length+1];
            GapFrames[0]=new(-1,0,0,0,fromSource);
            for(int i=0;i<words.Length;i++)GapFrames[i+1]=new(-1,0,words[i].Start+words[i].Length,0,fromSource);
        }
    }
    private static readonly ConditionalWeakTable<LyricLine, Plan> plans = new();
    private static readonly Regex tokens = new(@"\S+", RegexOptions.Compiled);
    internal static LyricWord[] ExportWords(LyricLine line,double end)=>Build(line,Math.Max(line.Seconds,end)).Words;
    internal static ReadAlongFrame At(LyricLine line, double end, double time)
    {
        end = Math.Max(line.Seconds, end);
        if (!plans.TryGetValue(line, out var plan) || Math.Abs(plan.End - end) > .001)
        {
            plans.Remove(line); plan = Build(line, end); plans.Add(line, plan);
        }
        int completed=0;
        for(int i=0;i<plan.Words.Length;i++)
        {
            var word=plan.Words[i];
            if (time < word.Seconds) break;
            double finish = Math.Min(end, word.EndSeconds ?? end);
            if (time < finish)
                return plan.ActiveFrames[i];
            completed=i+1;
        }
        return plan.GapFrames[completed];
    }
    private static Plan Build(LyricLine line, double end)
    {
        if (line.Words is { Length: > 0 } original)
        {
            var words = original.Select((word, i) => word with
            {
                EndSeconds = Math.Min(end, Math.Min(word.EndSeconds ?? double.MaxValue, i + 1 < original.Length ? original[i + 1].Seconds : end))
            }).ToArray();
            var filled = new List<LyricWord>(words.Length);
            int offset = 0;
            double cursor = line.Seconds;
            for (int i=0; i<=words.Length; i++)
            {
                var next = i<words.Length ? words[i] : null;
                int limit = next?.Start ?? line.Text.Length;
                double until = Math.Min(end,next?.Seconds ?? end);
                if (offset >= 0 && limit <= line.Text.Length && offset < limit &&
                    !HasNoWords(line.Text,offset,limit))
                {
                    int before=filled.Count;
                    Estimate(line.Text,offset,limit,cursor,until,filled);
                    if (before==filled.Count && filled.Count>0)
                    {
                        var last=filled[^1];
                        double split=until-Math.Min(.65,(until-last.Seconds)*.42);
                        if(split-last.Seconds>=.10 && until-split>=.09)
                        {
                            Estimate(line.Text,offset,limit,split,until,filled,.09);
                            if(filled.Count>before)
                                filled[before-1]=last with { EndSeconds=split };
                        }
                        if(before==filled.Count && next==null)
                        {
                            int right=limit;
                            while(right>offset && char.IsWhiteSpace(line.Text[right-1]))right--;
                            filled[^1]=last with { Length=right-last.Start, Estimated=true };
                        }
                    }
                    // A very short gap belongs with the upcoming marker. Never light it at the previous onset.
                    if(before==filled.Count && next!=null)
                    {
                        int left=offset;
                        while(left<limit && char.IsWhiteSpace(line.Text[left]))left++;
                        next=next with { Start=left, Length=next.Start+next.Length-left, Estimated=true };
                    }
                }
                if(next==null)break;
                filled.Add(next);
                offset=next.Start+next.Length;
                cursor=next.EndSeconds??end;
            }
            return new(end, filled.ToArray(), true);
        }
        var estimates = new List<LyricWord>();
        Estimate(line.Text, 0, line.Text.Length, line.Seconds, end, estimates);
        return new(end, estimates.ToArray(), false);
    }

    private static bool HasNoWords(string text,int first,int limit)
    {
        for(int i=first;i<limit;i++)if(char.IsLetterOrDigit(text[i]))return false;
        return true;
    }

    private static void Estimate(string text, int first, int limit, double start, double end, List<LyricWord> output, double minimum=.04)
    {
        if (first < 0 || first >= limit || limit > text.Length || end <= start) return;
        if (text.AsSpan(first,limit-first).IsWhiteSpace()) return;
        var spans = tokens.Matches(text[first..limit]).Cast<Match>()
            .Where(span => span.Value.Any(char.IsLetterOrDigit)).ToArray();
        if (spans.Length == 0 || end-start < minimum * spans.Length) return;
        double[] weights = spans.Select(span =>
        {
            int vowels = span.Value.Count(ch => "аеёиоуыэюяaeiouyАЕЁИОУЫЭЮЯAEIOUY".Contains(ch));
            int letters = span.Value.Count(char.IsLetterOrDigit);
            return Math.Max(.45, vowels + Math.Min(letters, 10) * .12) + (span.Value.EndsWith(',') || span.Value.EndsWith(';') ? .35 : span.Value.EndsWith('.') || span.Value.EndsWith('!') || span.Value.EndsWith('?') ? .55 : 0);
        }).ToArray();
        double total = weights.Sum(), cursor = start;
        for (int i = 0; i < spans.Length; i++)
        {
            double finish = i == spans.Length - 1 ? end : cursor + (end - start) * weights[i] / Math.Max(.001, total);
            output.Add(new LyricWord(cursor, first + spans[i].Index, spans[i].Length, finish, Estimated:true)); cursor = finish;
        }
    }
}
