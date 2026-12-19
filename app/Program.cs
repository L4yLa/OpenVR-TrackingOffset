using System.Globalization;
using Valve.VR;

namespace OvrTrackingOffset;

internal static class Program
{
    private static readonly TimeSpan VisibleFrame = TimeSpan.FromMilliseconds(11);
    private static readonly TimeSpan UiFrame = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan HiddenFrame = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DeviceRefresh = TimeSpan.FromSeconds(1);

    [STAThread]
    private static int Main(string[] args)
    {
        AppLog.Init();
        AppLog.Info($"OVR-TrackingOffset app {typeof(Program).Assembly.GetName().Version} starting.");

        bool register = args.Contains("--register", StringComparer.OrdinalIgnoreCase);
        bool unregister = args.Contains("--unregister", StringComparer.OrdinalIgnoreCase);
        bool utility = register || unregister;

        var initError = EVRInitError.None;
        OpenVR.Init(ref initError, utility ? EVRApplicationType.VRApplication_Utility : EVRApplicationType.VRApplication_Overlay);
        if (initError != EVRInitError.None)
        {
            AppLog.Error($"OpenVR initialization failed: {initError}.");
            return 1;
        }

        try
        {
            if (unregister)
                return Registration.Unregister() ? 0 : 1;
            if (register)
                return Registration.EnsureRegistered() ? 0 : 1;
            Registration.EnsureRegistered();
            return Run();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Fatal: {ex}");
            return 1;
        }
        finally
        {
            OpenVR.Shutdown();
            AppLog.Info("Stopped.");
        }
    }

    private static int Run()
    {
        using var overlay = new DashboardOverlay(UiRenderer.Width, UiRenderer.Height);
        using var texture = new D3D11OverlayTexture(UiRenderer.Width, UiRenderer.Height);
        using var gizmo = new GizmoOverlay();
        using var driver = new DriverClient();
        using var ui = new UiRenderer(serial =>
            driver.Snapshot.Offsets.TryGetValue(serial, out var v) ? v : OffsetValues.Default);

        (string Serial, OffsetSpace Space, OffsetField Field)? valueEntry = null;

        ui.OffsetEdited += driver.SetOffset;
        ui.FieldTouched += gizmo.SetActive;
        ui.ValueEntryRequested += (serial, space, field) =>
        {
            OffsetValues current = driver.Snapshot.Offsets.TryGetValue(serial, out var v) ? v : OffsetValues.Default;
            string text = OffsetFields.Get(current, space, field).ToString("0.0", CultureInfo.InvariantCulture);
            if (overlay.ShowKeyboard($"{space} {field} ({OffsetFields.Unit(field)})", text))
                valueEntry = (serial, space, field);
        };
        driver.Start();

        var inputs = new List<OverlayInput>();
        IReadOnlyList<VrDevice> devices = Array.Empty<VrDevice>();
        DateTime nextDeviceRefresh = DateTime.MinValue;
        DateTime nextUiFrame = DateTime.MinValue;

        while (true)
        {
            inputs.Clear();
            if (!overlay.PumpEvents(inputs)) break;

            foreach (OverlayInput input in inputs)
            {
                switch (input.Kind)
                {
                    case OverlayInputKind.PointerDown: ui.PointerDown(input.X, input.Y); break;
                    case OverlayInputKind.PointerMove: ui.PointerMove(input.X, input.Y); break;
                    case OverlayInputKind.PointerUp: ui.PointerUp(input.X, input.Y); break;
                    case OverlayInputKind.KeyboardDone:
                        if (valueEntry is { } entry &&
                            double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                        {
                            OffsetValues current = driver.Snapshot.Offsets.TryGetValue(entry.Serial, out var v)
                                ? v
                                : OffsetValues.Default;
                            gizmo.SetActive(entry.Field);
                            driver.SetOffset(entry.Serial, OffsetFields.With(current, entry.Space, entry.Field, value));
                        }
                        valueEntry = null;
                        break;
                    case OverlayInputKind.KeyboardClosed:
                        valueEntry = null;
                        break;
                }
            }

            if (!overlay.IsVisible)
            {
                gizmo.Hide();
                Thread.Sleep(HiddenFrame);
                continue;
            }

            DateTime now = DateTime.UtcNow;
            if (now >= nextDeviceRefresh)
            {
                devices = VrDevices.Enumerate();
                nextDeviceRefresh = now + DeviceRefresh;
            }

            if (now >= nextUiFrame || inputs.Count > 0)
            {
                ui.Render(devices, driver.Snapshot);
                texture.Update(ui.Pixels, ui.RowBytes);
                overlay.Submit(texture.NativePointer);
                nextUiFrame = now + UiFrame;
            }

            gizmo.Update(devices.FirstOrDefault(d => d.Serial == ui.SelectedSerial));

            Thread.Sleep(VisibleFrame);
        }
        return 0;
    }
}

internal static class Registration
{
    private static string ManifestPath => Path.Combine(AppContext.BaseDirectory, "manifest.vrmanifest");

    public static bool EnsureRegistered()
    {
        CVRApplications apps = OpenVR.Applications;

        if (apps.IsApplicationInstalled(Protocol.AppKey))
        {
            string registered = GetRegisteredBinary(apps);
            string current = Environment.ProcessPath ?? "";
            if (registered.Length == 0 || PathsEqual(registered, current))
                return true;

            string oldManifest = Path.Combine(Path.GetDirectoryName(registered) ?? "", "manifest.vrmanifest");
            var removeErr = apps.RemoveApplicationManifest(oldManifest);
            AppLog.Info($"Registered binary was {registered}; removing {oldManifest}: {removeErr}");
        }

        var err = apps.AddApplicationManifest(ManifestPath, false);
        if (err != EVRApplicationError.None)
        {
            AppLog.Error($"AddApplicationManifest failed: {err}");
            return false;
        }
        err = apps.SetApplicationAutoLaunch(Protocol.AppKey, true);
        if (err != EVRApplicationError.None)
        {
            AppLog.Error($"SetApplicationAutoLaunch failed: {err}");
            return false;
        }
        AppLog.Info($"Registered with SteamVR (auto launch): {ManifestPath}");
        return true;
    }

    public static bool Unregister()
    {
        CVRApplications apps = OpenVR.Applications;
        if (apps.IsApplicationInstalled(Protocol.AppKey))
            apps.SetApplicationAutoLaunch(Protocol.AppKey, false);
        var err = apps.RemoveApplicationManifest(ManifestPath);
        if (err != EVRApplicationError.None)
        {
            AppLog.Error($"RemoveApplicationManifest failed: {err}");
            return false;
        }
        AppLog.Info("Unregistered from SteamVR.");
        return true;
    }

    private static string GetRegisteredBinary(CVRApplications apps)
    {
        var error = EVRApplicationError.None;
        var sb = new System.Text.StringBuilder(1024);
        apps.GetApplicationPropertyString(Protocol.AppKey, EVRApplicationProperty.BinaryPath_String, sb, 1024, ref error);
        return error == EVRApplicationError.None ? sb.ToString() : "";
    }

    private static bool PathsEqual(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
