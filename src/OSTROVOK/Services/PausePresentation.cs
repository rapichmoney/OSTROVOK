namespace OSTROVOK.Services;

public sealed class PausePresentation
{
    private long? pausedAt;
    internal void CopyFrom(PausePresentation source)=>pausedAt=source.pausedAt;
    public bool IsActive(bool available, bool playing, long now, bool video = false)
    {
        if (!available || playing || video) { pausedAt = null; return available; }
        pausedAt ??= now;
        return now - pausedAt.Value < 5000;
    }
}
