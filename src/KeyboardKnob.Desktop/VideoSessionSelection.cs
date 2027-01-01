namespace KeyboardKnob;

internal readonly record struct VideoCandidate(string Id, bool Seekable, bool IsMusic, bool IsPlaying, bool IsForeground, bool IsCurrent);

internal static class VideoSessionSelection
{
    internal static (int Index, ActionStatus Failure) Choose(IReadOnlyList<VideoCandidate> sessions, string? heldId = null)
    {
        var eligible = Enumerable.Range(0, sessions.Count)
            .Where(i => sessions[i].Seekable && !sessions[i].IsMusic &&
                (heldId == null || StringComparer.OrdinalIgnoreCase.Equals(sessions[i].Id, heldId))).ToArray();
        if (eligible.Length == 0) return (-1, ActionStatus.NoVideoSession);
        if (eligible.Length == 1) return (eligible[0], default);
        if (heldId != null) return (-1, ActionStatus.Ambiguous);

        foreach (var filter in new Func<VideoCandidate, bool>[]
        {
            candidate => candidate.IsForeground && candidate.IsPlaying,
            candidate => candidate.IsForeground,
            candidate => candidate.IsPlaying && candidate.IsCurrent,
            candidate => candidate.IsPlaying,
            candidate => candidate.IsCurrent
        })
        {
            var matches = eligible.Where(i => filter(sessions[i])).ToArray();
            if (matches.Length == 1) return (matches[0], default);
            if (matches.Length > 1) eligible = matches;
        }
        return (-1, ActionStatus.Ambiguous);
    }
}
