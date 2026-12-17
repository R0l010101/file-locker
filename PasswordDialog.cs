namespace FileLocker;

/// <summary>Asks for a password: twice when locking, once when unlocking. Optional "remember" box.</summary>
public sealed class PasswordDialog : Form
{
    readonly bool _locking;
    readonly TextBox _pw = new() { UseSystemPasswordChar = true, Width = 300 };
    readonly TextBox _confirm = new() { UseSystemPasswordChar = true, Width = 300 };
    readonly CheckBox _show = new() { Text = "Show password", AutoSize = true };
    readonly CheckBox _remember = new() { AutoSize = true };
    readonly Label _error = new() { ForeColor = Color.Firebrick, AutoSize = true, MaximumSize = new Size(380, 0) };
    readonly Func<string, string?>? _check;

    public string Password => _pw.Text;
    public bool Remember => _remember.Checked;

    /// <param name="check">Unlock only: returns an error message for a wrong password, or null if it is right.
    /// Runs while the dialog stays open, so the user can simply try again.</param>
    PasswordDialog(bool locking, string what, Func<string, string?>? check)
    {
        _locking = locking;
        _check = check;
        Text = locking ? "Lock with password" : "Unlock";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new Font("Segoe UI", 9.5f);
        Padding = new Padding(16);
        Icon = Program.AppIcon;

        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label
        {
            Text = locking ? $"Choose a password for:\n{what}" : $"Enter the password for:\n{what}",
            AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 0, 0, 10),
        });
        layout.Controls.Add(new Label { Text = "Password", AutoSize = true });
        layout.Controls.Add(_pw);
        if (locking)
        {
            layout.Controls.Add(new Label { Text = "Confirm password", AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
            layout.Controls.Add(_confirm);
        }
        layout.Controls.Add(_show);

        if (locking)
        {
            _remember.Text = "Remember password on this PC (Windows Credential Manager)";
            _remember.Margin = new Padding(3, 8, 3, 0);
            layout.Controls.Add(_remember);
            layout.Controls.Add(new Label
            {
                Text = "Then it unlocks on this PC without asking. Anyone signed in to your Windows account can unlock it too.",
                ForeColor = Color.DimGray, AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(22, 0, 0, 6),
            });
            layout.Controls.Add(new Label
            {
                Text = "A forgotten password cannot be recovered.",
                ForeColor = Color.DimGray, AutoSize = true, Margin = new Padding(0, 0, 0, 6),
            });
        }
        layout.Controls.Add(_error);

        var ok = new Button { Text = locking ? "Lock" : "Unlock", DialogResult = DialogResult.None, AutoSize = true, MinimumSize = new Size(90, 30) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 30) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(buttons);
        Controls.Add(layout);

        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) => Submit();
        _show.CheckedChanged += (_, _) => _pw.UseSystemPasswordChar = _confirm.UseSystemPasswordChar = !_show.Checked;
    }

    public static PasswordDialog ForLock(string what) => new(true, what, null);
    public static PasswordDialog ForUnlock(string what, Func<string, string?> check) => new(false, what, check);

    void Submit()
    {
        _error.Text = "";
        if (_pw.Text.Length == 0) { _error.Text = "Enter a password."; _pw.Focus(); return; }
        if (_locking)
        {
            if (_pw.Text.Length < Locker.MinPasswordLength) { _error.Text = $"Use at least {Locker.MinPasswordLength} characters."; _pw.Focus(); return; }
            if (_pw.Text != _confirm.Text) { _error.Text = "The passwords do not match."; _confirm.SelectAll(); _confirm.Focus(); return; }
        }
        else if (_check != null)
        {
            UseWaitCursor = true;
            Enabled = false;
            string? err;
            try { err = _check(_pw.Text); }
            finally { Enabled = true; UseWaitCursor = false; }
            if (err != null) { _error.Text = err; _pw.SelectAll(); _pw.Focus(); return; }
        }
        DialogResult = DialogResult.OK;
    }
}
