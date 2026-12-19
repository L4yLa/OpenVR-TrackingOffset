using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace OvrTrackingOffset;

internal enum ConnectionState
{
    Connecting,
    DriverNotRunning,
    ProtocolMismatch,
    Connected,
}

internal sealed record DriverSnapshot(
    ConnectionState Connection,
    string DriverVersion,
    bool HookActive,
    IReadOnlyList<string> PoseSizeMismatchSerials,
    int MismatchMode,
    string ConfigState,
    string LastSaveError,
    IReadOnlyDictionary<string, OffsetValues> Offsets)
{
    public static readonly DriverSnapshot Initial = new(
        ConnectionState.Connecting, "", false, Array.Empty<string>(), 0, "", "", new Dictionary<string, OffsetValues>());
}

internal sealed class DriverClient : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LocalEditHold = TimeSpan.FromSeconds(2);

    private readonly ConcurrentDictionary<string, OffsetValues> _pending = new();
    private readonly ConcurrentDictionary<string, DateTime> _lastLocalEdit = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _snapshotGate = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private volatile DriverSnapshot _snapshot = DriverSnapshot.Initial;
    private NamedPipeClientStream? _pipe;
    private int _nextId;

    public DriverSnapshot Snapshot => _snapshot;

    public DriverClient()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "DriverClient" };
    }

    public void Start() => _thread.Start();

    private int _pendingMismatchMode = -1;

    public void SetMismatchMode(int mode)
    {
        Interlocked.Exchange(ref _pendingMismatchMode, mode);
        lock (_snapshotGate) _snapshot = _snapshot with { MismatchMode = mode };
        _wake.Set();
    }

    public void SetOffset(string serial, OffsetValues values)
    {
        _pending[serial] = values;
        _lastLocalEdit[serial] = DateTime.UtcNow;
        lock (_snapshotGate)
        {
            var offsets = new Dictionary<string, OffsetValues>(_snapshot.Offsets) { [serial] = values };
            _snapshot = _snapshot with { Offsets = offsets };
        }
        _wake.Set();
    }

    private void Run()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", Protocol.PipeName, PipeDirection.InOut);
                pipe.Connect(1000);
                _pipe = pipe;

                using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
                {
                    AutoFlush = true,
                    NewLine = "\n",
                };

                if (Handshake(reader, writer))
                {
                    AppLog.ResetOnce("driver-not-running");
                    if (AppLog.Once("connected"))
                        AppLog.Info("Connected to the driver.");
                    Serve(reader, writer);
                    SetConnection(ConnectionState.Connecting);
                }
            }
            catch (TimeoutException)
            {
                SetConnection(ConnectionState.DriverNotRunning);
                if (AppLog.Once("driver-not-running"))
                    AppLog.Warn("Driver pipe not found. Is the driver installed and SteamVR running?");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
                                       or System.Text.Json.JsonException)
            {
                if (_cts.IsCancellationRequested) break;
                SetConnection(ConnectionState.DriverNotRunning);
                if (AppLog.Once("connection-lost"))
                    AppLog.Warn($"Driver connection lost: {ex.Message}");
            }
            finally
            {
                _pipe = null;
            }

            if (_cts.Token.WaitHandle.WaitOne(RetryInterval)) break;
        }
    }

    private bool Handshake(StreamReader reader, StreamWriter writer)
    {
        JsonObject? reply = Request(reader, writer, new JsonObject { ["type"] = "hello", ["protocol"] = Protocol.Version });
        if (reply == null) return false;

        if ((string?)reply["type"] == "hello")
        {
            lock (_snapshotGate)
            {
                _snapshot = _snapshot with
                {
                    Connection = ConnectionState.Connected,
                    DriverVersion = (string?)reply["driverVersion"] ?? "",
                };
            }
            return true;
        }

        SetConnection(ConnectionState.ProtocolMismatch);
        if (AppLog.Once("protocol-mismatch"))
            AppLog.Error($"Driver protocol mismatch: app {Protocol.Version}, driver {reply["protocol"]}. " +
                         "Install the driver and app from the same release.");
        _cts.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
        return false;
    }

    private void Serve(StreamReader reader, StreamWriter writer)
    {
        var handles = new[] { _wake, _cts.Token.WaitHandle };
        DateTime nextPoll = DateTime.MinValue;

        while (!_cts.IsCancellationRequested)
        {
            foreach (string serial in _pending.Keys)
            {
                if (!_pending.TryRemove(serial, out OffsetValues? values)) continue;
                var cmd = new JsonObject
                {
                    ["type"] = "setOffset",
                    ["serial"] = serial,
                    ["offset"] = ToJson(values),
                };
                JsonObject? reply = Request(reader, writer, cmd);
                if (reply == null) return;
                if ((string?)reply["type"] == "error" && AppLog.Once("setoffset-rejected"))
                    AppLog.Warn($"Driver rejected setOffset: {reply.ToJsonString()}");
            }

            int mode = Interlocked.Exchange(ref _pendingMismatchMode, -1);
            if (mode >= 0)
            {
                JsonObject? reply = Request(reader, writer, new JsonObject { ["type"] = "setMismatchMode", ["mode"] = mode });
                if (reply == null) return;
            }

            if (DateTime.UtcNow >= nextPoll)
            {
                JsonObject? status = Request(reader, writer, new JsonObject { ["type"] = "getStatus" });
                JsonObject? offsets = Request(reader, writer, new JsonObject { ["type"] = "getOffsets" });
                if (status == null || offsets == null) return;
                ApplyStatus(status, offsets);
                nextPoll = DateTime.UtcNow + PollInterval;
            }

            TimeSpan wait = nextPoll - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) WaitHandle.WaitAny(handles, wait);
        }
    }

    private JsonObject? Request(StreamReader reader, StreamWriter writer, JsonObject request)
    {
        request["id"] = Interlocked.Increment(ref _nextId);
        writer.WriteLine(request.ToJsonString());
        string? line = reader.ReadLine();
        if (line == null) return null;
        return JsonNode.Parse(line) as JsonObject;
    }

    private void ApplyStatus(JsonObject status, JsonObject offsetsReply)
    {
        var hook = status["hook"] as JsonObject;
        var config = status["config"] as JsonObject;

        var offsets = new Dictionary<string, OffsetValues>();
        if (offsetsReply["devices"] is JsonObject devices)
        {
            foreach (var (serial, node) in devices)
            {
                if (node is JsonObject o) offsets[serial] = FromJson(o);
            }
        }

        lock (_snapshotGate)
        {
            DateTime now = DateTime.UtcNow;
            foreach (var (serial, editedAt) in _lastLocalEdit)
            {
                if (now - editedAt < LocalEditHold && _snapshot.Offsets.TryGetValue(serial, out var local))
                    offsets[serial] = local;
            }

            _snapshot = _snapshot with
            {
                Connection = ConnectionState.Connected,
                HookActive = (string?)hook?["state"] == "active",
                PoseSizeMismatchSerials = MismatchSerials(status["poseSizeMismatchDevices"]),
                MismatchMode = (int?)status["mismatchMode"] ?? 0,
                ConfigState = (string?)config?["state"] ?? "",
                LastSaveError = (string?)config?["lastSaveError"] ?? "",
                Offsets = offsets,
            };
        }
    }

    private void SetConnection(ConnectionState state)
    {
        lock (_snapshotGate) _snapshot = _snapshot with { Connection = state };
    }

    private static IReadOnlyList<string> MismatchSerials(JsonNode? node)
    {
        if (node is not JsonArray array) return Array.Empty<string>();
        return array
            .Select(n => n is JsonObject o ? (string?)o["serial"] ?? "" : "")
            .Where(s => s.Length > 0)
            .ToArray();
    }

    private static JsonObject ToJson(OffsetValues v) => new()
    {
        ["enabled"] = v.Enabled,
        ["yaw"] = v.Yaw,
        ["pitch"] = v.Pitch,
        ["roll"] = v.Roll,
        ["x"] = v.X,
        ["y"] = v.Y,
        ["z"] = v.Z,
    };

    private static OffsetValues FromJson(JsonObject o) => new(
        (bool?)o["enabled"] ?? true,
        (double?)o["yaw"] ?? 0,
        (double?)o["pitch"] ?? 0,
        (double?)o["roll"] ?? 0,
        (double?)o["x"] ?? 0,
        (double?)o["y"] ?? 0,
        (double?)o["z"] ?? 0);

    public void Dispose()
    {
        _cts.Cancel();
        try { _pipe?.Dispose(); } catch { }
        _thread.Join(TimeSpan.FromSeconds(2));
        _cts.Dispose();
        _wake.Dispose();
    }
}
