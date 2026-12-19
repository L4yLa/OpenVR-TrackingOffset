namespace OvrTrackingOffset;

// Keep in sync with driver/src/protocol.h.
internal static class Protocol
{
    public const int Version = 2;
    public const string PipeName = "OVR-TrackingOffset";
    public const string DataFolderName = "OVR-TrackingOffset";
    public const string AppKey = "l4yla.ovr_trackingoffset";

    public const double MaxAngleDeg = 180.0;
    public const double MaxTranslationMm = 500.0;
}

internal sealed record OffsetValues(bool Enabled, double Yaw, double Pitch, double Roll, double X, double Y, double Z)
{
    public static readonly OffsetValues Default = new(true, 0, 0, 0, 0, 0, 0);
}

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

    public static double Get(OffsetValues v, OffsetField f) => f switch
    {
        OffsetField.Yaw => v.Yaw,
        OffsetField.Pitch => v.Pitch,
        OffsetField.Roll => v.Roll,
        OffsetField.X => v.X,
        OffsetField.Y => v.Y,
        _ => v.Z,
    };

    public static OffsetValues With(OffsetValues v, OffsetField f, double value)
    {
        value = Math.Round(Math.Clamp(value, -Limit(f), Limit(f)), 1);
        return f switch
        {
            OffsetField.Yaw => v with { Yaw = value },
            OffsetField.Pitch => v with { Pitch = value },
            OffsetField.Roll => v with { Roll = value },
            OffsetField.X => v with { X = value },
            OffsetField.Y => v with { Y = value },
            _ => v with { Z = value },
        };
    }
}
