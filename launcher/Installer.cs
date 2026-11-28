// FIFA 10 PC setup. One exe: this program, then the release zip (tools/make_zip.ps1) appended, then a
// 16-byte footer ("F10SETUP" + the zip's offset, u64 little-endian). Built by tools/make_installer.ps1
// with the C# compiler that ships with Windows, so no installer toolkit is needed, and a single file
// holds the whole 2.8 GB (Inno Setup and NSIS split anything over ~2 GB into extra .bin files).
//
// Installs per user (no administrator prompt: the game writes its settings beside itself), adds shortcuts
// and an Apps & features entry; the launcher asks for the player's FIFA 10 ISO on first start. The same
// program without the payload is the uninstaller (Uninstall.exe).
//
// Unattended: Setup.exe /passive [/dir=<folder>] [/noshortcuts] [/novc]
//             (the progress window only; the result goes to %TEMP%\fifa10_setup.log, exit code 0 = installed)
//             Uninstall.exe /uninstall /quiet [/deletegame]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Fifa10Setup {

static class Program {
    [STAThread]
    static int Main(string[] args) {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Payload payload = Payload.Find();
        if (payload == null || Options.Has(args, "/uninstall"))
            return Uninstaller.Run(Options.Has(args, "/quiet"), Options.Has(args, "/deletegame"));
        var form = new SetupForm(payload, Options.Has(args, "/passive") ? args : null);
        Application.Run(form);
        return form.ExitCode;
    }
}

static class Options {
    public static bool Has(string[] args, string flag) {
        return args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
    }
    public static string Value(string[] args, string name) {
        string prefix = name + "=";
        var a = args.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return a == null ? null : a.Substring(prefix.Length).Trim('"');
    }
}

static class Product {
    public const string Name = "FIFA 10 PC";
    public const string RegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FIFA10PC";
    public const string LauncherExe = "FIFA 10 Launcher.exe";
    public const string ShortcutName = "FIFA 10.lnk";
    public const string ListFile = "uninstall.dat";
    public const string UninstallExe = "Uninstall.exe";

    public static string Gb(long bytes) { return (bytes / 1e9).ToString("0.0") + " GB"; }

    // FIFA 10 or its launcher running from that folder (their files can't be replaced or deleted meanwhile).
    public static bool GameRunning(string folder) {
        string prefix = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        foreach (var p in Process.GetProcessesByName("fifa10").Concat(Process.GetProcessesByName("FIFA 10 Launcher"))) {
            try {
                if (p.MainModule.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            } catch { }
        }
        return false;
    }
}

// ------------------------------------------------------------------------------------ payload
class Payload {
    public string ExePath;
    public long Offset, Length;

    public static Payload Find() {
        string exe = Application.ExecutablePath;
        try {
            using (var fs = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                if (fs.Length < 64) return null;
                var b = new byte[16];
                fs.Seek(-16, SeekOrigin.End);
                if (fs.Read(b, 0, 16) != 16 || Encoding.ASCII.GetString(b, 0, 8) != "F10SETUP") return null;
                long offset = BitConverter.ToInt64(b, 8), length = fs.Length - 16 - offset;
                if (offset <= 0 || length <= 0) return null;
                return new Payload { ExePath = exe, Offset = offset, Length = length };
            }
        } catch { return null; }
    }

    public ZipArchive Open() {
        var fs = new FileStream(ExePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return new ZipArchive(new SubStream(fs, Offset, Length), ZipArchiveMode.Read, false);
    }

    // The setup program alone: the uninstaller.
    public void WriteProgram(string path) {
        using (var src = new FileStream(ExePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var dst = new FileStream(path, FileMode.Create, FileAccess.Write)) {
            var buffer = new byte[1 << 16];
            long left = Offset;
            while (left > 0) {
                int n = src.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (n <= 0) throw new EndOfStreamException();
                dst.Write(buffer, 0, n);
                left -= n;
            }
        }
    }
}

// A read-only window [offset, offset + length) of a stream (the zip inside the setup exe).
class SubStream : Stream {
    readonly Stream inner;
    readonly long offset, length;
    long position;
    public SubStream(Stream inner, long offset, long length) { this.inner = inner; this.offset = offset; this.length = length; }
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

// ------------------------------------------------------------------------------------ system bits
static class Shell {
    public static void Shortcut(string lnk, string target, string description) {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(t);
        dynamic s = shell.CreateShortcut(lnk);
        s.TargetPath = target;
        s.WorkingDirectory = Path.GetDirectoryName(target);
        s.IconLocation = target + ",0";
        s.Description = description;
        s.Save();
    }

    public static string DesktopShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Product.ShortcutName); } }
    public static string StartMenuShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Product.ShortcutName); } }

    // The Visual C++ 2015-2022 runtime the game was built against (14.40 or later: an older one crashes
    // programs built with Visual Studio 17.10's library).
    public static bool VcRuntimeOk() {
        try {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64")) {
                if (k == null) return false;
                object installed = k.GetValue("Installed"), major = k.GetValue("Major"), minor = k.GetValue("Minor");
                return installed is int && (int)installed == 1 && major is int && minor is int &&
                       ((int)major > 14 || ((int)major == 14 && (int)minor >= 40));
            }
        } catch { return false; }
    }

    public static string InstalledLocation() {
        try {
            using (var k = Registry.CurrentUser.OpenSubKey(Product.RegistryKey))
                return k == null ? null : k.GetValue("InstallLocation") as string;
        } catch { return null; }
    }
}

// ------------------------------------------------------------------------------------ look
static class Theme {
    public static readonly Color Back = Color.FromArgb(20, 20, 22);
    public static readonly Color Panel = Color.FromArgb(32, 32, 35);
    public static readonly Color Field = Color.FromArgb(46, 46, 50);
    public static readonly Color Text = Color.FromArgb(238, 238, 240);
    public static readonly Color Dim = Color.FromArgb(160, 160, 165);
    public static readonly Color Red = Color.FromArgb(227, 25, 46);
    public static readonly Color Green = Color.FromArgb(61, 200, 120);
    public static Font Heavy(float size) { return new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Point); }
    public static Font Medium(float size) { return new Font("Segoe UI", size, FontStyle.Regular, GraphicsUnit.Point); }

    public static readonly Image HeaderArt = LoadHeaderArt();
    static Image LoadHeaderArt() {
        try {
            var s = typeof(Theme).Assembly.GetManifestResourceStream("header.jpg");
            return s != null ? Image.FromStream(s) : null;
        } catch { return null; }
    }

    public static void PaintHeader(Graphics g, Rectangle r, string subtitle) {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        if (HeaderArt != null) {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(HeaderArt, r);
        } else {
            using (var bg = new LinearGradientBrush(r, Color.FromArgb(120, 10, 22), Back, 0f)) g.FillRectangle(bg, r);
        }
        using (var f1 = Medium(11f)) using (var f2 = Heavy(24f))
        using (var dim = new SolidBrush(Color.FromArgb(215, 215, 220))) using (var white = new SolidBrush(Color.White)) {
            g.DrawString("EA SPORTS", f1, dim, 24, 14);
            g.DrawString("FIFA 10", f2, white, 20, 32);
            var size = g.MeasureString("FIFA 10", f2);
            g.DrawString(subtitle, f1, dim, 26 + size.Width, 50);
        }
        using (var red = new SolidBrush(Red)) g.FillRectangle(red, r.Left, r.Bottom - 4, r.Width, 4);
    }
}

class FlatButton : Button {
    public FlatButton(string text, bool primary) {
        Text = text;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = primary ? 0 : 1;
        FlatAppearance.BorderColor = Color.FromArgb(80, 80, 86);
        BackColor = primary ? Theme.Red : Theme.Field;
        ForeColor = Color.White;
        FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(245, 45, 66) : Color.FromArgb(62, 62, 68);
        FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(190, 15, 35) : Color.FromArgb(40, 40, 44);
        Cursor = Cursors.Hand;
    }
}

class ProgressStrip : Panel {
    double fraction;
    public double Fraction { get { return fraction; } set { fraction = Math.Max(0, Math.Min(1, value)); Invalidate(); } }
    public ProgressStrip() { BackColor = Theme.Field; DoubleBuffered = true; }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        using (var b = new SolidBrush(Theme.Red)) e.Graphics.FillRectangle(b, 0, 0, (int)(Width * fraction), Height);
    }
}

// ------------------------------------------------------------------------------------ setup
class SetupForm : Form {
    readonly Payload payload;
    enum Page { Welcome, Location, Installing, Done }
    Page page = Page.Welcome;
    Panel body;
    FlatButton backButton, nextButton, cancelButton;
    // location
    TextBox folderBox;
    Label spaceLabel;
    CheckBox desktopCheck, startMenuCheck, vcCheck;
    // installing
    Label phaseLabel, detailLabel;
    ProgressStrip bar;
    // done
    CheckBox launchCheck;
    Label doneText;
    Label doneTitle;

    long programBytes;
    bool vcMissing;
    volatile bool cancel;
    bool installing;
    Thread worker;
    string doneMessage = "";
    readonly string[] passive;   // unattended (/passive): the options, else null
    public int ExitCode = 1;

    public SetupForm(Payload payload, string[] passive) {
        this.payload = payload;
        this.passive = passive;
        Text = Product.Name + " Setup";
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = Theme.Medium(10f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(680, 470);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        try {
            using (var zip = payload.Open())
                foreach (var e in zip.Entries.Where(e => !e.FullName.EndsWith("/"))) programBytes += e.Length;
        } catch (Exception ex) {
            MessageBox.Show("This setup file is damaged (" + ex.Message + "). Download it again.", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Load += delegate { Close(); };
        }
        vcMissing = !Shell.VcRuntimeOk();

        var header = new Panel { Location = new Point(0, 0), Size = new Size(680, 96) };
        header.Paint += (s, e) => Theme.PaintHeader(e.Graphics, header.ClientRectangle, "SETUP");
        Controls.Add(header);
        body = new Panel { Location = new Point(28, 112), Size = new Size(624, 290), BackColor = Theme.Back };
        Controls.Add(body);
        backButton = new FlatButton("< Back", false) { Location = new Point(300, 418), Size = new Size(110, 36) };
        nextButton = new FlatButton("Next >", true) { Location = new Point(418, 418), Size = new Size(116, 36), Font = Theme.Heavy(10f) };
        cancelButton = new FlatButton("Cancel", false) { Location = new Point(542, 418), Size = new Size(110, 36) };
        backButton.Click += delegate { Go(Page.Welcome); };
        nextButton.Click += OnNext;
        cancelButton.Click += delegate { Close(); };
        Controls.AddRange(new Control[] { backButton, nextButton, cancelButton });
        AcceptButton = nextButton;
        FormClosing += OnClosing;
        BuildPages();
        Go(Page.Welcome);
        if (passive != null) Shown += delegate { StartPassive(); };
    }

    void StartPassive() {
        string dir = Options.Value(passive, "/dir");
        if (dir != null) folderBox.Text = dir;
        desktopCheck.Checked = startMenuCheck.Checked = !Options.Has(passive, "/noshortcuts");
        vcCheck.Checked = !Options.Has(passive, "/novc");
        try { Directory.CreateDirectory(Folder); } catch (Exception ex) { Finish("Can't create " + Folder + ": " + ex.Message, 2); return; }
        if (Product.GameRunning(Folder)) { Finish("FIFA 10 or its launcher is running from " + Folder + ".", 2); return; }
        StartInstall();
    }

    void Finish(string message, int code) {
        try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "fifa10_setup.log"), message + "\r\n"); } catch { }
        ExitCode = code;
        Close();
    }

    Label Title(string text) { return new Label { Text = text, Location = new Point(0, 0), AutoSize = true, Font = Theme.Heavy(15f), ForeColor = Color.White }; }
    Label Para(string text, int y, int height) {
        return new Label { Text = text, Location = new Point(0, y), Size = new Size(624, height), ForeColor = Theme.Dim, Font = Theme.Medium(10f) };
    }
    TextBox Box(int y, int width) {
        return new TextBox { Location = new Point(0, y), Width = width, BackColor = Theme.Field, ForeColor = Theme.Text,
                             BorderStyle = BorderStyle.FixedSingle, Font = Theme.Medium(10.5f) };
    }
    CheckBox Check(string text, int y, bool on) {
        return new CheckBox { Text = text, Location = new Point(0, y), AutoSize = true, Checked = on, ForeColor = Theme.Text, Font = Theme.Medium(10f) };
    }

    Dictionary<Page, Control[]> pages = new Dictionary<Page, Control[]>();

    void BuildPages() {
        pages[Page.Welcome] = new Control[] {
            Title("Welcome"),
            Para("This installs FIFA 10 PC, the unofficial recompiled PC port of FIFA 10 for Xbox 360: the game, " +
                 "its launcher, online play and the PlayStation-style menus.\r\n\r\n" +
                 "The game's own files come from your copy of FIFA 10: the first time you start it, the launcher " +
                 "asks for its disc image (an .iso file of the USA disc) and unpacks it.\r\n\r\n" +
                 "Space needed: " + Product.Gb(programBytes) + " for the program, and about 6.3 GB for the game files.", 44, 200)
        };

        string defaultFolder = Shell.InstalledLocation() ??
                               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Product.Name);
        folderBox = Box(76, 500);
        folderBox.Text = defaultFolder;
        folderBox.TextChanged += delegate { UpdateSpace(); };
        var browse = new FlatButton("Browse...", false) { Location = new Point(508, 73), Size = new Size(116, 30) };
        browse.Click += delegate {
            using (var dlg = new FolderBrowserDialog()) {
                dlg.Description = "Choose where to install FIFA 10 PC (a \"" + Product.Name + "\" folder is made inside it)";
                dlg.ShowNewFolderButton = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string p = dlg.SelectedPath;
                folderBox.Text = Path.GetFileName(p.TrimEnd('\\')).Equals(Product.Name, StringComparison.OrdinalIgnoreCase) ? p : Path.Combine(p, Product.Name);
            }
        };
        spaceLabel = new Label { Location = new Point(0, 108), AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Medium(9f) };
        desktopCheck = Check("Desktop shortcut", 150, true);
        startMenuCheck = Check("Start menu shortcut", 178, true);
        vcCheck = Check("Install the Microsoft Visual C++ runtime (the game needs it, and this PC doesn't have it)", 214, true);
        vcCheck.Visible = vcMissing;
        pages[Page.Location] = new Control[] {
            Title("Install location"),
            Para("FIFA 10 PC installs for your Windows account: no administrator rights needed.", 44, 24),
            folderBox, browse, spaceLabel, desktopCheck, startMenuCheck, vcCheck
        };

        phaseLabel = new Label { Location = new Point(0, 56), Size = new Size(624, 26), ForeColor = Theme.Text, Font = Theme.Medium(11f) };
        bar = new ProgressStrip { Location = new Point(0, 92), Size = new Size(624, 8) };
        detailLabel = new Label { Location = new Point(0, 110), Size = new Size(624, 44), ForeColor = Theme.Dim, Font = Theme.Medium(9f) };
        pages[Page.Installing] = new Control[] { Title("Installing"), phaseLabel, bar, detailLabel };

        doneTitle = Title("All done");
        doneText = Para("", 44, 140);
        launchCheck = Check("Start the FIFA 10 Launcher", 196, true);
        pages[Page.Done] = new Control[] { doneTitle, doneText, launchCheck };
    }

    void Go(Page p) {
        page = p;
        body.Controls.Clear();
        body.Controls.AddRange(pages[p]);
        backButton.Visible = p == Page.Location;
        nextButton.Text = p == Page.Location ? "Install" : p == Page.Done ? "Finish" : "Next >";
        nextButton.Visible = p != Page.Installing;
        cancelButton.Visible = p != Page.Done;
        if (p == Page.Location) UpdateSpace();
        if (p == Page.Done) doneText.Text = doneMessage;
        nextButton.Focus();
    }

    string Folder { get { return folderBox.Text.Trim().Trim('"'); } }

    static long FreeSpace(string folder) {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))).AvailableFreeSpace; } catch { return -1; }
    }

    void UpdateSpace() {
        long free = FreeSpace(Folder);
        spaceLabel.Text = free < 0 ? "" : "Free on that drive: " + Product.Gb(free) + " (the program takes " + Product.Gb(programBytes) +
                                          ", the game files about 6.3 GB more)";
    }

    void OnNext(object sender, EventArgs e) {
        if (page == Page.Welcome) { Go(Page.Location); return; }
        if (page == Page.Location) {
            if (Folder.Length == 0 || !Path.IsPathRooted(Folder)) { MessageBox.Show(this, "Choose a folder to install to.", Text); return; }
            try {
                Directory.CreateDirectory(Folder);
                string probe = Path.Combine(Folder, ".write_test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
            } catch {
                MessageBox.Show(this, "Setup can't write to " + Folder + ".\r\nChoose a folder in your own files (the game saves its settings beside itself).",
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (Product.GameRunning(Folder)) {
                MessageBox.Show(this, "Close FIFA 10 and the FIFA 10 Launcher first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            long free = FreeSpace(Folder);
            if (free >= 0 && free < programBytes + (128L << 20)) {
                MessageBox.Show(this, "Not enough free space on that drive: " + Product.Gb(programBytes) + " needed, " + Product.Gb(free) + " free.",
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            StartInstall();
            return;
        }
        if (page == Page.Done) {
            if (launchCheck.Checked && launchCheck.Visible) {
                try { Process.Start(new ProcessStartInfo(Path.Combine(Folder, Product.LauncherExe)) { WorkingDirectory = Folder }); } catch { }
            }
            Close();
        }
    }

    void OnClosing(object sender, FormClosingEventArgs e) {
        if (!installing) return;
        var r = MessageBox.Show(this, "Stop the installation?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) { e.Cancel = true; return; }
        cancel = true;
        if (worker != null) worker.Join(5000);
    }

    // ---------------------------------------------------------------- install
    void StartInstall() {
        Go(Page.Installing);
        installing = true;
        cancel = false;
        string folder = Folder;
        bool desktop = desktopCheck.Checked, startMenu = startMenuCheck.Checked, vc = vcMissing && vcCheck.Checked;
        worker = new Thread(() => Install(folder, desktop, startMenu, vc)) { IsBackground = true };
        worker.Start();
    }

    void Ui(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { } }

    void Report(string phase, string detail, double fraction) {
        Ui(() => { phaseLabel.Text = phase; detailLabel.Text = detail; bar.Fraction = fraction; });
    }

    void Install(string folder, bool desktop, bool startMenu, bool vc) {
        string error = null, note = "";
        bool done = false;
        long copied = 0;
        var last = DateTime.MinValue;
        try {
            // 1. the program
            var installed = new List<string>();
            using (var zip = payload.Open()) {
                var buffer = new byte[1 << 20];
                foreach (var entry in zip.Entries) {
                    if (cancel) break;
                    if (entry.FullName.EndsWith("/")) continue;
                    string rel = entry.FullName;
                    int slash = rel.IndexOf('/');
                    if (slash >= 0) rel = rel.Substring(slash + 1);   // ("FIFA 10 PC/...")
                    rel = rel.Replace('/', '\\');
                    if (rel.Length == 0 || rel.Split('\\').Any(part => part == ".." || part.Length == 0)) continue;
                    string path = Path.Combine(folder, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var src = entry.Open())
                    using (var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) {
                        int n;
                        while ((n = src.Read(buffer, 0, buffer.Length)) > 0) {
                            if (cancel) break;
                            dst.Write(buffer, 0, n);
                            copied += n;
                            if ((DateTime.UtcNow - last).TotalMilliseconds >= 120) {
                                last = DateTime.UtcNow;
                                Report("Installing FIFA 10 PC", rel, programBytes > 0 ? (double)copied / programBytes : 0);
                            }
                        }
                    }
                    installed.Add(rel);
                }
            }
            if (cancel) throw new OperationCanceledException();
            // 2. the uninstaller, shortcuts, Apps & features
            Report("Setting up shortcuts", "", 1);
            payload.WriteProgram(Path.Combine(folder, Product.UninstallExe));
            installed.Add(Product.UninstallExe);
            string launcher = Path.Combine(folder, Product.LauncherExe);
            var shortcuts = new List<string>();
            if (desktop) shortcuts.Add(Shell.DesktopShortcut);
            if (startMenu) shortcuts.Add(Shell.StartMenuShortcut);
            foreach (string lnk in shortcuts) {
                try { Shell.Shortcut(lnk, launcher, "FIFA 10 PC (launcher)"); } catch (Exception ex) { note += "A shortcut couldn't be made (" + ex.Message + ").\r\n"; }
            }
            File.WriteAllLines(Path.Combine(folder, Product.ListFile),
                               installed.Concat(shortcuts.Select(s => "shortcut:" + s)).ToArray(), Encoding.UTF8);
            Register(folder, programBytes);
            done = true;

            // 3. the Visual C++ runtime
            if (vc) {
                Report("Installing the Microsoft Visual C++ runtime", "Downloading from Microsoft...", 1);
                string vcError = InstallVcRuntime();
                if (vcError != null)
                    note += "The Microsoft Visual C++ runtime wasn't installed (" + vcError + "). Install it from " +
                            "https://aka.ms/vs/17/release/vc_redist.x64.exe before playing.\r\n";
            }
        } catch (OperationCanceledException) {
        } catch (Exception ex) {
            error = ex is IOException && (System.Runtime.InteropServices.Marshal.GetHRForException(ex) & 0xFFFF) == 112
                        ? "The drive is full." : ex.Message;
        }
        string message;
        if (error != null)
            message = "Setup stopped: " + error + "\r\n\r\nRun setup again to finish.";
        else if (!done)
            message = "Setup was stopped before FIFA 10 PC was installed. Run setup again to install it.";
        else
            message = "FIFA 10 PC is installed in " + folder + ".\r\n\r\n" +
                      "Start it with the FIFA 10 shortcut. The first time, the launcher asks for your FIFA 10 disc image " +
                      "(ISO) and unpacks it (about 6 GB, a few minutes, once). The first start with the ReGPU renderer " +
                      "then prepares the game's shaders (about half a minute, once).";
        if (note.Length > 0) message += "\r\n\r\n" + note.TrimEnd();
        Ui(() => {
            installing = false;
            doneMessage = message;
            if (passive != null) { Finish(message, error == null && done ? 0 : 3); return; }
            launchCheck.Visible = done && error == null;
            if (error != null || !done) doneTitle.Text = "Setup stopped";
            Go(Page.Done);
        });
    }

    static void Register(string folder, long bytes) {
        using (var k = Registry.CurrentUser.CreateSubKey(Product.RegistryKey)) {
            k.SetValue("DisplayName", Product.Name);
            k.SetValue("DisplayVersion", BuildInfo.Version);
            k.SetValue("Publisher", "FIFA 10 PC (unofficial port)");
            k.SetValue("DisplayIcon", Path.Combine(folder, Product.LauncherExe) + ",0");
            k.SetValue("InstallLocation", folder);
            k.SetValue("UninstallString", "\"" + Path.Combine(folder, Product.UninstallExe) + "\" /uninstall");
            k.SetValue("QuietUninstallString", "\"" + Path.Combine(folder, Product.UninstallExe) + "\" /uninstall /quiet");
            k.SetValue("EstimatedSize", (int)(bytes / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    static string InstallVcRuntime() {
        string exe = Path.Combine(Path.GetTempPath(), "vc_redist.x64.exe");
        try {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;   // TLS 1.2
            using (var web = new WebClient()) web.DownloadFile("https://aka.ms/vs/17/release/vc_redist.x64.exe", exe);
        } catch (Exception ex) { return "download failed: " + ex.Message; }
        try {
            using (var p = Process.Start(new ProcessStartInfo(exe, "/install /passive /norestart") { UseShellExecute = true })) {
                p.WaitForExit();
                // 1638: a newer one is installed; 3010: installed, restart pending
                if (p.ExitCode != 0 && p.ExitCode != 1638 && p.ExitCode != 3010) return "its installer returned " + p.ExitCode;
            }
            return null;
        } catch (Exception ex) {
            return ex.Message;   // (including a declined administrator prompt)
        } finally {
            try { File.Delete(exe); } catch { }
        }
    }
}

// ------------------------------------------------------------------------------------ uninstall
static class Uninstaller {
    public static int Run(bool quiet, bool deleteGameQuiet) {
        string dir = Path.GetDirectoryName(Application.ExecutablePath);
        string list = Path.Combine(dir, Product.ListFile);
        if (!File.Exists(list)) {
            if (!quiet) MessageBox.Show("FIFA 10 PC isn't installed in " + dir + ".", Product.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }
        if (Product.GameRunning(dir)) {
            if (!quiet) MessageBox.Show("Close FIFA 10 and the FIFA 10 Launcher first.", Product.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        string game = Path.Combine(dir, "game");
        bool hasGame = Directory.Exists(game);
        if (!quiet) {
            var r = MessageBox.Show("Remove FIFA 10 PC from\r\n" + dir + "?\r\n\r\nYour saved games and online profile " +
                                    "(Documents\\fifa10) are kept.", Product.Name + " Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return 1;
        }
        bool removeGame = quiet ? hasGame && deleteGameQuiet : hasGame && MessageBox.Show("Also delete the game files unpacked from your FIFA 10 ISO (" + game + ")?\r\n\r\n" +
                                                     "Keep them if you plan to install FIFA 10 PC again.", Product.Name + " Uninstall",
                                                     MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        string self = Application.ExecutablePath;
        foreach (string line in File.ReadAllLines(list, Encoding.UTF8)) {
            try {
                if (line.StartsWith("shortcut:")) { File.Delete(line.Substring(9)); continue; }
                if (line.Length == 0 || line.Contains("..")) continue;
                string path = Path.Combine(dir, line);
                if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase)) File.Delete(path);
            } catch { }
        }
        // what the launcher and the game write beside themselves
        foreach (string f in new[] { "launcher.ini", "fifa10.toml", "run.log", "mod_build.log", list })
            try { File.Delete(Path.Combine(dir, f)); } catch { }
        try { foreach (string f in Directory.GetFiles(dir, "*.log")) File.Delete(f); } catch { }
        // out\ (frame captures), mods\ (the PlayStation-style mod the launcher built from the game files),
        // and the mod builder with its Python (anything Python left there)
        foreach (string sub in new[] { "out", "mods", "modtools", "python" })
            try { if (Directory.Exists(Path.Combine(dir, sub))) Directory.Delete(Path.Combine(dir, sub), true); } catch { }
        if (removeGame) try { Directory.Delete(game, true); } catch { }
        RemoveEmptyDirectories(dir);
        try { Registry.CurrentUser.DeleteSubKeyTree(Product.RegistryKey, false); } catch { }
        // This exe (and the folder, if that leaves it empty) once it has exited.
        try {
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + self + "\" & rmdir \"" + dir + "\"") {
                CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        } catch { }
        if (!quiet)
            MessageBox.Show("FIFA 10 PC was removed." + (hasGame && !removeGame ? "\r\n\r\nThe game files are still in " + game + "." : ""),
                            Product.Name + " Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    static void RemoveEmptyDirectories(string dir) {
        try {
            foreach (string sub in Directory.GetDirectories(dir)) {
                RemoveEmptyDirectories(sub);
                if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub);
            }
        } catch { }
    }
}

}  // namespace Fifa10Setup
