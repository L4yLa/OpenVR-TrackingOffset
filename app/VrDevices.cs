using System.Text;
using Valve.VR;

namespace OvrTrackingOffset;

internal enum DeviceKind { Hmd, Controller, Tracker }

internal sealed record VrDevice(uint Index, DeviceKind Kind, string Hand, string Role, string Model, string Serial)
{
    public string Title => Kind switch
    {
        DeviceKind.Hmd => "HMD",
        DeviceKind.Controller => Hand.Length > 0 ? $"Controller ({Hand})" : "Controller",
        _ => Role.Length > 0 ? $"Tracker ({Role})" : "Tracker",
    };

    public int SortGroup => Kind switch
    {
        DeviceKind.Hmd => 0,
        DeviceKind.Controller when Hand == "Left" => 1,
        DeviceKind.Controller when Hand == "Right" => 2,
        DeviceKind.Controller => 3,
        _ => 4,
    };
}

internal static class VrDevices
{
    public static IReadOnlyList<VrDevice> Enumerate()
    {
        var list = new List<VrDevice>();
        CVRSystem? system = OpenVR.System;
        if (system == null) return list;

        for (uint i = 0; i < OpenVR.k_unMaxTrackedDeviceCount; i++)
        {
            if (!system.IsTrackedDeviceConnected(i)) continue;

            DeviceKind kind;
            string hand = "";
            switch (system.GetTrackedDeviceClass(i))
            {
                case ETrackedDeviceClass.HMD:
                    kind = DeviceKind.Hmd;
                    break;
                case ETrackedDeviceClass.Controller:
                    kind = DeviceKind.Controller;
                    hand = system.GetControllerRoleForTrackedDeviceIndex(i) switch
                    {
                        ETrackedControllerRole.LeftHand => "Left",
                        ETrackedControllerRole.RightHand => "Right",
                        _ => "",
                    };
                    break;
                case ETrackedDeviceClass.GenericTracker:
                    kind = DeviceKind.Tracker;
                    break;
                default:
                    continue;
            }

            string serial = GetString(system, i, ETrackedDeviceProperty.Prop_SerialNumber_String);
            if (serial.Length == 0) continue;
            string model = GetString(system, i, ETrackedDeviceProperty.Prop_ModelNumber_String);
            string role = kind == DeviceKind.Tracker
                ? TrackerRoles.Find(
                    GetString(system, i, ETrackedDeviceProperty.Prop_RegisteredDeviceType_String),
                    GetString(system, i, ETrackedDeviceProperty.Prop_ControllerType_String))
                : "";

            list.Add(new VrDevice(i, kind, hand, role, model, serial));
        }

        return list
            .OrderBy(d => d.SortGroup)
            .ThenBy(d => d.Serial, StringComparer.Ordinal)
            .ToList();
    }

    private static string GetString(CVRSystem system, uint index, ETrackedDeviceProperty prop)
    {
        var error = ETrackedPropertyError.TrackedProp_Success;
        var sb = new StringBuilder((int)OpenVR.k_unMaxPropertyStringSize);
        system.GetStringTrackedDeviceProperty(index, prop, sb, OpenVR.k_unMaxPropertyStringSize, ref error);
        return error == ETrackedPropertyError.TrackedProp_Success ? sb.ToString() : "";
    }
}

internal static class TrackerRoles
{
    private const string Section = "trackers";
    private const string RolePrefix = "TrackerRole_";
    private const string HandPrefix = "TrackedControllerRole_";
    private const string ControllerTypePrefix = "vive_tracker_";

    public static string Find(string registeredDeviceType, string controllerType)
    {
        string value = registeredDeviceType.Length > 0 ? GetSetting("/devices/" + registeredDeviceType) : "";
        if (value.Length > 0)
            return FromSettingsValue(value);

        if (controllerType.StartsWith(ControllerTypePrefix, StringComparison.OrdinalIgnoreCase))
            return Words(controllerType[ControllerTypePrefix.Length..].Split('_'));

        return "";
    }

    private static string GetSetting(string key)
    {
        CVRSettings? settings = OpenVR.Settings;
        if (settings == null) return "";
        var error = EVRSettingsError.None;
        var sb = new StringBuilder(256);
        settings.GetString(Section, key, sb, 256, ref error);
        return error == EVRSettingsError.None ? sb.ToString() : "";
    }

    private static string FromSettingsValue(string value)
    {
        string[] parts = value.Split(',', StringSplitOptions.TrimEntries);
        string role = CamelWords(Strip(parts[0], RolePrefix));
        if (role.Length == 0 || role.Equals("None", StringComparison.OrdinalIgnoreCase)) return "";

        string hand = parts.Length > 1 ? CamelWords(Strip(parts[1], HandPrefix)) : "";
        return hand.Length > 0 ? $"{role} ({hand})" : role;
    }

    private static string Strip(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;

    private static string CamelWords(string name)
    {
        var parts = new List<string>();
        int start = 0;
        for (int i = 1; i <= name.Length; i++)
        {
            if (i == name.Length || char.IsUpper(name[i]))
            {
                parts.Add(name[start..i]);
                start = i;
            }
        }
        return Words(parts);
    }

    private static string Words(IEnumerable<string> parts) =>
        string.Join(" ", parts
            .Where(p => p.Length > 0)
            .Select(p => char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));
}
