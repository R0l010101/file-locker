<#
  Takes the screenshots for the File Locker guide (docs\img\*.png).

  Safe to run while you work: it never moves the mouse or types. Buttons are pressed by sending messages
  straight to the installer's and File Locker's own windows, and pictures come from those windows drawing
  themselves (PrintWindow), so other windows are never clicked or captured.
  Uses only a demo folder, Downloads\File Locker Demo, with sample files, and deletes it afterwards.
    powershell -ExecutionPolicy Bypass -File docs\make-screenshots.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type -ReferencedAssemblies System.Drawing, System.Windows.Forms -TypeDefinition @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class Shot
{
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string l);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }

    public static Rectangle WindowRect(IntPtr h) { RECT r; GetWindowRect(h, out r); return Rectangle.FromLTRB(r.L, r.T, r.R, r.B); }

    /// The window draws itself into a bitmap, even if other windows cover it. crop is in screen coordinates.
    public static void SaveWindow(IntPtr h, string file, Rectangle crop)
    {
        Rectangle wr = WindowRect(h);
        using (var bmp = new Bitmap(wr.Width, wr.Height))
        {
            using (var g = Graphics.FromImage(bmp)) { IntPtr dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); }
            if (crop.IsEmpty) { bmp.Save(file); return; }
            crop.Intersect(wr); crop.Offset(-wr.X, -wr.Y);
            using (var part = bmp.Clone(crop, bmp.PixelFormat)) part.Save(file);
        }
    }

    public static void SetText(IntPtr h, string text) { SendMessage(h, 0x000C /*WM_SETTEXT*/, IntPtr.Zero, text); }
    public static void PressButton(IntPtr h) { SendMessage(h, 0x00F5 /*BM_CLICK*/, IntPtr.Zero, IntPtr.Zero); }

    // ---- the real Explorer right-click menu ("Show more options"), opened from our own window
    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eaten, out IntPtr pidl, IntPtr attrs);
        void EnumObjects(IntPtr hwnd, int flags, out IntPtr ppenum);
        void BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        void BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        void CreateViewObject(IntPtr hwnd, ref Guid riid, out IntPtr ppv);
        void GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
        void GetUIObjectOf(IntPtr hwnd, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
    }
    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint index, uint first, uint last, uint flags);
        void InvokeCommand(IntPtr pici);
        void GetCommandString(UIntPtr cmd, uint type, IntPtr reserved, StringBuilder name, uint cch);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr pbc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("shell32.dll")] static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IShellFolder ppv, out IntPtr child);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr m);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr m, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] static extern bool EndMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);

    /// Opens the classic right-click menu of a file at (x, y), saves a picture of the menu only, closes it.
    public static void SaveContextMenu(string path, int x, int y, string file)
    {
        var owner = new System.Windows.Forms.Form { ShowInTaskbar = false, Opacity = 0, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(x, y), Size = new Size(1, 1) };
        owner.Show();
        IntPtr pidl; uint outAttr;
        Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out outAttr));
        Guid iidSF = typeof(IShellFolder).GUID; IShellFolder folder; IntPtr child;
        Marshal.ThrowExceptionForHR(SHBindToParent(pidl, ref iidSF, out folder, out child));
        Guid iidCM = typeof(IContextMenu).GUID; IntPtr pcm;
        folder.GetUIObjectOf(owner.Handle, 1, new[] { child }, ref iidCM, IntPtr.Zero, out pcm);
        var cm = (IContextMenu)Marshal.GetObjectForIUnknown(pcm);
        IntPtr menu = CreatePopupMenu();
        cm.QueryContextMenu(menu, 0, 1, 0x7FFF, 0 /*CMF_NORMAL*/);

        var t = new Thread(() =>
        {
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(150);
                IntPtr m = FindWindow("#32768", null);
                if (m == IntPtr.Zero) continue;
                Thread.Sleep(500);                          // let it finish drawing
                Rectangle r = WindowRect(m);
                using (var bmp = new Bitmap(r.Width, r.Height))
                {
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);   // the menu area only
                    bmp.Save(file);
                }
                break;
            }
            owner.BeginInvoke(new Action(() => EndMenu()));
        });
        t.Start();
        TrackPopupMenuEx(menu, 0x0100 /*TPM_RETURNCMD*/, x, y, owner.Handle, IntPtr.Zero);   // returns when closed; runs nothing
        t.Join();
        DestroyMenu(menu); Marshal.Release(pcm); Marshal.FreeCoTaskMem(pidl); owner.Close();
    }
}
'@
[Shot]::SetProcessDPIAware() | Out-Null

$root  = Split-Path $PSScriptRoot
$img   = Join-Path $PSScriptRoot 'img'
$setup = Get-ChildItem "$root\bin\installer\FileLocker-Setup-*.exe" | Sort-Object LastWriteTime | Select-Object -Last 1
$app   = "$env:LOCALAPPDATA\Programs\File Locker\FileLocker.exe"
$downloads = (New-Object -ComObject Shell.Application).NameSpace('shell:Downloads').Self.Path
$demo  = Join-Path $downloads 'File Locker Demo'
New-Item -ItemType Directory -Force $img | Out-Null
if (Test-Path -LiteralPath $demo) { throw "$demo already exists; remove it first." }

$A = [System.Windows.Automation.AutomationElement]
$T = [System.Windows.Automation.ControlType]
$All = [System.Windows.Automation.Condition]::TrueCondition
$None = [System.Drawing.Rectangle]::Empty
function Cond($prop, $val) { New-Object System.Windows.Automation.PropertyCondition($prop, $val) }
function Wait-For([scriptblock]$get, [string]$what, [int]$tries = 80) {
    for ($i = 0; $i -lt $tries; $i++) { $r = & $get; if ($r) { Start-Sleep -Milliseconds 700; return $r }; Start-Sleep -Milliseconds 250 }
    throw "$what not found"
}
function Top([scriptblock]$match) { $A::RootElement.FindAll('Children', $All) | Where-Object $match | Select-Object -First 1 }
function Hwnd($el) { [IntPtr]$el.Current.NativeWindowHandle }
function Save($el, [string]$name, $crop = $None) { [Shot]::SaveWindow((Hwnd $el), "$img\$name.png", $crop); "  saved $name.png" }
function Invoke-Button($win, [string]$name) {
    $b = $win.FindAll('Descendants', (Cond $A::ControlTypeProperty $T::Button)) | Where-Object { $_.Current.Name -eq $name } | Select-Object -First 1
    $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Fill-Lock-Dialog {
    $dlg = Wait-For { Top { $_.Current.Name -eq 'Lock with password' } } 'Lock with password'
    $edits = @($dlg.FindAll('Descendants', (Cond $A::ControlTypeProperty $T::Edit)))
    [Shot]::SetText((Hwnd $edits[0]), 'demo1234'); [Shot]::SetText((Hwnd $edits[1]), 'demo1234')
    Start-Sleep -Milliseconds 400
    $dlg
}

# ------------------------------------------------------------------ 1. installer (reinstalls the same version)
"Installer: $($setup.Name)"
$started = Get-Date
$p = Start-Process $setup.FullName -PassThru
$wiz = Wait-For { Top { $_.Current.ClassName -eq 'TWizardForm' } } 'setup wizard'
$done = @{}
for ($i = 0; $i -lt 80 -and -not $p.HasExited; $i++) {
    Start-Sleep -Milliseconds 800
    try { $texts = ($wiz.FindAll('Descendants', $All) | ForEach-Object { $_.Current.Name }) -join ' | ' } catch { continue }
    $btn = { param($n) $wiz.FindAll('Descendants', (Cond $A::ClassNameProperty 'TNewButton')) | Where-Object { $_.Current.Name -eq $n -and $_.Current.IsEnabled -and -not $_.Current.IsOffscreen } | Select-Object -First 1 }
    if ($texts -like '*Completing the File Locker Setup Wizard*' -and ($b = & $btn 'Finish')) {
        if (-not $done.finish) { Save $wiz 'install-3-finish'; $done.finish = 1 }; [Shot]::PressButton((Hwnd $b))
    }
    elseif ($texts -like '*Ready to Install*' -and ($b = & $btn 'Install')) {
        if (-not $done.ready) { Save $wiz 'install-2-ready'; $done.ready = 1 }; [Shot]::PressButton((Hwnd $b))
    }
    elseif ($texts -like '*Select Additional Tasks*' -and ($b = & $btn 'Next')) {
        if (-not $done.options) { Save $wiz 'install-1-options'; $done.options = 1 }; [Shot]::PressButton((Hwnd $b))
    }
    elseif ($b = & $btn 'Next') { [Shot]::PressButton((Hwnd $b)) }
}
if (-not $p.HasExited) { throw 'The installer did not finish; it is still open.' }
Start-Sleep 2
# "Start File Locker now" is ticked on the last page: close the app it opened
Get-Process FileLocker -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -gt $started } | ForEach-Object { $_.CloseMainWindow() | Out-Null; $_.WaitForExit(5000) | Out-Null }

# ------------------------------------------------------------------ 2. demo folder
"Demo folder: $demo"
New-Item -ItemType Directory "$demo\HR Files" | Out-Null
Set-Content "$demo\HR Files\Employees.txt" 'sample'
foreach ($f in 'Sales Report.xlsx', 'Contract.pdf', 'Notes.docx') { [IO.File]::WriteAllBytes("$demo\$f", [byte[]](1..2000 | ForEach-Object { 65 })) }

Start-Process explorer.exe "`"$demo`""
$shell = New-Object -ComObject Shell.Application
$sw = Wait-For { $shell.Windows() | Where-Object { $_.LocationName -eq 'File Locker Demo' } | Select-Object -First 1 } 'Explorer window'
Start-Sleep 2
$ex = $A::FromHandle([IntPtr]$sw.HWND)
$items = Wait-For { $ex.FindFirst('Descendants', (Cond $A::NameProperty 'Items View')) } 'file list'
function Items-Crop { $r = $items.Current.BoundingRectangle; New-Object System.Drawing.Rectangle([int]$r.X, [int]$r.Y, [int][Math]::Min($r.Width, 900), [int][Math]::Min($r.Height, 260)) }

Save $ex 'use-1-before' (Items-Crop)
$w = [Shot]::WindowRect([IntPtr]$sw.HWND)
[Shot]::SaveContextMenu("$demo\Sales Report.xlsx", $w.X + 200, $w.Y + 200, "$img\use-2-menu.png"); '  saved use-2-menu.png'

# lock the file the way "Lock with File Locker" does
$pl = Start-Process $app -ArgumentList '--lock', "`"$demo\Sales Report.xlsx`"" -PassThru
$dlg = Fill-Lock-Dialog
Save $dlg 'use-3-password'
Invoke-Button $dlg 'Lock'; $pl.WaitForExit(30000) | Out-Null
# and the folder, for the "after" picture
$pf = Start-Process $app -ArgumentList '--lock', "`"$demo\HR Files`"" -PassThru
$dlg = Fill-Lock-Dialog
Invoke-Button $dlg 'Lock'; $pf.WaitForExit(30000) | Out-Null

$sw.Refresh(); Start-Sleep 3
Save $ex 'use-4-locked' (Items-Crop)

# what a double-click on the locked file opens: only the password prompt (cancelled; the sample isn't a real Excel file)
$pu = Start-Process $app -ArgumentList "`"$demo\Sales Report.xlsx-locked`"" -PassThru
$dlg = Wait-For { Top { $_.Current.Name -eq 'Unlock' } } 'Unlock prompt'
Save $dlg 'use-5-unlock'
Invoke-Button $dlg 'Cancel'; $pu.WaitForExit(10000) | Out-Null

# the File Locker window
$pm = Start-Process $app -PassThru
$main = Wait-For { Top { $_.Current.ProcessId -eq $pm.Id -and $_.Current.Name -eq 'File Locker' } } 'File Locker window'
Save $main 'use-6-app'
$pm.CloseMainWindow() | Out-Null; $pm.WaitForExit(5000) | Out-Null

# ------------------------------------------------------------------ cleanup
if (@($shell.Windows() | Where-Object { $_.HWND -eq $sw.HWND }).Count -eq 1) { $sw.Quit() }
Start-Sleep 1
Remove-Item -LiteralPath $demo -Recurse -Force
$list = "$env:APPDATA\FileLocker\items.json"
if (Test-Path $list) {
    $kept = @(Get-Content $list -Raw | ConvertFrom-Json | Where-Object { $_.Path -notlike "$demo\*" })
    ConvertTo-Json -InputObject $kept -Depth 3 | Set-Content $list -Encoding UTF8
}
"Done. Demo folder removed."
