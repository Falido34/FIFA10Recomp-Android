// Updates from the project's GitHub releases (the launcher header's "Check for updates").
//
// An installed copy (setup wrote uninstall.dat beside it) asks GitHub for the latest release. When its
// tag ("v1.0.2") is newer than this launcher (VERSION at the repository root, via BuildInfo), the Update
// button downloads that release's FIFA10-PC-Setup.exe, checks it against the SHA-256 GitHub publishes for
// it, and copies the program files out of the zip inside it: the same files setup installs. The
// downloaded setup is never run. The running launcher can't overwrite its own exe, so it renames it to
// "FIFA 10 Launcher.exe.old" (deleted on the next start) and starts the new one. Settings, the game
// files, the PlayStation-style mod and saves are left alone.
//
// Testing: FIFA10_UPDATE_URL=<a URL that answers like GitHub's releases/latest> replaces the address;
// "FIFA 10 Launcher.exe" --update checks, downloads and installs without the window (exit code 0 =
// updated, 1 = nothing newer, 2 = failed; the reason goes to %TEMP%\fifa10_update.log).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Fifa10Launcher {

class UpdateInfo {
    public Version Version;
    public string Tag, Url, Sha256;
    public long Size;
}

static class Updater {
    const string Repo = "Chrs2324/FIFA10Recomp";
    const string AssetName = "FIFA10-PC-Setup.exe";
    const string ListFile = "uninstall.dat", UninstallExe = "Uninstall.exe";
    const string RegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FIFA10PC";

    static string LatestUrl {
        get { return Environment.GetEnvironmentVariable("FIFA10_UPDATE_URL") ?? "https://api.github.com/repos/" + Repo + "/releases/latest"; }
    }
    static string WorkDir { get { return Path.Combine(AppDir.Path, "update"); } }
    static string LauncherExe { get { return System.Windows.Forms.Application.ExecutablePath; } }

    public static Version Current { get { return Norm(new Version(BuildInfo.Version)); } }

    // (1.0 = 1.0.0 = 1.0.0.0)
    static Version Norm(Version v) { return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0)); }

    public static Version TagVersion(string tag) {
        Version v;
        return tag != null && Version.TryParse(tag.Trim().TrimStart('v', 'V'), out v) ? Norm(v) : null;
    }

    // A copy that setup installed (a build folder or an unzipped copy is left alone).
    public static bool Installed { get { return File.Exists(Path.Combine(AppDir.Path, ListFile)); } }

    // What an earlier update left behind: the old launcher exe and its download folder.
    public static void CleanUp() {
        try { if (File.Exists(LauncherExe + ".old")) File.Delete(LauncherExe + ".old"); } catch { }
        try { if (Directory.Exists(WorkDir)) Directory.Delete(WorkDir, true); } catch { }
    }

    // On start: the same, but the launcher an update replaced may still be exiting (its exe can't be
    // deleted until it has), so the old exe is retried for a few seconds in the background.
    public static void CleanUpAfterStart() {
        CleanUp();
        string old = LauncherExe + ".old";
        if (!File.Exists(old)) return;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            for (int i = 0; i < 20 && File.Exists(old); i++) {
                System.Threading.Thread.Sleep(500);
                try { File.Delete(old); } catch { }
            }
        });
    }

    static HttpWebRequest Request(string url) {
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
        var r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "FIFA10-Launcher/" + BuildInfo.Version;   // (GitHub's API refuses requests without one)
        r.Timeout = 15000;
        r.ReadWriteTimeout = 30000;
        return r;
    }

    // The latest release when it is newer than this launcher and has the setup attached, else null.
    // Throws when GitHub can't be reached.
    public static UpdateInfo Check() {
        string json;
        var req = Request(LatestUrl);
        req.Accept = "application/vnd.github+json";
        using (var resp = req.GetResponse())
        using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
        var release = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        object tagObj, assetsObj;
        release.TryGetValue("tag_name", out tagObj);
        release.TryGetValue("assets", out assetsObj);
        Version v = TagVersion(tagObj as string);
        var assets = assetsObj as ArrayList;
        if (v == null || v <= Current || assets == null) return null;
        foreach (object item in assets) {
            var a = item as Dictionary<string, object>;
            if (a == null || !string.Equals(a["name"] as string, AssetName, StringComparison.OrdinalIgnoreCase)) continue;
            object digest, url, size;
            a.TryGetValue("digest", out digest);
            a.TryGetValue("browser_download_url", out url);
            a.TryGetValue("size", out size);
            string d = digest as string;
            return new UpdateInfo {
                Version = v, Tag = (string)tagObj, Url = url as string, Size = size != null ? Convert.ToInt64(size) : 0,
                Sha256 = d != null && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? d.Substring(7).ToLowerInvariant() : null };
        }
        return null;
    }

    // Downloads the release's setup into the update folder and checks its SHA-256; progress(done, total).
    public static string Download(UpdateInfo u, Action<long, long> progress, Func<bool> cancelled) {
        if (string.IsNullOrEmpty(u.Url)) throw new Exception("the release has no download address");
        if (u.Sha256 == null) throw new Exception("GitHub didn't give a checksum for the download");
        Directory.CreateDirectory(WorkDir);
        string path = Path.Combine(WorkDir, AssetName), part = path + ".part";
        using (var sha = new SHA256CryptoServiceProvider()) {
            using (var resp = Request(u.Url).GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) {
                long total = resp.ContentLength > 0 ? resp.ContentLength : u.Size, done = 0;
                var buffer = new byte[1 << 16];
                int n;
                while ((n = src.Read(buffer, 0, buffer.Length)) > 0) {
                    if (cancelled()) throw new OperationCanceledException();
                    dst.Write(buffer, 0, n);
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    done += n;
                    progress(done, total);
                }
            }
            sha.TransformFinalBlock(new byte[0], 0, 0);
            string got = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            if (got != u.Sha256) {
                try { File.Delete(part); } catch { }
                throw new Exception("the download is damaged (its checksum doesn't match GitHub's)");
            }
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(part, path);
        return path;
    }

    // Installs the program files from the downloaded setup over this copy.
    public static void Apply(string setup, UpdateInfo u) {
        long offset, length;
        using (var fs = File.OpenRead(setup)) {
            var b = new byte[16];
            fs.Seek(-16, SeekOrigin.End);
            if (fs.Read(b, 0, 16) != 16 || Encoding.ASCII.GetString(b, 0, 8) != "F10SETUP")
                throw new Exception("the download isn't a FIFA 10 PC setup");
            offset = BitConverter.ToInt64(b, 8);
            length = fs.Length - 16 - offset;
            if (offset <= 0 || length <= 0) throw new Exception("the download isn't a FIFA 10 PC setup");
        }
        string dir = AppDir.Path, staging = Path.Combine(WorkDir, "files");
        if (Directory.Exists(staging)) Directory.Delete(staging, true);

        // 1. unpack everything first: a damaged zip stops here, before anything is replaced
        var files = new List<string>();
        using (var fs = new FileStream(setup, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
        using (var zip = new ZipArchive(new WindowStream(fs, offset, length), ZipArchiveMode.Read, false)) {
            foreach (var entry in zip.Entries) {
                if (entry.FullName.EndsWith("/")) continue;
                string rel = entry.FullName;
                int slash = rel.IndexOf('/');
                if (slash >= 0) rel = rel.Substring(slash + 1);   // ("FIFA 10 PC/...")
                rel = rel.Replace('/', '\\');
                if (rel.Length == 0 || rel.Contains(':') || rel.Split('\\').Any(p => p == ".." || p.Length == 0)) continue;
                string to = Path.Combine(staging, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                using (var src = entry.Open())
                using (var dst = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) src.CopyTo(dst);
                files.Add(rel);
            }
        }
        if (!files.Any(f => string.Equals(f, Path.GetFileName(LauncherExe), StringComparison.OrdinalIgnoreCase)))
            throw new Exception("the download has no launcher in it");

        // 2. nothing that gets replaced may be in use (the launcher itself is renamed instead)
        foreach (string rel in files) {
            string target = Path.Combine(dir, rel);
            if (!File.Exists(target) || IsLauncher(target)) continue;
            try { using (new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
            catch (IOException) { throw new Exception(rel + " is in use. Close FIFA 10 and anything else started from its folder, then try again"); }
        }

        // 3. swap them in
        foreach (string rel in files) {
            string target = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            if (IsLauncher(target) && File.Exists(target)) {
                string old = target + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(target, old);
            }
            File.Copy(Path.Combine(staging, rel), target, true);
        }

        // 4. the uninstaller (the setup program without its zip), the uninstall list, Apps & features
        using (var src = File.OpenRead(setup))
        using (var dst = new FileStream(Path.Combine(dir, UninstallExe), FileMode.Create, FileAccess.Write)) {
            var buffer = new byte[1 << 16];
            for (long left = offset; left > 0; ) {
                int n = src.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (n <= 0) throw new EndOfStreamException();
                dst.Write(buffer, 0, n);
                left -= n;
            }
        }
        string list = Path.Combine(dir, ListFile);
        var lines = File.Exists(list) ? File.ReadAllLines(list, Encoding.UTF8).ToList() : new List<string>();
        var listed = new HashSet<string>(lines, StringComparer.OrdinalIgnoreCase);
        foreach (string rel in files) if (listed.Add(rel)) lines.Add(rel);
        File.WriteAllLines(list, lines.ToArray(), Encoding.UTF8);
        try {
            using (var k = Registry.CurrentUser.OpenSubKey(RegistryKey, true)) {
                string at = k == null ? null : k.GetValue("InstallLocation") as string;
                if (at != null && string.Equals(at.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    k.SetValue("DisplayVersion", u.Tag.Trim().TrimStart('v', 'V'));
            }
        } catch { }

        // 5. the download (the old launcher exe goes on the next start)
        try { Directory.Delete(WorkDir, true); } catch { }
    }

    static bool IsLauncher(string path) {
        return string.Equals(Path.GetFullPath(path), Path.GetFullPath(LauncherExe), StringComparison.OrdinalIgnoreCase);
    }

    // --update (no window): see the top of this file.
    public static int RunUnattended() {
        string log = Path.Combine(Path.GetTempPath(), "fifa10_update.log");
        try {
            if (!Installed) { File.WriteAllText(log, "not an installed copy\r\n"); return 2; }
            CleanUp();
            var u = Check();
            if (u == null) { File.WriteAllText(log, "no newer release than " + BuildInfo.Version + "\r\n"); return 1; }
            string setup = Download(u, delegate { }, () => false);
            Apply(setup, u);
            File.WriteAllText(log, "updated " + BuildInfo.Version + " -> " + u.Tag + "\r\n");
            return 0;
        } catch (Exception ex) {
            try { File.WriteAllText(log, "failed: " + ex.Message + "\r\n"); } catch { }
            return 2;
        }
    }
}

// A read-only window [offset, offset + length) of a stream: the zip inside the setup exe.
class WindowStream : Stream {
    readonly Stream inner;
    readonly long offset, length;
    long position;
    public WindowStream(Stream inner, long offset, long length) { this.inner = inner; this.offset = offset; this.length = length; }
    public override bool CanRead { get { return true; } }
    public override bool CanSeek { get { return true; } }
    public override bool CanWrite { get { return false; } }
    public override long Length { get { return length; } }
    public override long Position { get { return position; } set { position = value; } }
    public override void Flush() { }
    public override int Read(byte[] buffer, int index, int count) {
        long left = length - position;
        if (left <= 0) return 0;
        if (count > left) count = (int)left;
        inner.Seek(offset + position, SeekOrigin.Begin);
        int n = inner.Read(buffer, index, count);
        position += n;
        return n;
    }
    public override long Seek(long where, SeekOrigin origin) {
        position = origin == SeekOrigin.Begin ? where : origin == SeekOrigin.Current ? position + where : length + where;
        return position;
    }
    public override void SetLength(long value) { throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int index, int count) { throw new NotSupportedException(); }
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}

}  // namespace Fifa10Launcher
