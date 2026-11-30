// Room codes: online play without port forwarding, the way Dolphin's netplay does it. The host gets a
// room code (also sent in Discord invites); a joiner types it; the two PCs are introduced to each
// other and then talk directly, through both routers, with nothing forwarded.
//
// Dolphin's own traversal server does the introducing. Here it costs nothing and needs no server of
// this project's own:
//   - Google's public STUN servers tell each PC its address as seen from the internet (the router's
//     outside address and the port it gave the launcher's UDP socket);
//   - free public MQTT brokers (EMQX, HiveMQ, Mosquitto: whichever answer) carry the two short
//     messages "I'd like to join, I'm at ..." and "welcome, I'm at ...". They are encrypted and
//     signed with keys made from the room code, under a topic also made from it, so a broker sees
//     neither codes nor addresses, and nobody without the code can read or fake them.
//   - Then both PCs send UDP packets to each other's address for a few seconds ("hole punching"):
//     each router sees its own PC's packets go out to the other one and lets the replies in. Most
//     home routers allow that; two very strict ones (CGNAT, some mobile networks) can't be punched
//     through, as in Dolphin: then the host's ports have to be open, or the other player hosts.
//
// The game itself still talks to the host's server (redirector TCP 42100, Blaze TCP 10041, match
// relay UDP 3658). The joiner's launcher listens on those ports on 127.0.0.1 (the game is started
// with --online_server_ip=127.0.0.1) and carries everything over the one punched UDP path; the host's
// launcher passes it to its own server on 127.0.0.1 (which, seeing a local client, sends the game on
// to 127.0.0.1 again). TCP connections become reliable streams (numbered segments, acknowledgements,
// resends); relay packets go as they are, one flow per game socket.
//
// Tunnel packets: 'F' 'T' type u32-session ... (big-endian)
//   1 PUNCH  u8 ack            4 ACK    u16 stream u32 next-expected
//   2 ALIVE                    5 DGRAM  u16 flow (the game socket's port) payload
//   3 DATA   u16 stream u32 seq u8 flags (1 open: payload starts with u16 port, 2 fin) payload
//   6 RESET  u16 stream        7 BYE
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Fifa10Launcher {

// ------------------------------------------------------------------------------------ the code
static class RoomCode {
    const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";   // (no 0/O, 1/I: easy to read out)

    // 8 characters (40 bits), always with a digit, so it can't be mistaken for a computer name
    public static string New() {
        using (var rng = RandomNumberGenerator.Create()) {
            for (;;) {
                var b = new byte[8];
                rng.GetBytes(b);
                string s = new string(b.Select(x => Alphabet[x % 32]).ToArray());
                if (s.Any(char.IsDigit)) return s;
            }
        }
    }

    // "k7qm-4xzp" -> "K7QM4XZP"; null when the text is no room code (a server address, say)
    public static string Parse(string text) {
        if (text == null) return null;
        string t = text.Trim();
        bool dash = t.Length == 9 && t[4] == '-';
        string s = (dash ? t.Remove(4, 1) : t).ToUpperInvariant();
        if (s.Length != 8 || !s.All(c => Alphabet.IndexOf(c) >= 0)) return null;
        return dash || s.Any(char.IsDigit) ? s : null;
    }

    public static string Pretty(string code) { return code.Substring(0, 4) + "-" + code.Substring(4); }

    static byte[] Root(string code) {
        using (var sha = new SHA256CryptoServiceProvider()) return sha.ComputeHash(Encoding.UTF8.GetBytes("fifa10pc room v1:" + code));
    }
    static byte[] Derive(string code, string label) {
        using (var h = new HMACSHA256(Root(code))) return h.ComputeHash(Encoding.UTF8.GetBytes(label));
    }

    public static string Topic(string code) {
        return "fifa10pc/v1/" + BitConverter.ToString(Derive(code, "topic"), 0, 12).Replace("-", "").ToLowerInvariant();
    }

    // IV, AES-256-CBC of the text, then 16 bytes of HMAC-SHA256 over both (encrypt then sign)
    public static byte[] Seal(string code, string text) {
        using (var aes = new AesCryptoServiceProvider { Key = Derive(code, "enc"), Mode = CipherMode.CBC, Padding = PaddingMode.PKCS7 }) {
            aes.GenerateIV();
            byte[] plain = Encoding.UTF8.GetBytes(text), cipher;
            using (var e = aes.CreateEncryptor()) cipher = e.TransformFinalBlock(plain, 0, plain.Length);
            byte[] body = aes.IV.Concat(cipher).ToArray(), tag;
            using (var h = new HMACSHA256(Derive(code, "mac"))) tag = h.ComputeHash(body);
            return body.Concat(tag.Take(16)).ToArray();
        }
    }

    // The text, or null when the message isn't one sealed with this code.
    public static string Open(string code, byte[] msg) {
        if (msg == null || msg.Length < 16 + 16 + 16) return null;
        byte[] body = msg.Take(msg.Length - 16).ToArray(), tag;
        using (var h = new HMACSHA256(Derive(code, "mac"))) tag = h.ComputeHash(body);
        int diff = 0;
        for (int i = 0; i < 16; i++) diff |= tag[i] ^ msg[msg.Length - 16 + i];
        if (diff != 0) return null;
        try {
            using (var aes = new AesCryptoServiceProvider { Key = Derive(code, "enc"), IV = body.Take(16).ToArray(), Mode = CipherMode.CBC, Padding = PaddingMode.PKCS7 })
            using (var d = aes.CreateDecryptor())
                return Encoding.UTF8.GetString(d.TransformFinalBlock(body, 16, body.Length - 16));
        } catch { return null; }
    }
}

// ------------------------------------------------------------------------------------ MQTT
// Just enough MQTT 3.1.1 for the introductions: connect, subscribe, publish (QoS 0), keep alive.
class Mqtt : IDisposable {
    TcpClient tcp;
    NetworkStream net;
    readonly object sendLock = new object();
    volatile bool closed;
    public string Host;
    public event Action<string, byte[]> Message;   // topic, payload (on the reader thread)

    public static Mqtt Connect(string host, int port, int timeoutMs) {
        var m = new Mqtt { Host = host, tcp = new TcpClient() };
        try {
            var ar = m.tcp.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs) || !m.tcp.Connected) { m.Dispose(); return null; }
            m.tcp.EndConnect(ar);
            m.tcp.NoDelay = true;
            m.net = m.tcp.GetStream();
            m.net.ReadTimeout = timeoutMs;
            var id = new byte[6];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(id);
            var v = new List<byte>();
            Str(v, "MQTT"); v.Add(4); v.Add(0x02); v.Add(0); v.Add(60);          // level 4, clean session, keep alive 60 s
            Str(v, "f10pc-" + BitConverter.ToString(id).Replace("-", "").ToLowerInvariant());
            m.Send(0x10, v);
            int type; byte[] body;
            if (!m.Read(out type, out body) || type != 0x20 || body.Length < 2 || body[1] != 0) { m.Dispose(); return null; }
            m.net.ReadTimeout = Timeout.Infinite;
            new Thread(m.ReadLoop) { IsBackground = true }.Start();
            new Thread(m.PingLoop) { IsBackground = true }.Start();
            return m;
        } catch {
            m.Dispose();
            return null;
        }
    }

    public void Subscribe(string topic) {
        var v = new List<byte> { 0, 1 };   // packet id 1
        Str(v, topic);
        v.Add(0);                          // QoS 0
        Send(0x82, v);
    }

    public void Publish(string topic, byte[] payload) {
        var v = new List<byte>();
        Str(v, topic);
        v.AddRange(payload);
        Send(0x30, v);
    }

    void ReadLoop() {
        try {
            int type; byte[] body;
            while (!closed && Read(out type, out body)) {
                if ((type & 0xF0) != 0x30 || body.Length < 2) continue;   // PUBLISH (QoS 0: no packet id)
                int tl = body[0] << 8 | body[1];
                if (2 + tl > body.Length) continue;
                string topic = Encoding.UTF8.GetString(body, 2, tl);
                int at = 2 + tl + ((type & 0x06) != 0 ? 2 : 0);
                var payload = new byte[body.Length - at];
                Buffer.BlockCopy(body, at, payload, 0, payload.Length);
                var h = Message;
                if (h != null) { try { h(topic, payload); } catch { } }
            }
        } catch { }
        closed = true;
    }

    void PingLoop() {
        while (!closed) {
            for (int i = 0; i < 200 && !closed; i++) Thread.Sleep(100);
            try { if (!closed) Send(0xC0, new List<byte>()); } catch { closed = true; }
        }
    }

    bool Read(out int type, out byte[] body) {
        type = 0; body = null;
        int t = net.ReadByte();
        if (t < 0) return false;
        int len = 0, shift = 0, b;
        do {
            b = net.ReadByte();
            if (b < 0) return false;
            len |= (b & 0x7F) << shift;
            shift += 7;
        } while ((b & 0x80) != 0 && shift < 28);
        body = new byte[len];
        for (int got = 0; got < len; ) {
            int n = net.Read(body, got, len - got);
            if (n <= 0) return false;
            got += n;
        }
        type = t;
        return true;
    }

    void Send(int type, List<byte> v) {
        var p = new List<byte> { (byte)type };
        int len = v.Count;
        do { byte b = (byte)(len & 0x7F); len >>= 7; if (len > 0) b |= 0x80; p.Add(b); } while (len > 0);
        p.AddRange(v);
        byte[] a = p.ToArray();
        lock (sendLock) net.Write(a, 0, a.Length);
    }

    static void Str(List<byte> v, string s) {
        byte[] b = Encoding.UTF8.GetBytes(s);
        v.Add((byte)(b.Length >> 8)); v.Add((byte)b.Length);
        v.AddRange(b);
    }

    public void Dispose() {
        closed = true;
        try { if (net != null) lock (sendLock) net.Write(new byte[] { 0xE0, 0 }, 0, 2); } catch { }   // DISCONNECT
        try { if (tcp != null) tcp.Close(); } catch { }
    }
}

// The free public brokers, all at once (host and joiner may not reach the same ones).
class Rendezvous : IDisposable {
    static readonly string[] Brokers = { "broker.emqx.io", "broker.hivemq.com", "test.mosquitto.org" };
    readonly List<Mqtt> links = new List<Mqtt>();
    string topic;
    public event Action<byte[]> Message;
    public int Count { get { lock (links) return links.Count; } }

    // Connects to every broker that answers within timeoutMs; how many did.
    public int Open(string topicName, int timeoutMs) {
        topic = topicName;
        var threads = Brokers.Select(host => new Thread(() => {
            var m = Mqtt.Connect(host, 1883, timeoutMs);
            if (m == null) return;
            m.Message += (t, payload) => { var h = Message; if (h != null && t == topic) h(payload); };
            try { m.Subscribe(topic); } catch { m.Dispose(); return; }
            lock (links) links.Add(m);
        }) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join(timeoutMs + 1000));
        Thread.Sleep(300);   // (the subscriptions take effect)
        return Count;
    }

    public void Publish(byte[] payload) {
        lock (links) foreach (var m in links) { try { m.Publish(topic, payload); } catch { } }
    }

    public void Dispose() { lock (links) { foreach (var m in links) m.Dispose(); links.Clear(); } }
}

// ------------------------------------------------------------------------------------ the tunnel
class TunnelEndpoint : IDisposable {
    // the game's server, as the game reaches it
    public const int RedirectorPort = 42100, BlazePort = 10041, RelayPort = 3658;
    static readonly int[] StreamPorts = { RedirectorPort, BlazePort };
    static readonly string[] StunServers = { "stun.l.google.com:19302", "stun1.l.google.com:19302", "stun.cloudflare.com:3478" };
    const int Segment = 1100, Window = 96;

    public readonly bool IsHost;
    public IPAddress Target = IPAddress.Loopback;   // host: where its server listens
    Socket udp;
    volatile bool closed;
    readonly object gate = new object();
    readonly Dictionary<uint, TunnelPeer> peers = new Dictionary<uint, TunnelPeer>();     // by session
    readonly Dictionary<uint, List<IPEndPoint>> punching = new Dictionary<uint, List<IPEndPoint>>();
    readonly Random rnd = new Random();
    double loss;                                    // (testing: FIFA10_TUNNEL_LOSS drops this share of sends)
    public IPEndPoint Public;                       // from STUN
    public int LocalPort { get { return ((IPEndPoint)udp.LocalEndPoint).Port; } }
    public event Action<TunnelPeer> PeerUp, PeerDown;
    public event Action<string> Log;
    byte[] stunTx;
    readonly ManualResetEvent stunDone = new ManualResetEvent(false);

    public TunnelEndpoint(bool isHost) {
        IsHost = isHost;
        udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try { udp.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }   // SIO_UDP_CONNRESET off
        udp.Bind(new IPEndPoint(IPAddress.Any, 0));
        double.TryParse(Environment.GetEnvironmentVariable("FIFA10_TUNNEL_LOSS") ?? "", System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out loss);
        new Thread(ReceiveLoop) { IsBackground = true, Name = "tunnel receive" }.Start();
        new Thread(TickLoop) { IsBackground = true, Name = "tunnel tick" }.Start();
    }

    void Say(string s) { var h = Log; if (h != null) { try { h(s); } catch { } } }   // (a log never stops the room)

    // ---- addresses
    // This socket's address seen from the internet (STUN), or null.
    public IPEndPoint DiscoverPublic(int timeoutMs) {
        foreach (string server in StunServers) {
            try {
                string[] hp = server.Split(':');
                IPAddress ip = Dns.GetHostAddresses(hp[0]).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip == null) continue;
                var req = new byte[20];
                req[1] = 0x01; req[4] = 0x21; req[5] = 0x12; req[6] = 0xA4; req[7] = 0x42;
                lock (rnd) for (int i = 8; i < 20; i++) req[i] = (byte)rnd.Next(256);
                stunTx = req;
                stunDone.Reset();
                for (int attempt = 0; attempt < 3 && !stunDone.WaitOne(0); attempt++) {
                    udp.SendTo(req, new IPEndPoint(ip, int.Parse(hp[1])));
                    stunDone.WaitOne(timeoutMs / 3);
                }
                if (Public != null && stunDone.WaitOne(0)) return Public;
            } catch { }
        }
        return null;
    }

    // The addresses a peer can try: the internet one, then this PC's LAN ones (players behind one router).
    public List<string> Candidates() {
        var list = new List<string>();
        if (Public != null) list.Add(Public.ToString());
        int port = LocalPort;
        try {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()) {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var a in nic.GetIPProperties().UnicastAddresses) {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] b = a.Address.GetAddressBytes();
                    if (b[0] == 169 && b[1] == 254) continue;
                    list.Add(new IPEndPoint(a.Address, port).ToString());
                }
            }
        } catch { }
        return list.Distinct().ToList();
    }

    public static List<IPEndPoint> ParseCandidates(object list) {
        var eps = new List<IPEndPoint>();
        var items = list as System.Collections.IEnumerable;
        if (items == null) return eps;
        foreach (object o in items) {
            string s = o as string;
            int colon = s == null ? -1 : s.LastIndexOf(':');
            IPAddress ip; int port;
            if (colon > 0 && IPAddress.TryParse(s.Substring(0, colon), out ip) && int.TryParse(s.Substring(colon + 1), out port) &&
                ip.AddressFamily == AddressFamily.InterNetwork && port > 0 && port < 65536)
                eps.Add(new IPEndPoint(ip, port));
            if (eps.Count >= 8) break;
        }
        return eps;
    }

    // ---- punching: both sides send PUNCH to all of the other's addresses; the first that answers wins
    public void Punch(uint session, List<IPEndPoint> candidates) {
        lock (gate) punching[session] = candidates;
        new Thread(() => {
            var until = DateTime.UtcNow.AddSeconds(12);
            while (!closed && DateTime.UtcNow < until) {
                lock (gate) { if (!punching.ContainsKey(session)) return; }
                foreach (var ep in candidates) Send(ep, Packet(1, session, new byte[] { 0 }));
                Thread.Sleep(150);
            }
            lock (gate) punching.Remove(session);
        }) { IsBackground = true }.Start();
    }

    public TunnelPeer WaitPeer(uint session, int timeoutMs) {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until && !closed) {
            lock (gate) { TunnelPeer p; if (peers.TryGetValue(session, out p)) return p; }
            Thread.Sleep(50);
        }
        return null;
    }

    public int PeerCount { get { lock (gate) return peers.Count; } }

    // ---- packets
    internal static byte[] Packet(int type, uint session, byte[] body) {
        var p = new byte[7 + body.Length];
        p[0] = (byte)'F'; p[1] = (byte)'T'; p[2] = (byte)type;
        p[3] = (byte)(session >> 24); p[4] = (byte)(session >> 16); p[5] = (byte)(session >> 8); p[6] = (byte)session;
        Buffer.BlockCopy(body, 0, p, 7, body.Length);
        return p;
    }

    internal void Send(IPEndPoint to, byte[] packet) {
        if (closed) return;
        if (loss > 0) { lock (rnd) { if (rnd.NextDouble() < loss) return; } }
        try { udp.SendTo(packet, to); } catch { }
    }

    void ReceiveLoop() {
        var buf = new byte[65536];
        while (!closed) {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int n;
            try { n = udp.ReceiveFrom(buf, ref from); } catch { if (closed) return; continue; }
            var src = (IPEndPoint)from;
            try {
                if (n >= 20 && buf[0] == 0x01 && buf[1] == 0x01) { OnStun(buf, n); continue; }
                if (n < 7 || buf[0] != 'F' || buf[1] != 'T') continue;
                uint session = (uint)(buf[3] << 24 | buf[4] << 16 | buf[5] << 8 | buf[6]);
                int type = buf[2];
                TunnelPeer peer;
                lock (gate) peers.TryGetValue(session, out peer);
                if (type == 1) {
                    if (n < 8) continue;
                    bool known;
                    lock (gate) known = punching.ContainsKey(session) || peer != null;
                    if (!known) continue;
                    if (peer == null) {
                        peer = new TunnelPeer(this, session, src);
                        lock (gate) { peers[session] = peer; punching.Remove(session); }
                        Say("[room] connected to " + src + (IsHost ? "" : " (the host)"));
                        var h = PeerUp; if (h != null) h(peer);
                    }
                    peer.Heard(src);
                    if (buf[7] == 0) Send(src, Packet(1, session, new byte[] { 1 }));
                    continue;
                }
                if (peer == null || !peer.Remote.Equals(src)) continue;
                peer.Heard(src);
                peer.OnPacket(type, buf, 7, n - 7);
            } catch (Exception ex) { Say("[room] packet error: " + ex.Message); }
        }
    }

    void OnStun(byte[] m, int n) {
        byte[] tx = stunTx;
        if (tx == null) return;
        for (int i = 4; i < 20; i++) if (m[i] != tx[i]) return;
        int end = Math.Min(n, 20 + (m[2] << 8 | m[3]));
        for (int p = 20; p + 4 <= end; ) {
            int type = m[p] << 8 | m[p + 1], len = m[p + 2] << 8 | m[p + 3], v = p + 4;
            if (v + len > end) break;
            bool xor = type == 0x0020 || type == 0x8020;
            if ((xor || type == 0x0001) && len >= 8 && m[v + 1] == 0x01) {
                int port = m[v + 2] << 8 | m[v + 3];
                var a = new byte[4];
                for (int k = 0; k < 4; k++) a[k] = (byte)(xor ? m[v + 4 + k] ^ tx[4 + k] : m[v + 4 + k]);
                if (xor) port ^= 0x2112;
                Public = new IPEndPoint(new IPAddress(a), port);
                stunDone.Set();
                if (xor) return;
            }
            p = v + ((len + 3) & ~3);
        }
    }

    void TickLoop() {
        var lastAlive = DateTime.UtcNow;
        while (!closed) {
            Thread.Sleep(40);
            List<TunnelPeer> list;
            lock (gate) list = peers.Values.ToList();
            bool alive = (DateTime.UtcNow - lastAlive).TotalSeconds >= 2;
            if (alive) lastAlive = DateTime.UtcNow;
            foreach (var p in list) {
                if ((DateTime.UtcNow - p.LastHeard).TotalSeconds > 25) { Drop(p, "no answer for 25 s"); continue; }
                if (alive) Send(p.Remote, Packet(2, p.Session, new byte[0]));
                p.Tick();
            }
        }
    }

    internal void Drop(TunnelPeer p, string why) {
        lock (gate) { if (!peers.Remove(p.Session)) return; }
        Say("[room] " + p.Remote + " left (" + why + ")");
        p.Close();
        var h = PeerDown; if (h != null) h(p);
    }

    public void Dispose() {
        if (closed) return;
        List<TunnelPeer> list;
        lock (gate) list = peers.Values.ToList();
        foreach (var p in list) { Send(p.Remote, Packet(7, p.Session, new byte[0])); p.Close(); }
        closed = true;
        try { udp.Close(); } catch { }
        lock (gate) peers.Clear();
    }

    internal static bool AllowedStreamPort(int port) { return StreamPorts.Contains(port); }
    internal static int SegmentSize { get { return Segment; } }
    internal static int WindowSize { get { return Window; } }
}

// One host <-> joiner connection: reliable streams for the server's TCP ports, flows for the relay.
class TunnelPeer {
    readonly TunnelEndpoint ep;
    public readonly uint Session;
    public IPEndPoint Remote;
    public DateTime LastHeard = DateTime.UtcNow;
    readonly object gate = new object();
    readonly Dictionary<ushort, TunnelStream> streams = new Dictionary<ushort, TunnelStream>();
    ushort nextStream = 1;
    // host: relay flows (game socket port -> a socket to the server's relay); joiner: game sockets
    readonly Dictionary<ushort, UdpClient> hostFlows = new Dictionary<ushort, UdpClient>();
    public Action<ushort, byte[]> FlowToGame;       // joiner: relay packet back to game socket `flow`
    volatile bool closed;

    public TunnelPeer(TunnelEndpoint ep, uint session, IPEndPoint remote) { this.ep = ep; Session = session; Remote = remote; }

    public void Heard(IPEndPoint from) { LastHeard = DateTime.UtcNow; }

    internal void Raw(int type, byte[] body) { ep.Send(Remote, TunnelEndpoint.Packet(type, Session, body)); }

    // joiner: a game connection to one of the server's TCP ports, carried to the host
    public TunnelStream OpenStream(Socket local, int port) {
        TunnelStream s;
        lock (gate) {
            if (closed) return null;
            s = new TunnelStream(this, nextStream++, local);
            streams[s.Id] = s;
        }
        s.Begin(port);
        return s;
    }

    // joiner: a relay packet from game socket `flow`
    public void SendFlow(ushort flow, byte[] data, int count) {
        var b = new byte[2 + count];
        b[0] = (byte)(flow >> 8); b[1] = (byte)flow;
        Buffer.BlockCopy(data, 0, b, 2, count);
        Raw(5, b);
    }

    internal void OnPacket(int type, byte[] buf, int at, int len) {
        if (type == 7) { ep.Drop(this, "closed"); return; }
        if (type == 5 && len >= 2) {
            ushort flow = (ushort)(buf[at] << 8 | buf[at + 1]);
            var data = new byte[len - 2];
            Buffer.BlockCopy(buf, at + 2, data, 0, data.Length);
            if (ep.IsHost) ToRelay(flow, data);
            else { var h = FlowToGame; if (h != null) h(flow, data); }
            return;
        }
        if (len < 2) return;
        ushort id = (ushort)(buf[at] << 8 | buf[at + 1]);
        TunnelStream s;
        lock (gate) streams.TryGetValue(id, out s);
        if (type == 3 && len >= 7) {
            uint seq = (uint)(buf[at + 2] << 24 | buf[at + 3] << 16 | buf[at + 4] << 8 | buf[at + 5]);
            byte flags = buf[at + 6];
            var data = new byte[len - 7];
            Buffer.BlockCopy(buf, at + 7, data, 0, data.Length);
            if (s == null) {
                // host: a new game connection (its first segment names the port; a later one that
                // arrives first waits for its resend)
                if (!ep.IsHost) { Raw(6, new[] { (byte)(id >> 8), (byte)id }); return; }
                if (seq != 0 || (flags & 1) == 0 || data.Length < 2) return;
                int port = data[0] << 8 | data[1];
                lock (gate) { if (streams.Count >= 32 || closed) return; }
                if (!TunnelEndpoint.AllowedStreamPort(port)) { Raw(6, new[] { (byte)(id >> 8), (byte)id }); return; }
                Socket local;
                try {
                    local = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    local.Connect(new IPEndPoint(ep.Target, port));
                } catch { Raw(6, new[] { (byte)(id >> 8), (byte)id }); return; }
                s = new TunnelStream(this, id, local);
                lock (gate) streams[id] = s;
                s.Accepted();
            }
            s.OnData(seq, flags, data);
        } else if (type == 4 && len >= 6 && s != null) {
            s.OnAck((uint)(buf[at + 2] << 24 | buf[at + 3] << 16 | buf[at + 4] << 8 | buf[at + 5]));
        } else if (type == 6 && s != null) {
            s.Close(false);
        }
    }

    // host: relay traffic of game socket `flow`, through a socket of its own (the relay tells the
    // game's sockets apart by the address they send from)
    void ToRelay(ushort flow, byte[] data) {
        UdpClient u;
        lock (gate) {
            if (closed) return;
            if (!hostFlows.TryGetValue(flow, out u)) {
                if (hostFlows.Count >= 16) return;
                u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                try { u.Client.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }
                u.Connect(new IPEndPoint(ep.Target, TunnelEndpoint.RelayPort));
                hostFlows[flow] = u;
                var client = u;
                new Thread(() => {
                    var any = new IPEndPoint(IPAddress.Any, 0);
                    while (!closed) {
                        byte[] reply;
                        try { reply = client.Receive(ref any); } catch { if (closed) return; continue; }
                        var b = new byte[2 + reply.Length];
                        b[0] = (byte)(flow >> 8); b[1] = (byte)flow;
                        Buffer.BlockCopy(reply, 0, b, 2, reply.Length);
                        Raw(5, b);
                    }
                }) { IsBackground = true }.Start();
            }
        }
        try { u.Send(data, data.Length); } catch { }
    }

    internal void Forget(TunnelStream s) { lock (gate) streams.Remove(s.Id); }

    internal void Tick() {
        List<TunnelStream> list;
        lock (gate) list = streams.Values.ToList();
        foreach (var s in list) s.Tick();
    }

    public void Close() {
        closed = true;
        List<TunnelStream> list;
        lock (gate) { list = streams.Values.ToList(); streams.Clear(); }
        foreach (var s in list) s.Close(false);
        lock (gate) { foreach (var u in hostFlows.Values) { try { u.Close(); } catch { } } hostFlows.Clear(); }
    }
}

// A TCP connection carried over the tunnel: numbered segments, resent until acknowledged, delivered
// in order. The first segment says which server port it is for; a FIN segment ends it.
class TunnelStream {
    class Seg { public uint Seq; public byte Flags; public byte[] Data; public DateTime Sent; public int Tries; }
    readonly TunnelPeer peer;
    public readonly ushort Id;
    readonly Socket local;
    readonly object gate = new object();
    readonly LinkedList<Seg> unacked = new LinkedList<Seg>();
    readonly Dictionary<uint, Seg> early = new Dictionary<uint, Seg>();
    uint sendSeq, recvNext;
    int rtoMs = 200;
    volatile bool closed;

    public TunnelStream(TunnelPeer peer, ushort id, Socket local) { this.peer = peer; Id = id; this.local = local; }

    // joiner: the opening segment, then the game's bytes
    public void Begin(int port) {
        Queue(1, new[] { (byte)(port >> 8), (byte)port });
        StartReader();
    }

    public void Accepted() { StartReader(); }

    void StartReader() {
        new Thread(() => {
            var buf = new byte[TunnelEndpoint.SegmentSize];
            try {
                while (!closed) {
                    int n = local.Receive(buf);
                    if (n <= 0) break;
                    var d = new byte[n];
                    Buffer.BlockCopy(buf, 0, d, 0, n);
                    Queue(0, d);
                }
            } catch { }
            if (!closed) Queue(2, new byte[0]);   // FIN: the game closed it
        }) { IsBackground = true }.Start();
    }

    // sends a segment (waiting while the window is full)
    void Queue(byte flags, byte[] data) {
        Seg s;
        lock (gate) {
            while (unacked.Count >= TunnelEndpoint.WindowSize && !closed) Monitor.Wait(gate, 200);
            if (closed) return;
            s = new Seg { Seq = sendSeq++, Flags = flags, Data = data, Sent = DateTime.UtcNow, Tries = 1 };
            unacked.AddLast(s);
        }
        Transmit(s);
    }

    void Transmit(Seg s) {
        var b = new byte[7 + s.Data.Length];
        b[0] = (byte)(Id >> 8); b[1] = (byte)Id;
        b[2] = (byte)(s.Seq >> 24); b[3] = (byte)(s.Seq >> 16); b[4] = (byte)(s.Seq >> 8); b[5] = (byte)s.Seq;
        b[6] = s.Flags;
        Buffer.BlockCopy(s.Data, 0, b, 7, s.Data.Length);
        peer.Raw(3, b);
    }

    internal void OnAck(uint next) {
        bool finDone = false;
        lock (gate) {
            bool progress = false;
            while (unacked.Count > 0 && (int)(unacked.First.Value.Seq - next) < 0) {
                if ((unacked.First.Value.Flags & 2) != 0) finDone = true;
                unacked.RemoveFirst();
                progress = true;
            }
            if (progress) { rtoMs = 200; Monitor.PulseAll(gate); }
        }
        if (finDone) Close(false);
    }

    // What arrived, in order, for the local socket: written by a thread of its own (the tunnel's receive
    // thread must never wait on a socket: it also carries the acknowledgements). A null ends the stream.
    readonly System.Collections.Concurrent.BlockingCollection<byte[]> outbox = new System.Collections.Concurrent.BlockingCollection<byte[]>();
    Thread writer;

    void StartWriter() {
        writer = new Thread(() => {
            try {
                foreach (byte[] d in outbox.GetConsumingEnumerable()) {
                    if (d == null) break;                          // the other side closed, after its data
                    local.Send(d);
                }
            } catch { Close(true); return; }
            Close(false);
        }) { IsBackground = true };
        writer.Start();
    }

    internal void OnData(uint seq, byte flags, byte[] data) {
        var deliver = new List<Seg>();
        uint ack;
        lock (gate) {
            if (writer == null) StartWriter();
            if (outbox.Count > 1024) {
                // the local program is slow to read: take nothing more for now (it is sent again)
            } else if (seq == recvNext) {
                deliver.Add(new Seg { Seq = seq, Flags = flags, Data = data });
                recvNext++;
                Seg next;
                while (early.TryGetValue(recvNext, out next)) { early.Remove(recvNext); deliver.Add(next); recvNext++; }
            } else if ((int)(seq - recvNext) > 0 && (int)(seq - recvNext) < 4096 && !early.ContainsKey(seq)) {
                early[seq] = new Seg { Seq = seq, Flags = flags, Data = data };
            }
            ack = recvNext;
        }
        var a = new byte[6];
        a[0] = (byte)(Id >> 8); a[1] = (byte)Id;
        a[2] = (byte)(ack >> 24); a[3] = (byte)(ack >> 16); a[4] = (byte)(ack >> 8); a[5] = (byte)ack;
        peer.Raw(4, a);
        foreach (var s in deliver) {
            if ((s.Flags & 2) != 0) { try { outbox.Add(null); } catch { } return; }   // the other side closed
            if ((s.Flags & 1) != 0) continue;                                        // (the opening segment: the port)
            if (s.Data.Length > 0) { try { outbox.Add(s.Data); } catch { return; } }
        }
    }

    // resends what wasn't acknowledged in time (oldest first, a burst at most)
    internal void Tick() {
        var resend = new List<Seg>();
        lock (gate) {
            if (closed || unacked.Count == 0) return;
            var first = unacked.First.Value;
            if ((DateTime.UtcNow - first.Sent).TotalMilliseconds < rtoMs) return;
            if (first.Tries > 40) { closed = true; }
            else {
                foreach (var s in unacked.Take(16)) { s.Sent = DateTime.UtcNow; s.Tries++; resend.Add(s); }
                rtoMs = Math.Min(rtoMs * 2, 2000);
            }
        }
        if (closed) { Close(true); return; }
        foreach (var s in resend) Transmit(s);
    }

    public void Close(bool reset) {
        lock (gate) {
            if (closed && !reset) return;
            closed = true;
            Monitor.PulseAll(gate);
        }
        try { outbox.CompleteAdding(); } catch { }
        if (reset) peer.Raw(6, new[] { (byte)(Id >> 8), (byte)Id });
        try { local.Shutdown(SocketShutdown.Both); } catch { }
        try { local.Close(); } catch { }
        peer.Forget(this);
    }
}

// ------------------------------------------------------------------------------------ host / join
// Host: a room code for this server. Joiners knock (through the brokers), get this PC's addresses,
// and both sides punch; their traffic then reaches the server on 127.0.0.1.
class RoomHost : IDisposable {
    public string Code { get; private set; }
    public event Action<string> Log;
    public event Action PlayersChanged;
    TunnelEndpoint tunnel;
    Rendezvous rendezvous;
    readonly HashSet<string> seen = new HashSet<string>();
    volatile bool closed;
    readonly JavaScriptSerializer json = new JavaScriptSerializer();

    public int Players { get { return tunnel == null ? 0 : tunnel.PeerCount; } }

    void Say(string s) { var h = Log; if (h != null) { try { h(s); } catch { } } }   // (a log never stops the room)

    // Opens the room (a few seconds: STUN and the brokers); null and why when it can't.
    public static RoomHost Open(Action<string> log, out string error) {
        var r = new RoomHost();
        if (log != null) r.Log += log;
        error = null;
        try {
            r.tunnel = new TunnelEndpoint(true);
            // (testing: FIFA10_ROOM_TARGET=<address of the server> instead of 127.0.0.1)
            string target = Environment.GetEnvironmentVariable("FIFA10_ROOM_TARGET");
            if (!string.IsNullOrEmpty(target)) r.tunnel.Target = IPAddress.Parse(target);
            r.tunnel.Log += r.Say;
            r.tunnel.PeerUp += p => { var h = r.PlayersChanged; if (h != null) h(); };
            r.tunnel.PeerDown += p => { var h = r.PlayersChanged; if (h != null) h(); };
            if (r.tunnel.DiscoverPublic(3000) == null)
                r.Say("[room] couldn't learn the internet address (STUN): only players on this network can join by code");
            r.Code = RoomCode.New();
            r.rendezvous = new Rendezvous();
            r.rendezvous.Message += r.OnMessage;
            if (r.rendezvous.Open(RoomCode.Topic(r.Code), 5000) == 0) {
                error = "the free public servers that introduce players didn't answer";
                r.Dispose();
                return null;
            }
            r.Say("[room] code " + RoomCode.Pretty(r.Code) + ", internet address " + r.tunnel.Public + ", " + r.rendezvous.Count + " broker(s)");
            new Thread(r.Refresh) { IsBackground = true }.Start();
            return r;
        } catch (Exception ex) {
            error = ex.Message;
            r.Dispose();
            return null;
        }
    }

    void OnMessage(byte[] payload) {
        string text = RoomCode.Open(Code, payload);
        if (text == null) return;
        Dictionary<string, object> m;
        try { m = json.Deserialize<Dictionary<string, object>>(text); } catch { return; }
        object t, n, a, ts;
        if (!m.TryGetValue("t", out t) || (string)t != "knock" || !m.TryGetValue("n", out n) || !m.TryGetValue("a", out a)) return;
        if (m.TryGetValue("ts", out ts) && Math.Abs(Now() - Convert.ToInt64(ts)) > 120) return;   // (an old message)
        string nonce = n as string;
        if (nonce == null) return;
        lock (seen) { if (!seen.Add(nonce)) return; }
        var candidates = TunnelEndpoint.ParseCandidates(a);
        if (candidates.Count == 0) return;
        uint session;
        var b = new byte[4];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
        session = BitConverter.ToUInt32(b, 0) | 1;
        Say("[room] a player knocks (" + string.Join(", ", candidates.Select(c => c.ToString()).ToArray()) + ")");
        tunnel.Punch(session, candidates);
        var welcome = new Dictionary<string, object> {
            { "t", "welcome" }, { "n", nonce }, { "s", session.ToString() }, { "a", tunnel.Candidates() }, { "ts", Now() } };
        rendezvous.Publish(RoomCode.Seal(Code, json.Serialize(welcome)));
    }

    // keeps the router's mapping for the socket alive (and the address current)
    void Refresh() {
        while (!closed) {
            for (int i = 0; i < 250 && !closed; i++) Thread.Sleep(100);
            if (!closed) tunnel.DiscoverPublic(3000);
        }
    }

    internal static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds; }

    public void Dispose() {
        closed = true;
        if (rendezvous != null) rendezvous.Dispose();
        if (tunnel != null) tunnel.Dispose();
    }
}

// Joiner: reaches the room's host and serves the game its server on `bind` (127.0.0.1).
class RoomJoin : IDisposable {
    TunnelEndpoint tunnel;
    TunnelPeer host;
    readonly List<TcpListener> listeners = new List<TcpListener>();
    UdpClient relay;
    readonly Dictionary<ushort, IPEndPoint> gameSockets = new Dictionary<ushort, IPEndPoint>();
    volatile bool closed;
    public event Action Lost;   // the host went away

    // Blocks up to ~25 s. progress(text) reports the steps.
    public static RoomJoin Connect(string code, IPAddress bind, Action<string> progress, out string error) {
        var j = new RoomJoin();
        error = null;
        Action<string> say = s => { if (progress != null) { try { progress(s); } catch { } } };
        var json = new JavaScriptSerializer();
        Rendezvous rv = null;
        try {
            j.tunnel = new TunnelEndpoint(false);
            if (progress != null) j.tunnel.Log += progress;
            say("Finding your internet address ...");
            j.tunnel.DiscoverPublic(3000);
            say("Looking for room " + RoomCode.Pretty(code) + " ...");
            rv = new Rendezvous();
            var welcome = new ManualResetEvent(false);
            Dictionary<string, object> answer = null;
            string nonce = Guid.NewGuid().ToString("N");
            rv.Message += payload => {
                string text = RoomCode.Open(code, payload);
                if (text == null) return;
                try {
                    var m = json.Deserialize<Dictionary<string, object>>(text);
                    object t, n;
                    if (m.TryGetValue("t", out t) && (string)t == "welcome" && m.TryGetValue("n", out n) && (string)n == nonce) {
                        answer = m;
                        welcome.Set();
                    }
                } catch { }
            };
            if (rv.Open(RoomCode.Topic(code), 5000) == 0) { error = "the free public servers that introduce players didn't answer"; j.Dispose(); return null; }
            var knock = new Dictionary<string, object> { { "t", "knock" }, { "n", nonce }, { "a", j.tunnel.Candidates() }, { "ts", RoomHost.Now() }, { "v", 1 } };
            byte[] sealedKnock = RoomCode.Seal(code, json.Serialize(knock));
            for (int i = 0; i < 6 && !welcome.WaitOne(0); i++) {   // (resent: a broker may have missed one)
                rv.Publish(sealedKnock);
                welcome.WaitOne(2000);
            }
            if (answer == null) { error = "no room " + RoomCode.Pretty(code) + " (is the host's launcher still open, with Play pressed?)"; j.Dispose(); return null; }
            uint session;
            if (!uint.TryParse(answer["s"] as string, out session)) { error = "the host's answer was damaged"; j.Dispose(); return null; }
            var candidates = TunnelEndpoint.ParseCandidates(answer.ContainsKey("a") ? answer["a"] : null);
            say("Connecting to the host through both routers ...");
            j.tunnel.Punch(session, candidates);
            j.host = j.tunnel.WaitPeer(session, 12000);
            if (j.host == null) {
                error = "the host's router and yours couldn't be connected directly (one of them is too strict: CGNAT, or some mobile " +
                        "networks). The host can open the ports and give you the internet address, or you can host instead";
                j.Dispose();
                return null;
            }
            j.tunnel.PeerDown += p => { if (p == j.host && !j.closed) { var h = j.Lost; if (h != null) h(); } };
            if (!j.Serve(bind, out error)) { j.Dispose(); return null; }
            return j;
        } catch (Exception ex) {
            error = ex.Message;
            j.Dispose();
            return null;
        } finally {
            if (rv != null) rv.Dispose();
        }
    }

    // where the game expects its server: TCP 42100 and 10041, UDP 3658 on `bind`
    bool Serve(IPAddress bind, out string error) {
        error = null;
        try {
            foreach (int port in new[] { TunnelEndpoint.RedirectorPort, TunnelEndpoint.BlazePort }) {
                var l = new TcpListener(bind, port);
                l.Start();
                listeners.Add(l);
                int p = port;
                new Thread(() => {
                    while (!closed) {
                        Socket s;
                        try { s = l.AcceptSocket(); } catch { return; }
                        s.NoDelay = true;
                        host.OpenStream(s, p);
                    }
                }) { IsBackground = true }.Start();
            }
            relay = new UdpClient(new IPEndPoint(bind, TunnelEndpoint.RelayPort));
            try { relay.Client.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }
            host.FlowToGame = (flow, data) => {
                IPEndPoint game;
                lock (gameSockets) gameSockets.TryGetValue(flow, out game);
                if (game != null) { try { relay.Send(data, data.Length, game); } catch { } }
            };
            new Thread(() => {
                var from = new IPEndPoint(IPAddress.Any, 0);
                while (!closed) {
                    byte[] data;
                    try { data = relay.Receive(ref from); } catch { if (closed) return; continue; }
                    ushort flow = (ushort)from.Port;
                    lock (gameSockets) gameSockets[flow] = from;
                    host.SendFlow(flow, data, data.Length);
                }
            }) { IsBackground = true }.Start();
            return true;
        } catch (SocketException ex) {
            error = "another program uses the game's server ports on this PC (" + ex.Message + ")";
            return false;
        }
    }

    public void Dispose() {
        closed = true;
        foreach (var l in listeners) { try { l.Stop(); } catch { } }
        listeners.Clear();
        if (relay != null) { try { relay.Close(); } catch { } }
        if (tunnel != null) tunnel.Dispose();
    }
}

}  // namespace Fifa10Launcher
