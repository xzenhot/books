namespace LocalBookBinder.Infrastructure;

/// <summary>Persisted geometry of one dockable pane, keyed by the pane's <c>ContentId</c>.</summary>
public sealed class DockPaneState
{
    public string ContentId { get; set; } = string.Empty;

    /// <summary>Width of the pane while docked, in device-independent pixels.</summary>
    public double DockWidth { get; set; }

    /// <summary>True when the pane is shown in its own floating window.</summary>
    public bool IsFloating { get; set; }

    public double FloatingLeft { get; set; }
    public double FloatingTop { get; set; }
    public double FloatingWidth { get; set; }
    public double FloatingHeight { get; set; }
}
