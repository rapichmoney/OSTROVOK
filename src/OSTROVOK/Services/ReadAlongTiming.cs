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
            foreach (var word in words)
            {
                Estimate(line.Text, offset, word.Start, cursor, Math.Min(end,word.Seconds), filled);
                filled.Add(word);
                offset = word.Start + word.Length;
                cursor = word.EndSeconds ?? end;
            }
            Estimate(line.Text, offset, line.Text.Length, cursor, end, filled);
            return new(end, filled.ToArray(), true);
        }
        var estimates = new List<LyricWord>();
        Estimate(line.Text, 0, line.Text.Length, line.Seconds, end, estimates);
        return new(end, estimates.ToArray(), false);
    }

    // Only interpolate uncovered text. A pause between adjacent labels stays silent.
    private static void Estimate(string text, int first, int limit, double start, double end, List<LyricWord> output)
    {
        if (first < 0 || first >= limit || limit > text.Length || end <= start) return;
        if (text.AsSpan(first,limit-first).IsWhiteSpace()) return;
        var spans = tokens.Matches(text[first..limit]).Cast<Match>()
            .Where(span => span.Value.Any(char.IsLetterOrDigit)).ToArray();
        if (spans.Length == 0 || end-start < .04 * spans.Length) return;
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
