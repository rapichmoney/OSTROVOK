namespace OSTROVOK.Services;

internal sealed class MediaSourceStability
{
    private string? pending;
    private long since;
    internal bool Accept(string current, string candidate, bool playingMusic, long now, bool currentVideo = false)
    {
        if (current == candidate || current.Length == 0 || playingMusic)
        { pending = null; return true; }
        if (pending != candidate) { pending = candidate; since = now; return false; }
        // A browser tab transition can span more than one two-second window sample.
        return now - since >= (currentVideo && candidate.Length == 0 ? 4500 : 1200);
    }
}
