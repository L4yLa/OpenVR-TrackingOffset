using System.Text;

namespace OvrTrackingOffset;

internal static class AppLog
{
    private const long MaxBytes = 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly HashSet<string> OnceKeys = new();
    private static string? _path;

    public static string DataDirectory { get; private set; } = "";

    public static void Init()
    {
        try
        {
            DataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Protocol.DataFolderName);
            Directory.CreateDirectory(DataDirectory);
            _path = Path.Combine(DataDirectory, "app.log");
            RotateIfNeeded();
        }
        catch
        {
            _path = null;
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    public static bool Once(string key)
    {
        lock (Gate) return OnceKeys.Add(key);
    }

    public static void ResetOnce(string key)
    {
        lock (Gate) OnceKeys.Remove(key);
    }

    private static void Write(string level, string message)
    {
        lock (Gate)
        {
            if (_path == null) return;
            try
            {
                File.AppendAllText(_path,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}",
                    Encoding.UTF8);
                RotateIfNeeded();
            }
            catch
            {
            }
        }
    }

    private static void RotateIfNeeded()
    {
        if (_path == null) return;
        var info = new FileInfo(_path);
        if (info.Exists && info.Length >= MaxBytes)
        {
            File.Move(_path, _path + ".1", overwrite: true);
        }
    }
}
