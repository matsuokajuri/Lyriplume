namespace AppleMusicDesktopLyrics.Core.Models;

/// <summary>Outcome of searching every lyrics source again for a track.</summary>
public enum ProviderRefreshResult
{
    /// <summary>Another track or choice took over before the search finished.</summary>
    Superseded,

    /// <summary>No source could be reached; the previous result is kept.</summary>
    Failed,

    /// <summary>Some sources could not be reached; the others' results are shown.</summary>
    Partial,

    /// <summary>Every source answered.</summary>
    Complete
}
