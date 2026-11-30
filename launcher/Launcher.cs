// FIFA 10 (recomp) launcher: game files folder, online username, play offline / host a server /
// join a server. Builds with the C# 5 compiler that ships with Windows (.NET Framework 4):
//   launcher\build.ps1  ->  game\out\build\release\FIFA 10 Launcher.exe
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("FIFA 10 Launcher")]
[assembly: AssemblyDescription("Launcher for FIFA 10 PC, an unofficial open-source recompiled PC port of FIFA 10 (Xbox 360)")]
[assembly: AssemblyProduct("FIFA 10 PC")]
[assembly: AssemblyCompany("FIFA 10 PC project")]
[assembly: AssemblyCopyright("Open source: https://github.com/Chrs2324/FIFA10Recomp")]
[assembly: AssemblyVersion(Fifa10Launcher.BuildInfo.Version)]
[assembly: AssemblyFileVersion(Fifa10Launcher.BuildInfo.Version)]

namespace Fifa10Launcher {

static class Program {
    [STAThread]
    static int Main(string[] args) {
        // (the launcher itself, run as administrator by EnsureFirewallRules: set up Windows Firewall, then exit)
        if (args.Length >= 1 && args[0] == "--firewall") return Firewall.Setup(args.Length >= 2 ? args[1] : "");
        // (testing the updater without the window: see Updater.cs)
        if (args.Length >= 1 && args[0] == "--update") return Updater.RunUnattended();
        if (Updater.Installed) Updater.CleanUpAfterStart();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var form = new LauncherForm();
        if (Environment.GetCommandLineArgs().Any(a => a == "--build-mod")) form.BuildModAndExit();
        if (args.Length >= 2 && args[0] == "--extract-ps3") form.ExtractPs3AndExit(args[1]);
        Application.Run(form);
        return 0;
    }
}

// ------------------------------------------------------------------------------------ settings
class LauncherSettings {
    public string DataRoot = "";
    public string Ps3Root = "";           // the player's FIFA 10 PS3 copy (optional; see the mod build)
    public string Username = "";
    public string Mode = "offline";      // offline | host | join
    public string ServerAddress = "";
    public string PublicIp = "";
    public bool FirewallDone = false;
    public string Renderer = "regpu";     // regpu (default) | xenos (launcher.ini renderer=)
    public string Language = "";          // the game's text language (eng_us, ger_de...); "" = automatic
    public bool CheckUpdates = true;      // installed copies: look for a newer release on start (Updater.cs)
    public string UpdatedTo = "";         // the release tag the last update installed
    // 2: ReGPU is the default renderer. Launchers before it saved "renderer=xenos" (and the game's
    // PC SETTINGS screen gpu_plugin = "xenos") whether or not anyone chose it: see MigrateToRegpu.
    public const int CurrentVersion = 2;
    public int Version = 0;
    // Discord application ("FIFA 10" on discord.com/developers): its id names the game in Discord.
    // Everyone who plays together needs the same id for invites, so it is built in; launcher.ini
    // can override it (discord_app_id=..., or "off" to disable Discord).
    public const string BuiltInDiscordAppId = "1570482220890718228";
    public string DiscordAppId = BuiltInDiscordAppId;

    static string FilePath { get { return Path.Combine(AppDir.Path, "launcher.ini"); } }

    public static LauncherSettings Load() {
        var s = new LauncherSettings();
        try {
            if (!File.Exists(FilePath)) return s;
            foreach (var raw in File.ReadAllLines(FilePath, Encoding.UTF8)) {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim(), v = raw.Substring(eq + 1).Trim();
                if (k == "data_root") s.DataRoot = v;
                else if (k == "ps3_root") s.Ps3Root = v;
                else if (k == "username") s.Username = v;
                else if (k == "mode") s.Mode = v;
                else if (k == "server_address") s.ServerAddress = v;
                else if (k == "public_ip") s.PublicIp = v;
                else if (k == "firewall") s.FirewallDone = v == "1";
                else if (k == "discord_app_id" && v.Length > 0) s.DiscordAppId = v;
                else if (k == "renderer" && v.Length > 0) s.Renderer = v;
                else if (k == "language") s.Language = v;
                else if (k == "check_updates") s.CheckUpdates = v != "0";
                else if (k == "updated_to") s.UpdatedTo = v;
                else if (k == "settings_version") int.TryParse(v, out s.Version);
            }
        } catch { }
        if (s.Version < CurrentVersion) s.MigrateToRegpu();
        return s;
    }

    // Once, for settings an older launcher wrote: ReGPU becomes the renderer (the saved "xenos" was
    // the old default, not a choice). Picking Classic in PC SETTINGS afterwards sticks.
    void MigrateToRegpu() {
        Renderer = "regpu";
        string toml = Path.Combine(AppDir.Path, "fifa10.toml");
        try {
            if (File.Exists(toml)) {
                var lines = File.ReadAllLines(toml);
                bool changed = false;
                for (int i = 0; i < lines.Length; i++) {
                    string line = lines[i].Trim();
                    if (line.StartsWith("[")) break;   // top-level keys only
                    int eq = line.IndexOf('=');
                    if (eq > 0 && line.Substring(0, eq).Trim() == "gpu_plugin" && line.Substring(eq + 1).Trim().Trim('"') == "xenos") {
                        lines[i] = "gpu_plugin = \"regpu\"";
                        changed = true;
                    }
                }
                // (no byte order mark: the game's TOML reader refuses one)
                if (changed) File.WriteAllText(toml, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
            }
        } catch { }
        Version = CurrentVersion;
        if (File.Exists(FilePath)) Save();
    }

    public void Save() {
        try {
            File.WriteAllLines(FilePath, new[] {
                "data_root=" + DataRoot, "ps3_root=" + Ps3Root, "username=" + Username, "mode=" + Mode,
                "server_address=" + ServerAddress, "public_ip=" + PublicIp, "firewall=" + (FirewallDone ? "1" : "0"),
                // only written when it differs from the built-in id (so a new build's id applies)
                "discord_app_id=" + (DiscordAppId != BuiltInDiscordAppId ? DiscordAppId : ""),
                "renderer=" + Renderer, "language=" + Language, "check_updates=" + (CheckUpdates ? "1" : "0"), "updated_to=" + UpdatedTo,
                "settings_version=" + CurrentVersion }, Encoding.UTF8);
        } catch { }
    }
}

static class AppDir {
    public static string Path { get { return System.IO.Path.GetDirectoryName(Application.ExecutablePath); } }

    // The first of: <exe dir>\<name>, or the project layout (game\out\build\release -> repo root\<alt>).
    public static string Find(string name, string alt) {
        string a = System.IO.Path.Combine(Path, name);
        if (Directory.Exists(a)) return a;
        string b = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, @"..\..\..\..", alt));
        if (Directory.Exists(b)) return b;
        return null;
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

    static PrivateFontCollection fonts = new PrivateFontCollection();
    static FontFamily heavy, medium;

    // The game's own UI fonts (extracted into the mod folder by mods\build_mod.py).
    public static void LoadFonts() {
        string mods = AppDir.Find("mods", @"mods\out");
        if (mods == null) return;
        string dir = System.IO.Path.Combine(mods, "fonts");
        try {
            string h = System.IO.Path.Combine(dir, "ui_heavy.ttf"), m = System.IO.Path.Combine(dir, "ui_medium.ttf");
            if (File.Exists(h)) { fonts.AddFontFile(h); }
            if (File.Exists(m)) { fonts.AddFontFile(m); }
            foreach (var f in fonts.Families) {
                if (f.Name.IndexOf("Hv", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    f.Name.IndexOf("Heavy", StringComparison.OrdinalIgnoreCase) >= 0) heavy = f;
                else medium = f;
            }
            if (heavy == null && fonts.Families.Length > 0) heavy = fonts.Families[0];
            if (medium == null) medium = heavy;
        } catch { }
    }

    public static Font Heavy(float size) {
        return heavy != null ? new Font(heavy, size, FontStyle.Regular, GraphicsUnit.Point)
                             : new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Point);
    }
    public static Font Medium(float size) {
        return medium != null ? new Font(medium, size, FontStyle.Regular, GraphicsUnit.Point)
                              : new Font("Segoe UI", size, FontStyle.Regular, GraphicsUnit.Point);
    }
}

// Flat dark button with a red "primary" variant.
class FlatButton : Button {
    public bool Primary;
    public FlatButton(string text, bool primary) {
        Text = text; Primary = primary;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = primary ? 0 : 1;
        FlatAppearance.BorderColor = Color.FromArgb(80, 80, 86);
        BackColor = primary ? Theme.Red : Theme.Field;
        ForeColor = Color.White;
        FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(245, 45, 66) : Color.FromArgb(62, 62, 68);
        FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(190, 15, 35) : Color.FromArgb(40, 40, 44);
        Cursor = Cursors.Hand;
        TabStop = true;
    }
}

// A thin progress bar in the theme's red.
class ProgressStrip : Panel {
    double fraction;
    public double Fraction {
        get { return fraction; }
        set { fraction = Math.Max(0, Math.Min(1, value)); Invalidate(); }
    }
    public ProgressStrip() { BackColor = Theme.Field; DoubleBuffered = true; }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        using (var b = new SolidBrush(Theme.Red)) e.Graphics.FillRectangle(b, 0, 0, (int)(Width * fraction), Height);
    }
}

// A section card: grey title band like the game's settings screens.
class Section : Panel {
    public string Title;
    public Section(string title) {
        Title = title;
        BackColor = Theme.Panel;
        DoubleBuffered = true;
        Padding = new Padding(18, 44, 18, 14);
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        var g = e.Graphics;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;   // (grid fitting detaches the L's foot in the game's font)
        using (var b = new SolidBrush(Color.FromArgb(92, 92, 96))) g.FillRectangle(b, 0, 0, Width, 32);
        using (var r = new SolidBrush(Theme.Red)) g.FillRectangle(r, 0, 0, 5, 32);
        using (var f = Theme.Heavy(11f))
        using (var t = new SolidBrush(Color.White))
            g.DrawString(Title, f, t, 16, 6);
    }
}

// ------------------------------------------------------------------------------------ form
class LauncherForm : Form {
    LauncherSettings settings = LauncherSettings.Load();

    TextBox dataBox, userBox, serverBox, publicBox, logBox;
    Label dataStatus, userStatus, hostInfo, statusLabel, serverState;
    FlatButton offlineButton, hostButton, joinButton;
    string mode = "offline";
    Panel hostPanel, joinPanel;
    FlatButton playButton, browseButton, isoButton, stopServerButton, detectButton;
    ProgressStrip extractBar;
    System.Threading.Thread extractThread;
    volatile bool extracting, cancelExtract;
    bool playAfterExtract;   // (extraction started by Play: the game starts when it is done)
    // the mod build (installed game: see ModNeedsBuild)
    FlatButton ps3Button, ps3ClearButton;
    Label ps3Label;
    ComboBox languageBox;
    List<string> languageCodes = new List<string>();   // languageBox's items after "Automatic"
    bool fillingLanguages;
    Process modProcess;
    bool modBuilding, playAfterModBuild, skipModThisRun, closeAfterModBuild;
    List<string> modLog = new List<string>();
    Label upnpState;
    Process serverProcess;
    Process gameProcess;
    // Discord (see Discord.cs)
    DiscordIpc discord;
    Label discordState;
    System.Windows.Forms.Timer statusTimer;
    ServerStatus lastStatus;
    string gameMode, gameServerIp, joinSecret;
    string joinCheckedFor;  // a server that failed the reachability check: the next Play joins anyway
    long gameStartUnix;
    // room codes (Room.cs): the room this host opened, the room this player joined
    RoomHost roomHost;
    RoomJoin roomJoin;
    bool roomOpening;
    FlatButton copyCodeButton;
    // updates (installed copies: see Updater.cs)
    Label updateLabel;
    FlatButton updateButton;
    CheckBox updateCheck;
    UpdateInfo pendingUpdate;
    volatile bool updating, cancelUpdate;
    bool restartAfterClose;

    public LauncherForm() {
        Theme.LoadFonts();
        Text = "FIFA 10 Launcher";
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(720, 850);
        Font = Theme.Medium(10f);
        DoubleBuffered = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }   // launcher.ico, built in
        BuildUi();
        LoadIntoUi();
        HandleCreated += delegate { InitDiscord(); };
        FormClosing += OnClosing;
        FormClosed += delegate { if (restartAfterClose) StartNewLauncher(); };
        Shown += delegate { ActiveControl = playButton; ShowUpdateState(); };
    }

    // ---------------------------------------------------------------- layout
    void BuildUi() {
        var header = new Panel { Location = new Point(0, 0), Size = new Size(720, 112), BackColor = Theme.Back };
        header.Paint += PaintHeader;
        discordState = new Label { Location = new Point(470, 14), Size = new Size(236, 20), TextAlign = ContentAlignment.MiddleRight,
                                   BackColor = Color.Transparent, ForeColor = Theme.Dim, Font = Theme.Medium(8.5f) };
        header.Controls.Add(discordState);
        if (Updater.Installed) {
            updateLabel = new Label { Location = new Point(300, 36), Size = new Size(406, 20), TextAlign = ContentAlignment.MiddleRight,
                                      BackColor = Color.Transparent, ForeColor = Theme.Dim, Font = Theme.Medium(9f) };
            updateButton = new FlatButton("UPDATE", true) { Location = new Point(586, 58), Size = new Size(120, 26),
                                                             Font = Theme.Heavy(9.5f), Visible = false };
            updateButton.Click += OnUpdate;
            updateCheck = new CheckBox { Text = "Check for updates", AutoSize = true, Checked = settings.CheckUpdates,
                                         BackColor = Color.Transparent, ForeColor = Theme.Dim, Font = Theme.Medium(8.5f) };
            updateCheck.Location = new Point(706 - updateCheck.PreferredSize.Width, 87);
            updateCheck.CheckedChanged += delegate {
                settings.CheckUpdates = updateCheck.Checked;
                settings.Save();
                ShowUpdateState();
            };
            header.Controls.AddRange(new Control[] { updateLabel, updateButton, updateCheck });
        }
        Controls.Add(header);

        int x = 24, w = 672, y = 124;

        // game files
        // (an installed game builds its mod from the player's files: it gets a PS3 copy row)
        int filesH = ModBuilderPresent ? 210 : 128, extra = filesH - 128;
        ClientSize = new Size(720, 850 + extra);
        var files = new Section("GAME FILES") { Location = new Point(x, y), Size = new Size(w, filesH) };
        files.Controls.Add(new Label { Text = "Your FIFA 10 disc: its ISO file (extracted for you, once), or a folder with its files",
                                       Location = new Point(18, 42), AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Medium(9f) });
        dataBox = MakeBox(new Point(18, 66), 400);
        dataBox.TextChanged += delegate { ValidateData(); };
        isoButton = new FlatButton("ISO file...", false) { Location = new Point(426, 64), Size = new Size(112, 30) };
        isoButton.Click += OnIso;
        browseButton = new FlatButton("Folder...", false) { Location = new Point(546, 64), Size = new Size(108, 30) };
        browseButton.Click += OnBrowse;
        dataStatus = new Label { Location = new Point(18, 100), AutoSize = true, Font = Theme.Medium(9f) };
        extractBar = new ProgressStrip { Location = new Point(18, 121), Size = new Size(636, 4), Visible = false };
        files.Controls.AddRange(new Control[] { dataBox, isoButton, browseButton, dataStatus, extractBar });
        if (ModBuilderPresent) {
            ps3Label = new Label { Location = new Point(18, 141), Size = new Size(486, 20), Font = Theme.Medium(9f), AutoEllipsis = true };
            ps3ClearButton = new FlatButton("x", false) { Location = new Point(510, 136), Size = new Size(28, 28), Visible = false };
            ps3ClearButton.Click += delegate { SetPs3Root(""); };
            ps3Button = new FlatButton("PS3 copy...", false) { Location = new Point(546, 136), Size = new Size(108, 28) };
            ps3Button.Click += OnPs3;
            files.Controls.AddRange(new Control[] { ps3Label, ps3ClearButton, ps3Button });
            // the game's text language: one of the disc's (applied by the mod build: build_mod.py --language)
            files.Controls.Add(new Label { Text = "Language", Location = new Point(18, 178), AutoSize = true, Font = Theme.Medium(9.5f) });
            languageBox = new ComboBox { Location = new Point(110, 174), Width = 260, DropDownStyle = ComboBoxStyle.DropDownList,
                                         BackColor = Theme.Field, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, Font = Theme.Medium(9.5f) };
            languageBox.SelectedIndexChanged += OnLanguage;
            files.Controls.Add(languageBox);
            files.Controls.Add(new Label { Text = "Menus and text (commentary: in the game's settings)", Location = new Point(380, 178),
                                           AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Medium(8.5f) });
        }
        Controls.Add(files);
        y += filesH + 14;

        // profile
        var profile = new Section("ONLINE PROFILE") { Location = new Point(x, y), Size = new Size(w, 104) };
        profile.Controls.Add(new Label { Text = "Username", Location = new Point(18, 48), AutoSize = true });
        userBox = MakeBox(new Point(120, 44), 260);
        userBox.MaxLength = 15;
        userBox.TextChanged += delegate { ValidateUser(); };
        userStatus = new Label { Location = new Point(390, 48), AutoSize = true, Font = Theme.Medium(9f), ForeColor = Theme.Dim };
        profile.Controls.Add(new Label { Text = "Shown to other players. Letters, numbers and spaces; up to 15 characters.",
                                         Location = new Point(18, 78), AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Medium(9f) });
        profile.Controls.AddRange(new Control[] { userBox, userStatus });
        Controls.Add(profile);
        y += 104 + 14;

        // play mode
        var modeSection = new Section("PLAY MODE") { Location = new Point(x, y), Size = new Size(w, 214) };
        offlineButton = MakeModeButton("OFFLINE", "offline", 18);
        hostButton = MakeModeButton("HOST A SERVER", "host", 230);
        joinButton = MakeModeButton("JOIN A SERVER", "join", 442);
        modeSection.Controls.AddRange(new Control[] { offlineButton, hostButton, joinButton });

        hostPanel = new Panel { Location = new Point(18, 80), Size = new Size(636, 126), BackColor = Theme.Panel };
        hostInfo = new Label { Location = new Point(0, 0), Size = new Size(520, 44), ForeColor = Theme.Text };
        // the room code (Room.cs), once Play has opened the room
        copyCodeButton = new FlatButton("Copy code", false) { Location = new Point(526, 6), Size = new Size(110, 30), Visible = false };
        copyCodeButton.Click += delegate {
            if (roomHost == null) return;
            try { Clipboard.SetText(RoomCode.Pretty(roomHost.Code)); SetStatus("Room code copied: send it to your friends.", false); } catch { }
        };
        hostPanel.Controls.Add(copyCodeButton);
        hostPanel.Controls.Add(hostInfo);
        hostPanel.Controls.Add(new Label { Text = "Internet address", Location = new Point(0, 50), AutoSize = true });
        publicBox = MakeBox(new Point(150, 46), 190);
        hostPanel.Controls.Add(publicBox);
        detectButton = new FlatButton("Detect", false) { Location = new Point(348, 44), Size = new Size(90, 28) };
        detectButton.Click += OnDetect;
        hostPanel.Controls.Add(detectButton);
        upnpState = new Label { Location = new Point(446, 50), AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Medium(9f) };
        hostPanel.Controls.Add(upnpState);
        hostPanel.Controls.Add(new Label {
            Text = "Or players join with this internet address, if your router's ports are open: Play tries to open them\r\n" +
                   "(UPnP); if your router refuses, forward TCP 42100, TCP 10041 and UDP 3658. Room codes need none of this.",
            Location = new Point(0, 82), Size = new Size(636, 40), ForeColor = Theme.Dim, Font = Theme.Medium(8.5f) });
        modeSection.Controls.Add(hostPanel);

        joinPanel = new Panel { Location = new Point(18, 80), Size = new Size(636, 126), BackColor = Theme.Panel };
        joinPanel.Controls.Add(new Label { Text = "Room code or\r\nserver address", Location = new Point(0, 0), AutoSize = true, Font = Theme.Medium(9f) });
        serverBox = MakeBox(new Point(140, 2), 300);
        joinPanel.Controls.Add(serverBox);
        joinPanel.Controls.Add(new Label {
            Text = "The host's room code (like K7QM-4XZP), or click Join on their Discord invite. Or a server address:\r\n" +
                   "their internet address (e.g. 203.0.113.7), or on the same network their LAN address.\r\n" +
                   "You don't need to change anything on your router. Keep the launcher open while you play.",
            Location = new Point(0, 40), AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Medium(9f) });
        modeSection.Controls.Add(joinPanel);
        Controls.Add(modeSection);
        y += 214 + 26;

        // server log (host mode) / status
        serverState = new Label { Location = new Point(x, y), AutoSize = true, ForeColor = Theme.Dim };
        stopServerButton = new FlatButton("Stop server", false) { Location = new Point(x + w - 120, y - 4), Size = new Size(120, 28), Visible = false };
        stopServerButton.Click += delegate { StopServer(); };
        Controls.Add(serverState);
        Controls.Add(stopServerButton);
        y += 28;
        logBox = new TextBox { Location = new Point(x, y), Size = new Size(w, 120), Multiline = true, ReadOnly = true,
                               ScrollBars = ScrollBars.Vertical, BackColor = Color.FromArgb(12, 12, 14), ForeColor = Theme.Dim,
                               BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 8.5f), Visible = false };
        Controls.Add(logBox);

        // bottom bar
        playButton = new FlatButton("PLAY", true) { Location = new Point(x + w - 220, 782 + extra), Size = new Size(220, 50), Font = Theme.Heavy(16f) };
        playButton.Click += OnPlay;
        statusLabel = new Label { Location = new Point(x, 780 + extra), Size = new Size(w - 240, 56), ForeColor = Theme.Dim,
                                  TextAlign = ContentAlignment.MiddleLeft };   // room for two lines
        Controls.Add(playButton);
        Controls.Add(statusLabel);
        AcceptButton = playButton;
        EnableIsoDrop(this);   // (an ISO dropped anywhere on the launcher is extracted)
    }

    TextBox MakeBox(Point p, int width) {
        return new TextBox { Location = p, Width = width, BackColor = Theme.Field, ForeColor = Theme.Text,
                             BorderStyle = BorderStyle.FixedSingle, Font = Theme.Medium(10.5f) };
    }

    FlatButton MakeModeButton(string text, string value, int x) {
        var b = new FlatButton(text, false) { Location = new Point(x, 40), Size = new Size(204, 34), Font = Theme.Heavy(10.5f) };
        b.Click += delegate { mode = value; UpdateMode(); };
        return b;
    }

    static readonly Image HeaderArt = LoadHeaderArt();
    static Image LoadHeaderArt() {
        try {
            var s = typeof(LauncherForm).Assembly.GetManifestResourceStream("header.jpg");
            return s != null ? Image.FromStream(s) : null;
        } catch { return null; }
    }

    void PaintHeader(object sender, PaintEventArgs e) {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;   // (grid fitting detaches the L's foot in the game's font)
        var c = (Control)sender;
        // background: a strip of the game's menu art (PIC1.png: pitch + red swoosh), built in as header.jpg
        if (HeaderArt != null) {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(HeaderArt, new Rectangle(0, 0, c.Width, c.Height));
        } else {
            using (var bg = new LinearGradientBrush(new Rectangle(0, 0, c.Width, c.Height), Color.FromArgb(120, 10, 22), Theme.Back, 0f))
                g.FillRectangle(bg, 0, 0, c.Width, c.Height);
        }
        using (var f1 = Theme.Medium(13f)) using (var f2 = Theme.Heavy(30f))
        using (var dim = new SolidBrush(Color.FromArgb(215, 215, 220))) using (var white = new SolidBrush(Color.White)) {
            g.DrawString("EA SPORTS", f1, dim, 26, 18);
            g.DrawString("FIFA 10", f2, white, 22, 38);
            var size = g.MeasureString("FIFA 10", f2);
            g.DrawString("LAUNCHER", f1, dim, 30 + size.Width, 62);
        }
        using (var r = new SolidBrush(Theme.Red)) g.FillRectangle(r, 0, c.Height - 4, c.Width, 4);
    }

    // ---------------------------------------------------------------- state
    void LoadIntoUi() {
        dataBox.Text = settings.DataRoot.Length > 0 ? settings.DataRoot : GuessDataRoot();
        if (dataBox.Text.Length == 0) dataBox.Text = GuessIso();
        UpdatePs3Label();
        userBox.Text = settings.Username.Length > 0 ? settings.Username : SuggestedName();
        serverBox.Text = settings.ServerAddress;
        publicBox.Text = settings.PublicIp;
        mode = settings.Mode == "host" || settings.Mode == "join" ? settings.Mode : "offline";
        ShowHostInfo();
        ValidateData();
        ValidateUser();
        UpdateMode();
    }

    // The host panel's top lines: the room code once the room is open, and the LAN address.
    void ShowHostInfo() {
        string lan = LanAddress();
        var addrs = LocalAddresses();
        string extra = addrs.Count > 1 ? "   also: " + string.Join(", ", addrs.Skip(1).Take(2)) : "";
        string room = roomHost != null
            ? "Room code:  " + RoomCode.Pretty(roomHost.Code) + "   friends anywhere join with it (or with your Discord invite)" +
              (roomHost.Players > 0 ? ", " + roomHost.Players + " connected" : "")
            : roomOpening ? "Opening a room code ..."
            : "Press Play for a room code: friends anywhere join with it, no port forwarding.";
        hostInfo.Text = room + "\r\nOn your network players can also join with:  " + (lan ?? "(no network found)") + extra;
        hostInfo.ForeColor = roomHost != null ? Theme.Green : Theme.Text;
        copyCodeButton.Visible = roomHost != null;
    }

    // First run: a disc folder next to the launcher, if there is one.
    static string GuessDataRoot() {
        foreach (var d in new[] { Path.Combine(AppDir.Path, "game"), Path.Combine(AppDir.Path, "FIFA 10") })
            if (File.Exists(Path.Combine(d, "default.xex"))) return d;
        return "";
    }

    // First run without game files: a disc image next to the launcher, if there is exactly one.
    static string GuessIso() {
        try {
            var isos = Directory.GetFiles(AppDir.Path, "*.iso");
            return isos.Length == 1 ? isos[0] : "";
        } catch { return ""; }
    }

    string SuggestedName() {
        string n = new string(Environment.UserName.Where(ch => char.IsLetterOrDigit(ch) || ch == ' ').ToArray());
        return n.Length > 15 ? n.Substring(0, 15) : n;
    }

    string CurrentMode() { return mode; }

    void UpdateMode() {
        foreach (var pair in new[] { Tuple.Create(offlineButton, "offline"), Tuple.Create(hostButton, "host"), Tuple.Create(joinButton, "join") }) {
            bool on = pair.Item2 == mode;
            pair.Item1.BackColor = on ? Theme.Red : Theme.Field;
            pair.Item1.FlatAppearance.BorderSize = on ? 0 : 1;
            pair.Item1.FlatAppearance.MouseOverBackColor = on ? Color.FromArgb(245, 45, 66) : Color.FromArgb(62, 62, 68);
        }
        hostPanel.Visible = mode == "host";
        joinPanel.Visible = mode == "join";
        bool serverUp = serverProcess != null && !serverProcess.HasExited;
        logBox.Visible = mode == "host" || serverUp;
        serverState.Visible = logBox.Visible;
        if (!serverUp) serverState.Text = mode == "host" ? "Server: not running" : "";
    }

    bool ValidateData() {
        string d = dataBox.Text.Trim().Trim('"');
        string[] need = { "default.xex", "fifadllzf.xex", "data0.big" };
        if (extracting) return false;
        if (IsIsoPath(d)) {
            dataStatus.Text = "Disc image: press Play or \"ISO file...\" to extract it (once, about 6 GB).";
            dataStatus.ForeColor = Theme.Dim;
            return false;
        }
        bool ok = d.Length > 0 && Directory.Exists(d) && need.All(f => File.Exists(Path.Combine(d, f)));
        if (d.Length == 0) { dataStatus.Text = "Choose your FIFA 10 ISO (ISO file...) or its extracted folder (Folder...)."; dataStatus.ForeColor = Theme.Dim; }
        else if (ok) { dataStatus.Text = "✓  FIFA 10 game files found"; dataStatus.ForeColor = Theme.Green; }
        else {
            var missing = need.Where(f => !File.Exists(Path.Combine(d, f))).ToArray();
            dataStatus.Text = "✗  Not a FIFA 10 folder (missing " + string.Join(", ", missing) + ")";
            dataStatus.ForeColor = Theme.Red;
        }
        if (languageBox != null) FillLanguages(ok ? d : null);
        return ok;
    }

    // ---------------------------------------------------------------- language
    // Each disc has three text languages (locale.big's locale.ini: USA English/French/Spanish, Europe
    // English/Polish/Russian, French/German/Italian, Spanish/Czech/Hungarian). The mod build makes the
    // chosen one the game's (build_mod.py --language); "Automatic" is Windows' language when the disc has
    // it, else the disc's default.
    static readonly Dictionary<string, string> LanguageNames = new Dictionary<string, string> {
        { "eng_us", "English" }, { "fre_fr", "Français" }, { "spa_mx", "Español (México)" }, { "spa_es", "Español (España)" },
        { "ger_de", "Deutsch" }, { "ita_it", "Italiano" }, { "pol_pl", "Polski" }, { "rus_ru", "Русский" },
        { "cze_cz", "Čeština" }, { "hun_hu", "Magyar" } };
    static readonly Dictionary<string, string> WindowsLanguages = new Dictionary<string, string> {
        { "en", "eng" }, { "fr", "fre" }, { "es", "spa" }, { "de", "ger" }, { "it", "ita" }, { "pl", "pol" }, { "ru", "rus" },
        { "cs", "cze" }, { "hu", "hun" } };
    static string LanguageName(string code) { return LanguageNames.ContainsKey(code) ? LanguageNames[code] : code; }

    string languagesFor;                              // (DiscLanguages' cache)
    List<string> languagesCached = new List<string>();

    // The disc's text languages, its default first (none without the game files).
    List<string> DiscLanguages(string dataRoot) {
        if (dataRoot == null) return new List<string>();
        if (string.Equals(languagesFor, dataRoot, StringComparison.OrdinalIgnoreCase)) return languagesCached;
        var langs = new List<string>();
        try {
            byte[] big = File.ReadAllBytes(Path.Combine(dataRoot, "data", "loc", "locale.big"));
            Func<int, int> be = o => big[o] << 24 | big[o + 1] << 16 | big[o + 2] << 8 | big[o + 3];
            string magic = Encoding.ASCII.GetString(big, 0, 4);
            if (magic == "BIG4" || magic == "BIGF") {
                int count = be(8), pos = 16;
                for (int i = 0; i < count; i++) {
                    int off = be(pos), size = be(pos + 4), end = Array.IndexOf(big, (byte)0, pos + 8);
                    string name = Encoding.ASCII.GetString(big, pos + 8, end - pos - 8);
                    pos = end + 1;
                    if (name != "locale.ini") continue;
                    string ini = Encoding.ASCII.GetString(big, off, size);
                    var def = System.Text.RegularExpressions.Regex.Match(ini, @"(?m)^DEFAULT_LANGUAGE\s*=\s*(\w+),(\w+)");
                    foreach (System.Text.RegularExpressions.Match m in
                             System.Text.RegularExpressions.Regex.Matches(ini, @"(?m)^AVAILABLE_LANG_\d+\s*=\s*(\w+),(\w+)"))
                        langs.Add(m.Groups[1].Value + "_" + m.Groups[2].Value);
                    string d = def.Success ? def.Groups[1].Value + "_" + def.Groups[2].Value : null;
                    if (d != null && langs.Remove(d)) langs.Insert(0, d);
                }
            }
        } catch { }
        languagesFor = dataRoot;
        languagesCached = langs;
        return langs;
    }

    // The language the game gets: the chosen one, or Windows' / the disc's default ("": unknown disc).
    string AutomaticLanguage(List<string> langs) {
        if (langs.Count == 0) return "";
        string win = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        string prefix = WindowsLanguages.ContainsKey(win) ? WindowsLanguages[win] + "_" : null;
        return langs.FirstOrDefault(l => prefix != null && l.StartsWith(prefix)) ?? langs[0];
    }

    string ResolvedLanguage() {
        var langs = DiscLanguages(dataBox.Text.Trim().Trim('"'));
        return langs.Contains(settings.Language) ? settings.Language : AutomaticLanguage(langs);
    }

    void FillLanguages(string dataRoot) {
        var langs = DiscLanguages(dataRoot);
        fillingLanguages = true;
        languageBox.Items.Clear();
        languageCodes = new List<string>(langs);
        languageBox.Enabled = langs.Count > 0;
        if (langs.Count > 0) {
            languageBox.Items.Add("Automatic (" + LanguageName(AutomaticLanguage(langs)) + ")");
            foreach (string l in langs) languageBox.Items.Add(LanguageName(l));
            int at = langs.IndexOf(settings.Language);
            languageBox.SelectedIndex = at >= 0 ? at + 1 : 0;
        }
        fillingLanguages = false;
    }

    void OnLanguage(object sender, EventArgs e) {
        if (fillingLanguages || languageBox.SelectedIndex < 0) return;
        settings.Language = languageBox.SelectedIndex == 0 ? "" : languageCodes[languageBox.SelectedIndex - 1];
        settings.Save();
        if (ModNeedsBuild()) SetStatus("The game switches to " + LanguageName(ResolvedLanguage()) + " when you press Play.", false);
    }

    bool ValidateUser() {
        string u = userBox.Text.Trim();
        bool ok = u.Length >= 1 && u.Length <= 15 && u.All(ch => char.IsLetterOrDigit(ch) || ch == ' ');
        userStatus.Text = u.Length == 0 ? "Required" : ok ? "✓" : "Letters, numbers and spaces only";
        userStatus.ForeColor = ok ? Theme.Green : Theme.Red;
        return ok;
    }

    void OnBrowse(object sender, EventArgs e) {
        using (var dlg = new FolderBrowserDialog()) {
            dlg.Description = "Select the folder with your extracted FIFA 10 disc (contains default.xex)";
            dlg.ShowNewFolderButton = false;
            if (Directory.Exists(dataBox.Text.Trim())) dlg.SelectedPath = dataBox.Text.Trim();
            if (dlg.ShowDialog(this) == DialogResult.OK) dataBox.Text = dlg.SelectedPath;
        }
    }

    // ---------------------------------------------------------------- play
    void OnPlay(object sender, EventArgs e) {
        if (gameProcess != null && !gameProcess.HasExited) { SetStatus("FIFA 10 is already running.", false); return; }
        if (extracting) { SetStatus("Wait for the game files to finish extracting.", false); return; }
        if (IsIsoPath(dataBox.Text.Trim().Trim('"'))) {
            playAfterExtract = true;
            StartIsoExtract(dataBox.Text.Trim().Trim('"'));
            return;
        }
        if (!ValidateData()) { SetStatus("Choose your FIFA 10 game files folder first.", true); return; }
        if (!ValidateUser()) { SetStatus("Enter a valid username.", true); return; }
        string exe = Path.Combine(AppDir.Path, "fifa10.exe");
        if (!File.Exists(exe)) { SetStatus("fifa10.exe was not found next to the launcher.", true); return; }
        if (modBuilding) { SetStatus("Wait for the PlayStation-style menus to finish building.", false); return; }
        if (!skipModThisRun && ModNeedsBuild()) {
            playAfterModBuild = true;
            StartModBuild();
            return;
        }

        string mode = CurrentMode();
        if (mode == "join") {
            // joining someone else's game: this PC's own server (and its room) would only be in the way
            if (serverProcess != null && !serverProcess.HasExited) {
                StopServer();
                ServerLog("Server stopped: you're joining another player's game.");
            }
            string code = RoomCode.Parse(serverBox.Text);
            if (code != null) { JoinRoom(code); return; }
            string serverIp = ResolveIPv4(serverBox.Text.Trim());
            if (serverIp == null) { SetStatus("Could not find the server address \"" + serverBox.Text.Trim() + "\".", true); return; }
            if (joinCheckedFor == serverIp) { joinCheckedFor = null; LaunchGame(mode, serverIp); return; }
            // Is the server reachable from here? (TCP 42100 and 10041, and the relay's UDP 3658)
            playButton.Enabled = false;
            SetStatus("Checking the server at " + serverIp + " ...", false);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                string problem = CheckServer(serverIp);
                BeginInvoke((Action)delegate {
                    playButton.Enabled = true;
                    if (problem == null) { LaunchGame(mode, serverIp); return; }
                    joinCheckedFor = serverIp;
                    SetStatus(problem + " Press Play again to try anyway.", true);
                });
            });
        } else if (mode == "host") {
            string pub = publicBox.Text.Trim();
            if (pub.Length > 0 && ResolveIPv4(pub) == null) { SetStatus("The internet address is not a valid IP address.", true); return; }
            // router ports + public address (UPnP) take a few seconds: off the UI thread
            playButton.Enabled = false;
            SetStatus("Opening ports on your router ...", false);
            string lan = LanAddress();
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                string external, why;
                bool mapped = Upnp.OpenPorts(lan, out external, out why);
                // Without UPnP the router can't say whether it is reachable: look at the route out instead
                string nat = mapped ? null : NatDiagnosis();
                // ... nor tell us the internet address, which the server hands to remote players and which
                // is the address to share: ask a STUN server, as the Detect button does.
                if (pub.Length == 0 && (external == null || !IsPublic(external))) {
                    string ip = Stun.PublicAddress();
                    if (ip != null && IsPublic(ip)) external = ip;
                }
                BeginInvoke((Action)delegate {
                    ShowUpnpResult(mapped, external, why);
                    if (nat != null) SetStatus(nat, true);
                    if (pub.Length == 0 && external != null && IsPublic(external)) { pub = external; publicBox.Text = external; }
                    EnsureFirewallRules();
                    if (!StartServer(pub)) { playButton.Enabled = true; return; }
                    OpenRoom();
                    LaunchGame(mode, "127.0.0.1");
                });
            });
        } else {
            LaunchGame(mode, null);
        }
    }

    void LaunchGame(string mode, string serverIp) {
        string exe = Path.Combine(AppDir.Path, "fifa10.exe");
        settings.DataRoot = dataBox.Text.Trim().Trim('"');
        settings.Username = userBox.Text.Trim();
        settings.Mode = mode;
        settings.ServerAddress = serverBox.Text.Trim();
        settings.PublicIp = publicBox.Text.Trim();
        settings.Save();

        var args = new List<string> {
            Quote("--game_data_root=" + settings.DataRoot),
            // renderer: regpu (ReGPU, the default, when its plugin is beside the game) or xenos (the SDK's,
            // "Classic"); the in-game PC SETTINGS choice (fifa10.toml gpu_plugin) wins over launcher.ini
            "--gpu_plugin=" + (((SavedSetting("gpu_plugin") ?? settings.Renderer) == "regpu" &&
                                File.Exists(Path.Combine(AppDir.Path, "rexgpu-regpu.dll"))) ? "regpu" : "xenos"),
            "--readback_resolve=fast",
            "--edram_ownership_no_wrap=true", "--log_level=info", "--log_file=run.log",
            Quote("--user_gamertag=" + settings.Username), "--user_xuid=" + XuidFor(settings.Username) };
        // window / resolution: the in-game PC SETTINGS screen owns these once it has saved them
        if (!PcSettingsSaved()) args.AddRange(new[] { "--no-fullscreen", "--window_width=1280", "--window_height=720", "--resolution_scale=1" });
        string mods = skipModThisRun ? null : AppDir.Find("mods", @"mods\out");
        if (mods != null) args.Add(Quote("--mod_data_root=" + mods));
        // online: match traffic goes through the server's relay (UDP 3658), so players behind any
        // router can reach each other; only the host's router needs open ports.
        if (serverIp != null) args.AddRange(new[] { "--online_enabled=true", "--online_server_ip=" + serverIp,
                                                    "--online_relay=" + serverIp + ":3658" });

        try {
            var psi = new ProcessStartInfo(exe, string.Join(" ", args)) { WorkingDirectory = AppDir.Path, UseShellExecute = false };
            gameProcess = Process.Start(psi);
            gameProcess.EnableRaisingEvents = true;
            gameProcess.Exited += delegate {
                BeginInvoke((Action)delegate {
                    SetStatus("FIFA 10 closed.", false); playButton.Enabled = true;
                    if (roomJoin != null) { roomJoin.Dispose(); roomJoin = null; }   // (the joined room's tunnel)
                    UpdateDiscord();
                });
            };
            gameMode = mode;
            gameServerIp = mode == "host" ? "127.0.0.1" : serverIp;
            // what friends join with: the room code (host: once the room is open; joiner: the room it
            // joined), else the host's internet address (else this PC's LAN address) or the server joined
            string shareCode = mode == "host" ? (roomHost != null ? roomHost.Code : null)
                             : mode == "join" ? RoomCode.Parse(settings.ServerAddress) : null;
            string shareAddr = mode == "host" ? (settings.PublicIp.Length > 0 ? settings.PublicIp : LanAddress())
                             : mode == "join" ? settings.ServerAddress : null;
            joinSecret = shareCode != null ? DiscordIpc.SecretPrefix + "room:" + shareCode
                       : string.IsNullOrEmpty(shareAddr) ? null : DiscordIpc.SecretPrefix + shareAddr;
            gameStartUnix = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
            lastStatus = null;
            UpdateDiscord();
            PollServerStatus();
            playButton.Enabled = false;
            SetStatus(mode == "offline" ? "Starting FIFA 10 ..." :
                      mode == "host" ? "Starting FIFA 10 on your server ..." :
                      shareCode != null ? "Starting FIFA 10, joining room " + RoomCode.Pretty(shareCode) + " (keep the launcher open) ..." :
                      "Starting FIFA 10, joining " + serverIp + " ...", false);
            if (mode != "host") WindowState = FormWindowState.Minimized;
        } catch (Exception ex) {
            SetStatus("Could not start FIFA 10: " + ex.Message, true);
        }
    }

    // ---------------------------------------------------------------- internet hosting
    void OnDetect(object sender, EventArgs e) {
        detectButton.Enabled = false;
        upnpState.Text = "Asking your router ...";
        upnpState.ForeColor = Theme.Dim;
        string lan = LanAddress();
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            string routerWan, why;
            bool mapped = Upnp.OpenPorts(lan, out routerWan, out why);
            string pub = routerWan != null && IsPublic(routerWan) ? routerWan : null;
            // The router did not say: ask a STUN server (only when Detect is clicked).
            if (pub == null) {
                string ip = Stun.PublicAddress();
                if (ip != null && IsPublic(ip)) pub = ip;
            }
            BeginInvoke((Action)delegate {
                detectButton.Enabled = true;
                ShowUpnpResult(mapped, routerWan, why);   // a private router WAN address = CGNAT warning
                if (pub != null) publicBox.Text = pub;
                else if (routerWan == null) SetStatus("Could not find your internet address. Look it up and type it in.", true);
            });
        });
    }

    void ShowUpnpResult(bool mapped, string external, string why) {
        if (external != null && !IsPublic(external)) {
            upnpState.Text = "✗ Your internet provider shares your address (CGNAT)";
            upnpState.ForeColor = Theme.Red;
            SetStatus("Your provider shares your address (CGNAT), so players can't join by internet address. Room codes often still work; if not, let them host.", true);
        } else if (mapped) {
            upnpState.Text = "✓ Router ports opened";
            upnpState.ForeColor = Theme.Green;
        } else {
            upnpState.Text = "✗ " + (why ?? "Router did not open the ports");
            upnpState.ForeColor = Theme.Red;
            SetStatus("Room codes work without it; joining by internet address needs TCP 42100, TCP 10041 and UDP 3658 forwarded to " +
                      (LanAddress() ?? "this PC") + " in your router's settings.", true);
        }
    }

    // Joining: null when the server answers on its ports (TCP 42100 redirector, TCP 10041 Blaze) and its match relay (UDP 3658),
    // else what's wrong, for the status line.
    static bool TcpAnswers(string ip, int port) {
        try {
            using (var c = new TcpClient()) {
                var ar = c.BeginConnect(ip, port, null, null);
                bool ok = ar.AsyncWaitHandle.WaitOne(4000) && c.Connected;
                if (ok) c.EndConnect(ar);
                return ok;
            }
        } catch { return false; }
    }

    static string CheckServer(string ip) {
        if (!TcpAnswers(ip, 42100))
            return "Can't reach the server at " + ip + ": nothing answers on TCP 42100. The host's router or firewall " +
                   "isn't letting players in (port forwarding, or their provider shares one address between homes: CGNAT). " +
                   "Either of you can run the server and it plays the same, so the other player can host instead.";
        // the game is sent on to the Blaze port after the redirector
        if (!TcpAnswers(ip, 10041))
            return "The server at " + ip + " answers on TCP 42100 but not on TCP 10041, where the game logs in next: " +
                   "the host needs to forward TCP 10041 too (on AT&T: add it to the same custom service in NAT/Gaming).";
        bool udp = false;
        try {
            using (var u = new UdpClient()) {
                u.Client.ReceiveTimeout = 1500;
                var q = Encoding.ASCII.GetBytes("RLQ?");
                var from = new IPEndPoint(IPAddress.Any, 0);
                for (int i = 0; i < 3 && !udp; i++) {
                    u.Send(q, q.Length, ip, 3658);
                    try {
                        byte[] r = u.Receive(ref from);
                        udp = r.Length >= 4 && Encoding.ASCII.GetString(r, 0, 4) == "RLQS";
                    } catch (SocketException) { }
                }
            }
        } catch { udp = false; }
        if (!udp)
            return "The server at " + ip + " answers, but its match relay (UDP 3658) doesn't: matches would not start. " +
                   "The host should forward UDP 3658 as well as the TCP ports.";
        return null;
    }

    // Hosting without UPnP: the first few hops towards the internet. A private or shared (100.64/10)
    // address after the home router means another router sits in between (double NAT, forward the ports
    // on both) or the provider shares one address between homes (CGNAT: nothing can be forwarded).
    static string NatDiagnosis() {
        try {
            var target = IPAddress.Parse("8.8.8.8");
            var buf = new byte[32];
            using (var ping = new Ping()) {
                for (int ttl = 2; ttl <= 2; ttl++) {  // the hop right after the home router
                    PingReply r = null;
                    for (int attempt = 0; attempt < 2 && (r == null || r.Address == null); attempt++) {
                        try { r = ping.Send(target, 1500, buf, new PingOptions(ttl, true)); } catch { r = null; }
                    }
                    if (r == null || r.Address == null) continue;      // a silent hop
                    string hop = r.Address.ToString();
                    if (IsPublic(hop) || r.Status == IPStatus.Success) return null;   // reached the internet
                    byte[] b = r.Address.GetAddressBytes();
                    if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                        return "Your internet provider shares one internet address between homes (CGNAT, router " + hop +
                               "): players can't join this PC by internet address, even with port forwarding. Room codes often still work; if not, let the other player host.";
                    return "After your router the connection goes through another private network (" + hop + "). That usually means a " +
                           "second router (forward TCP 42100, TCP 10041 and UDP 3658 on both) or that your provider shares your " +
                           "address (CGNAT). Room codes don't need the ports; if players still can't join, let the other player host.";
                }
            }
        } catch { }
        return null;
    }

    static bool IsPublic(string ip) {
        IPAddress a;
        if (!IPAddress.TryParse(ip, out a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = a.GetAddressBytes();
        if (b[0] == 10 || b[0] == 127 || b[0] == 0) return false;
        if (b[0] == 192 && b[1] == 168) return false;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
        if (b[0] == 169 && b[1] == 254) return false;
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;   // carrier-grade NAT
        return true;
    }

    // Windows Firewall: opens the server's ports (once; one administrator prompt) and switches off the
    // "Block" rules Windows may have made for the Python that runs the server (see Firewall.Blocked).
    // The changes are made by this launcher itself, started again as administrator with --firewall
    // (Firewall.Setup, through Windows Firewall's own API).
    void EnsureFirewallRules() {
        string python = RealPython();
        bool blocked = python != null && Firewall.Blocked(python);
        if (settings.FirewallDone && !blocked) return;
        try {
            var psi = new ProcessStartInfo(Application.ExecutablePath, "--firewall " + Quote(blocked ? python : "\"\"")) {
                Verb = "runas", UseShellExecute = true, WorkingDirectory = AppDir.Path };
            using (var p = Process.Start(psi)) {
                p.WaitForExit(60000);
                if (p.HasExited && p.ExitCode == 0) { settings.FirewallDone = true; settings.Save(); }
            }
        } catch {
            // the user said no to the administrator prompt
        }
        if (python != null && Firewall.Blocked(python))
            SetStatus("Windows Firewall still blocks Python on this network, so players can't join by internet address (room codes still work).", true);
    }

    // the python.exe that "py -3" / "python" really runs (firewall rules name the real file)
    static string RealPython() {
        string launcher = FindPython();
        if (launcher == null) return null;
        try {
            var psi = new ProcessStartInfo(launcher, (launcher.EndsWith("py.exe", StringComparison.OrdinalIgnoreCase) ? "-3 " : "") +
                                           "-c \"import sys; print(sys.executable)\"") {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            using (var p = Process.Start(psi)) {
                string exe = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(10000);
                return File.Exists(exe) ? exe : null;
            }
        } catch { return null; }
    }

    static string Quote(string s) { return s.IndexOf(' ') >= 0 ? "\"" + s + "\"" : s; }

    // Stable per-name Xbox user ID, the same rule as run.ps1: first 11 hex digits of MD5(lower-case name).
    static string XuidFor(string name) {
        using (var md5 = MD5.Create()) {
            byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes(name.ToLowerInvariant()));
            return BitConverter.ToString(h).Replace("-", "").Substring(0, 11);
        }
    }

    // A value from fifa10.toml's PC SETTINGS block ("key = value" or "key = \"value\""), or null.
    static string SavedSetting(string key) {
        string toml = Path.Combine(AppDir.Path, "fifa10.toml");
        try {
            if (!File.Exists(toml)) return null;
            foreach (var raw in File.ReadAllLines(toml)) {
                string line = raw.Trim();
                if (line.StartsWith("[")) break;   // top-level keys only
                int eq = line.IndexOf('=');
                if (eq > 0 && line.Substring(0, eq).Trim() == key)
                    return line.Substring(eq + 1).Trim().Trim('"');
            }
        } catch { }
        return null;
    }

    static bool PcSettingsSaved() {
        string toml = Path.Combine(AppDir.Path, "fifa10.toml");
        try { return File.Exists(toml) && File.ReadAllText(toml).Contains("# --- PC SETTINGS"); } catch { return false; }
    }

    static string ResolveIPv4(string host) {
        if (string.IsNullOrEmpty(host)) return null;
        IPAddress ip;
        if (IPAddress.TryParse(host, out ip)) return ip.AddressFamily == AddressFamily.InterNetwork ? ip.ToString() : null;
        try {
            foreach (var a in Dns.GetHostAddresses(host))
                if (a.AddressFamily == AddressFamily.InterNetwork) return a.ToString();
        } catch { }
        return null;
    }

    // Home network address first (192.168.x, 10.x, 172.16-31.x on an adapter with a gateway), then
    // other adapters (VPNs such as Radmin VPN / Hamachi) as alternatives.
    static List<string> LocalAddresses() {
        var home = new List<string>();
        var other = new List<string>();
        try {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = ni.GetIPProperties();
                foreach (var ua in props.UnicastAddresses) {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] b = ua.Address.GetAddressBytes();
                    if (b[0] == 169 && b[1] == 254) continue;  // no DHCP
                    bool priv = b[0] == 192 && b[1] == 168 || b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31;
                    if (priv && props.GatewayAddresses.Count > 0) home.Add(ua.Address.ToString());
                    else other.Add(ua.Address.ToString() + " (" + ni.Name + ")");
                }
            }
        } catch { }
        home.AddRange(other);
        return home;
    }

    static string LanAddress() {
        var all = LocalAddresses();
        return all.Count > 0 ? all[0].Split(' ')[0] : null;
    }

    // ---------------------------------------------------------------- server
    bool StartServer(string publicIp) {
        if (serverProcess != null && !serverProcess.HasExited) return true;
        if (PortInUse(42100)) {
            serverState.Text = "Server: already running on this PC (port 42100 in use)";
            serverState.ForeColor = Theme.Green;
            return true;
        }
        string dir = AppDir.Find("server", "server");
        if (dir == null || !File.Exists(Path.Combine(dir, "blaze_server.py"))) {
            SetStatus("The server files (server\\blaze_server.py) were not found.", true);
            return false;
        }
        string python = FindPython();
        if (python == null) { SetStatus("Hosting needs Python 3 (python.org). It was not found.", true); return false; }
        string args = (python.EndsWith("py.exe", StringComparison.OrdinalIgnoreCase) ? "-3 " : "") + "-u blaze_server.py" +
                      (publicIp.Length > 0 ? " --public-ip " + publicIp : "");
        try {
            var psi = new ProcessStartInfo(python, args) {
                WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            serverProcess = Process.Start(psi);
            serverProcess.EnableRaisingEvents = true;
            serverProcess.OutputDataReceived += OnServerOutput;
            serverProcess.ErrorDataReceived += OnServerOutput;
            serverProcess.BeginOutputReadLine();
            serverProcess.BeginErrorReadLine();
            serverProcess.Exited += delegate {
                BeginInvoke((Action)delegate {
                    serverState.Text = "Server: stopped"; serverState.ForeColor = Theme.Dim; stopServerButton.Visible = false; });
            };
            serverState.Text = "Server: running   (players join with " + (LanAddress() ?? "your IP") +
                               (publicIp.Length > 0 ? " or " + publicIp : "") + ")";
            serverState.ForeColor = Theme.Green;
            stopServerButton.Visible = true;
            logBox.Visible = true;
            return true;
        } catch (Exception ex) {
            SetStatus("Could not start the server: " + ex.Message, true);
            return false;
        }
    }

    void OnServerOutput(object sender, DataReceivedEventArgs e) {
        if (e.Data == null) return;
        string line = e.Data;
        try {
            BeginInvoke((Action)delegate { ServerLog(line); });
        } catch { }
    }

    void StopServer() {
        try { if (serverProcess != null && !serverProcess.HasExited) serverProcess.Kill(); } catch { }
        CloseRoom();
    }

    // ---------------------------------------------------------------- room codes (Room.cs)
    // Host: a room code for the running server, so friends join without port forwarding.
    void OpenRoom() {
        if (roomHost != null || roomOpening) return;
        roomOpening = true;
        ShowHostInfo();
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            string error;
            var room = RoomHost.Open(line => UiPost(() => ServerLog(line)), out error);
            UiPost(() => {
                roomOpening = false;
                if (room == null) {
                    ShowHostInfo();
                    SetStatus("No room code this time: " + error + ". Friends can still join with your internet address if your ports are open.", true);
                    return;
                }
                if (serverProcess == null || serverProcess.HasExited) { room.Dispose(); ShowHostInfo(); return; }   // (stopped meanwhile)
                roomHost = room;
                room.PlayersChanged += () => UiPost(() => { if (roomHost == room) ShowHostInfo(); });
                ShowHostInfo();
                if (gameMode == "host") { joinSecret = DiscordIpc.SecretPrefix + "room:" + room.Code; UpdateDiscord(); }
                SetStatus("Room code " + RoomCode.Pretty(room.Code) + ": friends join with it (Join a server), or with your Discord invite.", false);
            });
        });
    }

    void CloseRoom() {
        if (roomHost != null) { roomHost.Dispose(); roomHost = null; }
        if (hostInfo != null) ShowHostInfo();
    }

    // Join by room code: the launcher reaches the host through both routers and serves the game its
    // server on 127.0.0.1 (so it stays open while you play).
    void JoinRoom(string code) {
        if (roomJoin != null) { roomJoin.Dispose(); roomJoin = null; }
        playButton.Enabled = false;
        SetStatus("Joining room " + RoomCode.Pretty(code) + " ...", false);
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            string error;
            var j = RoomJoin.Connect(code, IPAddress.Loopback, text => UiPost(() => {
                if (text.StartsWith("[")) ServerLog(text); else SetStatus(text, false);
            }), out error);
            UiPost(() => {
                playButton.Enabled = true;
                if (j == null) { SetStatus("Couldn't join room " + RoomCode.Pretty(code) + ": " + error + ".", true); return; }
                roomJoin = j;
                j.Lost += () => UiPost(() => SetStatus("The connection to the host of room " + RoomCode.Pretty(code) + " was lost.", true));
                LaunchGame("join", "127.0.0.1");
            });
        });
    }

    void ServerLog(string line) {
        if (logBox.TextLength > 60000) logBox.Text = logBox.Text.Substring(30000);
        logBox.AppendText(line + "\r\n");
    }

    static bool PortInUse(int port) {
        try {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(ep => ep.Port == port);
        } catch { return false; }
    }

    // The Python that runs the server: the one an installed copy brings (the mod builder's), so hosting
    // needs nothing installed; else one on the PATH.
    static string FindPython() {
        if (File.Exists(ModPython)) return ModPython;
        foreach (var name in new[] { "py.exe", "python.exe" }) {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var d in path.Split(';')) {
                try {
                    string p = Path.Combine(d.Trim(), name);
                    if (File.Exists(p) && p.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) < 0) return p;
                } catch { }
            }
        }
        return null;
    }

    // ---------------------------------------------------------------- the mod, from the player's files
    // An installed game carries no EA files: its PlayStation-style mod (button art, wording, the main
    // menu's Quit to Desktop; with a PS3 copy also EA's PS3 button art and the PS3 tutorial videos) is
    // built from the player's own game files by modtools\mods\build_mod.py with the bundled Python,
    // into mods\. Again whenever the game files, the PS3 copy or the builder change (mods\mod_build.txt).
    static string ModPython { get { return Path.Combine(AppDir.Path, "python", "python.exe"); } }
    static string ModScript { get { return Path.Combine(AppDir.Path, "modtools", "mods", "build_mod.py"); } }
    static string ModDir { get { return Path.Combine(AppDir.Path, "mods"); } }
    static bool ModBuilderPresent { get { return File.Exists(ModPython) && File.Exists(ModScript); } }

    // The folder of a FIFA 10 PS3 copy that holds data0.big: the one given, its USRDIR or PS3_GAME\USRDIR.
    static string FindPs3UsrDir(string folder) {
        if (string.IsNullOrEmpty(folder)) return null;
        foreach (string d in new[] { folder, Path.Combine(folder, "USRDIR"), Path.Combine(folder, "PS3_GAME", "USRDIR") })
            try { if (File.Exists(Path.Combine(d, "data0.big"))) return d; } catch { }
        return null;
    }

    static bool SamePath(string a, string b) {
        Func<string, string> norm = p => {
            if (string.IsNullOrEmpty(p)) return "";
            try { return Path.GetFullPath(p).TrimEnd('\\', '/').ToLowerInvariant(); } catch { return p.ToLowerInvariant(); }
        };
        return norm(a) == norm(b);
    }

    // What the mod in ModDir was built from (mod_build.txt), or null.
    static Dictionary<string, string> ReadModStamp() {
        var stamp = new Dictionary<string, string>();
        try {
            foreach (string line in File.ReadAllLines(Path.Combine(ModDir, "mod_build.txt"))) {
                int eq = line.IndexOf('=');
                if (eq > 0) stamp[line.Substring(0, eq)] = line.Substring(eq + 1);
            }
        } catch { return null; }
        return stamp;
    }

    // The mod is missing, or was built from other game files, PS3 copy or builder version (a full
    // build), or another language (textOnly: only its text is rebuilt).
    bool ModNeedsBuild() { bool textOnly; return ModNeedsBuild(out textOnly); }
    bool ModNeedsBuild(out bool textOnly) {
        textOnly = false;
        if (!ModBuilderPresent) return false;
        var stamp = ReadModStamp();
        if (stamp == null) return true;
        string version = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(ModScript), @"BUILDER_VERSION\s*=\s*(\d+)").Groups[1].Value;
        Func<string, string> get = k => stamp.ContainsKey(k) ? stamp[k] : "";
        bool full = get("version") != version || !SamePath(get("data"), dataBox.Text.Trim().Trim('"')) ||
                    !SamePath(get("ps3"), FindPs3UsrDir(settings.Ps3Root) ?? "");
        bool language = get("language") != ResolvedLanguage();
        textOnly = !full && language;
        return full || language;
    }

    static string Arg(string s) { return "\"" + s + (s.EndsWith("\\") ? "\\" : "") + "\""; }

    void StartModBuild() {
        string usr = FindPs3UsrDir(settings.Ps3Root);
        bool textOnly;
        ModNeedsBuild(out textOnly);
        string language = ResolvedLanguage();
        string args = "-I -B " + Arg(ModScript) + " --data " + Arg(dataBox.Text.Trim().Trim('"')) + " --out " + Arg(ModDir) +
                      " --work " + Arg(Path.Combine(Path.GetTempPath(), "fifa10_mod_work")) + (usr != null ? " --ps3 " + Arg(usr) : "") +
                      (language.Length > 0 ? " --language " + language : "") + (textOnly ? " --text-only" : "");
        var psi = new ProcessStartInfo(ModPython, args) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppDir.Path,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        psi.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
        modLog = new List<string> { "python " + args };
        try {
            Directory.CreateDirectory(ModDir);
            modProcess = new Process { StartInfo = psi, EnableRaisingEvents = true };
            modProcess.OutputDataReceived += (o, e) => { if (e.Data != null) UiPost(() => OnModLine(e.Data)); };
            modProcess.ErrorDataReceived += (o, e) => { if (e.Data != null) UiPost(() => OnModLine(e.Data)); };
            modProcess.Exited += (o, e) => UiPost(FinishModBuild);
            modProcess.Start();
            modProcess.BeginOutputReadLine();
            modProcess.BeginErrorReadLine();
        } catch (Exception ex) {
            modLog.Add(ex.Message);
            modProcess = null;
            modBuilding = true;
            FinishModBuild();
            return;
        }
        modBuilding = true;
        isoButton.Enabled = browseButton.Enabled = dataBox.Enabled = playButton.Enabled = false;
        if (ps3Button != null) ps3Button.Enabled = ps3ClearButton.Enabled = false;
        extractBar.Fraction = 0.02;
        extractBar.Visible = true;
        dataStatus.ForeColor = Theme.Text;
        if (textOnly) {
            dataStatus.Text = "Switching the game to " + LanguageName(language) + "...";
            SetStatus("Switching the game's menus and text to " + LanguageName(language) + " (a few seconds).", false);
            return;
        }
        dataStatus.Text = "Building the PlayStation-style menus from your game files...";
        SetStatus("Building the PlayStation-style menus from your game files (once, about a minute" +
                  (usr != null ? "; longer while the PS3 tutorial videos are copied" : "") + ").", false);
    }

    void OnModLine(string line) {
        modLog.Add(line);
        if (!modBuilding) return;
        string t = line.Trim();
        string step = null;
        double at = -1;
        if (t == "text:") { step = "the menu text"; at = 0.05; }
        else if (t == "fonts:") { step = "the fonts"; at = 0.2; }
        else if (t == "buttons (playstation):") { step = "the PlayStation buttons"; at = 0.25; }
        else if (t.StartsWith("text (PlayStation tutorial subtitles)")) {
            step = FindPs3UsrDir(settings.Ps3Root) != null ? "the PS3 tutorial videos" : "the tutorial subtitles"; at = 0.55; }
        else if (t == "buttons (xbox):") { step = "the Xbox buttons"; at = 0.85; }
        else if (t.Contains("strings changed")) { step = "done"; at = 1.0; }
        if (at >= 0) {
            extractBar.Fraction = at;
            dataStatus.Text = "Building the PlayStation-style menus from your game files: " + step + "...";
        }
    }

    void FinishModBuild() {
        if (!modBuilding) return;
        int code = -1;
        if (modProcess != null) {
            try { modProcess.WaitForExit(); code = modProcess.ExitCode; } catch { }   // (all output read)
            modProcess.Dispose();
            modProcess = null;
        }
        modBuilding = false;
        isoButton.Enabled = browseButton.Enabled = dataBox.Enabled = playButton.Enabled = true;
        if (ps3Button != null) ps3Button.Enabled = ps3ClearButton.Enabled = true;
        extractBar.Visible = false;
        try { File.WriteAllLines(Path.Combine(AppDir.Path, "mod_build.log"), modLog.ToArray(), Encoding.UTF8); } catch { }
        bool ok = code == 0 && !ModNeedsBuild();
        ValidateData();
        if (closeAfterModBuild) { Environment.ExitCode = ok ? 0 : 1; Close(); return; }
        if (ok) {
            SetStatus("The PlayStation-style menus are ready.", false);
            if (playAfterModBuild) { playAfterModBuild = false; OnPlay(this, EventArgs.Empty); }
            return;
        }
        string tail = string.Join("\r\n", modLog.Skip(Math.Max(0, modLog.Count - 6)).ToArray());
        var r = MessageBox.Show(this, "Building the PlayStation-style menus from your game files didn't work:\r\n\r\n" + tail +
                                "\r\n\r\n(The whole report is in mod_build.log.) Play with the game's original menus this time?",
                                "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        bool play = playAfterModBuild;
        playAfterModBuild = false;
        if (r == DialogResult.Yes) {
            skipModThisRun = true;
            if (play) OnPlay(this, EventArgs.Empty);
        } else {
            SetStatus("The PlayStation-style menus weren't built (see mod_build.log).", true);
        }
    }

    // (testing: "FIFA 10 Launcher.exe" --build-mod builds the mod with the saved settings, then exits)
    public void BuildModAndExit() {
        Shown += delegate {
            if (!ModNeedsBuild()) { Environment.ExitCode = ModBuilderPresent ? 0 : 2; Close(); return; }
            closeAfterModBuild = true;
            StartModBuild();
            if (!modBuilding) Close();
        };
    }

    void UpdatePs3Label() {
        if (ps3Label == null) return;
        string usr = FindPs3UsrDir(settings.Ps3Root);
        if (usr != null) {
            ps3Label.Text = "PS3 copy: " + settings.Ps3Root;
            ps3Label.ForeColor = Theme.Green;
        } else {
            ps3Label.Text = settings.Ps3Root.Length > 0 ? "PS3 copy not found: " + settings.Ps3Root
                                                         : "Optional: your FIFA 10 PS3 copy (disc image or folder) adds EA's PS3 button art and tutorial videos";
            ps3Label.ForeColor = settings.Ps3Root.Length > 0 ? Theme.Red : Theme.Dim;
        }
        ps3ClearButton.Visible = settings.Ps3Root.Length > 0;
    }

    void SetPs3Root(string folder) {
        settings.Ps3Root = folder;
        settings.Save();
        UpdatePs3Label();
        if (ModNeedsBuild() && ValidateData())
            SetStatus("The PlayStation-style menus are rebuilt " + (folder.Length > 0 ? "with your PS3 copy" : "without the PS3 copy") +
                      " when you press Play.", false);
    }

    // "PS3 copy...": a disc image (copied out once: StartPs3Extract) or a folder.
    void OnPs3(object sender, EventArgs e) {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Disc image (.iso)...", null, delegate { ChoosePs3Iso(); });
        menu.Items.Add("Folder...", null, delegate { ChoosePs3Folder(); });
        menu.Show(ps3Button, new Point(0, ps3Button.Height));
    }

    void ChoosePs3Iso() {
        using (var dlg = new OpenFileDialog()) {
            dlg.Title = "Select your FIFA 10 PS3 disc image";
            dlg.Filter = "PS3 disc image (*.iso)|*.iso|All files (*.*)|*.*";
            if (dlg.ShowDialog(this) == DialogResult.OK) StartPs3Extract(dlg.FileName);
        }
    }

    void ChoosePs3Folder() {
        using (var dlg = new FolderBrowserDialog()) {
            dlg.Description = "Select your FIFA 10 PS3 copy: its folder with PS3_GAME (or PS3_GAME\\USRDIR). " +
                              "EA's PS3 button art and the PS3 tutorial videos are taken from it.";
            dlg.ShowNewFolderButton = false;
            if (Directory.Exists(settings.Ps3Root)) dlg.SelectedPath = settings.Ps3Root;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            if (FindPs3UsrDir(dlg.SelectedPath) == null) {
                MessageBox.Show(this, "That folder isn't a FIFA 10 PS3 copy (no data0.big in it, in USRDIR or in PS3_GAME\\USRDIR).\r\n\r\n" +
                                "Choose the folder that holds PS3_GAME, from a PS3 copy of FIFA 10.",
                                "FIFA 10 Launcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SetPs3Root(dlg.SelectedPath);
        }
    }

    // ---------------------------------------------------------------- ISO extraction
    // The discs this port runs: FIFA Soccer 10 (USA), whose code it is recompiled from, and the three
    // FIFA 10 (Europe) discs, the same build of the game (game/src/disc_compat.cpp). Another version's
    // code differs, and the recompiled game can't run it. {default.xex SHA-1, fifadllzf.xex SHA-1, name}
    static readonly string[][] KnownDiscs = {
        new[] { "2d7fe58bb8be6553bdd4d70a33c1bb88227ca3c7", "e6df51f65207560304cfd8631bfcf85d820e6a0e", "FIFA Soccer 10 (USA)" },
        new[] { "4afbc5e9a34a424f02e01778300794a7e14293fd", "30f61ad1fb709503091d982b7c092f46be603468", "FIFA 10 (Europe) English, Polish, Russian" },
        new[] { "a71a123ed3a6236e765debddee52ccae6ecdaf13", "cbc745ee518e23d5c5017928fc91c52ae8c1737f", "FIFA 10 (Europe) French, German, Italian" },
        new[] { "bb947d3404221394fc09d45de52e24f2e0229d47", "d9a78aafb267e491cef21eadbd9478361d574342", "FIFA 10 (Europe) Spanish, Czech, Hungarian" },
    };

    static string KnownDisc(string exeSha1, string dllSha1) {
        var d = KnownDiscs.FirstOrDefault(k => k[0] == exeSha1 && k[1] == dllSha1);
        return d == null ? null : d[2];
    }

    static bool IsIsoPath(string p) {
        return p.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) && File.Exists(p);
    }

    static string Gb(long bytes) { return (bytes / 1e9).ToString("0.0") + " GB"; }

    void OnIso(object sender, EventArgs e) {
        using (var dlg = new OpenFileDialog()) {
            dlg.Title = "Select your FIFA 10 disc image";
            dlg.Filter = "Xbox 360 disc image (*.iso)|*.iso|All files (*.*)|*.*";
            string current = dataBox.Text.Trim().Trim('"');
            if (IsIsoPath(current)) dlg.FileName = current;
            else dlg.InitialDirectory = AppDir.Path;
            if (dlg.ShowDialog(this) == DialogResult.OK) StartIsoExtract(dlg.FileName);
        }
    }

    void EnableIsoDrop(Control c) {
        c.AllowDrop = true;
        c.DragEnter += (s, e) => { e.Effect = DroppedIso(e) != null && !extracting ? DragDropEffects.Copy : DragDropEffects.None; };
        c.DragDrop += (s, e) => { string p = DroppedIso(e); if (p != null) StartIsoExtract(p); };
        foreach (Control child in c.Controls) EnableIsoDrop(child);
    }

    static string DroppedIso(DragEventArgs e) {
        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        return paths != null && paths.Length == 1 && IsIsoPath(paths[0]) ? paths[0] : null;
    }

    void StartIsoExtract(string iso) {
        if (extracting) return;
        bool thenPlay = playAfterExtract;
        playAfterExtract = false;
        XboxIso image = null;
        List<XboxIso.Entry> files;
        try {
            image = XboxIso.Open(iso);
            if (image == null) {
                if (IsPs3Iso(iso)) { StartPs3Extract(iso); return; }   // (a PS3 copy: see Ps3Iso.cs)
                MessageBox.Show(this, Path.GetFileName(iso) + " isn't an Xbox 360 disc image.", "FIFA 10 Launcher",
                                MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            files = image.Files();
        } catch (Exception ex) {
            if (image != null) image.Dispose();
            MessageBox.Show(this, "Couldn't read " + Path.GetFileName(iso) + ":\r\n" + ex.Message, "FIFA 10 Launcher",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        bool started = false;
        try {
            Func<string, XboxIso.Entry> find = name => files.FirstOrDefault(f => string.Equals(f.Path, name, StringComparison.OrdinalIgnoreCase));
            XboxIso.Entry exe = find("default.xex"), dll = find("fifadllzf.xex"), data0 = find("data0.big");
            if (exe == null || dll == null || data0 == null) {
                MessageBox.Show(this, Path.GetFileName(iso) + " isn't a FIFA 10 disc (no default.xex, fifadllzf.xex and data0.big on it).",
                                "FIFA 10 Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (KnownDisc(XboxIso.Sha1(image.ReadFile(exe)), XboxIso.Sha1(image.ReadFile(dll))) == null) {
                var r = MessageBox.Show(this, "This is a different version of FIFA 10 than the ones this port runs (FIFA Soccer 10 " +
                                        "USA, and the three FIFA 10 Europe discs: English/Polish/Russian, French/German/Italian, " +
                                        "Spanish/Czech/Hungarian). Its game code differs, so it will most likely not start.\r\n\r\n" +
                                        "Extract it anyway?", "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) return;
            }
            // (the console's system update is not part of the game)
            files = files.Where(f => !f.Path.StartsWith("$SystemUpdate\\", StringComparison.OrdinalIgnoreCase)).ToList();
            long total = files.Sum(f => f.Size);

            string dest = Path.Combine(AppDir.Path, "game");
            var where = MessageBox.Show(this, "Extract the game files (" + Gb(total) + ") into\r\n\r\n    " + dest + "\r\n\r\n" +
                                        "Yes: extract them there.\r\nNo: choose another folder.",
                                        "FIFA 10 Launcher", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (where == DialogResult.Cancel) return;
            if (where == DialogResult.No) {
                using (var dlg = new FolderBrowserDialog()) {
                    dlg.Description = "Choose a folder for the FIFA 10 game files (" + Gb(total) + ")";
                    dlg.ShowNewFolderButton = true;
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    dest = dlg.SelectedPath;
                }
            }
            // room for what isn't there yet (an earlier, stopped extraction's files are kept)
            long needed = 0;
            foreach (var f in files) {
                string path = Path.Combine(dest, f.Path);
                if (!(File.Exists(path) && new FileInfo(path).Length == f.Size)) needed += f.Size;
            }
            try {
                long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dest))).AvailableFreeSpace;
                if (free < needed + (64L << 20)) {
                    MessageBox.Show(this, "Not enough free space on that drive: the game files need " + Gb(needed) +
                                    ", and " + Gb(free) + " is free.", "FIFA 10 Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            } catch { }   // (a network path: no free space figure; the copy reports a full disk)

            extracting = true;
            cancelExtract = false;
            isoButton.Enabled = browseButton.Enabled = dataBox.Enabled = false;
            extractBar.Fraction = 0;
            extractBar.Visible = true;
            dataStatus.ForeColor = Theme.Text;
            dataStatus.Text = "Extracting the game files...";
            SetStatus("Extracting FIFA 10 from " + Path.GetFileName(iso) + ". This takes a few minutes, once.", false);
            var img = image;
            var list = files;
            string target = dest;
            extractThread = new System.Threading.Thread(() => ExtractFiles(img, list, target, total)) { IsBackground = true };
            extractThread.Start();
            started = true;
            playAfterExtract = thenPlay;
        } finally {
            if (!started) image.Dispose();
        }
    }

    // (extraction thread) Each file goes to <name>.part, renamed when complete: a stopped run leaves
    // no half files, and the next one skips what is already there.
    void ExtractFiles(XboxIso image, List<XboxIso.Entry> files, string dest, long total) {
        string error = null;
        bool complete = false;
        long copied = 0;
        var lastReport = DateTime.MinValue;
        try {
            foreach (var f in files) {
                string path = Path.Combine(dest, f.Path);
                if (File.Exists(path) && new FileInfo(path).Length == f.Size) { copied += f.Size; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string part = path + ".part";
                bool finished;
                using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) {
                    string name = f.Path;
                    finished = image.CopyFile(f, output, n => {
                        copied += n;
                        if ((DateTime.UtcNow - lastReport).TotalMilliseconds < 150) return;
                        lastReport = DateTime.UtcNow;
                        long c = copied;
                        UiPost(() => ShowExtractProgress(name, c, total));
                    }, () => cancelExtract);
                }
                if (!finished) { try { File.Delete(part); } catch { } break; }
                if (File.Exists(path)) File.Delete(path);
                File.Move(part, path);
            }
            complete = !cancelExtract;
        } catch (Exception ex) {
            error = ex is IOException && (Marshal.GetHRForException(ex) & 0xFFFF) == 112 ? "The drive is full." : ex.Message;
        } finally {
            image.Dispose();
        }
        UiPost(() => FinishExtract(dest, complete, error));
    }

    void UiPost(Action a) {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { }   // (the launcher closing meanwhile)
    }

    void ShowExtractProgress(string file, long copied, long total) {
        if (!extracting) return;
        extractBar.Fraction = total > 0 ? (double)copied / total : 0;
        dataStatus.Text = "Extracting: " + Gb(copied) + " of " + Gb(total) + " (" + (int)(extractBar.Fraction * 100) + "%)   " + file;
    }

    void FinishExtract(string dest, bool complete, string error) {
        extracting = false;
        if (!complete) playAfterExtract = false;
        isoButton.Enabled = browseButton.Enabled = dataBox.Enabled = true;
        extractBar.Visible = false;
        if (complete) {
            dataBox.Text = dest;
            settings.DataRoot = dest;
            settings.Save();
            SetStatus("FIFA 10 is ready. Press Play. (The launcher uses the extracted files: you can keep or delete the ISO.)", false);
            if (playAfterExtract) {
                playAfterExtract = false;
                ValidateData();
                OnPlay(this, EventArgs.Empty);
                return;
            }
        } else if (error != null) {
            SetStatus("Extracting stopped: " + error, true);
            MessageBox.Show(this, "Extracting the game files stopped:\r\n" + error + "\r\n\r\nChoosing the ISO again continues where it stopped.",
                            "FIFA 10 Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
        } else {
            SetStatus("Extracting stopped. Choosing the ISO again continues where it stopped.", false);
        }
        ValidateData();
    }

    // ---------------------------------------------------------------- PS3 copy from a disc image
    // Copies what the mod builder uses (Ps3Iso.cs) into <launcher>\ps3_copy once; that folder becomes the
    // PS3 copy. Encrypted (Redump) images need the disc's .dkey: one beside the image is found by itself.
    static string Ps3CopyDir { get { return Path.Combine(AppDir.Path, "ps3_copy"); } }
    bool closeAfterPs3Extract;   // (testing: --extract-ps3)

    static bool IsPs3Iso(string path) {
        try { using (var p = Ps3Iso.Open(path)) return p != null; } catch { return false; }
    }

    static bool Ps3Wanted(string path) {
        string p = path.ToLowerInvariant();
        return p == @"ps3_game\usrdir\data0.big" || p == @"ps3_game\usrdir\data1.big" ||
               (p.StartsWith(@"ps3_game\usrdir\data\movies\") && p.EndsWith(".vp6"));
    }

    // A disc key that decrypts the image (its data0.big then starts "BIG"): the USA and European discs'
    // keys are built in (Ps3Iso.KnownKeys); for another release, a .dkey beside the image (its own name
    // first), else one the player picks. An image decrypted already (PS3Dec keeps the encrypted regions'
    // list in sector 0) needs none.
    bool FindDiscKey(Ps3Iso image, Ps3Iso.Entry probe, string iso, bool ask) {
        Func<byte[], bool> isBig = s => s != null && s[0] == 'B' && s[1] == 'I' && s[2] == 'G';
        string disc = image.DiscId.Length > 0 ? " (disc " + image.DiscId + ")" : "";
        // the image itself first: decrypted already, unfinished or unreadable?
        byte[] raw;
        try { raw = image.RawFirstSector(probe); }
        catch (Exception ex) { if (ask) Ps3ImageProblem(image, iso, ex.Message); return false; }
        if (isBig(raw)) { image.MarkDecrypted(); return true; }
        if (raw != null && raw.All(b => b == 0)) {
            if (ask) Ps3ImageProblem(image, iso, "The part of it that holds the game's data is empty (all zeros), as in a download that hasn't finished.");
            return false;
        }
        // the built-in keys: this disc's by its ID, then each (a header may be unreadable or changed)
        Func<byte[], bool> fits = k => {
            try { image.SetKey(k); return isBig(image.FirstSector(probe)); } catch { return false; }
        };
        byte[] known;
        bool knownDisc = Ps3Iso.KnownKeys.TryGetValue(image.DiscId, out known);
        if (knownDisc && fits(known)) return true;
        foreach (byte[] k in Ps3Iso.KnownKeys.Values) if (fits(k)) return true;
        if (knownDisc) {
            // (every copy of this disc has the same key: when it doesn't fit, the image is damaged)
            if (ask) Ps3ImageProblem(image, iso, "Its game data doesn't decrypt, so the image is damaged or was changed.");
            return false;
        }
        string why = null;   // (why the last key file couldn't be tried, if it couldn't)
        Func<string, bool> fileFits = path => {
            why = null;
            byte[] file;
            try {
                if (!File.Exists(path)) return false;
                if (new FileInfo(path).Length > 1 << 16) { why = Path.GetFileName(path) + " isn't a disc key: a .dkey file is 32 characters long."; return false; }
                file = File.ReadAllBytes(path);
            } catch (Exception ex) { why = "Couldn't read " + Path.GetFileName(path) + ": " + ex.Message; return false; }
            var keys = Ps3Iso.KeysFrom(file);
            if (keys.Count == 0) { why = Path.GetFileName(path) + " has no disc key in it: a .dkey holds 32 hex digits (0-9 and A-F)."; return false; }
            try {
                foreach (byte[] k in keys) { image.SetKey(k); if (isBig(image.FirstSector(probe))) return true; }
            } catch (Exception ex) { why = "Couldn't check the key: " + ex.GetType().Name + ": " + ex.Message; }
            return false;
        };
        var candidates = new List<string> { Path.ChangeExtension(iso, ".dkey") };
        try { candidates.AddRange(Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(iso)), "*.dkey")); } catch { }
        foreach (string c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            if (fileFits(c)) return true;
        while (ask) {
            var r = MessageBox.Show(this, Path.GetFileName(iso) + disc + " is encrypted, as PS3 disc images from Redump are. The launcher " +
                                    "unlocks FIFA 10's USA and European discs by itself; this one needs its disc key (a .dkey file, " +
                                    "also from Redump).\r\n\r\nChoose the .dkey file now?",
                                    "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r != DialogResult.Yes) return false;
            using (var dlg = new OpenFileDialog()) {
                dlg.Title = "Select the disc key (.dkey) of " + Path.GetFileName(iso);
                dlg.Filter = "Disc key (*.dkey)|*.dkey|All files (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return false;
                if (fileFits(dlg.FileName)) return true;
            }
            string text = why ?? "That key doesn't unlock this disc image" + disc + ".\r\n\r\nEvery PS3 release has its own key. " +
                          "Choose the .dkey made for this exact disc" + (image.DiscId.Length > 0 ? " (" + image.DiscId + "; Redump lists its key)" : "") + ".";
            MessageBox.Show(this, text + Ps3SizeNote(image), "FIFA 10 Launcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        return false;
    }

    // The Redump images of FIFA 10 for PS3, by disc ID: their size in bytes. Another size means another dump
    // of the disc, or a copy that didn't finish.
    static readonly Dictionary<string, long> Ps3RedumpSizes = new Dictionary<string, long> {
        { "BLUS-30385", 7639531520L },    // FIFA Soccer 10 (USA) (En,Fr,Es)
        { "BLES-00615", 10329325568L },   // FIFA 10 (Europe, Asia) (En,Fr,De,Es,It,Nl,Pt,Sv,No,Da,Pl,Ru,Cs,Hu)
    };

    static string Ps3SizeNote(Ps3Iso image) {
        long want;
        if (!Ps3RedumpSizes.TryGetValue(image.DiscId, out want) || image.Length == want) return "";
        return "\r\n\r\nThis image is " + image.Length.ToString("N0") + " bytes, but the Redump image of " + image.DiscId + " is " +
               want.ToString("N0") + " bytes: " + (image.Length < want ? "this copy looks unfinished (the download or copy stopped early)."
                                                                       : "this is a different dump of the disc.");
    }

    void Ps3ImageProblem(Ps3Iso image, string iso, string detail) {
        MessageBox.Show(this, "There's a problem with " + Path.GetFileName(iso) + ": " + detail + Ps3SizeNote(image) +
                        "\r\n\r\nDownload or copy the disc image again.", "FIFA 10 Launcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void StartPs3Extract(string iso) {
        if (extracting) return;
        bool ask = !closeAfterPs3Extract;
        Action<string> fail = text => {
            if (ask) MessageBox.Show(this, text, "FIFA 10 Launcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else { modLog.Add(text); FinishPs3Extract(null, false, text); }
        };
        if (!ModBuilderPresent) {
            fail("A PS3 copy is used when the launcher builds the PlayStation-style menus, which an installed FIFA 10 PC does.");
            return;
        }
        Ps3Iso image = null;
        bool started = false;
        try {
            image = Ps3Iso.Open(iso);
            if (image == null) { fail(Path.GetFileName(iso) + " isn't a PS3 disc image."); return; }
            var files = image.Files();
            var wanted = files.Where(f => Ps3Wanted(f.Path)).ToList();
            var data0 = wanted.FirstOrDefault(f => f.Path.EndsWith(@"USRDIR\data0.big", StringComparison.OrdinalIgnoreCase));
            if (data0 == null || !wanted.Any(f => f.Path.EndsWith(@"USRDIR\data1.big", StringComparison.OrdinalIgnoreCase))) {
                fail(Path.GetFileName(iso) + " isn't a FIFA 10 PS3 disc (no data0.big and data1.big in PS3_GAME\\USRDIR).");
                return;
            }
            if (image.Encrypted && !FindDiscKey(image, data0, iso, ask)) {
                if (!ask) fail("no disc key (.dkey) beside " + iso);
                return;
            }
            long total = wanted.Sum(f => f.Size), needed = 0;
            string dest = Ps3CopyDir;
            foreach (var f in wanted) {
                string path = Path.Combine(dest, f.Path);
                if (!(File.Exists(path) && new FileInfo(path).Length == f.Size)) needed += f.Size;
            }
            try {
                long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dest))).AvailableFreeSpace;
                if (free < needed + (64L << 20)) {
                    fail("Not enough free space: the PS3 button art and tutorial videos need " + Gb(needed) + ", and " + Gb(free) + " is free.");
                    return;
                }
            } catch { }
            extracting = true;
            cancelExtract = false;
            isoButton.Enabled = browseButton.Enabled = dataBox.Enabled = false;
            ps3Button.Enabled = ps3ClearButton.Enabled = false;
            extractBar.Fraction = 0;
            extractBar.Visible = true;
            ps3Label.ForeColor = Theme.Text;
            ps3Label.Text = "Copying from the PS3 disc image...";
            SetStatus("Copying EA's PS3 button art and tutorial videos from " + Path.GetFileName(iso) + " (" + Gb(total) + ", once).", false);
            var img = image;
            extractThread = new System.Threading.Thread(() => ExtractPs3Files(img, wanted, dest, total)) { IsBackground = true };
            extractThread.Start();
            started = true;
        } catch (Exception ex) {
            fail("Couldn't read " + Path.GetFileName(iso) + ":\r\n" + ex.Message);
        } finally {
            if (!started && image != null) image.Dispose();
        }
    }

    // (extraction thread) as ExtractFiles: .part files, renamed when complete
    void ExtractPs3Files(Ps3Iso image, List<Ps3Iso.Entry> files, string dest, long total) {
        string error = null;
        bool complete = false;
        long copied = 0;
        var lastReport = DateTime.MinValue;
        try {
            foreach (var f in files) {
                string path = Path.Combine(dest, f.Path);
                if (File.Exists(path) && new FileInfo(path).Length == f.Size) { copied += f.Size; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string part = path + ".part";
                bool finished;
                using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) {
                    string name = Path.GetFileName(f.Path);
                    finished = image.CopyFile(f, output, n => {
                        copied += n;
                        if ((DateTime.UtcNow - lastReport).TotalMilliseconds < 150) return;
                        lastReport = DateTime.UtcNow;
                        long c = copied;
                        UiPost(() => {
                            if (!extracting) return;
                            extractBar.Fraction = total > 0 ? (double)c / total : 0;
                            ps3Label.Text = "Copying from the PS3 disc image: " + Gb(c) + " of " + Gb(total) + "   " + name;
                        });
                    }, () => cancelExtract);
                }
                if (!finished) { try { File.Delete(part); } catch { } break; }
                if (File.Exists(path)) File.Delete(path);
                File.Move(part, path);
            }
            complete = !cancelExtract;
        } catch (Exception ex) {
            error = ex is IOException && (Marshal.GetHRForException(ex) & 0xFFFF) == 112 ? "The drive is full." : ex.Message;
        } finally {
            image.Dispose();
        }
        UiPost(() => FinishPs3Extract(dest, complete, error));
    }

    void FinishPs3Extract(string dest, bool complete, string error) {
        extracting = false;
        isoButton.Enabled = browseButton.Enabled = dataBox.Enabled = true;
        if (ps3Button != null) ps3Button.Enabled = ps3ClearButton.Enabled = true;
        extractBar.Visible = false;
        if (complete) {
            SetPs3Root(dest);
            SetStatus("Your PS3 copy is ready: the PlayStation-style menus are rebuilt with it when you press Play.", false);
        } else if (error != null) {
            UpdatePs3Label();
            SetStatus("Copying from the PS3 disc image stopped: " + error, true);
            if (!closeAfterPs3Extract)
                MessageBox.Show(this, "Copying from the PS3 disc image stopped:\r\n" + error, "FIFA 10 Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
        } else {
            UpdatePs3Label();
            SetStatus("Copying from the PS3 disc image stopped. Choosing it again continues where it stopped.", false);
        }
        if (closeAfterPs3Extract) { Environment.ExitCode = complete ? 0 : 1; Close(); }
    }

    // (testing: "FIFA 10 Launcher.exe" --extract-ps3 <iso> copies the PS3 copy without questions, then exits)
    public void ExtractPs3AndExit(string iso) {
        closeAfterPs3Extract = true;
        Shown += delegate { StartPs3Extract(iso); };
    }

    void SetStatus(string text, bool error) {
        statusLabel.Text = text;
        statusLabel.ForeColor = error ? Theme.Red : Theme.Dim;
    }

    // ---------------------------------------------------------------- Discord
    void InitDiscord() {
        string id = settings.DiscordAppId;
        if (string.IsNullOrEmpty(id) || id == "off") {
            discordState.Text = string.IsNullOrEmpty(id) ? "Discord: no application id" : "";
            return;
        }
        DiscordIpc.Register(id);
        discord = new DiscordIpc(id, this);
        discord.ConnectionChanged += c => {
            discordState.Text = c ? "● Discord connected" + (discord.UserName != null ? " (" + discord.UserName + ")" : "") : "Discord not running";
            discordState.ForeColor = c ? Theme.Green : Theme.Dim;
        };
        discord.Join += OnDiscordJoin;
        discord.JoinRequest += (userId, name) => {
            var toast = new JoinRequestToast(name, ok => { if (discord != null) discord.AnswerJoinRequest(userId, ok); });
            toast.Show();
        };
        discordState.Text = "Discord not running";
        statusTimer = new System.Windows.Forms.Timer { Interval = 15000 };
        statusTimer.Tick += delegate { PollServerStatus(); };
        statusTimer.Start();
        UpdateDiscord();
    }

    bool GameRunning() { return gameProcess != null && !gameProcess.HasExited; }

    // asks the server what this player is doing (in the background)
    void PollServerStatus() {
        if (discord == null || !GameRunning() || gameMode == "offline" || gameServerIp == null) return;
        string ip = gameServerIp;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            var st = ServerStatus.Query(ip);
            try { BeginInvoke((Action)delegate { if (st != null) lastStatus = st; UpdateDiscord(); }); } catch { }
        });
    }

    void UpdateDiscord() {
        if (discord == null) return;
        if (!GameRunning()) { discord.SetActivity(null); return; }
        var a = new Dictionary<string, object> {
            { "timestamps", new Dictionary<string, object> { { "start", gameStartUnix } } },
            { "assets", new Dictionary<string, object> { { "large_image", "fifa10" }, { "large_text", "FIFA 10" } } },
        };
        if (gameMode == "offline") {
            a["details"] = "Playing offline";
        } else {
            a["details"] = gameMode == "host" ? "Hosting online games" : "Playing online";
            var me = lastStatus != null ? lastStatus.Find(settings.Username) : null;
            string vs = me != null && me.Vs.Length > 0 ? " vs " + string.Join(", ", me.Vs) : "";
            a["state"] = me == null ? "In the online menus"
                       : me.State == "match" ? "In a match" + vs
                       : me.State == "lobby" ? "Starting a match" + vs
                       : me.State == "searching" ? "Looking for an opponent"
                       : "In the online menus";
            if (joinSecret != null) {
                // party: everyone on this server; Discord shows "(1 of 2)" and Ask to Join / invites
                int n = Math.Max(1, lastStatus != null ? lastStatus.Players.Count : 1);
                a["party"] = new Dictionary<string, object> {
                    { "id", "fifa10-" + joinSecret.GetHashCode().ToString("x8") },
                    { "size", new object[] { n, Math.Max(2, n) } } };
                a["secrets"] = new Dictionary<string, object> { { "join", joinSecret } };
            }
        }
        discord.SetActivity(a);
    }

    // A friend's invite was accepted (or Join clicked) in Discord: join their server.
    void OnDiscordJoin(string secret) {
        if (!secret.StartsWith(DiscordIpc.SecretPrefix)) return;
        string addr = secret.Substring(DiscordIpc.SecretPrefix.Length).Trim();
        // "room:<code>": the host's room code (Room.cs), else a server address
        if (addr.StartsWith("room:")) {
            string code = RoomCode.Parse(addr.Substring(5));
            if (code == null) return;
            addr = RoomCode.Pretty(code);
        }
        if (addr.Length == 0) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (GameRunning()) {
            if (gameMode == "join" && string.Equals(settings.ServerAddress, addr, StringComparison.OrdinalIgnoreCase)) return;
            var r = MessageBox.Show(this, "Join the FIFA 10 game at " + addr + "?\r\n\r\nFIFA 10 will restart to connect.",
                                    "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return;
            try { gameProcess.Kill(); gameProcess.WaitForExit(5000); } catch { }
        }
        mode = "join";
        serverBox.Text = addr;
        UpdateMode();
        SetStatus("Joining " + addr + " from Discord ...", false);
        OnPlay(this, EventArgs.Empty);
    }

    // ---------------------------------------------------------------- updates (Updater.cs)
    // On start (and when "Check for updates" is ticked): ask GitHub for a newer release.
    void ShowUpdateState() {
        if (updateLabel == null || updating) return;
        // the launcher an update just installed: say so once
        if (settings.UpdatedTo.Length > 0 && Updater.TagVersion(settings.UpdatedTo) == Updater.Current) {
            SetStatus("Updated to version " + BuildInfo.Version + ".", false);
            settings.UpdatedTo = "";
            settings.Save();
        }
        updateButton.Visible = false;
        pendingUpdate = null;
        if (!settings.CheckUpdates) { ShowVersion(""); return; }
        updateLabel.Text = "Checking for updates ...";
        updateLabel.ForeColor = Theme.Dim;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            UpdateInfo found = null;
            bool failed = false;
            try { found = Updater.Check(); } catch { failed = true; }
            Ui(delegate {
                if (!settings.CheckUpdates || updating) return;
                // (a release whose launcher still says an older version: installed once, not offered again)
                if (found != null && found.Tag == settings.UpdatedTo) found = null;
                if (found == null) { ShowVersion(failed ? "" : ", up to date"); return; }
                pendingUpdate = found;
                updateLabel.Text = "Update available: version " + found.Version.ToString(3) + " (" + Mb(found.Size) + ")";
                updateLabel.ForeColor = Color.White;
                updateButton.Visible = true;
            });
        });
    }

    void ShowVersion(string suffix) {
        updateLabel.Text = "Version " + BuildInfo.Version + suffix;
        updateLabel.ForeColor = Theme.Dim;
        updateButton.Visible = false;
    }

    static string Mb(long bytes) { return bytes > 0 ? (bytes / 1e6).ToString("0") + " MB" : "size unknown"; }

    void Ui(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { } }

    // Why the files can't be replaced right now, or null.
    string UpdateBlocker() {
        if (gameProcess != null && !gameProcess.HasExited) return "Close FIFA 10 first.";
        string prefix = AppDir.Path.TrimEnd('\\') + "\\";
        foreach (var p in Process.GetProcessesByName("fifa10")) {
            try { if (p.MainModule.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "Close FIFA 10 first."; } catch { }
        }
        if (serverProcess != null && !serverProcess.HasExited) return "Stop your server first (the Stop server button).";
        if (modBuilding) return "Wait until the PlayStation-style menus are built.";
        if (extracting) return "Wait until the game files are extracted.";
        return null;
    }

    void OnUpdate(object sender, EventArgs e) {
        var u = pendingUpdate;
        if (u == null || updating) return;
        string blocker = UpdateBlocker();
        if (blocker != null) { MessageBox.Show(this, blocker, "FIFA 10 Launcher", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (MessageBox.Show(this, "Download and install FIFA 10 PC " + u.Version.ToString(3) + " (" + Mb(u.Size) + ") from GitHub?\r\n\r\n" +
                            "The launcher restarts when it's done. Your settings, game files and saves are kept.",
                            "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        updating = true;
        cancelUpdate = false;
        updateButton.Enabled = playButton.Enabled = updateCheck.Enabled = false;
        updateLabel.Text = "Downloading the update ...";
        var last = DateTime.MinValue;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            string error = null;
            try {
                string setup = Updater.Download(u, (done, total) => {
                    if ((DateTime.UtcNow - last).TotalMilliseconds < 200) return;
                    last = DateTime.UtcNow;
                    string text = "Downloading the update: " + (total > 0 ? (100 * done / total) + "% of " + Mb(total) : Mb(done));
                    Ui(delegate { updateLabel.Text = text; });
                }, () => cancelUpdate);
                Ui(delegate { updateLabel.Text = "Installing the update ..."; });
                Updater.Apply(setup, u);
            } catch (OperationCanceledException) {
                error = "";
            } catch (Exception ex) {
                error = ex.Message;
            }
            Ui(delegate { FinishUpdate(u, error); });
        });
    }

    void FinishUpdate(UpdateInfo u, string error) {
        updating = false;
        if (error != null) {
            Updater.CleanUp();
            updateButton.Enabled = playButton.Enabled = updateCheck.Enabled = true;
            updateLabel.Text = "Update available: version " + u.Version.ToString(3) + " (" + Mb(u.Size) + ")";
            if (error.Length > 0)
                SetStatus("The update didn't install: " + error.TrimEnd('.') + ". Try again, or get the new setup from the GitHub releases page.", true);
            return;
        }
        // the new launcher takes over (OnClosing saves the settings first; FormClosed starts it)
        settings.UpdatedTo = u.Tag;
        restartAfterClose = true;
        Close();
    }

    static void StartNewLauncher() {
        try { Process.Start(new ProcessStartInfo(Application.ExecutablePath) { WorkingDirectory = AppDir.Path, UseShellExecute = false }); } catch { }
    }

    void OnClosing(object sender, FormClosingEventArgs e) {
        if (updating) {
            var r = MessageBox.Show(this, "The update is still downloading. Stop it?", "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) { e.Cancel = true; return; }
            cancelUpdate = true;
        }
        if (roomJoin != null && GameRunning()) {
            var r = MessageBox.Show(this, "You joined a room with its code: the launcher carries your connection to the host. " +
                                    "Closing it disconnects you from the online game.\r\n\r\nClose anyway?",
                                    "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) { e.Cancel = true; return; }
        }
        if (serverProcess != null && !serverProcess.HasExited) {
            var r = MessageBox.Show(this, "Closing the launcher stops your server. Players connected to it will be disconnected.\r\n\r\nClose anyway?",
                                    "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) { e.Cancel = true; return; }
            StopServer();
        }
        if (modBuilding && !closeAfterModBuild) {
            var r = MessageBox.Show(this, "The PlayStation-style menus are still being built. Stop?\r\n\r\n" +
                                    "They are built again the next time you press Play.",
                                    "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) { e.Cancel = true; return; }
            try { if (modProcess != null && !modProcess.HasExited) modProcess.Kill(); } catch { }
        }
        if (extracting) {
            var r = MessageBox.Show(this, "The game files are still being extracted. Stop?\r\n\r\n" +
                                    "What is done so far is kept: choosing the ISO again continues where it stopped.",
                                    "FIFA 10 Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) { e.Cancel = true; return; }
            cancelExtract = true;
            if (extractThread != null) extractThread.Join(5000);
        }
        if (statusTimer != null) statusTimer.Stop();
        if (discord != null) { discord.Dispose(); discord = null; }
        Upnp.ClosePorts();
        CloseRoom();
        if (roomJoin != null) { roomJoin.Dispose(); roomJoin = null; }
        settings.DataRoot = dataBox.Text.Trim().Trim('"');
        settings.Username = userBox.Text.Trim();
        settings.Mode = CurrentMode();
        settings.ServerAddress = serverBox.Text.Trim();
        settings.PublicIp = publicBox.Text.Trim();
        settings.Save();
    }
}

// ------------------------------------------------------------------------------------ Windows Firewall
// Through Windows Firewall's own API (HNetCfg.FwPolicy2). Reading the rules needs no administrator
// rights; Setup runs in this launcher started again as administrator (LauncherForm.EnsureFirewallRules).
static class Firewall {
    const string RuleName = "FIFA 10 Server";
    const int Inbound = 1, Block = 0, Allow = 1, Tcp = 6, Udp = 17, AllProfiles = 0x7FFFFFFF;

    static dynamic Policy() { return Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")); }

    static bool IsFor(dynamic rule, string program) {
        string app = rule.ApplicationName;
        return app != null && string.Equals(Environment.ExpandEnvironmentVariables(app), program, StringComparison.OrdinalIgnoreCase);
    }

    static bool IsInboundBlock(dynamic rule) {
        return (int)rule.Direction == Inbound && (int)rule.Action == Block && (bool)rule.Enabled;
    }

    // An enabled inbound Block rule for this program. Windows makes those when its "allow this app on the
    // network" prompt is answered with only Private ticked, and a Block rule beats every Allow rule, so on a
    // network Windows calls Public nobody from outside could connect.
    public static bool Blocked(string program) {
        try {
            foreach (dynamic r in Policy().Rules)
                if (IsInboundBlock(r) && IsFor(r, program)) return true;
        } catch { }
        return false;
    }

    // The server's ports in (TCP 42100 and 10041, UDP 3658), and the inbound Block rules of `program` (the
    // Python that runs the server; "" = none) switched off. Exit code 0 = done.
    public static int Setup(string program) {
        try {
            dynamic rules = Policy().Rules;
            int ours = 0;
            foreach (dynamic r in rules) if ((string)r.Name == RuleName) ours++;
            for (int i = 0; i < ours; i++) rules.Remove(RuleName);
            rules.Add(Rule(Tcp, "42100,10041"));
            rules.Add(Rule(Udp, "3658"));
            if (program.Length > 0)
                foreach (dynamic r in rules)
                    if (IsInboundBlock(r) && IsFor(r, program)) r.Enabled = false;
            return 0;
        } catch { return 1; }
    }

    static dynamic Rule(int protocol, string ports) {
        dynamic r = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule"));
        r.Name = RuleName;
        r.Description = "FIFA 10 PC online play: the match server the FIFA 10 Launcher hosts";
        r.Protocol = protocol;   // (before the ports)
        r.LocalPorts = ports;
        r.Direction = Inbound;
        r.Action = Allow;
        r.Profiles = AllProfiles;
        r.Enabled = true;
        return r;
    }
}

// ------------------------------------------------------------------------------------ STUN
// This PC's internet address from a public STUN server (an RFC 5389 Binding request over UDP, the way
// games and video calls find it), for hosting when the router doesn't say.
static class Stun {
    static readonly string[] Servers = { "stun.l.google.com:19302", "stun1.l.google.com:19302", "stun.cloudflare.com:3478" };

    public static string PublicAddress() {
        var random = new Random();
        foreach (string server in Servers) {
            try {
                string[] hp = server.Split(':');
                IPAddress host = Dns.GetHostAddresses(hp[0]).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (host == null) continue;
                using (var udp = new UdpClient(AddressFamily.InterNetwork)) {
                    udp.Client.ReceiveTimeout = 1500;
                    var request = new byte[20];
                    request[1] = 0x01;                                                              // Binding request
                    request[4] = 0x21; request[5] = 0x12; request[6] = 0xA4; request[7] = 0x42;     // magic cookie
                    var id = new byte[12];
                    random.NextBytes(id);
                    Buffer.BlockCopy(id, 0, request, 8, 12);                                        // transaction ID
                    var to = new IPEndPoint(host, int.Parse(hp[1]));
                    for (int attempt = 0; attempt < 2; attempt++) {
                        udp.Send(request, request.Length, to);
                        IPEndPoint from = null;
                        byte[] reply;
                        try { reply = udp.Receive(ref from); } catch (SocketException) { continue; }
                        string ip = Parse(reply, request);
                        if (ip != null) return ip;
                    }
                }
            } catch { }
        }
        return null;
    }

    // the IPv4 address in a Binding success response to `request`: XOR-MAPPED-ADDRESS, else MAPPED-ADDRESS
    static string Parse(byte[] m, byte[] request) {
        if (m.Length < 20 || m[0] != 0x01 || m[1] != 0x01) return null;
        for (int i = 4; i < 20; i++) if (m[i] != request[i]) return null;
        int end = Math.Min(m.Length, 20 + ((m[2] << 8) | m[3]));
        string mapped = null;
        for (int p = 20; p + 4 <= end; ) {
            int type = (m[p] << 8) | m[p + 1], len = (m[p + 2] << 8) | m[p + 3], v = p + 4;
            if (v + len > end) break;
            bool xor = type == 0x0020 || type == 0x8020;
            if ((xor || type == 0x0001) && len >= 8 && m[v + 1] == 0x01) {   // family 1 = IPv4
                var a = new byte[4];
                for (int k = 0; k < 4; k++) a[k] = (byte)(xor ? m[v + 4 + k] ^ request[4 + k] : m[v + 4 + k]);
                string ip = new IPAddress(a).ToString();
                if (xor) return ip;
                mapped = ip;
            }
            p = v + ((len + 3) & ~3);
        }
        return mapped;
    }
}

// ------------------------------------------------------------------------------------ UPnP
// Opens the host's ports on the router with a small built-in UPnP client and reads the router's
// internet address; the mappings are removed again when the launcher closes. Windows' own client
// (HNetCfg.NATUPnP) is not used: it finds nothing when the network is set to "Public", because
// Windows then turns network discovery off. Asking the default gateway directly works either way.
static class Upnp {
    static readonly int[] TcpPorts = { 42100, 10041 };
    static readonly int[] UdpPorts = { 3658 };
    static readonly List<Tuple<int, string>> opened = new List<Tuple<int, string>>();
    static string controlUrl, serviceType;   // the router's WAN connection service, once found

    // gateways of the adapter that owns lanIp first, then every other IPv4 gateway
    static List<IPAddress> Gateways(string lanIp) {
        var first = new List<IPAddress>();
        var rest = new List<IPAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()) {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            IPInterfaceProperties p;
            try { p = nic.GetIPProperties(); } catch { continue; }
            bool owns = p.UnicastAddresses.Any(a => a.Address.ToString() == lanIp);
            foreach (var g in p.GatewayAddresses) {
                if (g.Address.AddressFamily != AddressFamily.InterNetwork || g.Address.Equals(IPAddress.Any)) continue;
                (owns ? first : rest).Add(g.Address);
            }
        }
        return first.Concat(rest).Distinct().ToList();
    }

    // SSDP M-SEARCH sent straight to each gateway and to the multicast group; returns description URLs
    static List<string> Discover(string lanIp) {
        var found = new List<string>();
        var targets = Gateways(lanIp).Select(g => new IPEndPoint(g, 1900)).ToList();
        targets.Add(new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
        using (var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0))) {
            udp.Client.ReceiveTimeout = 2500;
            foreach (string st in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
                                          "urn:schemas-upnp-org:device:InternetGatewayDevice:2" }) {
                byte[] msg = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\n" +
                    "MAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + st + "\r\n\r\n");
                foreach (var t in targets) { try { udp.Send(msg, msg.Length, t); } catch { } }
            }
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline) {
                IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
                byte[] data;
                try { data = udp.Receive(ref from); } catch { break; }
                foreach (string line in Encoding.ASCII.GetString(data).Split('\n')) {
                    int c = line.IndexOf(':');
                    if (c > 0 && line.Substring(0, c).Trim().Equals("LOCATION", StringComparison.OrdinalIgnoreCase)) {
                        string url = line.Substring(c + 1).Trim();
                        if (!found.Contains(url)) found.Add(url);
                    }
                }
                if (found.Count > 0) {   // collect late extra replies briefly, then stop
                    var soon = DateTime.UtcNow.AddMilliseconds(400);
                    if (soon < deadline) deadline = soon;
                }
            }
        }
        return found;
    }

    static string Http(string url, string soapAction, string body) {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Timeout = req.ReadWriteTimeout = 5000;
        req.Proxy = null;
        if (soapAction != null) {
            req.Method = "POST";
            req.ContentType = "text/xml; charset=\"utf-8\"";
            req.Headers.Add("SOAPAction", "\"" + soapAction + "\"");
            byte[] b = Encoding.UTF8.GetBytes(body);
            req.ContentLength = b.Length;
            using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
        }
        try {
            using (var resp = req.GetResponse())
            using (var r = new StreamReader(resp.GetResponseStream())) return r.ReadToEnd();
        } catch (WebException ex) {
            // SOAP faults come back as HTTP 500 with the error inside
            if (ex.Response == null) throw;
            using (var r = new StreamReader(ex.Response.GetResponseStream()))
                throw new InvalidOperationException(Tag(r.ReadToEnd(), "errorDescription") ?? ex.Message);
        }
    }

    static string Tag(string xml, string name) {
        var m = System.Text.RegularExpressions.Regex.Match(xml, "<(?:\\w+:)?" + name + ">([^<]*)<");
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    // finds the WANIPConnection / WANPPPConnection service in a device description
    static bool FindService(string location) {
        string xml = Http(location, null, null);
        foreach (System.Text.RegularExpressions.Match s in
                 System.Text.RegularExpressions.Regex.Matches(xml, "<service>([\\s\\S]*?)</service>")) {
            string type = Tag(s.Groups[1].Value, "serviceType");
            string ctl = Tag(s.Groups[1].Value, "controlURL");
            if (type == null || ctl == null) continue;
            if (!type.Contains(":WANIPConnection:") && !type.Contains(":WANPPPConnection:")) continue;
            string baseUrl = Tag(xml, "URLBase");
            Uri root = new Uri(string.IsNullOrEmpty(baseUrl) ? location : baseUrl);
            controlUrl = new Uri(root, ctl).ToString();
            serviceType = type;
            return true;
        }
        return false;
    }

    static string Soap(string action, string args) {
        string body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:" + action + " xmlns:u=\"" +
            serviceType + "\">" + args + "</u:" + action + "></s:Body></s:Envelope>";
        return Http(controlUrl, serviceType + "#" + action, body);
    }

    static void Add(int port, string proto, string lanIp) {
        string common = "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + port + "</NewExternalPort><NewProtocol>" +
            proto + "</NewProtocol><NewInternalPort>" + port + "</NewInternalPort><NewInternalClient>" + lanIp +
            "</NewInternalClient><NewEnabled>1</NewEnabled><NewPortMappingDescription>FIFA 10 Server</NewPortMappingDescription>";
        try {
            Soap("AddPortMapping", common + "<NewLeaseDuration>0</NewLeaseDuration>");
        } catch (InvalidOperationException) {
            // some routers only take timed leases; a week is plenty (they are removed on exit anyway)
            Soap("AddPortMapping", common + "<NewLeaseDuration>604800</NewLeaseDuration>");
        }
        // Some routers answer OK and then store nothing (seen on this project's own router), so look it up.
        string entry;
        try {
            entry = Soap("GetSpecificPortMappingEntry", "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + port +
                         "</NewExternalPort><NewProtocol>" + proto + "</NewProtocol>");
        } catch (InvalidOperationException) {
            throw new InvalidOperationException("router said OK but did not open it");
        }
        string client = Tag(entry, "NewInternalClient");
        if (client != null && client != lanIp)
            throw new InvalidOperationException("already forwarded to " + client);
    }

    static void Remove(int port, string proto) {
        Soap("DeletePortMapping", "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + port +
             "</NewExternalPort><NewProtocol>" + proto + "</NewProtocol>");
    }

    public static bool OpenPorts(string lanIp, out string externalIp, out string why) {
        externalIp = null;
        why = null;
        if (string.IsNullOrEmpty(lanIp)) { why = "No network connection"; return false; }
        try {
            if (controlUrl == null) {
                foreach (string loc in Discover(lanIp)) {
                    try { if (FindService(loc)) break; } catch { }
                }
                if (controlUrl == null) { why = "Router did not answer UPnP"; return false; }
            }
            try { externalIp = Tag(Soap("GetExternalIPAddress", ""), "NewExternalIPAddress"); } catch { }
            if (externalIp == "") externalIp = null;
            bool all = true;
            string firstError = null;
            foreach (var entry in TcpPorts.Select(p => Tuple.Create(p, "TCP")).Concat(UdpPorts.Select(p => Tuple.Create(p, "UDP")))) {
                try {
                    Add(entry.Item1, entry.Item2, lanIp);
                    lock (opened) if (!opened.Contains(entry)) opened.Add(entry);
                } catch (Exception ex) {
                    all = false;
                    if (firstError == null) firstError = entry.Item2 + " " + entry.Item1 + ": " + ex.Message;
                }
            }
            if (!all) why = "Router refused " + firstError;
            return all;
        } catch (Exception ex) {
            why = "UPnP failed (" + ex.Message + ")";
            return false;
        }
    }

    public static void ClosePorts() {
        lock (opened) {
            if (controlUrl != null) foreach (var e in opened) { try { Remove(e.Item1, e.Item2); } catch { } }
            opened.Clear();
        }
    }
}

}  // namespace Fifa10Launcher
