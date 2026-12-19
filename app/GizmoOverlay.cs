using System.Runtime.InteropServices;
using Valve.VR;

namespace OvrTrackingOffset;

internal sealed class GizmoOverlay : IDisposable
{
    private const string KeyPrefix = Protocol.AppKey + ".gizmo.";
    private const int RingTextureSize = 256;
    private const int ArrowTextureWidth = 512;
    private const int ArrowTextureHeight = 64;
    private const float Radius = 0.12f;
    private const float ArrowLength = 0.18f;
    private const float ActiveAlpha = 0.95f;
    private const float InactiveAlpha = 0.35f;

    private static readonly (float R, float G, float B) Inactive = (0.7f, 0.7f, 0.7f);
    private static readonly (float R, float G, float B)[] AxisColors =
    {
        (1.0f, 0.3f, 0.3f),
        (0.35f, 1.0f, 0.35f),
        (0.4f, 0.6f, 1.0f),
    };

    private enum Part { Ring, Arrow }

    private sealed record Element(ulong Handle, Part Part, int Axis, HmdMatrix34_t Basis);

    private readonly List<Element> _elements = new();
    private uint _deviceIndex = uint.MaxValue;
    private OffsetField? _active;
    private bool _activeApplied;
    private bool _shown;

    public GizmoOverlay()
    {
        byte[] ring = MakeRingTexture();
        byte[] arrow = MakeArrowTexture();

        for (int axis = 0; axis < 3; axis++)
        {
            Add($"ring{axis}", Part.Ring, axis, RingBasis(axis), ring, RingTextureSize, RingTextureSize);
            int[] others = Enumerable.Range(0, 3).Where(a => a != axis).ToArray();
            Add($"arrow{axis}a", Part.Arrow, axis, ArrowBasis(axis, others[0]), arrow, ArrowTextureWidth, ArrowTextureHeight);
            Add($"arrow{axis}b", Part.Arrow, axis, ArrowBasis(axis, others[1]), arrow, ArrowTextureWidth, ArrowTextureHeight);
        }
    }

    public void SetActive(OffsetField? field)
    {
        if (field == _active) return;
        _active = field;
        _activeApplied = false;
    }

    public void Update(VrDevice? target)
    {
        if (_elements.Count == 0) return;
        if (target == null || target.Kind == DeviceKind.Hmd)
        {
            Hide();
            return;
        }

        if (target.Index != _deviceIndex)
        {
            _deviceIndex = target.Index;
            PlaceAll();
        }

        if (!_activeApplied)
        {
            ApplyColors();
            _activeApplied = true;
        }

        if (!_shown)
        {
            foreach (Element e in _elements) Check(OpenVR.Overlay.ShowOverlay(e.Handle), "ShowOverlay");
            _shown = true;
        }
    }

    public void Hide()
    {
        if (!_shown) return;
        foreach (Element e in _elements) Check(OpenVR.Overlay.HideOverlay(e.Handle), "HideOverlay");
        _shown = false;
    }

    private void PlaceAll()
    {
        foreach (Element e in _elements)
        {
            HmdMatrix34_t m = e.Basis;
            float width;
            if (e.Part == Part.Ring)
            {
                width = Radius * 2f;
            }
            else
            {
                width = ArrowLength;
                float half = ArrowLength / 2f;
                m.m3 = e.Axis == 0 ? half : 0f;
                m.m7 = e.Axis == 1 ? half : 0f;
                m.m11 = e.Axis == 2 ? half : 0f;
            }
            Check(OpenVR.Overlay.SetOverlayWidthInMeters(e.Handle, width), "SetOverlayWidthInMeters");
            Check(OpenVR.Overlay.SetOverlayTransformTrackedDeviceRelative(e.Handle, _deviceIndex, ref m),
                "SetOverlayTransformTrackedDeviceRelative");
        }
    }

    private void ApplyColors()
    {
        (Part part, int axis)? highlighted = _active switch
        {
            OffsetField.Yaw => (Part.Ring, 1),
            OffsetField.Pitch => (Part.Ring, 0),
            OffsetField.Roll => (Part.Ring, 2),
            OffsetField.X => (Part.Arrow, 0),
            OffsetField.Y => (Part.Arrow, 1),
            OffsetField.Z => (Part.Arrow, 2),
            _ => null,
        };

        for (int i = 0; i < _elements.Count; i++)
        {
            Element e = _elements[i];
            bool on = highlighted is { } h && h.part == e.Part && h.axis == e.Axis;
            (float r, float g, float b) = on ? AxisColors[e.Axis] : Inactive;
            Check(OpenVR.Overlay.SetOverlayColor(e.Handle, r, g, b), "SetOverlayColor");
            Check(OpenVR.Overlay.SetOverlayAlpha(e.Handle, on ? ActiveAlpha : InactiveAlpha), "SetOverlayAlpha");
            Check(OpenVR.Overlay.SetOverlaySortOrder(e.Handle, (uint)(on ? _elements.Count + i : i)), "SetOverlaySortOrder");
        }
    }

    private void Add(string name, Part part, int axis, HmdMatrix34_t basis, byte[] pixels, int width, int height)
    {
        ulong handle = 0;
        var err = OpenVR.Overlay.CreateOverlay(KeyPrefix + name, "OVR-TrackingOffset Gizmo " + name, ref handle);
        if (err != EVROverlayError.None)
        {
            AppLog.Warn($"Gizmo overlay {name} unavailable: CreateOverlay failed: {err}");
            return;
        }

        GCHandle pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            Check(OpenVR.Overlay.SetOverlayRaw(handle, pin.AddrOfPinnedObject(), (uint)width, (uint)height, 4), "SetOverlayRaw");
        }
        finally
        {
            pin.Free();
        }
        _elements.Add(new Element(handle, part, axis, basis));
    }

    private static (float X, float Y, float Z) Unit(int axis) =>
        (axis == 0 ? 1f : 0f, axis == 1 ? 1f : 0f, axis == 2 ? 1f : 0f);

    private static (float X, float Y, float Z) Cross((float X, float Y, float Z) a, (float X, float Y, float Z) b) =>
        (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static HmdMatrix34_t Basis((float X, float Y, float Z) x, (float X, float Y, float Z) y)
    {
        var z = Cross(x, y);
        return new HmdMatrix34_t
        {
            m0 = x.X, m1 = y.X, m2 = z.X,
            m4 = x.Y, m5 = y.Y, m6 = z.Y,
            m8 = x.Z, m9 = y.Z, m10 = z.Z,
        };
    }

    private static HmdMatrix34_t RingBasis(int axis)
    {
        var normal = Unit(axis);
        var x = Unit((axis + 1) % 3);
        var y = Cross(normal, x);
        return Basis(x, y);
    }

    private static HmdMatrix34_t ArrowBasis(int axis, int side) => Basis(Unit(axis), Unit(side));

    private static byte[] MakeRingTexture()
    {
        const int n = RingTextureSize;
        var pixels = new byte[n * n * 4];
        float half = n / 2f;
        const float outer = 0.96f;
        const float inner = 0.86f;
        float mid = (outer + inner) / 2f;
        for (int py = 0; py < n; py++)
        {
            for (int px = 0; px < n; px++)
            {
                float x = (px + 0.5f - half) / half;
                float y = (half - py - 0.5f) / half;
                float r = MathF.Sqrt(x * x + y * y);
                float a = Math.Clamp(Math.Min(r - inner, outer - r) * half, 0f, 1f);

                float hx = x - mid;
                float hy = y - 0.02f;
                if (hy <= 0.16f && hy >= -0.1f)
                {
                    float halfWidth = (0.16f - hy) * 0.6f;
                    if (Math.Abs(hx) <= halfWidth) a = 1f;
                }
                Write(pixels, (py * n + px) * 4, a);
            }
        }
        return pixels;
    }

    private static byte[] MakeArrowTexture()
    {
        const int w = ArrowTextureWidth;
        const int h = ArrowTextureHeight;
        var pixels = new byte[w * h * 4];
        const float headStart = 0.82f;
        for (int py = 0; py < h; py++)
        {
            for (int px = 0; px < w; px++)
            {
                float u = (px + 0.5f) / w;
                float v = Math.Abs((py + 0.5f) / h - 0.5f) * 2f;
                bool shaft = u < headStart && v <= 0.25f;
                bool head = u >= headStart && v <= (1f - u) / (1f - headStart);
                Write(pixels, (py * w + px) * 4, shaft || head ? 1f : 0f);
            }
        }
        return pixels;
    }

    private static void Write(byte[] pixels, int i, float alpha)
    {
        pixels[i] = 255;
        pixels[i + 1] = 255;
        pixels[i + 2] = 255;
        pixels[i + 3] = (byte)(255 * alpha);
    }

    private static void Check(EVROverlayError err, string what)
    {
        if (err != EVROverlayError.None && AppLog.Once("gizmo-" + what + err))
            AppLog.Warn($"Gizmo {what} failed: {err}");
    }

    public void Dispose()
    {
        foreach (Element e in _elements) OpenVR.Overlay?.DestroyOverlay(e.Handle);
        _elements.Clear();
    }
}
