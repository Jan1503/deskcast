namespace DeskCast;

internal static class Program
{
    /// <summary>
    ///     <c>--config &lt;file&gt;</c> uses another settings file (a second wall, a test setup);
    ///     <c>--start</c> starts streaming right away (for autostart at sign-in).
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        var start = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--config" when i + 1 < args.Length:
                    AppSettings.FilePath = Path.GetFullPath(args[++i]);
                    break;
                case "--start":
                    start = true;
                    break;
            }
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new UI.MainForm(AppSettings.Load(), start));
    }
}
