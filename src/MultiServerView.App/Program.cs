namespace MultiServerView.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Self-test (for the automatic check on Windows): MultiServerView.exe --smoke <output folder>
        string? smokeDir = null;
        var i = Array.IndexOf(args, "--smoke");
        if (i >= 0)
        {
            smokeDir = i + 1 < args.Length ? args[i + 1] : Path.Combine(Path.GetTempPath(), "msv-smoke");
            Directory.CreateDirectory(smokeDir);
            // Separate, empty data folders - the real data stays untouched.
            Environment.SetEnvironmentVariable("MSV_DATA_DIR", Path.Combine(smokeDir, "data"));
        }

        // An exception on the window thread used to end the program with a dialog (or silently). Now it is logged and the
        // window goes on; whatever else goes wrong in the background is logged as well (crash.log in the data folder).
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => CrashLog.Write("Exception on the window thread (the program goes on)", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write(e.IsTerminating ? "UNHANDLED exception - the program ends" : "Unhandled exception", e.ExceptionObject as Exception, e.ExceptionObject as Exception == null ? e.ExceptionObject?.ToString() : null);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("Exception in a background task nobody waited for", e.Exception);
            e.SetObserved();
        };

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(smokeDir));
    }
}
