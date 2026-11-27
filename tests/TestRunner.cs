using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AmplifierTuner.Tests
{
    internal sealed class FakeClock : IMonotonicClock
    {
        public double Time;
        public double NowMs { get { return Time; } }
    }

    internal sealed class RecordingOutput : IKeyingOutput
    {
        public bool Ptt, Key, Closed, FailKeyRelease, FailAssert, FailHealth;
        public readonly List<string> Writes = new List<string>();
        public string Name { get { return "Test output"; } }
        public bool IsSimulation { get { return true; } }
        public void SetPtt(bool active)
        {
            lock (Writes) { Writes.Add("ptt:" + active); Ptt = active; }
            if (active && FailAssert) throw new IOException("PTT write failed.");
        }
        public void SetKey(bool active)
        {
            lock (Writes) { Writes.Add("key:" + active); Key = active; }
            if (!active && FailKeyRelease) throw new IOException("CW write failed.");
        }
        public void CheckHealth() { if (FailHealth) throw new IOException("Adapter unplugged."); }
        public void Dispose() { Closed = true; }
    }

    internal sealed class Fixture : IDisposable
    {
        public readonly FakeClock Clock = new FakeClock();
        public readonly RecordingOutput Output = new RecordingOutput();
        public readonly TuningController Controller;
        public Fixture() { Controller = new TuningController(Clock, false); Controller.Connect(Output); Controller.LocalHeartbeat(); }
        public void Start(string mode) { Controller.Start(mode, null, Controller.GetState().revision); }
        public void At(double ms) { Clock.Time = ms; Controller.Tick(); }
        public void LocalAdvance(int durationMs)
        {
            double end = Clock.Time + durationMs;
            while (Clock.Time < end) { Clock.Time = Math.Min(end, Clock.Time + 100); Controller.LocalHeartbeat(); Controller.Tick(); }
        }
        public void Dispose() { Controller.Dispose(); }
    }

    internal static partial class TestRunner
    {
        private static int passed, failed;
        private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        private static void Equal(double expected, double actual) { Check(Math.Abs(expected - actual) < 0.0001, "Expected " + expected + "; got " + actual); }
        private static void Reject(Action action, int status)
        {
            try { action(); }
            catch (ControlException ex) { Check(ex.StatusCode == status, "Expected HTTP " + status + ", got " + ex.StatusCode); return; }
            throw new Exception("Expected rejection " + status);
        }
        private static void Invalid(Action action)
        {
            try { action(); } catch (ArgumentException) { return; }
            throw new Exception("Expected invalid input to fail.");
        }
        private static void Test(string name, Action action)
        {
            try { action(); passed++; Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex); }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--serve") return Serve(args);
            using (var timer = new TimerResolution())
            {
                Test("Default speed, duty, and 300 ms pre-delay", delegate
                {
                    var settings = new TuningSettings(); settings.Validate();
                    Equal(300, settings.PreDelayMs); Equal(60, settings.OnMs); Equal(60, settings.OffMs); Equal(1000.0 / 120, settings.FrequencyHz);
                    settings.DutyPercent = 25; Equal(30, settings.OnMs); Equal(90, settings.OffMs); Equal(120, settings.PeriodMs);
                });
                Test("QR pairs in one scan with code in a URL fragment", delegate
                {
                    string link = PhoneQr.PairingUrl("http://192.0.2.10:8073", "ABCDEF1234");
                    var uri = new Uri(link);
                    Check(uri.Host == "192.0.2.10" && uri.Port == 8073, "QR address changed.");
                    Check(uri.PathAndQuery == "/" && uri.Fragment == "#pair=ABCDEF1234", "Pairing code leaked into HTTP path/query.");
                    Invalid(delegate { PhoneQr.PairingUrl("http://127.0.0.1:8073", "bad-code"); });
                    using (var bitmap = PhoneQr.Create(link, 3))
                    {
                        Check(bitmap.Width == bitmap.Height && bitmap.Width >= 100, "QR image is invalid.");
                        Check(bitmap.GetPixel(0, 0).ToArgb() == System.Drawing.Color.White.ToArgb(), "QR quiet zone is missing.");
                    }
                });
                Test("Reject invalid speeds, weights, delays, limits, and pin conflicts", delegate
                {
                    foreach (double value in new[] { double.NaN, double.PositiveInfinity, 0, 101 }) Invalid(delegate { new TuningSettings { Wpm = value }.Validate(); });
                    foreach (double value in new[] { double.NaN, double.NegativeInfinity, 0, 100 }) Invalid(delegate { new TuningSettings { DutyPercent = value }.Validate(); });
                    Invalid(delegate { new TuningSettings { PreDelayMs = -1 }.Validate(); });
                    Invalid(delegate { new TuningSettings { PreDelayMs = 3001 }.Validate(); });
                    Invalid(delegate { new TuningSettings { PulseLimitSeconds = 0 }.Validate(); });
                    Invalid(delegate { new TuningSettings { KeyDownLimitSeconds = 16 }.Validate(); });
                    Invalid(delegate { new PortSettings { PttLine = "DTR", CwLine = "DTR" }.Validate(); });
                    Invalid(delegate { new PortSettings { Simulation = false, PortName = "arbitrary" }.Validate(); });
                    new PortSettings { Simulation = false, PortName = "COM123" }.Validate();
                });
                Test("PTT precedes CW by configured delay, then 50% pulses", delegate
                {
                    using (var f = new Fixture())
                    {
                        f.Start("pulse"); Check(f.Output.Ptt && !f.Output.Key, "PTT must assert alone.");
                        f.At(299); Check(!f.Output.Key, "CW started early.");
                        f.At(300); Check(f.Output.Key, "First pulse missing.");
                        f.At(359); Check(f.Output.Key, "Pulse shortened.");
                        f.At(360); Check(!f.Output.Key && f.Output.Ptt, "PTT must stay up during the off interval.");
                        f.At(420); Check(f.Output.Key, "Second pulse missing.");
                        f.Controller.Stop("test");
                        Check(!f.Output.Key && !f.Output.Ptt, "Stop did not release.");
                        Check(f.Output.Writes[f.Output.Writes.Count - 2] == "key:False" && f.Output.Writes[f.Output.Writes.Count - 1] == "ptt:False", "Release CW before PTT.");
                    }
                });
                Test("Custom pre-delay also applies to continuous key-down", delegate
                {
                    using (var f = new Fixture())
                    {
                        f.Controller.UpdateSettings(new TuningSettings { PreDelayMs = 450 }, null); f.Start("keydown");
                        f.At(449); Check(f.Output.Ptt && !f.Output.Key, "Early key-down.");
                        f.At(450); Check(f.Output.Key, "Key-down missing.");
                        f.At(900); Check(f.Output.Key, "Key-down must be continuous.");
                    }
                });
                Test("Stop during pre-delay prevents all subsequent keying", delegate
                {
                    using (var f = new Fixture()) { f.Start("pulse"); f.At(100); f.Controller.Stop("released"); f.At(500); Check(!f.Output.Ptt && !f.Output.Key, "Delayed CW started after Stop."); }
                });
                Test("LED snapshots retain fast pulse activity and next-edge timing", delegate
                {
                    using (var f = new Fixture())
                    {
                        f.Controller.UpdateSettings(new TuningSettings { Wpm = 60, DutyPercent = 10 }, null); f.Start("pulse");
                        Equal(300, f.Controller.GetState().transitionInMs);
                        f.At(300); Equal(1, f.Controller.GetState().keyPulses); Equal(4, f.Controller.GetState().transitionInMs);
                        f.At(304); Check(!f.Output.Key, "4 ms pulse did not end."); Equal(1, f.Controller.GetState().keyPulses); Equal(36, f.Controller.GetState().transitionInMs);
                        f.At(340); Equal(2, f.Controller.GetState().keyPulses);
                        f.Controller.Stop("test"); Check(!f.Controller.GetState().ptt, "LED state remains active after stop.");
                    }
                });
                Test("25% duty uses 30 ms on and 90 ms off at 20 WPM", delegate
                {
                    using (var f = new Fixture())
                    {
                        f.Controller.UpdateSettings(new TuningSettings { DutyPercent = 25 }, null); f.Start("pulse");
                        f.At(300); f.At(329); Check(f.Output.Key, "On period too short."); f.At(330); Check(!f.Output.Key, "On period too long.");
                        f.At(419); Check(!f.Output.Key, "Off period too short."); f.At(420); Check(f.Output.Key, "Cycle rate changed.");
                    }
                });
                Test("Slow scheduler never bursts through missed pulse edges", delegate
                {
                    using (var f = new Fixture()) { f.Start("pulse"); f.At(300); int before = f.Output.Writes.Count; f.At(575); Check(f.Output.Writes.Count == before + 1 && !f.Output.Key, "Catch-up generated multiple edges."); }
                });
                Test("PC UI heartbeat expiration releases both lines", delegate
                {
                    using (var f = new Fixture()) { f.Start("keydown"); f.At(300); f.At(999); Check(f.Output.Ptt, "Released early."); f.At(1000); Check(!f.Output.Ptt && !f.Output.Key, "UI watchdog did not release."); }
                });
                Test("Pulse and key-down limits remain effective with live heartbeats", delegate
                {
                    foreach (string mode in new[] { "pulse", "keydown" })
                    {
                        using (var f = new Fixture())
                        {
                            f.Controller.UpdateSettings(new TuningSettings { PulseLimitSeconds = 2, KeyDownLimitSeconds = 2 }, null);
                            f.Start(mode); f.LocalAdvance(1999); Check(f.Output.Ptt, "Limit fired early.");
                            f.LocalAdvance(1); Check(!f.Output.Ptt && !f.Output.Key, "Transmit limit not enforced.");
                            Check(f.Controller.GetState().message.Contains("time limit"), "Wrong stop reason.");
                        }
                    }
                });
                Test("Start and settings cannot extend or replace an active transmission", delegate
                {
                    using (var f = new Fixture())
                    {
                        f.Start("pulse"); Reject(delegate { f.Start("keydown"); }, 409);
                        Reject(delegate { f.Controller.UpdateSettings(new TuningSettings { Wpm = 40 }, null); }, 409);
                    }
                });
                Test("Phone watchdog expires without local status reads extending it", delegate
                {
                    using (var f = new Fixture())
                    {
                        PhoneSession session = f.Controller.PairPhone();
                        f.Controller.Start("pulse", session.token, session.state.revision);
                        f.At(300); f.Controller.LocalHeartbeat(); f.Controller.GetState();
                        f.At(999); Check(f.Output.Ptt, "Phone expired early.");
                        f.At(1000); Check(!f.Output.Ptt && !f.Output.Key, "Phone watchdog failed.");
                        Reject(delegate { f.Controller.PhoneHeartbeat(session.token, session.challenge, false); }, 401);
                        Check(f.Controller.GetState().owner == "pc", "Expired phone kept ownership.");
                    }
                });
                Test("Fresh phone challenge extends lease, replay cannot", delegate
                {
                    using (var f = new Fixture())
                    {
                        PhoneSession old = f.Controller.PairPhone(); f.Clock.Time = 600;
                        PhoneSession current = f.Controller.PhoneHeartbeat(old.token, old.challenge, true);
                        f.Controller.Start("keydown", current.token, current.state.revision);
                        f.At(900); Check(f.Output.Key, "No key-down.");
                        f.Clock.Time = 1100; Reject(delegate { f.Controller.PhoneHeartbeat(old.token, old.challenge, true); }, 409);
                        f.At(1599); Check(f.Output.Ptt, "Fresh challenge did not extend lease.");
                        f.At(1600); Check(!f.Output.Ptt, "Replay extended lease.");
                    }
                });
                Test("Late heartbeat is rejected even before the worker runs", delegate
                {
                    using (var f = new Fixture())
                    {
                        PhoneSession session = f.Controller.PairPhone(); f.Controller.Start("pulse", session.token, session.state.revision);
                        f.Clock.Time = 1000;
                        Reject(delegate { f.Controller.PhoneHeartbeat(session.token, session.challenge, true); }, 401);
                        Check(!f.Output.Ptt, "Expired lease revived.");
                    }
                });
                Test("Released phone hold stops key-down via heartbeat", delegate
                {
                    using (var f = new Fixture())
                    {
                        PhoneSession session = f.Controller.PairPhone(); f.Controller.Start("keydown", session.token, session.state.revision);
                        f.At(300); f.Controller.PhoneHeartbeat(session.token, session.challenge, false);
                        Check(!f.Output.Key && !f.Output.Ptt, "Hold release ignored.");
                    }
                });
                Test("Only one owner; PC Stop and takeover always work", delegate
                {
                    using (var f = new Fixture())
                    {
                        PhoneSession session = f.Controller.PairPhone();
                        Reject(delegate { f.Controller.PairPhone(); }, 409);
                        Reject(delegate { f.Start("pulse"); }, 409);
                        f.Controller.Start("pulse", session.token, session.state.revision);
                        f.Controller.Stop("PC Stop"); Check(!f.Output.Ptt, "PC Stop failed.");
                        f.Controller.TakeLocalControl("PC takeover");
                        Reject(delegate { f.Controller.Start("pulse", session.token, f.Controller.GetState().revision); }, 401);
                    }
                });
                Test("Phone cannot pair during PC transmission", delegate
                {
                    using (var f = new Fixture()) { f.Start("pulse"); Reject(delegate { f.Controller.PairPhone(); }, 409); Check(f.Output.Ptt, "Rejected pair interfered with PC transmission."); }
                });
                Test("Stop invalidates delayed and replayed Start requests", delegate
                {
                    using (var f = new Fixture())
                    {
                        PhoneSession session = f.Controller.PairPhone(); f.Controller.StopFromPhone(session.token);
                        Reject(delegate { f.Controller.Start("keydown", session.token, session.state.revision); }, 409);
                        Check(!f.Output.Ptt, "Delayed Start keyed after Stop.");
                        long revision = f.Controller.GetState().revision; f.Controller.Start("pulse", session.token, revision);
                        Reject(delegate { f.Controller.Start("pulse", session.token, revision); }, 409);
                    }
                });
                Test("Reconnect starts idle and never resumes transmission", delegate
                {
                    using (var f = new Fixture())
                    {
                        PhoneSession old = f.Controller.PairPhone(); f.Controller.Start("pulse", old.token, old.state.revision); f.At(1000);
                        PhoneSession current = f.Controller.PairPhone();
                        Check(current.state.mode == "idle" && !f.Output.Ptt, "Pairing restarted transmission.");
                        Reject(delegate { f.Controller.Start("pulse", old.token, current.state.revision); }, 401);
                    }
                });
                Test("Serial fault releases PTT even when CW release throws", delegate
                {
                    using (var f = new Fixture())
                    {
                        f.Start("pulse"); f.At(300); f.Output.FailKeyRelease = true;
                        f.Controller.Stop("stop");
                        Check(!f.Output.Ptt && f.Output.Closed, "PTT release skipped after CW error.");
                        Check(!f.Controller.GetState().connected && f.Controller.GetState().message.Contains("unconfirmed"), "Fault not exposed.");
                    }
                });
                Test("Failed PTT assertion is cleaned up", delegate
                {
                    using (var f = new Fixture()) { f.Output.FailAssert = true; Reject(delegate { f.Start("pulse"); }, 503); Check(!f.Output.Ptt && f.Output.Closed, "Assert failure leaked output."); }
                });
                Test("USB health failure releases steady key-down and revokes phone", delegate
                {
                    using (var f = new Fixture())
                    {
                        PhoneSession session = f.Controller.PairPhone(); f.Controller.Start("keydown", session.token, session.state.revision);
                        f.At(300); f.Output.FailHealth = true; f.At(550);
                        Check(!f.Output.Ptt && !f.Output.Key && f.Output.Closed, "Adapter failure not handled.");
                        Reject(delegate { f.Controller.PhoneHeartbeat(session.token, session.challenge, true); }, 401);
                    }
                });
                Test("Long timing interruption releases even with a new UI heartbeat", delegate
                {
                    using (var f = new Fixture()) { f.Start("pulse"); f.At(300); f.Clock.Time = 1400; f.Controller.LocalHeartbeat(); f.Controller.Tick(); Check(!f.Output.Ptt, "Timing interruption resumed output."); }
                });
                Test("Dispose and disconnect release outputs and invalidate sessions", delegate
                {
                    var f = new Fixture(); PhoneSession session = f.Controller.PairPhone(); f.Controller.Start("pulse", session.token, session.state.revision);
                    f.Controller.Disconnect(); Check(!f.Output.Ptt && f.Output.Closed, "Disconnect failed.");
                    Reject(delegate { f.Controller.PhoneHeartbeat(session.token, session.challenge, false); }, 401); f.Dispose(); f.Dispose();
                });
                Test("Real worker releases lost phone connection without HTTP or UI work", delegate
                {
                    var output = new RecordingOutput();
                    using (var controller = new TuningController())
                    {
                        controller.Connect(output); PhoneSession session = controller.PairPhone();
                        controller.Start("keydown", session.token, session.state.revision);
                        Thread.Sleep(1150);
                        ControllerState state = controller.GetState();
                        Check(!state.ptt && !state.key && state.mode == "idle", "Worker watchdog did not run.");
                    }
                });
                Test("HTTP pairing, commands, authentication, origins, and disable", HttpIntegration);
                TestRadioCat();
            }
            Console.WriteLine("\n" + passed + " passed; " + failed + " failed.");
            return failed == 0 ? 0 : 1;
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port;
        }

        private static Dictionary<string, object> Post(int port, string path, object body, int expected, string origin)
        {
            var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
            request.Proxy = null; request.Method = "POST"; request.KeepAlive = false; request.Timeout = 2000;
            request.ServicePoint.Expect100Continue = false;
            request.ContentType = "application/json";
            if (origin != null) request.Headers["Origin"] = origin;
            byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body)); request.ContentLength = bytes.Length;
            using (Stream stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
            HttpWebResponse response;
            try { response = (HttpWebResponse)request.GetResponse(); }
            catch (WebException ex) { response = (HttpWebResponse)ex.Response; if (response == null) throw; }
            using (response)
            {
                Check((int)response.StatusCode == expected, path + " expected " + expected + " got " + response.StatusCode);
                Check(response.Headers["Cache-Control"] == "no-store", "API response can be cached.");
                using (var reader = new StreamReader(response.GetResponseStream())) return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
            }
        }

        private static void HttpIntegration()
        {
            using (var f = new Fixture())
            using (var server = new PhoneServer(f.Controller, FreePort(), true))
            {
                int port = server.Port;
                Post(port, "/api/pair", new { code = "wrong" }, 401, null);
                Post(port, "/api/pair", new { code = server.PairingCode }, 403, "http://untrusted.example");
                var pair = Post(port, "/api/pair", new { code = server.PairingCode }, 200, "http://127.0.0.1:" + port);
                string token = (string)pair["token"], challenge = (string)pair["challenge"];
                var state = (Dictionary<string, object>)pair["state"];
                Post(port, "/api/start", new { token = "wrong", mode = "pulse", revision = state["revision"] }, 401, null);
                Post(port, "/api/settings", new { token = token, settings = new { Wpm = 30 } }, 400, null);
                Post(port, "/api/settings", new { token = token, settings = new TuningSettings { Wpm = 101 } }, 400, null);
                var settings = new TuningSettings { PreDelayMs = 500, DutyPercent = 25, Wpm = 100 };
                state = Post(port, "/api/settings", new { token = token, settings = settings }, 200, null);
                Post(port, "/api/start", new { token = token, mode = "pulse", revision = state["revision"] }, 200, null);
                f.At(499); Check(f.Output.Ptt && !f.Output.Key, "HTTP settings ignored."); f.At(500); Check(f.Output.Key, "HTTP start failed.");
                f.At(506); Check(!f.Output.Key, "100 WPM at 25% must key for 6 ms.");
                Post(port, "/api/heartbeat", new { token = token, challenge = challenge, held = false }, 200, null);
                Post(port, "/api/stop", new { token = token }, 200, null); Check(!f.Output.Ptt, "HTTP Stop failed.");
                server.Dispose(); Check(f.Controller.GetState().owner == "pc", "Disable retained phone control.");
                Reject(delegate { f.Controller.Start("pulse", token, f.Controller.GetState().revision); }, 401);
            }
        }

        private static int Serve(string[] args)
        {
            // Explicit simulation-only browser test fixture. It cannot open COM ports.
            int port = args.Length > 1 ? int.Parse(args[1]) : 18073;
            using (var timer = new TimerResolution())
            using (var controller = new TuningController())
            {
                controller.Connect(new SimulationOutput());
                using (var server = new PhoneServer(controller, port, true))
                {
                    string info = new JavaScriptSerializer().Serialize(new { port = port, code = server.PairingCode });
                    Console.WriteLine(info);
                    if (args.Length > 2) File.WriteAllText(args[2], info);
                    Console.WriteLine("Simulation server running on loopback. Press Enter to stop.");
                    Console.ReadLine();
                }
            }
            return 0;
        }
    }
}
