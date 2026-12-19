namespace OvrTrackingOffset;

// Keep in sync with driver/src/protocol.h.
internal static class Protocol
{
    public const int Version = 3;
    public const string PipeName = "OVR-TrackingOffset";
    public const string DataFolderName = "OVR-TrackingOffset";
    public const string AppKey = "l4yla.ovr_trackingoffset";

    public const double MaxAngleDeg = 180.0;
    public const double MaxTranslationMm = 500.0;
}

internal sealed record Transform(double Yaw, double Pitch, double Roll, double X, double Y, double Z)
{
    public static readonly Transform Zero = new(0, 0, 0, 0, 0, 0);
}

internal sealed record OffsetValues(bool Enabled, Transform Local, Transform World)
{
    public static readonly OffsetValues Default = new(true, Transform.Zero, Transform.Zero);

    public Transform Get(OffsetSpace space) => space == OffsetSpace.Local ? Local : World;

    public OffsetValues With(OffsetSpace space, Transform t) =>
        space == OffsetSpace.Local ? this with { Local = t } : this with { World = t };
}

internal enum OffsetSpace { Local, World }

internal enum OffsetField { Yaw, Pitch, Roll, X, Y, Z }

internal static class OffsetFields
{
    public static readonly OffsetField[] All =
    {
        OffsetField.Yaw, OffsetField.Pitch, OffsetField.Roll, OffsetField.X, OffsetField.Y, OffsetField.Z,
    };

    public static bool IsAngle(OffsetField f) => f is OffsetField.Yaw or OffsetField.Pitch or OffsetField.Roll;

    public static string Unit(OffsetField f) => IsAngle(f) ? "deg" : "mm";

    public static double Limit(OffsetField f) => IsAngle(f) ? Protocol.MaxAngleDeg : Protocol.MaxTranslationMm;

    public static double SliderRange(OffsetField f) => IsAngle(f) ? 180.0 : 100.0;

    public const double FineStep = 1.0;
    public const double CoarseStep = 10.0;

    public static double Get(OffsetValues v, OffsetSpace space, OffsetField f)
    {
        Transform t = v.Get(space);
        return f switch
        {
            OffsetField.Yaw => t.Yaw,
            OffsetField.Pitch => t.Pitch,
            OffsetField.Roll => t.Roll,
            OffsetField.X => t.X,
            OffsetField.Y => t.Y,
            _ => t.Z,
        };
    }

    public static OffsetValues With(OffsetValues v, OffsetSpace space, OffsetField f, double value)
    {
        value = Math.Round(Math.Clamp(value, -Limit(f), Limit(f)), 1);
        Transform t = v.Get(space);
        t = f switch
        {
            OffsetField.Yaw => t with { Yaw = value },
            OffsetField.Pitch => t with { Pitch = value },
            OffsetField.Roll => t with { Roll = value },
            OffsetField.X => t with { X = value },
            OffsetField.Y => t with { Y = value },
            _ => t with { Z = value },
        };
        return v.With(space, t);
    }
}
