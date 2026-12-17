using System.Diagnostics;

namespace FileLocker;

public sealed class MainForm : Form
{
    readonly ItemList _list = ItemList.Load();
    readonly ListView _view = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
        BorderStyle = BorderStyle.None, MultiSelect = true,
    };
    readonly Button _lockFiles = Btn("Lock files…");
    readonly Button _lockFolder = Btn("Lock folder…");
    readonly Button _unlock = Btn("Unlock");
    readonly Button _openLocked = Btn("Unlock a locked file…");
    readonly Button _show = Btn("Show in folder");
    readonly Button _forget = Btn("Forget saved password");
    readonly Button _remove = Btn("Remove from list");
    readonly ProgressBar _progress = new() { Dock = DockStyle.Right, Width = 220, Visible = false };
    readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    bool _busy;

    public MainForm()
    {
        Text = "File Locker";
        Icon = Program.AppIcon;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(920, 520);
        MinimumSize = new Size(700, 380);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;

        var header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Color.FromArgb(47, 91, 234) };
        header.Controls.Add(new Label
        {
            Text = "File Locker", ForeColor = Color.White, Font = new Font("Segoe UI", 15f, FontStyle.Bold),
            AutoSize = true, Location = new Point(16, 8),
        });
        header.Controls.Add(new Label
        {
            Text = "Lock files and folders with a password. Drag them here, or right-click them in Explorer.",
            ForeColor = Color.FromArgb(220, 228, 255), AutoSize = true, Location = new Point(18, 38),
        });

        // AutoSize: on a narrow window the buttons wrap onto a second row instead of being cut off.
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
            Padding = new Padding(10, 8, 10, 6), BackColor = Color.FromArgb(245, 246, 248),
        };
        toolbar.Controls.AddRange(new Control[] { _lockFiles, _lockFolder, _unlock, _openLocked, _show, _forget, _remove });

        _view.Columns.Add("Name", 230);
        _view.Columns.Add("Type", 90);
        _view.Columns.Add("Location", 330);
        _view.Columns.Add("Locked on", 130);
        _view.Columns.Add("Saved password", 110);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(10, 4, 10, 4), BackColor = Color.FromArgb(245, 246, 248) };
        footer.Controls.Add(_status);
        footer.Controls.Add(_progress);

        Controls.Add(_view);
        Controls.Add(toolbar);
        Controls.Add(header);
        Controls.Add(footer);

        _lockFiles.Click += async (_, _) =>
        {
            using var d = new OpenFileDialog { Title = "Choose files to lock", Multiselect = true };
            if (d.ShowDialog(this) == DialogResult.OK) await LockAsync(d.FileNames);
        };
        _lockFolder.Click += async (_, _) =>
        {
            using var d = new FolderBrowserDialog { Description = "Choose a folder to lock", UseDescriptionForTitle = true };
            if (d.ShowDialog(this) == DialogResult.OK) await LockAsync(new[] { d.SelectedPath });
        };
        _openLocked.Click += async (_, _) =>
        {
            using var d = new OpenFileDialog { Title = "Choose a locked file", Filter = "Locked items|*.locked;*-locked" };
            if (d.ShowDialog(this) == DialogResult.OK) await UnlockAsync(d.FileName);
        };
        _unlock.Click += async (_, _) => { foreach (var p in SelectedPaths()) if (!await UnlockAsync(p)) break; };
        _view.ItemActivate += async (_, _) => { if (SelectedPaths().FirstOrDefault() is { } p) await UnlockAsync(p); };
        _show.Click += (_, _) =>
        {
            if (SelectedPaths().FirstOrDefault() is { } p && File.Exists(p))
                Process.Start("explorer.exe", $"/select,\"{p}\"");
        };
        _forget.Click += (_, _) => ForgetSelected();
        _remove.Click += (_, _) => { foreach (var p in SelectedPaths()) _list.Remove(p); RefreshList(); };
        _view.SelectedIndexChanged += (_, _) => UpdateButtons();
        _view.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) _remove.PerformClick(); };

        DragEnter += (_, e) => e.Effect = !_busy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += async (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths) await HandlePathsAsync(paths);
        };

        Shown += (_, _) => RefreshList();
        Activated += (_, _) => { if (!_busy) RefreshList(); };
    }

    static Button Btn(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(0, 30), Margin = new Padding(0, 2, 6, 2) };

    // ------------------------------------------------------------------ actions

    /// <summary>.locked files are unlocked, everything else is locked (one password for the batch).</summary>
    async Task HandlePathsAsync(IEnumerable<string> paths)
    {
        // Sort first: once unlocked, a path no longer looks locked and must not be offered for locking.
        var all = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        var toUnlock = all.Where(Locker.IsLockedPath).ToList();
        var toLock = all.Except(toUnlock).ToArray();
        foreach (var p in toUnlock)
            if (!await UnlockAsync(p)) return;
        if (toLock.Length > 0) await LockAsync(toLock);
    }

    async Task LockAsync(string[] paths)
    {
        if (_busy || paths.Length == 0) return;
        string what = paths.Length == 1 ? Path.GetFileName(paths[0].TrimEnd('\\')) : $"{paths.Length} items";
        string password;
        bool remember;
        using (var dlg = PasswordDialog.ForLock(what))
        {
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            password = dlg.Password;
            remember = dlg.Remember;
        }

        int ok = 0;
        var problems = new List<string>();
        await RunBusy(async progress =>
        {
            foreach (var path in paths)
            {
                string name = Path.GetFileName(path.TrimEnd('\\'));
                SetStatus($"Locking {name}…");
                try
                {
                    bool isDir = Directory.Exists(path);
                    var r = await Task.Run(() => Locker.Lock(path, password, progress));
                    _list.Add(r.LockedPath, r.ItemId, isDir);
                    FileTypes.EnsureFor(r.LockedPath);   // original icon + padlock in Explorer
                    if (remember) CredentialStore.Save(r.ItemId, r.Key, Path.GetFileName(r.LockedPath));
                    if (r.Warning != null) problems.Add($"{name}: {r.Warning}");
                    ok++;
                }
                catch (Exception e) { problems.Add($"{name}: {e.Message}"); }
            }
        });

        SetStatus(ok == 1 ? $"Locked {what}." : $"Locked {ok} item(s).");
        if (problems.Count > 0)
            MessageBox.Show(this, string.Join("\n\n", problems), "File Locker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Returns false if the user cancelled.</summary>
    async Task<bool> UnlockAsync(string path)
    {
        if (_busy) return false;
        string name = FileTypes.DisplayName(path);
        if (!File.Exists(path))
        {
            if (MessageBox.Show(this, $"\"{name}\" is no longer there. Remove it from the list?", "File Locker",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) { _list.Remove(path); RefreshList(); }
            return true;
        }

        Locker.Header h;
        try { h = Locker.ReadHeader(path); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "File Locker", MessageBoxButtons.OK, MessageBoxIcon.Error); return true; }

        // 1. A password remembered in Windows Credential Manager.
        byte[]? key = CredentialStore.Read(h.ItemId);
        if (key != null && Locker.CheckKey(path, key) == null) key = null;

        // 2. Otherwise ask; the dialog stays open on a wrong password.
        if (key == null)
        {
            using var dlg = PasswordDialog.ForUnlock(name, pw =>
            {
                var k = Locker.DeriveKey(pw, h);
                if (Locker.CheckKey(path, k) == null) return "Wrong password. Try again.";
                key = k;
                return null;
            });
            if (dlg.ShowDialog(this) != DialogResult.OK) return false;
        }

        string? restored = null;
        await RunBusy(async progress =>
        {
            SetStatus($"Unlocking {name}…");
            try { restored = await Task.Run(() => Locker.Unlock(path, key!, progress)); }
            catch (Exception e) { MessageBox.Show(this, e.Message, "File Locker", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        });
        if (restored == null) { SetStatus(""); return true; }

        _list.Remove(path);
        // The item is no longer locked, so its saved key has no use.
        try { CredentialStore.Delete(h.ItemId); } catch { }
        RefreshList();
        SetStatus($"Unlocked → {restored}");
        QuickActions.Open(restored);   // same as double-clicking it in Explorer: the file opens
        return true;
    }

    void ForgetSelected()
    {
        var items = SelectedItems().ToList();
        if (items.Count == 0)
        {
            if (MessageBox.Show(this, "Forget every password File Locker saved on this PC?\n\nThe locked items stay locked; you will be asked for their passwords again.",
                    "File Locker", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            SetStatus($"Forgot {CredentialStore.DeleteAll()} saved password(s).");
        }
        else
        {
            foreach (var i in items) CredentialStore.Delete(i.ItemId);
            SetStatus($"Forgot the saved password for {items.Count} item(s).");
        }
        RefreshList();
    }

    // ------------------------------------------------------------------ list & state

    void RefreshList()
    {
        var selected = SelectedPaths().ToHashSet(StringComparer.OrdinalIgnoreCase);
        _view.BeginUpdate();
        _view.Items.Clear();
        foreach (var i in _list.Items.OrderByDescending(i => i.LockedAt))
        {
            bool exists = File.Exists(i.Path);
            var row = new ListViewItem(FileTypes.DisplayName(i.Path)) { Tag = i };
            row.SubItems.Add(!exists ? "missing" : i.IsFolder ? "Folder" : "File");
            row.SubItems.Add(Path.GetDirectoryName(i.Path));
            row.SubItems.Add(i.LockedAt.ToString("yyyy-MM-dd HH:mm"));
            row.SubItems.Add(CredentialStore.Has(i.ItemId) ? "Yes" : "No");
            if (!exists) row.ForeColor = Color.Gray;
            row.Selected = selected.Contains(i.Path);
            _view.Items.Add(row);
        }
        _view.EndUpdate();
        if (_view.Items.Count == 0 && string.IsNullOrEmpty(_status.Text))
            _status.Text = "Nothing locked yet. Drag files or folders onto this window, or use the buttons above.";
        UpdateButtons();
    }

    IEnumerable<ItemList.Item> SelectedItems() => _view.SelectedItems.Cast<ListViewItem>().Select(r => (ItemList.Item)r.Tag!);
    IEnumerable<string> SelectedPaths() => SelectedItems().Select(i => i.Path);

    void UpdateButtons()
    {
        bool any = _view.SelectedItems.Count > 0;
        _lockFiles.Enabled = _lockFolder.Enabled = _openLocked.Enabled = !_busy;
        _unlock.Enabled = _show.Enabled = _remove.Enabled = any && !_busy;
        _forget.Enabled = !_busy;
        _forget.Text = any ? "Forget saved password" : "Forget all saved passwords";
    }

    void SetStatus(string text) => _status.Text = text;

    async Task RunBusy(Func<IProgress<double>, Task> work)
    {
        _busy = true;
        UpdateButtons();
        UseWaitCursor = true;
        _progress.Value = 0;
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Visible = true;
        var progress = new Progress<double>(p =>
        {
            if (p < 0) { _progress.Style = ProgressBarStyle.Marquee; return; }
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = Math.Clamp((int)(p * 1000), 0, 1000);
        });
        _progress.Maximum = 1000;
        try { await work(progress); }
        finally
        {
            _progress.Visible = false;
            UseWaitCursor = false;
            _busy = false;
            RefreshList();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_busy && e.CloseReason == CloseReason.UserClosing)
        {
            MessageBox.Show(this, "Please wait until File Locker has finished.", "File Locker");
            e.Cancel = true;
        }
        base.OnFormClosing(e);
    }
}
