// Xbox 360 disc images: the launcher's "ISO file..." extraction. Reads the disc's XDVDFS file system
// (the "XISO" format) from a full disc image (redump: the game partition at an XGD2, XGD3 or XGD1
// offset) or a trimmed one (the game partition only), and copies the files out.
//
// XDVDFS: 2048-byte sectors. The volume descriptor at partition + 0x10000 starts with
// "MICROSOFT*XBOX*MEDIA", then u32 root directory sector and u32 its size (little-endian). A directory
// is a binary tree of entries: u16 left and u16 right child (offsets in 4-byte units from the table's
// start, 0 = none), u32 first sector, u32 size, u8 attributes (0x10 = directory), u8 name length, name.
// 0xFFFF fills the rest of a sector.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Fifa10Launcher {

class XboxIso : IDisposable {
    public class Entry {
        public string Path;   // relative, '\'-separated
        public long Sector, Size;
    }

    const int SectorSize = 2048;
    // XISO (trimmed), XGD2 (most Xbox 360 games, FIFA 10 among them), XGD3, XGD1
    static readonly long[] PartitionOffsets = { 0, 0xFD90000, 0x2080000, 0x18300000 };
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("MICROSOFT*XBOX*MEDIA");
    static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

    FileStream fs;
    long partition, rootSector, rootSize;

    XboxIso() { }

    // The image's file system, or null if the file isn't an Xbox disc image.
    public static XboxIso Open(string path) {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try {
            foreach (long offset in PartitionOffsets) {
                if (offset + 0x10000 + 0x20 > fs.Length) continue;
                byte[] d = ReadAt(fs, offset + 0x10000, 0x20);
                if (!d.Take(Magic.Length).SequenceEqual(Magic)) continue;
                var iso = new XboxIso { fs = fs, partition = offset, rootSector = LE32(d, 0x14), rootSize = LE32(d, 0x18) };
                return iso;
            }
        } catch {
            fs.Dispose();
            throw;
        }
        fs.Dispose();
        return null;
    }

    public void Dispose() { if (fs != null) { fs.Dispose(); fs = null; } }

    // Every file on the disc.
    public List<Entry> Files() {
        var list = new List<Entry>();
        ReadDirectory(rootSector, rootSize, "", list, 0);
        return list;
    }

    void ReadDirectory(long sector, long size, string prefix, List<Entry> list, int depth) {
        if (size <= 0 || depth > 32) return;
        long bytes = (size + SectorSize - 1) / SectorSize * SectorSize;
        if (bytes > 64L << 20) throw new InvalidDataException("A directory on the disc is damaged.");
        byte[] t = ReadAt(fs, partition + sector * SectorSize, (int)bytes);
        var seen = new HashSet<int>();
        var pending = new Stack<int>();
        pending.Push(0);
        while (pending.Count > 0) {
            int o = pending.Pop() * 4;
            if (o + 14 > t.Length || !seen.Add(o)) continue;
            int left = LE16(t, o), right = LE16(t, o + 2);
            if (left == 0xFFFF) continue;   // (an empty directory, or sector padding)
            long first = LE32(t, o + 4), length = LE32(t, o + 8);
            int attributes = t[o + 12], nameLength = t[o + 13];
            if (left != 0) pending.Push(left);
            if (right != 0) pending.Push(right);
            if (nameLength == 0 || o + 14 + nameLength > t.Length) continue;
            string name = Latin1.GetString(t, o + 14, nameLength);
            // (no path tricks from a damaged or hostile image: plain names only)
            if (name == "." || name == ".." || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) continue;
            if ((attributes & 0x10) != 0) ReadDirectory(first, length, prefix + name + "\\", list, depth + 1);
            else list.Add(new Entry { Path = prefix + name, Sector = first, Size = length });
        }
    }

    // A whole (small) file.
    public byte[] ReadFile(Entry e) {
        if (e.Size > 256L << 20) throw new InvalidOperationException("too large to read at once");
        return ReadAt(fs, partition + e.Sector * SectorSize, (int)e.Size);
    }

    public static string Sha1(byte[] data) {
        using (var sha = SHA1.Create())
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    // Copies a file to `target`; progress(bytes) after each block. False if cancelled.
    public bool CopyFile(Entry e, Stream target, Action<long> progress, Func<bool> cancelled) {
        long at = partition + e.Sector * SectorSize, left = e.Size;
        if (at + left > fs.Length) throw new EndOfStreamException("The disc image is incomplete (" + e.Path + " is cut off).");
        var buffer = new byte[4 << 20];
        fs.Seek(at, SeekOrigin.Begin);
        while (left > 0) {
            if (cancelled()) return false;
            int n = fs.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (n <= 0) throw new EndOfStreamException("The disc image ended early.");
            target.Write(buffer, 0, n);
            left -= n;
            progress(n);
        }
        return true;
    }

    static byte[] ReadAt(FileStream fs, long offset, int count) {
        var b = new byte[count];
        fs.Seek(offset, SeekOrigin.Begin);
        int got = 0;
        while (got < count) {
            int n = fs.Read(b, got, count - got);
            if (n <= 0) throw new EndOfStreamException("The disc image ended early.");
            got += n;
        }
        return b;
    }
    static int LE16(byte[] b, int o) { return b[o] | b[o + 1] << 8; }
    static long LE32(byte[] b, int o) { return (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24); }
}

}  // namespace Fifa10Launcher
