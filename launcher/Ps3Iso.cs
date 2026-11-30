// PS3 disc images: the launcher's "PS3 copy" from an .iso (FIFA 10 PS3, USA or Europe). Only what the
// mod builder takes from a PS3 copy is copied out (Ps3Files): data0.big (how it recognises a copy),
// data1.big (EA's PS3 button art) and data/movies/*.vp6 (the tutorial videos).
//
// The file system is ISO 9660 with Joliet names (the supplementary volume descriptor at sector 17,
// UCS-2 big-endian names with ";1"); a file over 4 GB minus a bit comes in several extents (flag 0x80
// on all but the last). Redump-style images keep the disc's encryption: sector 0 lists the plain
// regions (u32 count, then u32 first and last sector of each, big-endian), and every sector outside
// them is AES-128-CBC with the disc key and an IV of the sector number (big-endian, last 4 bytes).
// The key is the disc's ".dkey" (32 hex digits; Redump publishes one per disc). Images decrypted
// already (PS3Dec) need none.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Fifa10Launcher {

class Ps3Iso : IDisposable {
    public class Entry {
        public string Path;                       // e.g. PS3_GAME\USRDIR\data\movies\Vpro.vp6
        public List<long[]> Extents = new List<long[]>();   // {first sector, bytes}
        public long Size { get { return Extents.Sum(x => x[1]); } }
    }

    const int SectorSize = 2048;
    FileStream fs;
    List<long[]> plain = new List<long[]>();   // {first, last} sectors stored unencrypted
    byte[] key;

    Ps3Iso() { }

    // The image, or null if the file isn't a PS3 disc image.
    public static Ps3Iso Open(string path) {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try {
            if (fs.Length < 20 * SectorSize) { fs.Dispose(); return null; }
            byte[] s1 = ReadAt(fs, SectorSize, 16);
            if (Encoding.ASCII.GetString(s1, 0, 12) != "PlayStation3") { fs.Dispose(); return null; }
            var iso = new Ps3Iso { fs = fs };
            byte[] s0 = ReadAt(fs, 0, SectorSize);
            long count = BE32(s0, 0);
            for (int i = 0; i < count && 8 + i * 8 + 8 <= SectorSize; i++)
                iso.plain.Add(new[] { BE32(s0, 8 + i * 8), BE32(s0, 12 + i * 8) });
            if (iso.plain.Count == 0) iso.plain.Add(new[] { 0L, long.MaxValue });   // (a decrypted image)
            return iso;
        } catch {
            fs.Dispose();
            throw;
        }
    }

    public void Dispose() {
        if (fs != null) { fs.Dispose(); fs = null; }
        if (ecb != null) { ecb.Dispose(); ecb = null; }
    }

    // Whether some sectors are encrypted (then a disc key is needed).
    public bool Encrypted {
        get {
            long sectors = fs.Length / SectorSize;
            return plain.Sum(r => Math.Min(r[1], sectors - 1) - r[0] + 1) < sectors;
        }
    }

    public void SetKey(byte[] k) {
        key = k;
        if (ecb != null) ecb.Dispose();
        using (var aes = new AesManaged { Mode = CipherMode.ECB, Padding = PaddingMode.None, Key = k })
            ecb = aes.CreateDecryptor();
    }
    ICryptoTransform ecb;   // (CBC by hand: one decryptor for every sector)

    // A key from a .dkey file's text (32 hex digits), or null.
    public static byte[] ParseKey(string text) {
        string hex = new string((text ?? "").Where(Uri.IsHexDigit).ToArray());
        if (hex.Length < 32) return null;
        var k = new byte[16];
        for (int i = 0; i < 16; i++) k[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return k;
    }

    // Every file (Joliet names).
    public List<Entry> Files() {
        byte[] svd = ReadAt(fs, 17 * SectorSize, SectorSize);
        if (svd[0] != 2 || Encoding.ASCII.GetString(svd, 1, 5) != "CD001")
            throw new InvalidDataException("The PS3 disc image has no Joliet file names.");
        var list = new List<Entry>();
        ReadDirectory(LE32(svd, 156 + 2), LE32(svd, 156 + 10), "", list, 0);
        return list;
    }

    void ReadDirectory(long sector, long size, string prefix, List<Entry> list, int depth) {
        if (size <= 0 || depth > 32 || size > 16L << 20) return;
        byte[] d = ReadSectors(sector, (int)((size + SectorSize - 1) / SectorSize));   // (directories are in plain regions)
        Entry pending = null;
        for (int o = 0; o < d.Length; ) {
            int len = d[o];
            if (len == 0) { o = (o / SectorSize + 1) * SectorSize; continue; }
            if (o + 33 > d.Length) break;
            long first = LE32(d, o + 2), bytes = LE32(d, o + 10);
            int flags = d[o + 25], nameLength = d[o + 32];
            if (nameLength > 1 && o + 33 + nameLength <= d.Length) {
                string name = Encoding.BigEndianUnicode.GetString(d, o + 33, nameLength);
                int semi = name.IndexOf(';');
                if (semi >= 0) name = name.Substring(0, semi);
                if (name.Length > 0 && name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 && name != "." && name != "..") {
                    if ((flags & 2) != 0) ReadDirectory(first, bytes, prefix + name + "\\", list, depth + 1);
                    else {
                        if (pending == null || pending.Path != prefix + name) {
                            pending = new Entry { Path = prefix + name };
                            list.Add(pending);
                        }
                        pending.Extents.Add(new[] { first, bytes });
                        if ((flags & 0x80) == 0) pending = null;   // (the last extent)
                    }
                }
            }
            o += len;
        }
    }

    // The file's first sector, decrypted: lets the caller check the key.
    public byte[] FirstSector(Entry e) { return ReadSectors(e.Extents[0][0], 1); }

    // Copies a file to `target`; progress(bytes) after each block. False if cancelled.
    public bool CopyFile(Entry e, Stream target, Action<long> progress, Func<bool> cancelled) {
        foreach (long[] x in e.Extents) {
            long sector = x[0], left = x[1];
            while (left > 0) {
                if (cancelled()) return false;
                int n = (int)Math.Min(left, 2048L * SectorSize);
                byte[] b = ReadSectors(sector, (n + SectorSize - 1) / SectorSize);
                target.Write(b, 0, n);
                sector += (n + SectorSize - 1) / SectorSize;
                left -= n;
                progress(n);
            }
        }
        return true;
    }

    byte[] ReadSectors(long first, int count) {
        long end = (first + count) * SectorSize;
        if (end > fs.Length) throw new EndOfStreamException("The PS3 disc image ended early.");
        byte[] b = ReadAt(fs, first * SectorSize, count * SectorSize);
        for (int i = 0; i < count; i++) {
            long s = first + i;
            if (plain.Any(r => s >= r[0] && s <= r[1])) continue;
            if (key == null) throw new InvalidOperationException("The PS3 disc image is encrypted and has no disc key.");
            Decrypt(b, i * SectorSize, s);
        }
        return b;
    }

    // AES-128-CBC: each block decrypted, then XORed with the previous ciphertext block (the IV first).
    void Decrypt(byte[] b, int at, long sector) {
        var cipher = new byte[SectorSize];
        Buffer.BlockCopy(b, at, cipher, 0, SectorSize);
        ecb.TransformBlock(cipher, 0, SectorSize, b, at);
        var iv = new byte[16];
        iv[12] = (byte)(sector >> 24); iv[13] = (byte)(sector >> 16); iv[14] = (byte)(sector >> 8); iv[15] = (byte)sector;
        for (int i = 0; i < 16; i++) b[at + i] ^= iv[i];
        for (int i = 16; i < SectorSize; i++) b[at + i] ^= cipher[i - 16];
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
    static long LE32(byte[] b, int o) { return (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24); }
    static long BE32(byte[] b, int o) { return (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]); }
}

}  // namespace Fifa10Launcher
