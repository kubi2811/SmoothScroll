namespace BrowserSmoothScroll;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Diagnostics run headless and exit; they never touch the hook or the tray.
        if (DiagnosticsCli.TryRun(args))
        {
            return;
        }

        ApplicationConfiguration.Initialize();

        // --settings opens the dialog directly, so the UI can be inspected and captured
        // without hunting for an icon in the tray overflow.
        if (args.Contains("--settings"))
        {
            using var form = new SettingsForm(new SettingsStore().Load());
            _ = form.ShowDialog();
            return;
        }

        Application.Run(new TrayApplicationContext());
    }
}
