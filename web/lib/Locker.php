<?php
/**
 * Locker — password-locks files and folders inside a vault directory.
 *
 * A locked item becomes "<name>.locked". Folders are zipped first.
 * Key:    Argon2id (libsodium crypto_pwhash) from the password + a random salt.
 * Cipher: XChaCha20-Poly1305 secretstream, 64 KiB chunks (authenticated, so a
 *         wrong password or a tampered file is detected, never silently decrypted).
 *
 * File layout:
 *   "FLK1" | type (F|D) | opslimit (u32) | memlimit (u32) | salt (16) | stream header (24)
 *   then chunks: length (u32) | ciphertext
 *   chunk 1 = JSON metadata {name, type}, data chunks, final empty chunk with TAG_FINAL.
 */
final class Locker
{
    const MAGIC = 'FLK1';
    const EXT = '.locked';
    const CHUNK = 65536;
    const MIN_PASSWORD = 6;

    private $root;

    public function __construct($root)
    {
        if (!is_dir($root) && !mkdir($root, 0700, true)) {
            throw new RuntimeException('Cannot create vault folder.');
        }
        $this->root = rtrim(str_replace('\\', '/', realpath($root)), '/');
    }

    public function root()
    {
        return $this->root;
    }

    /** Turn a vault-relative path into an absolute one; refuses anything outside the vault. */
    public function resolve($rel, $mustExist = true)
    {
        $parts = [];
        foreach (explode('/', str_replace('\\', '/', (string) $rel)) as $p) {
            if ($p === '' || $p === '.') {
                continue;
            }
            if ($p === '..') {
                throw new RuntimeException('Invalid path.');
            }
            $parts[] = $p;
        }
        $abs = $this->root . ($parts ? '/' . implode('/', $parts) : '');
        if ($mustExist) {
            $real = realpath($abs);
            if ($real === false) {
                throw new RuntimeException('Item not found.');
            }
            $real = str_replace('\\', '/', $real);
            if ($real !== $this->root && strpos($real, $this->root . '/') !== 0) {
                throw new RuntimeException('Invalid path.');
            }
        }
        return $abs;
    }

    public static function cleanName($name)
    {
        $name = basename(str_replace('\\', '/', (string) $name));
        $name = preg_replace('/[\x00-\x1F<>:"\/\\\\|?*]/', '', $name);
        $name = trim($name, " .");
        if ($name === '') {
            throw new RuntimeException('Invalid name.');
        }
        return $name;
    }

    /** List a folder: [name, kind, size, mtime]; kind = folder|file|locked-file|locked-folder */
    public function listDir($abs)
    {
        $items = [];
        foreach (scandir($abs) as $n) {
            if ($n === '.' || $n === '..' || $n[0] === '.' || substr($n, -5) === '.part') {
                continue;
            }
            $p = $abs . '/' . $n;
            if (is_dir($p)) {
                $kind = 'folder';
            } elseif (self::isLocked($p)) {
                $kind = $this->lockedType($p) === 'D' ? 'locked-folder' : 'locked-file';
            } else {
                $kind = 'file';
            }
            $items[] = ['name' => $n, 'kind' => $kind, 'size' => is_file($p) ? filesize($p) : null, 'mtime' => filemtime($p)];
        }
        usort($items, function ($a, $b) {
            $da = $a['kind'] === 'folder' ? 0 : 1;
            $db = $b['kind'] === 'folder' ? 0 : 1;
            return $da <=> $db ?: strcasecmp($a['name'], $b['name']);
        });
        return $items;
    }

    public static function isLocked($path)
    {
        return is_file($path) && substr($path, -strlen(self::EXT)) === self::EXT;
    }

    public function lockedType($path)
    {
        $h = @file_get_contents($path, false, null, 0, 5);
        return ($h !== false && strlen($h) === 5 && substr($h, 0, 4) === self::MAGIC) ? $h[4] : null;
    }

    // ------------------------------------------------------------------ lock

    public function lock($abs, $password)
    {
        $this->checkPassword($password);
        if (self::isLocked($abs)) {
            throw new RuntimeException('Already locked.');
        }
        $target = $abs . self::EXT;
        if (file_exists($target)) {
            throw new RuntimeException('"' . basename($target) . '" already exists.');
        }

        $isDir = is_dir($abs);
        $source = $abs;
        $tmpZip = null;
        if ($isDir) {
            $tmpZip = $this->zipDir($abs);
            $source = $tmpZip;
        }

        $part = $target . '.part';
        try {
            $this->encryptFile($source, $part, $password, $isDir ? 'D' : 'F', basename($abs));
            if (!rename($part, $target)) {
                throw new RuntimeException('Could not write the locked file.');
            }
        } catch (Throwable $e) {
            @unlink($part);
            throw $e;
        } finally {
            if ($tmpZip) {
                @unlink($tmpZip);
            }
        }

        // Only remove the original after the locked copy is fully written.
        $isDir ? self::rrmdir($abs) : unlink($abs);
        return basename($target);
    }

    private function encryptFile($src, $dst, $password, $type, $name)
    {
        $salt = random_bytes(SODIUM_CRYPTO_PWHASH_SALTBYTES);
        $ops = SODIUM_CRYPTO_PWHASH_OPSLIMIT_INTERACTIVE;
        $mem = SODIUM_CRYPTO_PWHASH_MEMLIMIT_INTERACTIVE;
        $key = $this->deriveKey($password, $salt, $ops, $mem);
        list($state, $header) = sodium_crypto_secretstream_xchacha20poly1305_init_push($key);
        sodium_memzero($key);

        $in = fopen($src, 'rb');
        $out = fopen($dst, 'wb');
        if (!$in || !$out) {
            throw new RuntimeException('Cannot open files for encryption.');
        }
        try {
            fwrite($out, self::MAGIC . $type . pack('NN', $ops, $mem) . $salt . $header);
            $meta = json_encode(['name' => $name, 'type' => $type]);
            $this->writeChunk($out, sodium_crypto_secretstream_xchacha20poly1305_push($state, $meta));
            while (!feof($in)) {
                $buf = fread($in, self::CHUNK);
                if ($buf === false) {
                    throw new RuntimeException('Read error.');
                }
                if ($buf !== '') {
                    $this->writeChunk($out, sodium_crypto_secretstream_xchacha20poly1305_push($state, $buf));
                }
            }
            $this->writeChunk($out, sodium_crypto_secretstream_xchacha20poly1305_push(
                $state, '', '', SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_TAG_FINAL
            ));
        } finally {
            fclose($in);
            fclose($out);
        }
    }

    // ---------------------------------------------------------------- unlock

    /** Decrypts and restores the original file/folder, then removes the .locked file. */
    public function unlock($abs, $password)
    {
        if (!self::isLocked($abs)) {
            throw new RuntimeException('Not a locked item.');
        }
        $part = $abs . '.part';
        $dest = null;
        try {
            $meta = $this->decryptToFile($abs, $part, $password);
            $dest = dirname($abs) . '/' . self::cleanName($meta['name']);
            if (file_exists($dest)) {
                throw new RuntimeException('"' . basename($dest) . '" already exists here. Rename or move it first.');
            }
            if ($meta['type'] === 'D') {
                $this->unzipTo($part, $dest);
                unlink($part);
            } elseif (!rename($part, $dest)) {
                throw new RuntimeException('Could not restore the file.');
            }
        } catch (Throwable $e) {
            @unlink($part);
            throw $e;
        }
        unlink($abs);
        return basename($dest);
    }

    /** Decrypts to a temp file without unlocking. Returns [tmpPath, downloadName]. */
    public function decryptForDownload($abs, $password)
    {
        if (!self::isLocked($abs)) {
            throw new RuntimeException('Not a locked item.');
        }
        $tmp = tempnam(sys_get_temp_dir(), 'flk');
        try {
            $meta = $this->decryptToFile($abs, $tmp, $password);
        } catch (Throwable $e) {
            @unlink($tmp);
            throw $e;
        }
        $name = self::cleanName($meta['name']);
        return [$tmp, $meta['type'] === 'D' ? $name . '.zip' : $name];
    }

    private function decryptToFile($src, $dst, $password)
    {
        $in = fopen($src, 'rb');
        if (!$in) {
            throw new RuntimeException('Cannot open locked file.');
        }
        $out = null;
        try {
            $head = fread($in, 4 + 1 + 8 + SODIUM_CRYPTO_PWHASH_SALTBYTES + SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_HEADERBYTES);
            if (strlen($head) < 53 || substr($head, 0, 4) !== self::MAGIC) {
                throw new RuntimeException('Not a valid locked file.');
            }
            $lim = unpack('Nops/Nmem', substr($head, 5, 8));
            $salt = substr($head, 13, SODIUM_CRYPTO_PWHASH_SALTBYTES);
            $header = substr($head, 13 + SODIUM_CRYPTO_PWHASH_SALTBYTES);

            $key = $this->deriveKey($password, $salt, $lim['ops'], $lim['mem']);
            $state = sodium_crypto_secretstream_xchacha20poly1305_init_pull($header, $key);
            sodium_memzero($key);

            $res = sodium_crypto_secretstream_xchacha20poly1305_pull($state, $this->readChunk($in));
            if ($res === false) {
                throw new RuntimeException('Wrong password.');
            }
            $meta = json_decode($res[0], true);
            if (!is_array($meta) || !isset($meta['name'], $meta['type'])) {
                throw new RuntimeException('Locked file is damaged.');
            }

            $out = fopen($dst, 'wb');
            $final = false;
            while (!$final) {
                $chunk = $this->readChunk($in);
                if ($chunk === null) {
                    throw new RuntimeException('Locked file is incomplete or damaged.');
                }
                $res = sodium_crypto_secretstream_xchacha20poly1305_pull($state, $chunk);
                if ($res === false) {
                    throw new RuntimeException('Locked file is damaged.');
                }
                fwrite($out, $res[0]);
                $final = $res[1] === SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_TAG_FINAL;
            }
            return $meta;
        } finally {
            fclose($in);
            if ($out) {
                fclose($out);
            }
        }
    }

    // --------------------------------------------------------------- helpers

    private function checkPassword($password)
    {
        if (strlen((string) $password) < self::MIN_PASSWORD) {
            throw new RuntimeException('Password must be at least ' . self::MIN_PASSWORD . ' characters.');
        }
    }

    private function deriveKey($password, $salt, $ops, $mem)
    {
        return sodium_crypto_pwhash(
            SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_KEYBYTES,
            (string) $password, $salt, $ops, $mem, SODIUM_CRYPTO_PWHASH_ALG_ARGON2ID13
        );
    }

    private function writeChunk($fh, $data)
    {
        fwrite($fh, pack('N', strlen($data)) . $data);
    }

    private function readChunk($fh)
    {
        $len = fread($fh, 4);
        if ($len === false || strlen($len) < 4) {
            return null;
        }
        $n = unpack('N', $len)[1];
        if ($n > self::CHUNK + 1024) {
            return null;
        }
        $data = $n ? fread($fh, $n) : '';
        return strlen($data) === $n ? $data : null;
    }

    private function zipDir($dir)
    {
        $tmp = tempnam(sys_get_temp_dir(), 'flz');
        $zip = new ZipArchive();
        if ($zip->open($tmp, ZipArchive::OVERWRITE) !== true) {
            throw new RuntimeException('Cannot create zip.');
        }
        $base = strlen(str_replace('\\', '/', realpath($dir))) + 1;
        $it = new RecursiveIteratorIterator(
            new RecursiveDirectoryIterator($dir, FilesystemIterator::SKIP_DOTS),
            RecursiveIteratorIterator::SELF_FIRST
        );
        foreach ($it as $f) {
            $rel = substr(str_replace('\\', '/', $f->getRealPath()), $base);
            $f->isDir() ? $zip->addEmptyDir($rel) : $zip->addFile($f->getRealPath(), $rel);
        }
        if (!$zip->close() && $zip->numFiles > 0) {
            throw new RuntimeException('Cannot write zip.');
        }
        if (!file_exists($tmp)) {
            touch($tmp); // empty folder: libzip writes no file
        }
        return $tmp;
    }

    private function unzipTo($zipPath, $dest)
    {
        if (!mkdir($dest, 0700, true)) {
            throw new RuntimeException('Cannot create folder.');
        }
        if (filesize($zipPath) === 0) {
            return; // was an empty folder
        }
        $zip = new ZipArchive();
        if ($zip->open($zipPath) !== true || !$zip->extractTo($dest)) {
            self::rrmdir($dest);
            throw new RuntimeException('Cannot extract folder.');
        }
        $zip->close();
    }

    public static function rrmdir($dir)
    {
        $it = new RecursiveIteratorIterator(
            new RecursiveDirectoryIterator($dir, FilesystemIterator::SKIP_DOTS),
            RecursiveIteratorIterator::CHILD_FIRST
        );
        foreach ($it as $f) {
            $f->isDir() ? rmdir($f->getPathname()) : unlink($f->getPathname());
        }
        rmdir($dir);
    }
}
