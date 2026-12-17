namespace FileLocker;

static class Program
{
    public static Icon AppIcon { get; private set; } = SystemIcons.Shield;

    /// <summary>
    /// FileLocker.exe                 open the main window
    /// FileLocker.exe &lt;path&gt;...       lock it, or unlock and open it if it is locked, with only the
    ///                                 password dialog (Explorer double-click and the right-click menu use this)
    /// FileLocker.exe --lock &lt;path&gt;   same, kept for the right-click menu
    /// FileLocker.exe --register      set up the "original icon + padlock" file types (run by the installer)
    /// FileLocker.exe --unregister    remove them again (run by the uninstaller)
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--register")) { FileTypes.RegisterCommon(); return; }
        if (args.Contains("--unregister")) { FileTypes.UnregisterAll(); return; }

        // Lets the installer and uninstaller ask the user to close File Locker first.
        using var running = new Mutex(false, @"Local\FileLocker.Running");

        ApplicationConfiguration.Initialize();
        AppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Shield;

        var paths = args.Where(a => !a.StartsWith("--")).ToArray();
        if (paths.Length > 0)
        {
            // Started from Explorer (right-click or double-click): just the password dialog, no main window.
            foreach (var p in paths) FileTypes.EnsureFor(p);   // a locked file from another PC may be a new type here
            QuickActions.Run(paths);
            return;
        }
        Application.Run(new MainForm());
    }
}
