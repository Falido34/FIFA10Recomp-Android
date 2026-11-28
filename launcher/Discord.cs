// Discord Rich Presence + invites for the FIFA 10 launcher.
//
// Talks to the Discord desktop app over its local IPC pipe (\\.\pipe\discord-ipc-N), the same
// protocol Discord's own RPC libraries use, so no Discord DLL is needed:
//   frame = int32 opcode (0 handshake, 1 frame, 2 close, 3 ping, 4 pong) + int32 length + UTF-8 JSON
//   handshake {"v":1,"client_id":APP_ID} -> DISPATCH READY
//   SET_ACTIVITY {pid, activity}; SUBSCRIBE ACTIVITY_JOIN / ACTIVITY_JOIN_REQUEST
//   SEND_ACTIVITY_JOIN_INVITE / CLOSE_ACTIVITY_REQUEST {user_id} answer an "Ask to Join"
// Invites: the activity carries a party and a join secret ("fifa10:<server address>"). When a
// friend accepts an invite or clicks Join, Discord starts this launcher through the
// discord-<APP_ID>:// URL protocol (registered in HKCU by Register) if it is not running, and sends
// ACTIVITY_JOIN with the secret once the launcher has connected.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Fifa10Launcher {

sealed class DiscordIpc : IDisposable {
    public const string SecretPrefix = "fifa10:";

    readonly string appId;
    readonly Control ui;                 // events are raised on this control's thread
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly object sendLock = new object();
    readonly Thread thread;
    volatile bool stopping;
    NamedPipeClientStream pipe;
    Dictionary<string, object> activity; // latest wanted activity (null = clear)
    bool activitySent;

    public bool Connected { get; private set; }
    public string UserName { get; private set; }
    public string LastError { get; private set; }   // Discord's last refusal, for troubleshooting
    public event Action<bool> ConnectionChanged;
    public event Action<string> Join;                   // secret
    public event Action<string, string> JoinRequest;    // user id, display name

    public DiscordIpc(string appId, Control ui) {
        this.appId = appId;
        this.ui = ui;
        thread = new Thread(Run) { IsBackground = true, Name = "Discord IPC" };
        thread.Start();
    }

    // ---------------------------------------------------------------- public API (any thread)
    public void SetActivity(Dictionary<string, object> a) {
        lock (sendLock) {
            activity = a;
            activitySent = false;
        }
        TrySendActivity();
    }

    public void AnswerJoinRequest(string userId, bool accept) {
        Send(new Dictionary<string, object> {
            { "cmd", accept ? "SEND_ACTIVITY_JOIN_INVITE" : "CLOSE_ACTIVITY_REQUEST" },
            { "args", new Dictionary<string, object> { { "user_id", userId } } },
            { "nonce", Guid.NewGuid().ToString() } });
    }

    public void Dispose() {
        stopping = true;
        try {
            // leave no stale "Playing FIFA 10" behind
            if (Connected) Send(ActivityCommand(null));
        } catch { }
        try { if (pipe != null) pipe.Dispose(); } catch { }
    }

    // Lets Discord start the launcher for invites accepted while it is closed.
    public static void Register(string appId) {
        try {
            string exe = Application.ExecutablePath;
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\discord-" + appId)) {
                k.SetValue("", "URL:Run game " + appId + " protocol");
                k.SetValue("URL Protocol", "");
                using (var icon = k.CreateSubKey("DefaultIcon")) icon.SetValue("", "\"" + exe + "\"");
                using (var cmd = k.CreateSubKey(@"shell\open\command")) cmd.SetValue("", "\"" + exe + "\" --discord");
            }
        } catch { }
    }

    // ---------------------------------------------------------------- connection
    void Run() {
        while (!stopping) {
            try {
                if (Connect()) ReadLoop();
            } catch { }
            SetConnected(false);
            try { if (pipe != null) pipe.Dispose(); } catch { }
            pipe = null;
            for (int i = 0; i < 50 && !stopping; i++) Thread.Sleep(100);   // Discord not running: retry in 5 s
        }
    }

    bool Connect() {
        for (int n = 0; n < 10; n++) {
            var p = new NamedPipeClientStream(".", "discord-ipc-" + n, PipeDirection.InOut, PipeOptions.Asynchronous);
            try {
                p.Connect(300);
                pipe = p;
                Write(0, new Dictionary<string, object> { { "v", 1 }, { "client_id", appId } });
                return true;
            } catch {
                p.Dispose();
            }
        }
        return false;
    }

    void ReadLoop() {
        var header = new byte[8];
        while (!stopping) {
            ReadExactly(header, 8);
            int op = BitConverter.ToInt32(header, 0), len = BitConverter.ToInt32(header, 4);
            if (len < 0 || len > 1 << 20) throw new IOException("bad frame");
            var body = new byte[len];
            ReadExactly(body, len);
            string text = Encoding.UTF8.GetString(body);
            if (op == 2) throw new IOException("closed by Discord: " + text);   // e.g. invalid application id
            if (op == 3) { WriteRaw(4, body); continue; }                      // ping -> pong
            if (op != 1) continue;
            Dictionary<string, object> msg;
            try { msg = json.Deserialize<Dictionary<string, object>>(text); } catch { continue; }
            Handle(msg);
        }
    }

    void Handle(Dictionary<string, object> msg) {
        string cmd = Str(msg, "cmd"), evt = Str(msg, "evt");
        var data = msg.ContainsKey("data") ? msg["data"] as Dictionary<string, object> : null;
        if (evt == "ERROR") {   // a command was refused (e.g. SET_ACTIVITY with bad fields)
            LastError = cmd + ": " + (data != null ? Str(data, "message") : "?");
            return;
        }
        if (cmd == "DISPATCH" && evt == "READY") {
            var user = data != null && data.ContainsKey("user") ? data["user"] as Dictionary<string, object> : null;
            UserName = user != null ? (Str(user, "global_name") ?? Str(user, "username")) : null;
            foreach (var e in new[] { "ACTIVITY_JOIN", "ACTIVITY_JOIN_REQUEST" })
                Send(new Dictionary<string, object> { { "cmd", "SUBSCRIBE" }, { "evt", e }, { "nonce", Guid.NewGuid().ToString() } });
            SetConnected(true);
            lock (sendLock) activitySent = false;
            TrySendActivity();
        } else if (cmd == "DISPATCH" && evt == "ACTIVITY_JOIN" && data != null) {
            string secret = Str(data, "secret");
            if (secret != null && Join != null) Post(() => Join(secret));
        } else if (cmd == "DISPATCH" && evt == "ACTIVITY_JOIN_REQUEST" && data != null) {
            var user = data.ContainsKey("user") ? data["user"] as Dictionary<string, object> : null;
            if (user != null && JoinRequest != null) {
                string id = Str(user, "id"), name = Str(user, "global_name") ?? Str(user, "username") ?? "Someone";
                if (id != null) Post(() => JoinRequest(id, name));
            }
        }
    }

    void SetConnected(bool c) {
        if (Connected == c) return;
        Connected = c;
        if (ConnectionChanged != null) Post(() => ConnectionChanged(c));
    }

    void Post(Action a) {
        try { if (ui.IsHandleCreated) ui.BeginInvoke(a); } catch { }
    }

    // ---------------------------------------------------------------- sending
    void TrySendActivity() {
        Dictionary<string, object> a;
        lock (sendLock) {
            if (!Connected || activitySent) return;
            a = activity;
            activitySent = true;
        }
        Send(ActivityCommand(a));
    }

    static Dictionary<string, object> ActivityCommand(Dictionary<string, object> a) {
        var args = new Dictionary<string, object> { { "pid", Process.GetCurrentProcess().Id } };
        if (a != null) args["activity"] = a;
        return new Dictionary<string, object> { { "cmd", "SET_ACTIVITY" }, { "args", args }, { "nonce", Guid.NewGuid().ToString() } };
    }

    void Send(Dictionary<string, object> msg) {
        try { Write(1, msg); } catch { }
    }

    void Write(int op, Dictionary<string, object> msg) {
        WriteRaw(op, Encoding.UTF8.GetBytes(json.Serialize(msg)));
    }

    void WriteRaw(int op, byte[] body) {
        var p = pipe;
        if (p == null) return;
        var frame = new byte[8 + body.Length];
        BitConverter.GetBytes(op).CopyTo(frame, 0);
        BitConverter.GetBytes(body.Length).CopyTo(frame, 4);
        body.CopyTo(frame, 8);
        lock (sendLock) {
            p.Write(frame, 0, frame.Length);
            p.Flush();
        }
    }

    void ReadExactly(byte[] buf, int len) {
        int got = 0;
        while (got < len) {
            int n = pipe.Read(buf, got, len - got);
            if (n <= 0) throw new IOException("pipe closed");
            got += n;
        }
    }

    static string Str(Dictionary<string, object> d, string k) {
        object v;
        return d != null && d.TryGetValue(k, out v) && v != null ? v.ToString() : null;
    }
}

// What the FIFA 10 server says about its players (blaze_server.server_status), asked over the
// match relay port: "RLQ?" -> "RLQS" + JSON {"players":[{"name","state","vs":[...]}], "games":n}.
sealed class ServerStatus {
    public sealed class Player {
        public string Name, State;   // State: menus | searching | lobby | match
        public string[] Vs;
    }
    public List<Player> Players = new List<Player>();

    public Player Find(string name) {
        foreach (var p in Players)
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
        return null;
    }

    public static ServerStatus Query(string serverIp, int port = 3658) {
        try {
            using (var udp = new UdpClient()) {
                udp.Client.ReceiveTimeout = 2000;
                var q = Encoding.ASCII.GetBytes("RLQ?");
                udp.Send(q, q.Length, serverIp, port);
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] r = udp.Receive(ref from);
                if (r.Length < 4 || Encoding.ASCII.GetString(r, 0, 4) != "RLQS") return null;
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(r, 4, r.Length - 4));
                var s = new ServerStatus();
                var list = d.ContainsKey("players") ? d["players"] as System.Collections.ArrayList : null;
                if (list != null)
                    foreach (var o in list) {
                        var p = o as Dictionary<string, object>;
                        if (p == null) continue;
                        var vs = new List<string>();
                        var vl = p.ContainsKey("vs") ? p["vs"] as System.Collections.ArrayList : null;
                        if (vl != null) foreach (var v in vl) if (v != null) vs.Add(v.ToString());
                        s.Players.Add(new Player {
                            Name = p.ContainsKey("name") ? Convert.ToString(p["name"]) : "",
                            State = p.ContainsKey("state") ? Convert.ToString(p["state"]) : "menus",
                            Vs = vs.ToArray() });
                    }
                return s;
            }
        } catch {
            return null;
        }
    }
}

// "<name> wants to join your game" in the corner of the screen, above a fullscreen game.
sealed class JoinRequestToast : Form {
    public JoinRequestToast(string name, Action<bool> answer) {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Panel;
        ForeColor = Theme.Text;
        Size = new Size(380, 120);
        var area = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(area.Right - Width - 24, area.Bottom - Height - 24);
        Controls.Add(new Panel { Location = new Point(0, 0), Size = new Size(6, 120), BackColor = Theme.Red });
        Controls.Add(new Label { Text = "DISCORD", Location = new Point(22, 12), AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Heavy(9f) });
        Controls.Add(new Label { Text = name + " wants to join your FIFA 10 game", Location = new Point(22, 34),
                                 Size = new Size(340, 24), Font = Theme.Medium(10.5f) });
        bool answered = false;
        Action<bool> done = ok => { if (answered) return; answered = true; answer(ok); Close(); };
        var accept = new FlatButton("ACCEPT", true) { Location = new Point(22, 70), Size = new Size(160, 36), Font = Theme.Heavy(10f) };
        var decline = new FlatButton("DECLINE", false) { Location = new Point(196, 70), Size = new Size(160, 36), Font = Theme.Heavy(10f) };
        accept.Click += delegate { done(true); };
        decline.Click += delegate { done(false); };
        Controls.Add(accept);
        Controls.Add(decline);
        // Discord drops unanswered requests after 30 s
        var timer = new System.Windows.Forms.Timer { Interval = 30000 };
        timer.Tick += delegate { timer.Stop(); if (!answered) { answered = true; Close(); } };
        timer.Start();
    }

    protected override bool ShowWithoutActivation { get { return true; } }   // don't steal focus from the game
}

}  // namespace Fifa10Launcher
