using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FileLocker;

/// <summary>
/// Locks a file or folder into a locked file in the same folder ("a.xlsx-locked", see FileTypes) and back.
///
/// Key:    PBKDF2-SHA256 (600,000 rounds) from the password and a random salt.
/// Cipher: AES-256-GCM in 1 MiB chunks. Every chunk is authenticated together with the
///         header, its index and an end marker, so a wrong password, a changed byte, reordered
///         or missing chunks are all detected. Nothing is ever decrypted silently wrong.
///
/// File layout:
///   header  "FLK2" | version (1) | kind 'F'/'D' | item id (16) | rounds (u32) | salt (16) | nonce (12)
///   records flag (1: 1 = last) | length (u32) | ciphertext + tag
///   record 0 = JSON metadata (original name), then the data, then an empty last record.
/// Folders are zipped first.
/// </summary>
public static class Locker
{
    public const string Ext = ".locked";
    public const int MinPasswordLength = 6;

    const int Chunk = 1 << 20;
    const int TagSize = 16;
    const int HeaderSize = 4 + 1 + 1 + 16 + 4 + 16 + 12;
    const int Rounds = 600_000;
    static readonly byte[] Magic = "FLK2"u8.ToArray();

    public sealed record Header(char Kind, Guid ItemId, int Rounds, byte[] Salt, byte[] Nonce, byte[] Raw)
    {
        public bool IsFolder => Kind == 'D';
    }

    sealed record Meta(string Name, DateTime LockedUtc);

    public sealed record LockResult(string LockedPath, Guid ItemId, byte[] Key, string? Warning);

    // ------------------------------------------------------------------ public API

    /// <summary>A file named like a locked item ("a.locked", "a.xlsx-locked", "X.folder-locked").</summary>
    public static bool IsLockedPath(string path) => FileTypes.LooksLocked(path) && File.Exists(path);

    public static Header ReadHeader(string path)
    {
        using var fs = File.OpenRead(path);
        return ReadHeader(fs);
    }

    public static byte[] DeriveKey(string password, Header h) => DeriveKey(password, h.Salt, h.Rounds);

    /// <summary>Returns the original name if the key is right, null if it is wrong.</summary>
    public static string? CheckKey(string lockedPath, byte[] key)
    {
        using var fs = File.OpenRead(lockedPath);
        var h = ReadHeader(fs);
        using var aes = new AesGcm(key, TagSize);
        return TryReadMeta(fs, aes, h)?.Name;
    }

    public static LockResult Lock(string source, string password, IProgress<double>? progress = null)
    {
        if (password.Length < MinPasswordLength)
            throw new ArgumentException($"The password must be at least {MinPasswordLength} characters.");

        source = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
        bool isDir = Directory.Exists(source);
        if (!isDir && !File.Exists(source)) throw new FileNotFoundException($"\"{source}\" was not found.");
        if (!isDir && FileTypes.LooksLocked(source))
            throw new InvalidOperationException($"\"{Path.GetFileName(source)}\" is already locked.");
        if (isDir) SafetyCheckFolder(source);

        // Same folder, same name plus a lock suffix: "a.xlsx" → "a.xlsx-locked" (see FileTypes).
        string target = FileTypes.LockedPathFor(source, isDir);
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException($"\"{Path.GetFileName(target)}\" already exists here.");

        string? tmpZip = null;
        string part = target + ".part";
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var id = Guid.NewGuid();
        var key = DeriveKey(password, salt, Rounds);
        try
        {
            string input = source;
            if (isDir)
            {
                progress?.Report(-1); // zipping: no percentage
                tmpZip = Path.Combine(Path.GetTempPath(), $"filelocker-{Guid.NewGuid():N}.zip");
                ZipFile.CreateFromDirectory(source, tmpZip, CompressionLevel.Fastest, includeBaseDirectory: false);
                input = tmpZip;
            }

            var header = BuildHeader(isDir ? 'D' : 'F', id, Rounds, salt, nonce);
            using (var inp = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var outp = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var aes = new AesGcm(key, TagSize))
            {
                File.SetAttributes(part, FileAttributes.Hidden);
                outp.Write(header);
                var meta = JsonSerializer.SerializeToUtf8Bytes(new Meta(Path.GetFileName(source), DateTime.UtcNow));
                var ct = new byte[Chunk + TagSize];
                WriteRecord(outp, aes, header, nonce, 0, false, meta, ct);

                var buf = new byte[Chunk];
                long index = 1, done = 0, total = Math.Max(1, inp.Length);
                int n;
                while ((n = ReadFull(inp, buf)) > 0)
                {
                    WriteRecord(outp, aes, header, nonce, index++, false, buf.AsSpan(0, n), ct);
                    done += n;
                    progress?.Report(0.5 * done / total);
                }
                WriteRecord(outp, aes, header, nonce, index, true, ReadOnlySpan<byte>.Empty, ct);
                outp.Flush(true);
            }

            // Read the whole locked file back before the original is removed.
            Decrypt(part, key, null, p => progress?.Report(0.5 + 0.5 * p));
            File.SetAttributes(part, FileAttributes.Normal);
            File.Move(part, target);
        }
        catch
        {
            TryDelete(part);
            throw;
        }
        finally
        {
            if (tmpZip != null) TryDelete(tmpZip);
        }

        string? warning = null;
        try
        {
            if (isDir) DeleteFolder(source);
            else { File.SetAttributes(source, FileAttributes.Normal); File.Delete(source); }
        }
        catch (Exception e)
        {
            warning = $"Locked, but the original could not be fully removed ({e.Message}). Delete it yourself.";
        }
        return new LockResult(target, id, key, warning);
    }

    /// <summary>Restores the original next to the .locked file and deletes the .locked file.</summary>
    public static string Unlock(string lockedPath, byte[] key, IProgress<double>? progress = null)
    {
        var h = ReadHeader(lockedPath);
        string name = CheckKey(lockedPath, key) ?? throw new WrongPasswordException();
        name = SafeName(name);
        string dir = Path.GetDirectoryName(Path.GetFullPath(lockedPath))!;
        string dest = Path.Combine(dir, name);
        if (File.Exists(dest) || Directory.Exists(dest))
            throw new IOException($"\"{name}\" already exists in this folder. Rename or move it first.");

        string part = Path.Combine(dir, $".{name}.{Guid.NewGuid():N}.part");
        string? extractTo = null;
        try
        {
            using (var outp = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                File.SetAttributes(part, FileAttributes.Hidden);
                Decrypt(lockedPath, key, outp, p => progress?.Report(h.IsFolder ? 0.8 * p : p));
            }
            if (h.IsFolder)
            {
                progress?.Report(-1);
                extractTo = part + ".dir";
                Directory.CreateDirectory(extractTo);          // an empty folder's zip has no entries to create it
                ZipFile.ExtractToDirectory(part, extractTo);   // refuses entries that escape the folder
                Directory.Move(extractTo, dest);
                extractTo = null;
                File.Delete(part);
            }
            else
            {
                File.SetAttributes(part, FileAttributes.Normal);
                File.Move(part, dest);
            }
        }
        catch
        {
            TryDelete(part);
            if (extractTo != null && Directory.Exists(extractTo)) DeleteFolder(extractTo);
            throw;
        }
        File.Delete(lockedPath);
        return dest;
    }

    // ------------------------------------------------------------------ format

    static byte[] BuildHeader(char kind, Guid id, int rounds, byte[] salt, byte[] nonce)
    {
        var h = new byte[HeaderSize];
        Magic.CopyTo(h, 0);
        h[4] = 1;
        h[5] = (byte)kind;
        id.ToByteArray().CopyTo(h, 6);
        BinaryPrimitives.WriteInt32BigEndian(h.AsSpan(22), rounds);
        salt.CopyTo(h, 26);
        nonce.CopyTo(h, 42);
        return h;
    }

    static Header ReadHeader(Stream s)
    {
        var raw = new byte[HeaderSize];
        if (ReadFull(s, raw) != HeaderSize) throw new InvalidDataException("This is not a File Locker file.");
        if (raw.AsSpan(0, 4).SequenceEqual("FLK1"u8))
            throw new InvalidDataException("This file was locked with the old web version of File Locker. Unlock it there.");
        if (!raw.AsSpan(0, 4).SequenceEqual(Magic) || raw[4] != 1 || (raw[5] != 'F' && raw[5] != 'D'))
            throw new InvalidDataException("This is not a File Locker file, or it was made by a newer version.");
        int rounds = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(22));
        if (rounds < 10_000 || rounds > 10_000_000) throw new InvalidDataException("The locked file is damaged.");
        return new Header((char)raw[5], new Guid(raw.AsSpan(6, 16)), rounds, raw[26..42], raw[42..54], raw);
    }

    static void WriteRecord(Stream s, AesGcm aes, byte[] header, byte[] baseNonce, long index, bool last,
                            ReadOnlySpan<byte> plain, byte[] ct)
    {
        Span<byte> nonce = stackalloc byte[12];
        MakeNonce(baseNonce, index, nonce);
        var c = ct.AsSpan(0, plain.Length + TagSize);
        aes.Encrypt(nonce, plain, c[..plain.Length], c[plain.Length..], Aad(header, index, last));
        Span<byte> rh = stackalloc byte[5];
        rh[0] = last ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32BigEndian(rh[1..], c.Length);
        s.Write(rh);
        s.Write(c);
    }

    /// <summary>Reads the next record; null at end of file. Throws if the record is damaged.</summary>
    static byte[]? ReadRecord(Stream s, AesGcm aes, Header h, long index, out bool last)
    {
        last = false;
        Span<byte> rh = stackalloc byte[5];
        int got = ReadFull(s, rh);
        if (got == 0) return null;
        if (got != 5) throw new InvalidDataException("The locked file is incomplete or damaged.");
        last = rh[0] == 1;
        int len = BinaryPrimitives.ReadInt32BigEndian(rh[1..]);
        if (rh[0] > 1 || len < TagSize || len > Chunk + TagSize)
            throw new InvalidDataException("The locked file is damaged.");
        var c = new byte[len];
        if (ReadFull(s, c) != len) throw new InvalidDataException("The locked file is incomplete or damaged.");
        var plain = new byte[len - TagSize];
        Span<byte> nonce = stackalloc byte[12];
        MakeNonce(h.Nonce, index, nonce);
        aes.Decrypt(nonce, c.AsSpan(0, plain.Length), c.AsSpan(plain.Length), plain, Aad(h.Raw, index, last));
        return plain;
    }

    static Meta? TryReadMeta(Stream s, AesGcm aes, Header h)
    {
        try
        {
            var m = ReadRecord(s, aes, h, 0, out bool last);
            if (m == null || last) throw new InvalidDataException("The locked file is damaged.");
            return JsonSerializer.Deserialize<Meta>(m) ?? throw new InvalidDataException("The locked file is damaged.");
        }
        catch (AuthenticationTagMismatchException)
        {
            return null; // wrong key
        }
    }

    /// <summary>Decrypts everything (to <paramref name="output"/>, or nowhere just to verify).</summary>
    static void Decrypt(string lockedPath, byte[] key, Stream? output, Action<double>? progress)
    {
        using var fs = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var h = ReadHeader(fs);
        using var aes = new AesGcm(key, TagSize);
        if (TryReadMeta(fs, aes, h) == null) throw new WrongPasswordException();
        long total = Math.Max(1, fs.Length);
        try
        {
            for (long i = 1; ; i++)
            {
                var data = ReadRecord(fs, aes, h, i, out bool last)
                           ?? throw new InvalidDataException("The locked file is incomplete or damaged.");
                output?.Write(data);
                progress?.Invoke((double)fs.Position / total);
                if (last) break;
            }
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new InvalidDataException("The locked file is damaged.");
        }
        if (fs.Position != fs.Length) throw new InvalidDataException("The locked file is damaged.");
        output?.Flush();
    }

    static byte[] Aad(byte[] header, long index, bool last)
    {
        var a = new byte[header.Length + 9];
        header.CopyTo(a, 0);
        BinaryPrimitives.WriteInt64BigEndian(a.AsSpan(header.Length), index);
        a[^1] = last ? (byte)1 : (byte)0;
        return a;
    }

    static void MakeNonce(byte[] baseNonce, long index, Span<byte> nonce)
    {
        baseNonce.CopyTo(nonce);
        Span<byte> ctr = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(ctr, index);
        for (int i = 0; i < 8; i++) nonce[4 + i] ^= ctr[i];
    }

    static byte[] DeriveKey(string password, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, rounds, HashAlgorithmName.SHA256, 32);

    // ------------------------------------------------------------------ helpers

    /// <summary>Refuses drive roots and Windows/system/profile folders, which must never be moved into a locked file.</summary>
    static void SafetyCheckFolder(string dir)
    {
        string full = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        if (Path.GetPathRoot(full)?.Equals(full, StringComparison.OrdinalIgnoreCase) == true)
            throw new InvalidOperationException("A whole drive cannot be locked. Lock a folder inside it.");

        var protectedFolders = new[]
        {
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos,
        }.Select(Environment.GetFolderPath).Where(p => p.Length > 0)
         .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"))
         .Append(AppContext.BaseDirectory);

        foreach (var p in protectedFolders)
        {
            string pf = Path.GetFullPath(p).TrimEnd('\\') + "\\";
            if (pf.StartsWith(full, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"\"{dir}\" is a Windows or system folder (or contains one) and cannot be locked. Lock a folder inside it instead.");
        }
    }

    static string SafeName(string name)
    {
        name = Path.GetFileName(name.Replace('/', '\\'));
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c.ToString(), "");
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "unlocked" : name;
    }

    static int ReadFull(Stream s, Span<byte> buf)
    {
        int total = 0;
        while (total < buf.Length)
        {
            int n = s.Read(buf[total..]);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    static void DeleteFolder(string dir)
    {
        foreach (var f in Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, File.GetAttributes(f) & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
        Directory.Delete(dir, true);
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); } } catch { }
    }
}

public sealed class WrongPasswordException : Exception
{
    public WrongPasswordException() : base("Wrong password.") { }
}
