using System.Runtime.InteropServices;
using System.Text;
using Valve.VR;

namespace OvrTrackingOffset;

internal enum OverlayInputKind { PointerDown, PointerMove, PointerUp, KeyboardDone, KeyboardClosed }

internal readonly record struct OverlayInput(OverlayInputKind Kind, float X, float Y, string Text);

internal sealed class DashboardOverlay : IDisposable
{
    private const string OverlayKey = Protocol.AppKey + ".dashboard";
    private const string OverlayName = "OVR-TrackingOffset";
    private const float WidthInMeters = 2.8125f;
    private const uint KeyboardMaxChars = 16;

    private readonly uint _eventSize = (uint)Marshal.SizeOf(typeof(VREvent_t));
    private readonly int _textureHeight;
    private ulong _main;
    private ulong _thumbnail;

    public DashboardOverlay(int textureWidth, int textureHeight)
    {
        _textureHeight = textureHeight;

        var err = OpenVR.Overlay.CreateDashboardOverlay(OverlayKey, OverlayName, ref _main, ref _thumbnail);
        if (err == EVROverlayError.KeyInUse)
            throw new InvalidOperationException("Another instance is already running.");
        if (err != EVROverlayError.None)
            throw new InvalidOperationException($"CreateDashboardOverlay failed: {err}");

        Log(OpenVR.Overlay.SetOverlayWidthInMeters(_main, WidthInMeters), "SetOverlayWidthInMeters");
        Log(OpenVR.Overlay.SetOverlayInputMethod(_main, VROverlayInputMethod.Mouse), "SetOverlayInputMethod");

        var scale = new HmdVector2_t { v0 = textureWidth, v1 = textureHeight };
        Log(OpenVR.Overlay.SetOverlayMouseScale(_main, ref scale), "SetOverlayMouseScale");

        string icon = Path.Combine(AppContext.BaseDirectory, "icon.png");
        Log(OpenVR.Overlay.SetOverlayFromFile(_thumbnail, icon), "SetOverlayFromFile(thumbnail)");
    }

    public bool IsVisible => OpenVR.Overlay.IsOverlayVisible(_main);

    public void Submit(IntPtr d3d11Texture)
    {
        var texture = new Texture_t
        {
            handle = d3d11Texture,
            eType = ETextureType.DirectX,
            eColorSpace = EColorSpace.Auto,
        };
        var err = OpenVR.Overlay.SetOverlayTexture(_main, ref texture);
        if (err != EVROverlayError.None && AppLog.Once("submit-" + err))
            AppLog.Error($"SetOverlayTexture failed: {err}");
    }

    public bool ShowKeyboard(string description, string existingText)
    {
        var err = OpenVR.Overlay.ShowKeyboardForOverlay(
            _main,
            (int)EGamepadTextInputMode.k_EGamepadTextInputModeNormal,
            (int)EGamepadTextInputLineMode.k_EGamepadTextInputLineModeSingleLine,
            0,
            description,
            KeyboardMaxChars,
            existingText,
            0);
        if (err != EVROverlayError.None)
        {
            if (AppLog.Once("keyboard-" + err))
                AppLog.Warn($"ShowKeyboardForOverlay failed: {err}");
            return false;
        }
        return true;
    }

    public bool PumpEvents(List<OverlayInput> inputs)
    {
        var ev = new VREvent_t();

        if (OpenVR.System != null)
        {
            while (OpenVR.System.PollNextEvent(ref ev, _eventSize))
            {
                var type = (EVREventType)ev.eventType;
                if (type == EVREventType.VREvent_Quit)
                {
                    AppLog.Info("SteamVR requested quit.");
                    OpenVR.System.AcknowledgeQuit_Exiting();
                    return false;
                }
                AddKeyboardEvent(type, inputs);
            }
        }

        while (OpenVR.Overlay.PollNextOverlayEvent(_main, ref ev, _eventSize))
        {
            var type = (EVREventType)ev.eventType;
            // SteamVR mouse Y origin is bottom-left.
            float x = ev.data.mouse.x;
            float y = _textureHeight - ev.data.mouse.y;
            bool left = ev.data.mouse.button == (uint)EVRMouseButton.Left;

            switch (type)
            {
                case EVREventType.VREvent_MouseButtonDown when left:
                    inputs.Add(new OverlayInput(OverlayInputKind.PointerDown, x, y, ""));
                    break;
                case EVREventType.VREvent_MouseButtonUp when left:
                    inputs.Add(new OverlayInput(OverlayInputKind.PointerUp, x, y, ""));
                    break;
                case EVREventType.VREvent_MouseMove:
                    inputs.Add(new OverlayInput(OverlayInputKind.PointerMove, x, y, ""));
                    break;
                default:
                    AddKeyboardEvent(type, inputs);
                    break;
            }
        }
        return true;
    }

    private static void AddKeyboardEvent(EVREventType type, List<OverlayInput> inputs)
    {
        if (type == EVREventType.VREvent_KeyboardDone)
        {
            var sb = new StringBuilder(256);
            OpenVR.Overlay.GetKeyboardText(sb, 256);
            inputs.Add(new OverlayInput(OverlayInputKind.KeyboardDone, 0, 0, sb.ToString()));
        }
        else if (type == EVREventType.VREvent_KeyboardClosed)
        {
            inputs.Add(new OverlayInput(OverlayInputKind.KeyboardClosed, 0, 0, ""));
        }
    }

    private static void Log(EVROverlayError err, string what)
    {
        if (err != EVROverlayError.None) AppLog.Warn($"{what} failed: {err}");
    }

    public void Dispose()
    {
        if (_main != 0)
        {
            OpenVR.Overlay?.DestroyOverlay(_main);
            _main = 0;
        }
    }
}
