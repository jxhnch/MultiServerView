using System.Text;

namespace MultiServerView.App;

/// <summary>
/// A small log file (crash.log in the data folder) for what Windows does not record: exceptions that were caught instead of
/// ending the program, a window that stopped answering, a crashed browser part. It never contains passwords, only
/// error messages, stack traces and the names of the bridge calls that were running.
/// </summary>
internal static class CrashLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static string FilePath()
    {
        var dataOverride = Environment.GetEnvironmentVariable("MSV_DATA_DIR");
        var dir = !string.IsNullOrWhiteSpace(dataOverride)
            ? dataOverride
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MultiServerView");
        return Path.Combine(dir, "crash.log");
    }

    public static void Write(string what, Exception? ex = null, string? extra = null)
    {
        try
        {
            lock (Gate)
            {
                var path = FilePath();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // keep the file small: when it is too big the older half goes
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                {
                    var lines = File.ReadAllLines(path);
                    File.WriteAllLines(path, lines.Skip(lines.Length / 2));
                }
                var sb = new StringBuilder();
                sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("] ").AppendLine(what);
                if (extra != null) sb.Append("    ").AppendLine(extra);
                if (ex != null) sb.AppendLine(ex.ToString());
                File.AppendAllText(path, sb.ToString());
            }
        }
        catch (Exception)
        {
            // a log that cannot be written must never cause a second problem
        }
    }
}
