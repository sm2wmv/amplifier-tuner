using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AmplifierTuner
{
    // A deliberately small, bounded HTTP/1.1 server for the local control page.
    // TcpListener avoids machine-wide HTTP URL reservations/admin installation.
    // Each request gets one response and the connection is then closed.
    public sealed class PhoneServer : IDisposable
    {
        private readonly TuningController controller;
        private readonly object lifecycle = new object();
        private readonly object attemptsGate = new object();
        private readonly Queue<DateTime> failedPairs = new Queue<DateTime>();
        private readonly HashSet<string> allowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, byte[]> assets = new Dictionary<string, byte[]>();
        private readonly Semaphore slots = new Semaphore(24, 24);
        private TcpListener listener;
        private Thread acceptThread;
        private volatile bool stopped;
        public int Port { get; private set; }
        public string PairingCode { get; private set; }
        public string[] Addresses { get; private set; }

        public PhoneServer(TuningController controller, int port, bool loopbackOnly)
        {
            if (port < 1024 || port > 65535) throw new ArgumentException("Phone port must be between 1024 and 65535.");
            this.controller = controller;
            Port = port;
            PairingCode = TuningController.RandomToken(5).ToUpperInvariant();
            var addresses = new List<string>();
            allowedHosts.Add("localhost:" + port);
            allowedHosts.Add("127.0.0.1:" + port);
            if (!loopbackOnly)
            {
                // Prefer a usable LAN route over host-only VM adapters, which
                // Windows often lists first but phones cannot normally reach.
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces().OrderByDescending(NetworkPriority))
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation item in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (item.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string host = item.Address + ":" + port;
                        if (allowedHosts.Add(host)) addresses.Add("http://" + host);
                    }
                }
            }
            addresses.Add("http://127.0.0.1:" + port);
            Addresses = addresses.ToArray();
            foreach (string filename in new[] { "index.html", "style.css", "app.js" })
            {
                using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("web." + filename))
                {
                    if (source == null) throw new InvalidOperationException("Missing phone page: " + filename);
                    using (var buffer = new MemoryStream()) { source.CopyTo(buffer); assets["/" + filename] = buffer.ToArray(); }
                }
            }
            listener = new TcpListener(loopbackOnly ? IPAddress.Loopback : IPAddress.Any, port);
            listener.Start(24);
            acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "Phone HTTP listener" };
            acceptThread.Start();
        }

        private static int NetworkPriority(NetworkInterface nic)
        {
            int score = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 20 : nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 10 : 0;
            if (nic.GetIPProperties().GatewayAddresses.Any(item => item.Address.AddressFamily == AddressFamily.InterNetwork && !item.Address.Equals(IPAddress.Any))) score += 100;
            return score;
        }

        private void AcceptLoop()
        {
            try
            {
                while (!stopped)
                {
                    TcpClient client = listener.AcceptTcpClient();
                    if (!slots.WaitOne(0)) { client.Close(); continue; }
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try { Handle(client); }
                        finally { client.Close(); slots.Release(); }
                    });
                }
            }
            catch (SocketException) { if (!stopped) controller.TakeLocalControl("Phone listener failed. PTT released."); }
            catch (ObjectDisposedException) { }
        }

        private void Handle(TcpClient client)
        {
            client.ReceiveTimeout = 1200;
            client.SendTimeout = 1200;
            client.NoDelay = true;
            NetworkStream stream = client.GetStream();
            try
            {
                Request request = ReadRequest(stream);
                if (!allowedHosts.Contains(request.Host)) throw new ControlException("Use the PC address shown in the app.", 403);
                if (request.Origin != null && request.Origin != "http://" + request.Host)
                    throw new ControlException("Cross-origin control is not allowed.", 403);
                if (request.Method == "GET")
                {
                    string path = request.Path == "/" ? "/index.html" : request.Path;
                    byte[] asset;
                    if (!assets.TryGetValue(path, out asset)) throw new ControlException("Not found.", 404);
                    string contentType = path.EndsWith(".css") ? "text/css" : path.EndsWith(".js") ? "text/javascript" : "text/html";
                    WriteResponse(stream, 200, contentType + "; charset=utf-8", asset);
                    return;
                }
                if (request.Method != "POST") throw new ControlException("Method not allowed.", 405);
                if (!request.ContentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase))
                    throw new ControlException("JSON is required.", 415);
                var json = new JavaScriptSerializer { MaxJsonLength = 8192, RecursionLimit = 8 };
                Dictionary<string, object> body;
                try { body = json.Deserialize<Dictionary<string, object>>(request.Body); }
                catch { throw new ControlException("Invalid JSON.", 400); }
                if (body == null) throw new ControlException("JSON object required.", 400);
                object result;
                if (request.Path == "/api/cat" || request.Path == "/api/start")
                {
                    // Serial I/O needs its own request slot so heartbeats, Stop,
                    // and Disable stay responsive while the radio replies.
                    if (stopped) throw new ControlException("Phone control is disabled.", 503);
                    result = request.Path == "/api/cat" ? DispatchCat(body) : Dispatch(request.Path, body, json);
                }
                else lock (lifecycle)
                {
                    if (stopped) throw new ControlException("Phone control is disabled.", 503);
                    result = Dispatch(request.Path, body, json);
                }
                WriteJson(stream, 200, result);
            }
            catch (ControlException ex) { TryError(stream, ex.StatusCode, ex.Message); }
            catch (ArgumentException ex) { TryError(stream, 400, ex.Message); }
            catch (IOException) { }
            catch (SocketException) { }
            catch (Exception) { TryError(stream, 500, "Request failed. Check the PC application."); }
        }

        private object Dispatch(string path, Dictionary<string, object> body, JavaScriptSerializer json)
        {
            if (path == "/api/pair")
            {
                lock (attemptsGate)
                {
                    DateTime now = DateTime.UtcNow;
                    while (failedPairs.Count > 0 && (now - failedPairs.Peek()).TotalSeconds > 60) failedPairs.Dequeue();
                    if (failedPairs.Count >= 8) throw new ControlException("Too many pairing attempts. Wait one minute.", 429);
                    string code = StringField(body, "code").Replace(" ", "").Replace("-", "").ToUpperInvariant();
                    if (code != PairingCode)
                    {
                        failedPairs.Enqueue(now);
                        throw new ControlException("Pairing code does not match the PC.", 401);
                    }
                }
                return controller.PairPhone();
            }
            string token = StringField(body, "token");
            switch (path)
            {
                case "/api/heartbeat":
                    object held;
                    if (!body.TryGetValue("held", out held) || !(held is bool)) throw new ArgumentException("Held state is required.");
                    return controller.PhoneHeartbeat(token, StringField(body, "challenge"), (bool)held);
                case "/api/start":
                    controller.Start(StringField(body, "mode"), token, IntegerField(body, "revision"));
                    return controller.GetState();
                case "/api/stop":
                    controller.StopFromPhone(token);
                    return controller.GetState();
                case "/api/release":
                    controller.ReleasePhone(token);
                    return new { released = true };
                case "/api/settings":
                    object raw;
                    if (!body.TryGetValue("settings", out raw)) throw new ArgumentException("Settings are required.");
                    var fields = raw as Dictionary<string, object>;
                    if (fields == null) throw new ArgumentException("Settings must be an object.");
                    foreach (string name in new[] { "Wpm", "DutyPercent", "PreDelayMs", "PulseLimitSeconds", "KeyDownLimitSeconds" })
                        if (!fields.ContainsKey(name) || fields[name] == null) throw new ArgumentException("Missing setting: " + name);
                    TuningSettings value;
                    try { value = json.Deserialize<TuningSettings>(json.Serialize(fields)); }
                    catch { throw new ArgumentException("Settings must contain numeric values."); }
                    controller.UpdateSettings(value, token);
                    return controller.GetState();
                default: throw new ControlException("Not found.", 404);
            }
        }

        private ControllerState DispatchCat(Dictionary<string, object> body)
        {
            string token = StringField(body, "token");
            string name = StringField(body, "action");
            CatCommand command;
            if (!Enum.TryParse(name, out command) || Enum.GetName(typeof(CatCommand), command) != name)
                throw new ArgumentException("Unknown radio CAT action.");
            long value = command == CatCommand.Read ? 0 : IntegerField(body, "value");
            return controller.ChangeCat(command, value, token, IntegerField(body, "revision"));
        }

        private static long IntegerField(Dictionary<string, object> body, string name)
        {
            object value;
            long number;
            if (!body.TryGetValue(name, out value) ||
                !Int64.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                throw new ArgumentException("An integer is required for " + name + ".");
            return number;
        }

        private static string StringField(Dictionary<string, object> body, string name)
        {
            object value;
            if (!body.TryGetValue(name, out value) || !(value is string) || ((string)value).Length == 0)
                throw new ArgumentException("Missing field: " + name);
            return (string)value;
        }

        private sealed class Request
        {
            public string Method, Path, Host, Origin, ContentType = "", Body;
        }

        private static Request ReadRequest(NetworkStream stream)
        {
            var header = new List<byte>();
            int matched = 0;
            byte[] terminator = { 13, 10, 13, 10 };
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (matched < 4)
            {
                if (header.Count >= 8192 || timer.ElapsedMilliseconds > 1500) throw new ControlException("Request headers too large or too slow.", 400);
                int value = stream.ReadByte();
                if (value < 0) throw new IOException("Client disconnected.");
                header.Add((byte)value);
                matched = value == terminator[matched] ? matched + 1 : (value == 13 ? 1 : 0);
            }
            string[] lines = Encoding.ASCII.GetString(header.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length != 3 || first[2] != "HTTP/1.1") throw new ControlException("HTTP/1.1 is required.", 400);
            var request = new Request { Method = first[0], Path = first[1] };
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length && lines[i].Length != 0; i++)
            {
                int split = lines[i].IndexOf(':');
                if (split < 1) throw new ControlException("Invalid header.", 400);
                string name = lines[i].Substring(0, split);
                if (headers.ContainsKey(name)) throw new ControlException("Duplicate header.", 400);
                headers[name] = lines[i].Substring(split + 1).Trim();
            }
            if (!headers.TryGetValue("Host", out request.Host)) throw new ControlException("Host required.", 400);
            headers.TryGetValue("Origin", out request.Origin);
            string contentType;
            if (headers.TryGetValue("Content-Type", out contentType)) request.ContentType = contentType;
            if (headers.ContainsKey("Transfer-Encoding") || headers.ContainsKey("Expect")) throw new ControlException("Unsupported request encoding.", 400);
            int length = 0;
            string lengthText;
            if (headers.TryGetValue("Content-Length", out lengthText) && (!int.TryParse(lengthText, out length) || length < 0 || length > 8192))
                throw new ControlException("Request body too large.", 413);
            byte[] data = new byte[length];
            int read = 0;
            while (read < length)
            {
                if (timer.ElapsedMilliseconds > 1500) throw new ControlException("Request too slow.", 400);
                int count = stream.Read(data, read, length - read);
                if (count == 0) throw new IOException("Client disconnected.");
                read += count;
            }
            request.Body = Encoding.UTF8.GetString(data);
            return request;
        }

        private static void WriteJson(NetworkStream stream, int status, object body)
        {
            WriteResponse(stream, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body)));
        }

        private static void TryError(NetworkStream stream, int status, string error)
        {
            try { WriteJson(stream, status, new { error = error }); } catch { }
        }

        private static void WriteResponse(NetworkStream stream, int status, string contentType, byte[] content)
        {
            string reason = status == 200 ? "OK" : "Error";
            string headers = "HTTP/1.1 " + status + " " + reason + "\r\nContent-Type: " + contentType +
                "\r\nContent-Length: " + content.Length + "\r\nConnection: close\r\nCache-Control: no-store\r\n" +
                "X-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\n" +
                "Content-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'\r\n\r\n";
            byte[] bytes = Encoding.ASCII.GetBytes(headers);
            stream.Write(bytes, 0, bytes.Length);
            stream.Write(content, 0, content.Length);
        }

        public void Dispose()
        {
            lock (lifecycle)
            {
                if (stopped) return;
                stopped = true;
                controller.TakeLocalControl("Phone control disabled. PTT released.");
                listener.Stop();
            }
            if (acceptThread != null) acceptThread.Join(1500);
        }
    }
}
