using System.Diagnostics;

namespace FileLocker;

/// <summary>
/// What happens when File Locker is started from Explorer, without the main window:
///   right-click → "Lock with File Locker"  only the password dialog, then the item is locked
///   double-click a locked item             only the password prompt, then the original opens
/// </summary>
public static class QuickActions
{
    public static void Run(string[] paths)
    {
        // Sort first: once unlocked, a path no longer looks locked and must not be offered for locking.
        var existing = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        var toUnlock = existing.Where(Locker.IsLockedPath).ToList();
        var toLock = existing.Except(toUnlock).ToArray();
        foreach (var p in toUnlock)
            if (!Unlock(p)) return;
        if (toLock.Length > 0) Lock(toLock);
    }

    static void Lock(string[] paths)
    {
        string what = paths.Length == 1 ? Path.GetFileName(paths[0].TrimEnd('\\')) : $"{paths.Length} items";
        string password;
        bool remember;
        using (var dlg = PasswordDialog.ForLock(what))
        {
            if (ShowStandalone(dlg) != DialogResult.OK) return;
            password = dlg.Password;
            remember = dlg.Remember;
        }

        var list = ItemList.Load();
        var problems = new List<string>();
        foreach (var path in paths)
        {
            string name = Path.GetFileName(path.TrimEnd('\\'));
            try
            {
                bool isDir = Directory.Exists(path);
                var r = ProgressDialog.Run($"Locking {name}…", p => Locker.Lock(path, password, p));
                list.Add(r.LockedPath, r.ItemId, isDir);
                FileTypes.EnsureFor(r.LockedPath);
                if (remember) CredentialStore.Save(r.ItemId, r.Key, Path.GetFileName(r.LockedPath));
                if (r.Warning != null) problems.Add($"{name}: {r.Warning}");
            }
            catch (Exception e) { problems.Add($"{name}: {e.Message}"); }
        }
        if (problems.Count > 0) Message(string.Join("\n\n", problems), MessageBoxIcon.Warning);
    }

    /// <summary>Returns false if the user cancelled.</summary>
    static bool Unlock(string path)
    {
        string name = FileTypes.DisplayName(path);
        Locker.Header h;
        try { h = Locker.ReadHeader(path); }
        catch (Exception e) { Message(e.Message, MessageBoxIcon.Error); return true; }

        // A password remembered in Windows Credential Manager opens it without asking.
        byte[]? key = CredentialStore.Read(h.ItemId);
        if (key != null && Locker.CheckKey(path, key) == null) key = null;
        if (key == null)
        {
            using var dlg = PasswordDialog.ForUnlock(name, pw =>
            {
                var k = Locker.DeriveKey(pw, h);
                if (Locker.CheckKey(path, k) == null) return "Wrong password. Try again.";
                key = k;
                return null;
            });
            if (ShowStandalone(dlg) != DialogResult.OK) return false;
        }

        string restored;
        try { restored = ProgressDialog.Run($"Opening {name}…", p => Locker.Unlock(path, key!, p)); }
        catch (Exception e) { Message(e.Message, MessageBoxIcon.Error); return true; }

        ItemList.Load().Remove(path);
        try { CredentialStore.Delete(h.ItemId); } catch { }
        Open(restored);
        return true;
    }

    /// <summary>Opens a file with its usual program (Excel, Word, ...) or a folder in Explorer.</summary>
    public static void Open(string path)
    {
        try
        {
            if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
            else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            // e.g. no program is set up for this file type
            Message($"Unlocked, but it could not be opened:\n{path}\n\n{e.Message}", MessageBoxIcon.Information);
        }
    }

    /// <summary>A dialog with no main window behind it: own taskbar button, centred, in front.</summary>
    static DialogResult ShowStandalone(Form dlg)
    {
        dlg.ShowInTaskbar = true;
        dlg.StartPosition = FormStartPosition.CenterScreen;
        dlg.Shown += (_, _) => { dlg.TopMost = true; dlg.Activate(); dlg.TopMost = false; };
        return dlg.ShowDialog();
    }

    static void Message(string text, MessageBoxIcon icon) =>
        MessageBox.Show(text, "File Locker", MessageBoxButtons.OK, icon, MessageBoxDefaultButton.Button1,
                        MessageBoxOptions.DefaultDesktopOnly);
}

/// <summary>Runs work in the background; a small progress window appears only if it takes more than a moment.</summary>
public sealed class ProgressDialog : Form
{
    readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 22, Maximum = 1000 };
    readonly System.Runtime.CompilerServices.StrongBox<double> _value = new();   // written by the worker, read by the timer

    ProgressDialog(string text)
    {
        Text = "File Locker";
        Icon = Program.AppIcon;
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ControlBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(380, 80);
        Padding = new Padding(16);
        Controls.Add(_bar);
        Controls.Add(new Label { Text = text, Dock = DockStyle.Top, Height = 26, AutoEllipsis = true });
        var t = new System.Windows.Forms.Timer { Interval = 100, Enabled = true };
        t.Tick += (_, _) =>
        {
            double v = Volatile.Read(ref _value.Value);
            if (v < 0) _bar.Style = ProgressBarStyle.Marquee;
            else { _bar.Style = ProgressBarStyle.Continuous; _bar.Value = Math.Clamp((int)(v * 1000), 0, 1000); }
        };
    }

    public static T Run<T>(string text, Func<IProgress<double>, T> work)
    {
        using var dlg = new ProgressDialog(text);
        var box = dlg._value;
        var progress = new Reporter(v => Volatile.Write(ref box.Value, v));
        var task = Task.Run(() => work(progress));
        bool quick = ((IAsyncResult)task).AsyncWaitHandle.WaitOne(400);   // does not throw if the work failed
        if (!quick)
        {
            // Close when done. If it finishes before the window exists, Shown closes it instead.
            task.ContinueWith(_ => { if (dlg.IsHandleCreated) dlg.BeginInvoke(dlg.Close); }, TaskScheduler.Default);
            dlg.Shown += (_, _) => { if (task.IsCompleted) dlg.Close(); };
            dlg.ShowDialog();
        }
        return task.GetAwaiter().GetResult();   // rethrows the original exception
    }

    sealed class Reporter(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
