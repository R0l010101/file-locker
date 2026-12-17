<?php
/**
 * File Locker — a mini system to put a password on files and folders.
 * Everything lives in ./vault. Lock = encrypt with a password; Unlock = decrypt back.
 */
declare(strict_types=1);
session_start();
set_time_limit(0);
require __DIR__ . '/lib/Locker.php';

// The installed app keeps the vault in Documents (set by launch.ps1); the XAMPP copy uses ./vault.
$locker = new Locker(getenv('FILELOCKER_VAULT') ?: __DIR__ . '/vault');

if (empty($_SESSION['csrf'])) {
    $_SESSION['csrf'] = bin2hex(random_bytes(16));
}

function h($s): string { return htmlspecialchars((string) $s, ENT_QUOTES, 'UTF-8'); }
function flash(string $type, string $msg): void { $_SESSION['flash'][] = [$type, $msg]; }
function back(string $dir): void { header('Location: ?dir=' . rawurlencode($dir)); exit; }
function join_rel(string $dir, string $name): string { return ltrim($dir . '/' . $name, '/'); }
function size_fmt($b): string {
    if ($b === null) return '—';
    $u = ['B', 'KB', 'MB', 'GB']; $i = 0;
    while ($b >= 1024 && $i < 3) { $b /= 1024; $i++; }
    return round($b, $i ? 1 : 0) . ' ' . $u[$i];
}

$dir = trim(str_replace('\\', '/', (string) ($_REQUEST['dir'] ?? '')), '/');

// ------------------------------------------------------------------ actions
if ($_SERVER['REQUEST_METHOD'] === 'POST') {
    $action = $_POST['action'] ?? '';
    try {
        if (!hash_equals($_SESSION['csrf'], (string) ($_POST['csrf'] ?? ''))) {
            throw new RuntimeException('Session expired. Please try again.');
        }
        $dirAbs = $locker->resolve($dir);
        if (!is_dir($dirAbs)) throw new RuntimeException('Folder not found.');

        switch ($action) {
            case 'upload':
                $f = $_FILES['file'] ?? null;
                if (!$f || $f['error'] !== UPLOAD_ERR_OK) {
                    throw new RuntimeException('Upload failed (error ' . ($f['error'] ?? '?') . '). Check upload_max_filesize in php.ini.');
                }
                $name = Locker::cleanName($f['name']);
                if (file_exists("$dirAbs/$name")) throw new RuntimeException("\"$name\" already exists.");
                move_uploaded_file($f['tmp_name'], "$dirAbs/$name");
                flash('ok', "Uploaded \"$name\".");
                break;

            case 'mkdir':
                $name = Locker::cleanName($_POST['name'] ?? '');
                if (file_exists("$dirAbs/$name")) throw new RuntimeException("\"$name\" already exists.");
                mkdir("$dirAbs/$name", 0700);
                flash('ok', "Folder \"$name\" created.");
                break;

            case 'lock':
                $item = $locker->resolve(join_rel($dir, Locker::cleanName($_POST['item'] ?? '')));
                if (($_POST['password'] ?? '') !== ($_POST['confirm'] ?? '')) {
                    throw new RuntimeException('Passwords do not match.');
                }
                $out = $locker->lock($item, (string) $_POST['password']);
                flash('ok', "Locked → \"$out\". Keep the password safe: it cannot be recovered.");
                break;

            case 'unlock':
                $item = $locker->resolve(join_rel($dir, Locker::cleanName($_POST['item'] ?? '')));
                $out = $locker->unlock($item, (string) ($_POST['password'] ?? ''));
                flash('ok', "Unlocked → \"$out\".");
                break;

            case 'download':
                $item = $locker->resolve(join_rel($dir, Locker::cleanName($_POST['item'] ?? '')));
                list($tmp, $name) = $locker->decryptForDownload($item, (string) ($_POST['password'] ?? ''));
                header('Content-Type: application/octet-stream');
                header('Content-Length: ' . filesize($tmp));
                header("Content-Disposition: attachment; filename*=UTF-8''" . rawurlencode($name));
                header('Cache-Control: no-store');
                readfile($tmp);
                unlink($tmp);
                exit;

            default:
                throw new RuntimeException('Unknown action.');
        }
    } catch (Throwable $e) {
        flash('err', $e->getMessage());
    }
    back($dir);
}

// --------------------------------------------------------------------- view
try {
    $dirAbs = $locker->resolve($dir);
    if (!is_dir($dirAbs)) throw new RuntimeException('Folder not found.');
    $items = $locker->listDir($dirAbs);
} catch (Throwable $e) {
    flash('err', $e->getMessage());
    if ($dir !== '') back('');
    $items = [];
}
$messages = $_SESSION['flash'] ?? [];
unset($_SESSION['flash']);
$csrf = $_SESSION['csrf'];
$icons = ['folder' => '📁', 'file' => '📄', 'locked-file' => '🔒', 'locked-folder' => '🔐'];
$crumbs = $dir === '' ? [] : explode('/', $dir);
?>
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>File Locker</title>
<style>
  :root { --bg:#f5f6f8; --card:#fff; --ink:#1d2330; --mute:#6b7280; --line:#e5e7eb; --accent:#2f5bea; --ok:#127a3a; --err:#b42318; }
  * { box-sizing: border-box; }
  body { margin:0; font:14px/1.5 system-ui, Segoe UI, sans-serif; background:var(--bg); color:var(--ink); }
  .wrap { max-width: 980px; margin: 32px auto; padding: 0 16px; }
  h1 { font-size: 22px; margin: 0 0 4px; }
  .sub { color: var(--mute); margin: 0 0 20px; }
  .card { background:var(--card); border:1px solid var(--line); border-radius:10px; padding:16px; margin-bottom:16px; }
  .crumbs a { color: var(--accent); text-decoration: none; }
  .tools { display:flex; gap:12px; flex-wrap:wrap; margin-top:12px; }
  .tools form { display:flex; gap:6px; align-items:center; }
  input[type=text], input[type=password] { padding:6px 8px; border:1px solid var(--line); border-radius:6px; font:inherit; }
  button { padding:6px 12px; border:1px solid var(--accent); background:var(--accent); color:#fff; border-radius:6px; font:inherit; cursor:pointer; }
  button.ghost { background:#fff; color:var(--accent); }
  table { width:100%; border-collapse:collapse; }
  th, td { text-align:left; padding:10px 8px; border-bottom:1px solid var(--line); vertical-align:top; }
  th { color:var(--mute); font-weight:600; font-size:12px; text-transform:uppercase; }
  td.n a { color: var(--ink); text-decoration:none; font-weight:500; }
  td.n a:hover { color: var(--accent); }
  .tag { font-size:11px; padding:1px 6px; border-radius:10px; background:#eef2ff; color:var(--accent); margin-left:6px; }
  details summary { cursor:pointer; color:var(--accent); user-select:none; }
  details form { display:flex; gap:6px; flex-wrap:wrap; margin-top:8px; }
  .msg { padding:10px 12px; border-radius:8px; margin-bottom:10px; }
  .msg.ok { background:#e8f5ee; color:var(--ok); } .msg.err { background:#fdecea; color:var(--err); }
  .empty { color:var(--mute); text-align:center; padding:28px; }
  .note { color:var(--mute); font-size:12px; }
</style>
</head>
<body>
<div class="wrap">
  <h1>🔐 File Locker</h1>
  <p class="sub">Put a password on files and folders. Locked items are encrypted (Argon2id + XChaCha20-Poly1305) and can only be opened with their password.</p>

  <?php foreach ($messages as [$t, $m]): ?>
    <div class="msg <?= h($t) ?>"><?= h($m) ?></div>
  <?php endforeach; ?>

  <div class="card">
    <div class="crumbs">
      <a href="?">vault</a>
      <?php $acc = ''; foreach ($crumbs as $c): $acc = join_rel($acc, $c); ?>
        / <a href="?dir=<?= h(rawurlencode($acc)) ?>"><?= h($c) ?></a>
      <?php endforeach; ?>
    </div>
    <div class="tools">
      <form method="post" enctype="multipart/form-data">
        <input type="hidden" name="csrf" value="<?= h($csrf) ?>">
        <input type="hidden" name="dir" value="<?= h($dir) ?>">
        <input type="hidden" name="action" value="upload">
        <input type="file" name="file" required>
        <button>Upload</button>
      </form>
      <form method="post">
        <input type="hidden" name="csrf" value="<?= h($csrf) ?>">
        <input type="hidden" name="dir" value="<?= h($dir) ?>">
        <input type="hidden" name="action" value="mkdir">
        <input type="text" name="name" placeholder="New folder name" required>
        <button class="ghost">Create folder</button>
      </form>
    </div>
  </div>

  <div class="card">
    <table>
      <thead><tr><th>Name</th><th>Size</th><th>Modified</th><th style="width:44%">Action</th></tr></thead>
      <tbody>
      <?php if ($dir !== ''): ?>
        <tr><td class="n" colspan="4"><a href="?dir=<?= h(rawurlencode(implode('/', array_slice($crumbs, 0, -1)))) ?>">⬆️ ..</a></td></tr>
      <?php endif; ?>
      <?php if (!$items): ?>
        <tr><td colspan="4" class="empty">This folder is empty. Upload a file or create a folder.</td></tr>
      <?php endif; ?>
      <?php foreach ($items as $it): $locked = strpos($it['kind'], 'locked') === 0; ?>
        <tr>
          <td class="n">
            <?= $icons[$it['kind']] ?>
            <?php if ($it['kind'] === 'folder'): ?>
              <a href="?dir=<?= h(rawurlencode(join_rel($dir, $it['name']))) ?>"><?= h($it['name']) ?></a>
            <?php else: ?>
              <?= h($it['name']) ?>
            <?php endif; ?>
            <?php if ($locked): ?><span class="tag"><?= $it['kind'] === 'locked-folder' ? 'locked folder' : 'locked file' ?></span><?php endif; ?>
          </td>
          <td><?= h(size_fmt($it['size'])) ?></td>
          <td><?= h(date('Y-m-d H:i', $it['mtime'])) ?></td>
          <td>
            <?php if ($locked): ?>
              <details>
                <summary>🔓 Unlock / open</summary>
                <form method="post">
                  <input type="hidden" name="csrf" value="<?= h($csrf) ?>">
                  <input type="hidden" name="dir" value="<?= h($dir) ?>">
                  <input type="hidden" name="item" value="<?= h($it['name']) ?>">
                  <input type="password" name="password" placeholder="Password" required autocomplete="off">
                  <button name="action" value="unlock">Unlock</button>
                  <button name="action" value="download" class="ghost" title="Download a decrypted copy; the item stays locked">Download</button>
                </form>
              </details>
            <?php else: ?>
              <details>
                <summary>🔒 Lock with password</summary>
                <form method="post">
                  <input type="hidden" name="csrf" value="<?= h($csrf) ?>">
                  <input type="hidden" name="dir" value="<?= h($dir) ?>">
                  <input type="hidden" name="item" value="<?= h($it['name']) ?>">
                  <input type="hidden" name="action" value="lock">
                  <input type="password" name="password" placeholder="Password (min <?= Locker::MIN_PASSWORD ?>)" minlength="<?= Locker::MIN_PASSWORD ?>" required autocomplete="new-password">
                  <input type="password" name="confirm" placeholder="Confirm" required autocomplete="new-password">
                  <button>Lock</button>
                </form>
              </details>
            <?php endif; ?>
          </td>
        </tr>
      <?php endforeach; ?>
      </tbody>
    </table>
  </div>
  <p class="note">Lost passwords cannot be recovered — there is no backdoor. Download gives you a decrypted copy (folders as .zip) and leaves the item locked.</p>
</div>
</body>
</html>
