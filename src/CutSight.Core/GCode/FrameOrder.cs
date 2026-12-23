namespace CutSight.Core.GCode;

/// <summary>What can move the program's coordinates on the part.</summary>
internal enum FramePart
{
    Exchange,
    Mirror,
    Scale,
    Turn,
    Shift,
}

/// <summary>The order in which mirror, scaling and rotation work on a programmed point.</summary>
internal enum FrameOrder
{
    /// <summary>
    /// Philips: first scaling and mirror, then rotation (Programming CNC 3460/700, 9.6.3). Also taken for the wire,
    /// where no manual says it.
    /// </summary>
    MirrorScaleTurn,

    /// <summary>
    /// Fanuc: with one axis mirrored the rotation goes the other way (B-64604EN §15.1), so the mirror is outside:
    /// it mirrors the figure that is already scaled and turned.
    /// </summary>
    ScaleTurnMirror,

    /// <summary>Heidenhain: as they were programmed, each one in the coordinates of those before it (<see cref="FramePart"/>).</summary>
    AsProgrammed,
}
