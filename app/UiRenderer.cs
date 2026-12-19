using SkiaSharp;

namespace OvrTrackingOffset;

internal sealed class UiRenderer : IDisposable
{
    public const int Width = 1280;
    public const int Height = 768;

    private static readonly SKColor Background = new(0x1E, 0x1F, 0x24);
    private static readonly SKColor Panel = new(0x2A, 0x2C, 0x33);
    private static readonly SKColor Selected = new(0x3A, 0x5B, 0x8C);
    private static readonly SKColor Button = new(0x3C, 0x3F, 0x48);
    private static readonly SKColor Track = new(0x44, 0x47, 0x52);
    private static readonly SKColor Accent = new(0x5A, 0x96, 0xF0);
    private static readonly SKColor Text = new(0xE8, 0xE8, 0xEC);
    private static readonly SKColor SubText = new(0x9A, 0x9C, 0xA6);
    private static readonly SKColor Good = new(0x6C, 0xD1, 0x8A);
    private static readonly SKColor Warn = new(0xE6, 0xC0, 0x5C);
    private static readonly SKColor Bad = new(0xE5, 0x6B, 0x6B);

    private enum TargetKind { Button, Slider, Value }

    private readonly record struct Target(SKRect Rect, TargetKind Kind, Action? Click, string Serial, OffsetSpace Space, OffsetField Field);

    private readonly SKBitmap _bitmap = new(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul));
    private readonly SKTypeface _typeface = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
    private readonly List<Target> _targets = new();
    private readonly Func<string, OffsetValues> _currentValues;
    private Target? _drag;
    private int _page;
    private OffsetSpace _space = OffsetSpace.Local;

    public UiRenderer(Func<string, OffsetValues> currentValues)
    {
        _currentValues = currentValues;
    }

    public IntPtr Pixels => _bitmap.GetPixels();
    public int RowBytes => _bitmap.RowBytes;

    public string? SelectedSerial { get; private set; }

    public event Action<string, OffsetValues>? OffsetEdited;
    public event Action<OffsetField?>? FieldTouched;
    public event Action<string, OffsetSpace, OffsetField>? ValueEntryRequested;

    public void PointerDown(float x, float y)
    {
        for (int i = _targets.Count - 1; i >= 0; i--)
        {
            Target t = _targets[i];
            if (!t.Rect.Contains(x, y)) continue;

            switch (t.Kind)
            {
                case TargetKind.Button:
                    t.Click?.Invoke();
                    break;
                case TargetKind.Slider:
                    _drag = t;
                    DragTo(t, x);
                    break;
                case TargetKind.Value:
                    ValueEntryRequested?.Invoke(t.Serial, t.Space, t.Field);
                    break;
            }
            return;
        }
    }

    public void PointerMove(float x, float y)
    {
        if (_drag is Target t) DragTo(t, x);
    }

    public void PointerUp(float x, float y)
    {
        if (_drag is Target t) DragTo(t, x);
        _drag = null;
    }

    private void DragTo(Target slider, float x)
    {
        double range = OffsetFields.SliderRange(slider.Field);
        double ratio = Math.Clamp((x - slider.Rect.Left) / slider.Rect.Width, 0.0, 1.0);
        double value = -range + ratio * 2.0 * range;
        OffsetValues current = _currentValues(slider.Serial);
        FieldTouched?.Invoke(slider.Field);
        Edit(slider.Serial, OffsetFields.With(current, slider.Space, slider.Field, value));
    }

    public void Render(IReadOnlyList<VrDevice> devices, DriverSnapshot driver)
    {
        _targets.Clear();
        using var canvas = new SKCanvas(_bitmap);
        canvas.Clear(Background);

        DrawHeader(canvas, driver);
        DrawDeviceList(canvas, devices);

        VrDevice? selected = devices.FirstOrDefault(d => d.Serial == SelectedSerial);
        if (selected == null && _drag != null) _drag = null;
        DrawEditor(canvas, selected);

        canvas.Flush();
    }

    private void DrawHeader(SKCanvas canvas, DriverSnapshot driver)
    {
        const float x = 412;
        const float maxWidth = Width - 20 - x;
        DrawText(canvas, "OVR-TrackingOffset", x, 50, 28, Text, bold: true, maxWidth: maxWidth);

        (string text, SKColor color) = driver.Connection switch
        {
            ConnectionState.Connected when driver.HookActive =>
                ($"Driver {driver.DriverVersion}: active", Good),
            ConnectionState.Connected =>
                ($"Driver {driver.DriverVersion}: inactive (no supported SteamVR interface)", Bad),
            ConnectionState.ProtocolMismatch => ("Driver version does not match this app", Bad),
            ConnectionState.DriverNotRunning => ("Driver not found (installed? SteamVR restarted?)", Bad),
            _ => ("Connecting to driver...", SubText),
        };
        DrawText(canvas, text, x, 80, 16, color, maxWidth: maxWidth);

        var warnings = new List<string>();
        if (driver.ConfigState is "broken")
            warnings.Add("Settings file was unreadable; it will be backed up on the next change");
        if (driver.ConfigState is "unsupported_version")
            warnings.Add("Settings file is from a newer version; changes are not saved");
        if (driver.LastSaveError.Length > 0)
            warnings.Add($"Save failed: {driver.LastSaveError}");
        if (warnings.Count > 0)
            DrawText(canvas, warnings[0], x, 104, 14, Warn, maxWidth: maxWidth);
    }

    private void DrawDeviceList(SKCanvas canvas, IReadOnlyList<VrDevice> devices)
    {
        const int maxRows = 13;
        const int pagedRows = 12;
        const float rowHeight = 48;
        const float rowPitch = 50;

        var area = new SKRect(20, 20, 380, Height - 20);
        FillRect(canvas, area, Panel);
        DrawText(canvas, "Devices", area.Left + 16, area.Top + 30, 20, SubText);

        int perPage = devices.Count <= maxRows ? maxRows : pagedRows;
        int pages = Math.Max(1, (devices.Count + perPage - 1) / perPage);
        _page = Math.Clamp(_page, 0, pages - 1);

        float y = area.Top + 44;
        foreach (VrDevice d in devices.Skip(_page * perPage).Take(perPage))
        {
            var row = new SKRect(area.Left + 8, y, area.Right - 8, y + rowHeight);
            if (d.Serial == SelectedSerial) FillRect(canvas, row, Selected);
            DrawText(canvas, d.Title, row.Left + 12, row.Top + 21, 17, Text, maxWidth: row.Width - 24);
            DrawText(canvas, $"{d.Model}  {d.Serial}", row.Left + 12, row.Top + 40, 13, SubText, maxWidth: row.Width - 24);

            string serial = d.Serial;
            _targets.Add(new Target(row, TargetKind.Button, () =>
            {
                if (SelectedSerial != serial) FieldTouched?.Invoke(null);
                SelectedSerial = serial;
            }, serial, default, default));
            y += rowPitch;
        }

        if (pages > 1)
        {
            float by = area.Bottom - 48;
            AddButton(canvas, new SKRect(area.Left + 8, by, area.Left + 108, by + 40), "<", Button,
                () => _page = Math.Max(0, _page - 1));
            AddButton(canvas, new SKRect(area.Right - 108, by, area.Right - 8, by + 40), ">", Button,
                () => _page = Math.Min(pages - 1, _page + 1));
            DrawCentered(canvas, $"{_page + 1} / {pages}", new SKRect(area.Left + 108, by, area.Right - 108, by + 40), 16, SubText);
        }

        if (devices.Count == 0)
            DrawText(canvas, "No devices", area.Left + 16, area.Top + 70, 18, SubText);
    }

    private void DrawEditor(SKCanvas canvas, VrDevice? device)
    {
        var area = new SKRect(396, 120, Width - 20, Height - 20);
        FillRect(canvas, area, Panel);

        if (device == null)
        {
            DrawText(canvas, "Select a device", area.Left + 20, area.Top + 40, 22, SubText);
            return;
        }

        string serial = device.Serial;
        OffsetValues v = _currentValues(serial);

        DrawText(canvas, device.Title, area.Left + 20, area.Top + 36, 26, Text, bold: true, maxWidth: area.Width - 40);
        DrawText(canvas, $"{device.Model}  {device.Serial}", area.Left + 20, area.Top + 64, 17, Text, maxWidth: area.Width - 40);

        float x = area.Left + 20;
        float y = area.Top + 80;
        AddButton(canvas, new SKRect(x, y, x + 150, y + 44), v.Enabled ? "Enabled" : "Disabled",
            v.Enabled ? Good : Button, () => Edit(serial, v with { Enabled = !v.Enabled }));
        float sx = x + 170;
        foreach (OffsetSpace space in new[] { OffsetSpace.Local, OffsetSpace.World })
        {
            OffsetSpace s = space;
            AddButton(canvas, new SKRect(sx, y, sx + 110, y + 44), s.ToString(), _space == s ? Selected : Button,
                () => _space = s);
            sx += 114;
        }
        OffsetSpace shown = _space;
        AddButton(canvas, new SKRect(area.Right - 170, y, area.Right - 20, y + 44), "Reset", Bad,
            () =>
            {
                FieldTouched?.Invoke(null);
                Edit(serial, _currentValues(serial).With(shown, Transform.Zero));
            });

        y += 68;
        foreach (OffsetField field in OffsetFields.All)
        {
            DrawRow(canvas, area, ref y, serial, v, field);
        }
    }

    private void DrawRow(SKCanvas canvas, SKRect area, ref float y, string serial, OffsetValues v, OffsetField field)
    {
        OffsetSpace space = _space;
        double value = OffsetFields.Get(v, space, field);
        const float h = 44;

        float x = area.Left + 20;
        DrawText(canvas, field.ToString(), x, y + 29, 20, Text);

        var valueRect = new SKRect(x + 62, y, x + 162, y + h);
        FillRect(canvas, valueRect, Button);
        string valueText = $"{value:0.0}";
        DrawCentered(canvas, valueText, valueRect, 19, Text);
        DrawText(canvas, OffsetFields.Unit(field), valueRect.Right + 6, y + 29, 14, SubText);
        _targets.Add(new Target(valueRect, TargetKind.Value, null, serial, space, field));

        const float buttonWidth = 42;
        const float buttonPitch = 46;
        double?[] steps = { -OffsetFields.CoarseStep, -OffsetFields.FineStep, null, OffsetFields.FineStep, OffsetFields.CoarseStep };
        float bx = area.Right - 20 - steps.Length * buttonPitch + (buttonPitch - buttonWidth);

        var slider = new SKRect(x + 206, y, bx - 12, y + h);
        DrawSlider(canvas, slider, value, OffsetFields.SliderRange(field));
        _targets.Add(new Target(slider, TargetKind.Slider, null, serial, space, field));

        foreach (double? step in steps)
        {
            double? s = step;
            string label = s is double d ? d.ToString("+0;-0", System.Globalization.CultureInfo.InvariantCulture) : "0";
            AddButton(canvas, new SKRect(bx, y, bx + buttonWidth, y + h), label, Button,
                () =>
                {
                    OffsetValues current = _currentValues(serial);
                    double next = s is double delta ? OffsetFields.Get(current, space, field) + delta : 0.0;
                    FieldTouched?.Invoke(field);
                    Edit(serial, OffsetFields.With(current, space, field, next));
                },
                textSize: 15);
            bx += buttonPitch;
        }

        y += h + 12;
    }

    private static void DrawSlider(SKCanvas canvas, SKRect rect, double value, double range)
    {
        float midY = rect.MidY;
        using var track = new SKPaint { Color = Track, IsAntialias = true, StrokeWidth = 6, StrokeCap = SKStrokeCap.Round };
        canvas.DrawLine(rect.Left + 8, midY, rect.Right - 8, midY, track);

        using var tick = new SKPaint { Color = SubText, IsAntialias = true, StrokeWidth = 2 };
        canvas.DrawLine(rect.MidX, midY - 10, rect.MidX, midY + 10, tick);

        double ratio = Math.Clamp((value + range) / (2.0 * range), 0.0, 1.0);
        float knobX = rect.Left + 8 + (float)ratio * (rect.Width - 16);
        using var fill = new SKPaint { Color = Accent, IsAntialias = true, StrokeWidth = 6, StrokeCap = SKStrokeCap.Round };
        canvas.DrawLine(rect.MidX, midY, knobX, midY, fill);
        using var knob = new SKPaint { Color = Text, IsAntialias = true };
        canvas.DrawCircle(knobX, midY, 11, knob);
    }

    private void Edit(string serial, OffsetValues values) => OffsetEdited?.Invoke(serial, values);

    private void AddButton(SKCanvas canvas, SKRect rect, string label, SKColor color, Action action, float textSize = 18)
    {
        FillRect(canvas, rect, color);
        DrawCentered(canvas, label, rect, textSize, Text);
        _targets.Add(new Target(rect, TargetKind.Button, action, "", default, default));
    }

    private void DrawCentered(SKCanvas canvas, string text, SKRect rect, float size, SKColor color)
    {
        using var paint = MakeTextPaint(size, color, bold: false);
        float w = paint.MeasureText(text);
        canvas.DrawText(text, rect.MidX - w / 2, rect.MidY + size * 0.35f, paint);
    }

    private static void FillRect(SKCanvas canvas, SKRect rect, SKColor color)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        canvas.DrawRoundRect(rect, 8, 8, paint);
    }

    private void DrawText(SKCanvas canvas, string text, float x, float y, float size, SKColor color,
        bool bold = false, float maxWidth = float.MaxValue)
    {
        using var paint = MakeTextPaint(size, color, bold);
        if (paint.MeasureText(text) > maxWidth)
        {
            const string ellipsis = "...";
            int length = text.Length;
            while (length > 0 && paint.MeasureText(text[..length] + ellipsis) > maxWidth) length--;
            text = text[..length] + ellipsis;
        }
        canvas.DrawText(text, x, y, paint);
    }

    private SKPaint MakeTextPaint(float size, SKColor color, bool bold) => new()
    {
        Color = color,
        IsAntialias = true,
        TextSize = size,
        Typeface = _typeface,
        FakeBoldText = bold,
    };

    public void Dispose()
    {
        _bitmap.Dispose();
        _typeface.Dispose();
    }
}
