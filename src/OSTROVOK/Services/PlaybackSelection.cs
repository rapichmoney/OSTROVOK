namespace OSTROVOK.Services;

internal readonly record struct PlaybackCandidate(string Source, int Priority, bool SystemCurrent);

internal static class PlaybackSelection
{
    // Stable order on ties. User preference applies only within a playback priority.
    internal static int Choose(IReadOnlyList<PlaybackCandidate> candidates, string? preferred, string current)
    {
        int winner = -1, best = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            var item = candidates[i];
            int score = item.Priority * 8 + (item.Source == preferred ? 4 : 0)
                + (item.Source == current ? 2 : 0) + (item.SystemCurrent ? 1 : 0);
            if (score <= best) continue;
            best = score;
            winner = i;
        }
        return winner;
    }
}
