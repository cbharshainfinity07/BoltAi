namespace Bolt.Shell.Core;

public enum PlacementMode { MacNotch, Island }

public enum MotionPreset { Apple, OnePlus, Xiaomi }

public enum ShapeKind { Idle, Compact, Expanded }

/// <summary>
/// Sizes locked on 2026-12-06. Units are Windows DIPs (1 Apple point = 1 DIP).
/// Sources: Apple HIG (Live Activities) for the island; measured MacBook notch proportions.
/// </summary>
public static class IslandSpec
{
    // MacBook notch mode
    public const double MacIdleW = 188, MacH = 32, MacTop = 0;
    public const double MacShoulderIdle = 4.5, MacShoulderExpanded = 10;
    public const double MacRadiusIdle = 8, MacRadiusExpanded = 26;

    // Dynamic Island mode
    public const double IslIdleW = 126, IslH = 36.67, IslTop = 11, IslRadiusExpanded = 44;

    // Shared
    public const double CompactLead = 62.33;     // each side of the idle shape
    public const double ExpandedW = 408;
    public const double ExpandedMinH = 84, ExpandedMaxH = 160;
    public const double Minimal = 36.67;          // second-activity bubble
    public const double BubbleGap = 6;
    public const double Padding = 14;
    public const double HoverGrowW = 12, HoverGrowH = 2;

    /// <summary>Canvas the overlay window covers, in DIPs. Must hold the largest shape plus spring overshoot.</summary>
    public const double CanvasW = 600, CanvasH = 210;

    public static ShapeDims Dims(ShapeKind kind, double expandedH, PlacementMode mode, bool hover, bool split)
    {
        bool isl = mode == PlacementMode.Island;
        double idleW = isl ? IslIdleW : MacIdleW;
        double h0 = isl ? IslH : MacH;
        double w, h;
        switch (kind)
        {
            case ShapeKind.Idle: w = idleW; h = h0; break;
            case ShapeKind.Compact: w = idleW + 2 * CompactLead; h = h0; break;
            default: w = ExpandedW; h = Math.Clamp(expandedH, ExpandedMinH, ExpandedMaxH); break;
        }
        bool small = kind != ShapeKind.Expanded;
        if (hover && small) { w += HoverGrowW; h += HoverGrowH; }
        double r = isl ? (small ? h / 2 : Math.Min(IslRadiusExpanded, h / 2)) : (small ? MacRadiusIdle : MacRadiusExpanded);
        double s = isl ? 0 : (small ? MacShoulderIdle : MacShoulderExpanded);
        double bub = isl ? Minimal : MacH;
        return new ShapeDims(w, h, r, isl ? IslTop : MacTop, s, split ? bub : 0);
    }
}

public readonly record struct ShapeDims(double W, double H, double Radius, double Top, double Shoulder, double Bubble);
