using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AmplifierTuner.Tests
{
    internal static partial class TestRunner
    {
        private const string K3NormalPower = "IC\u0080\u0080\u0080\u0080\u0080;";

        private sealed class ScriptedCat : ICatTransport
        {
            private readonly Queue<string> script;
            private Queue<char> input = new Queue<char>();
            public bool Disposed { get; private set; }
            public Action<string> OnWrite { get; set; }

            internal ScriptedCat(params string[] exchanges) { script = new Queue<string>(exchanges); }
            public void Open() { }
            public void DiscardInput() { input.Clear(); }
            public void Write(string commands)
            {
                Check(script.Count >= 2, "Unexpected CAT write " + commands);
                string expected = script.Dequeue();
                Check(commands == expected, "Expected CAT write " + expected + " but got " + commands);
                input = new Queue<char>(script.Dequeue());
                if (OnWrite != null) OnWrite(commands);
            }
            public int ReadByte(int timeoutMs)
            {
                if (input.Count == 0) throw new TimeoutException();
                return input.Dequeue();
            }
            public void Dispose() { Disposed = true; }
            internal void CheckComplete() { Check(script.Count == 0, "Expected additional CAT commands."); }
        }

        private static void TestRadioCat()
        {
            Test("FTDX101D and MP have nine-digit frequencies and model-specific power ranges", delegate
            {
                foreach (string id in new[] { "0681", "0682" })
                {
                    bool mp = id == "0682";
                    string max = mp ? "200" : "100";
                    var cat = new ScriptedCat("ID;", "ID" + id + ";", "FT;", mp ? "FT1;" : "FT0;", mp ? "MD13;MD1;" : "MD03;MD0;", mp ? "MD13;" : "MD03;",
                        "FA;", "FB050000000;FA014025000;", "PC;", "PC005;",
                        "FA050100000;FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA050100000;", "PC;", "PC005;",
                        "FA;", "FA050100000;", "PC;", "PC005;", "PC005;PC;", "PC005;",
                        "FA;", "FA050100000;", "PC;", "PC095;", "PC" + max + ";PC;", "PC" + max + ";");
                    using (var radio = new RadioCat(CatRadio.YaesuFtdx101, cat))
                    {
                        CatReading initial = radio.Connect();
                        Equal(14025000, initial.FrequencyHz);
                        Equal(5, (double)initial.PowerWatts.Value);
                        Equal(5, radio.MinPower);
                        Equal(mp ? 200 : 100, radio.MaxPower);
                        Equal(50100000, radio.SetFrequency(50100000).FrequencyHz);
                        Equal(5, (double)radio.StepPower(-1).PowerWatts.Value);
                        Equal(mp ? 200 : 100, (double)radio.SetPower(210).PowerWatts.Value);
                        cat.CheckComplete();
                    }
                    Check(cat.Disposed, "CAT transport was not released.");
                }
            });
            Test("K3 band and power changes report the radio's actual settings", delegate
            {
                var cat = new ScriptedCat("OM;", "OM -P----------;", "FT;", "FT0;", "MD3;MD;", "MD3;",
                    "FA;", "FA00007030000;", "IC;", K3NormalPower, "PC;", "PC010;",
                    "FA00014030009;FT;", "IFignored;FT1;", "MD$3;MD$;", "MD$3;", "FA;", "FA00014030000;", "IC;", K3NormalPower, "PC;", "PC025;",
                    "FA;", "FA00014030000;", "IC;", K3NormalPower, "PC;", "PC025;", "PC030;PC;", "PC028;");
                using (var radio = new RadioCat(CatRadio.ElecraftK3, cat))
                {
                    Equal(7030000, radio.Connect().FrequencyHz);
                    Equal(110, radio.MaxPower);
                    CatReading band = radio.SetFrequency(14030009);
                    Check(band.FrequencyHz == 14030000 && band.PowerWatts == 25 && band.Notice != null, "Band change readback is stale.");
                    CatReading power = radio.StepPower(5);
                    Check(power.PowerWatts == 28 && power.Notice != null, "Power limit was not reported.");
                    cat.CheckComplete();
                }
            });
            Test("K3 extended power mode preserves KPA3 settings and restores the CAT mode", delegate
            {
                var cat = new ScriptedCat("OM;", "OM ------------;", "FT;", "FT0;", "MD3;MD;", "MD3;", "FA;", "FA00001835000;", "IC;", K3NormalPower, "PC;", "PC0300;",
                    "FA;", "FA00001835000;", "IC;", K3NormalPower, "PC;", "PC0300;", "K2;", "K23;", "K21;PC012;PC;", "PC012;", "K23;", "");
                using (var radio = new RadioCat(CatRadio.ElecraftK3, cat))
                {
                    Equal(3, (double)radio.Connect().PowerWatts.Value);
                    Equal(12, radio.MaxPower);
                    Equal(12, (double)radio.StepPower(10).PowerWatts.Value);
                    cat.CheckComplete();
                }
            });
            Test("K3 milliwatt mode blocks watt commands", delegate
            {
                const string low = "IC\u0090\u0080\u0080\u0080\u0080;";
                var cat = new ScriptedCat("OM;", "OM ------------;", "FT;", "FT0;", "MD3;MD;", "MD3;", "FA;", "FA00001835000;", "IC;", low,
                    "FA;", "FA00001835000;", "IC;", low);
                using (var radio = new RadioCat(CatRadio.ElecraftK3, cat))
                {
                    Check(!radio.Connect().PowerWatts.HasValue, "Milliwatts were presented as watts.");
                    Check(!radio.SetPower(10).PowerWatts.HasValue, "Watt command was sent in a milliwatt range.");
                    cat.CheckComplete();
                }
            });
            Test("CAT validates its input, handles no reply, and loads old preferences", delegate
            {
                Equal(1800000, RadioCat.ParseMhz("1,8"));
                Equal(54000000, RadioCat.ParseMhz("54.000000"));
                Invalid(delegate { RadioCat.ParseMhz("14.2500001"); });
                Invalid(delegate { RadioCat.ParseMhz("54.000001"); });
                Invalid(delegate { new CatSettings { PortName = "COM1", Radio = CatRadio.ElecraftK3 }.Validate(true); });
                var serializer = new JavaScriptSerializer();
                var old = serializer.Deserialize<AppPreferences>("{\"PhonePort\":8073}");
                old.Cat.Validate(false);
                using (var radio = new RadioCat(CatRadio.YaesuFtdx101, new ScriptedCat("ID;", "")))
                {
                    try { radio.Connect(); }
                    catch (TimeoutException ex) { Check(ex.Message.Contains("No ID reply"), "Missing CAT timeout details."); return; }
                    throw new Exception("Missing response did not time out.");
                }
            });
            Test("CAT operations and tuning cannot start over each other", delegate
            {
                using (var f = new Fixture())
                {
                    f.Controller.UseRadioCat(delegate
                    {
                        Reject(delegate { f.Start("pulse"); }, 409);
                        f.Controller.Stop("Test stop during CAT");
                        return true;
                    });
                    f.Start("pulse");
                    Reject(delegate { f.Controller.UseRadioCat(() => true); }, 409);
                    f.Controller.Stop("Test stop during tuning");
                    f.Controller.PairPhone();
                    Reject(delegate { f.Controller.UseRadioCat(() => true); }, 409);
                }
            });
            Test("Radio-only phone pairing supports CAT frequency and power changes", PhoneCatIntegration);
            Test("Phone CAT neither blocks heartbeats nor writes after the phone loses control", PhoneCatConcurrency);
            Test("Tune starts only after the transmit VFO confirms CW", StartRequiresCw);
            Test("Phone key-down release cancels an in-progress CW confirmation", PhoneCwCancellation);
        }

        private static void PhoneCatIntegration()
        {
            var cat = new ScriptedCat("ID;", "ID0681;", "FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA014030000;", "PC;", "PC010;",
                "FA050100000;FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA050100000;", "PC;", "PC010;",
                "FA;", "FA050105000;", "FA050130000;FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA050130000;", "PC;", "PC010;",
                "FA;", "FA050130000;", "FA050080000;FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA050080000;", "PC;", "PC010;",
                "FA;", "FA050080000;", "FA050180000;FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA050180000;", "PC;", "PC010;",
                "FA;", "FA050180000;", "PC;", "PC010;", "PC025;PC;", "PC025;",
                "FA;", "FA050180000;", "PC;", "PC025;", "PC015;PC;", "PC015;");
            using (var controller = new TuningController(new FakeClock(), false))
            using (var server = new PhoneServer(controller, FreePort(), true))
            {
                controller.ConnectCat(new RadioCat(CatRadio.YaesuFtdx101, cat), "COM12", false);
                var pair = Post(server.Port, "/api/pair", new { code = server.PairingCode }, 200, null);
                string token = (string)pair["token"];
                var state = (Dictionary<string, object>)pair["state"];
                Check(!(bool)state["connected"], "The radio-only test unexpectedly has a keying output.");
                CheckCatReadback(state, 14030000, 10);
                Post(server.Port, "/api/cat", new { token = "invalid", action = "SetPower", value = 25, revision = state["revision"] }, 401, null);
                Post(server.Port, "/api/start", new { token, mode = "pulse", revision = state["revision"] }, 409, null);
                state = PostCat(server.Port, token, "SetFrequency", 50100000, state["revision"]);
                CheckCatReadback(state, 50100000, 10);
                state = PostCat(server.Port, token, "StepFrequency", 25000, state["revision"]);
                CheckCatReadback(state, 50130000, 10);
                state = PostCat(server.Port, token, "StepFrequency", -50000, state["revision"]);
                CheckCatReadback(state, 50080000, 10);
                state = PostCat(server.Port, token, "StepFrequency", 100000, state["revision"]);
                CheckCatReadback(state, 50180000, 10);
                state = PostCat(server.Port, token, "SetPower", 25, state["revision"]);
                CheckCatReadback(state, 50180000, 25);
                state = PostCat(server.Port, token, "StepPower", -10, state["revision"]);
                CheckCatReadback(state, 50180000, 15);
                Post(server.Port, "/api/cat", new { token, action = "StepFrequency", value = 75000, revision = state["revision"] }, 400, null);
                Post(server.Port, "/api/cat", new { token, action = "SetPower", value = 5, revision = state["revision"] }, 409, null);
                cat.CheckComplete();
            }
            Check(cat.Disposed, "Controller did not close the CAT connection.");
        }

        private static void PhoneCatConcurrency()
        {
            var cat = new ScriptedCat("ID;", "ID0681;", "FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA014030000;", "PC;", "PC010;",
                "FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA014030000;");
            using (var fixture = new Fixture())
            using (var server = new PhoneServer(fixture.Controller, FreePort(), true))
            using (var waiting = new ManualResetEventSlim())
            using (var resume = new ManualResetEventSlim())
            {
                fixture.Controller.ConnectCat(new RadioCat(CatRadio.YaesuFtdx101, cat), "COM12", false);
                var pair = Post(server.Port, "/api/pair", new { code = server.PairingCode }, 200, null);
                string token = (string)pair["token"], challenge = (string)pair["challenge"];
                var state = (Dictionary<string, object>)pair["state"];
                Post(server.Port, "/api/start", new { token, mode = "pulse", revision = state["revision"] }, 200, null);
                Post(server.Port, "/api/cat", new { token, action = "Read", revision = fixture.Controller.GetState().revision }, 409, null);
                state = Post(server.Port, "/api/stop", new { token }, 200, null);
                cat.OnWrite = commands =>
                {
                    if (commands == "FA;")
                    {
                        waiting.Set();
                        Check(resume.Wait(2500), "The CAT request blocked concurrent control requests.");
                    }
                };
                Task request = Task.Run(() => Post(server.Port, "/api/cat", new { token, action = "StepFrequency", value = 25000, revision = state["revision"] }, 401, null));
                try
                {
                    Check(waiting.Wait(1500), "The CAT request did not reach the radio.");
                    var beat = Post(server.Port, "/api/heartbeat", new { token, challenge, held = false }, 200, null);
                    var busy = (Dictionary<string, object>)beat["state"];
                    Check((bool)busy["catBusy"], "A heartbeat should report the pending CAT operation.");
                    Post(server.Port, "/api/start", new { token, mode = "pulse", revision = busy["revision"] }, 409, null);
                    Post(server.Port, "/api/stop", new { token }, 200, null);
                    Post(server.Port, "/api/release", new { token }, 200, null);
                }
                finally { resume.Set(); }
                request.GetAwaiter().GetResult();
                cat.CheckComplete();
                Check(!fixture.Controller.GetState().catBusy && !fixture.Output.Ptt, "CAT left tuning active or busy after losing ownership.");
            }
        }

        private static void StartRequiresCw()
        {
            var cat = new ScriptedCat("ID;", "ID0681;", "FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA014030000;", "PC;", "PC010;",
                "FT;", "FT0;", "MD03;MD0;", "MD02;",
                "FT;", "FT1;", "MD13;MD1;", "MD13;");
            using (var fixture = new Fixture())
            {
                cat.OnWrite = commands => Check(!fixture.Output.Ptt && !fixture.Output.Key, "Keying asserted before CW confirmation.");
                fixture.Controller.ConnectCat(new RadioCat(CatRadio.YaesuFtdx101, cat), "COM12", false);
                Reject(() => fixture.Start("pulse"), 409);
                Check(!fixture.Output.Writes.Contains("ptt:True"), "An unconfirmed CW mode allowed a transmission.");
                Check(fixture.Controller.GetState().cat != null && !fixture.Controller.GetState().catBusy, "The CW failure prevented a retry.");
                fixture.Start("pulse");
                Check(fixture.Output.Ptt && !fixture.Output.Key, "Successful CW confirmation did not start the PTT pre-delay.");
                cat.CheckComplete();
            }
        }

        private static void PhoneCwCancellation()
        {
            var cat = new ScriptedCat("ID;", "ID0681;", "FT;", "FT0;", "MD03;MD0;", "MD03;", "FA;", "FA014030000;", "PC;", "PC010;",
                "FT;", "FT0;", "MD03;MD0;", "MD03;");
            using (var fixture = new Fixture())
            using (var server = new PhoneServer(fixture.Controller, FreePort(), true))
            using (var waiting = new ManualResetEventSlim())
            using (var resume = new ManualResetEventSlim())
            {
                fixture.Controller.ConnectCat(new RadioCat(CatRadio.YaesuFtdx101, cat), "COM12", false);
                var pair = Post(server.Port, "/api/pair", new { code = server.PairingCode }, 200, null);
                string token = (string)pair["token"], challenge = (string)pair["challenge"];
                var state = (Dictionary<string, object>)pair["state"];
                cat.OnWrite = commands =>
                {
                    if (commands != "MD03;MD0;") return;
                    waiting.Set();
                    Check(resume.Wait(2500), "The CW check blocked the phone heartbeat.");
                };
                Task request = Task.Run(() => Post(server.Port, "/api/start", new { token, mode = "keydown", revision = state["revision"] }, 409, null));
                try
                {
                    Check(waiting.Wait(1500), "The Start request did not reach CW confirmation.");
                    var beat = Post(server.Port, "/api/heartbeat", new { token, challenge, held = false }, 200, null);
                    var released = (Dictionary<string, object>)beat["state"];
                    Check((bool)released["catBusy"] && (string)released["message"] == "Key-down released.", "Heartbeat did not cancel the pending Start.");
                }
                finally { resume.Set(); }
                request.GetAwaiter().GetResult();
                Check(!fixture.Output.Writes.Contains("ptt:True"), "PTT pulsed after the phone released key-down.");
                cat.CheckComplete();
            }
        }

        private static Dictionary<string, object> PostCat(int port, string token, string action, long value, object revision)
        {
            return Post(port, "/api/cat", new { token, action, value, revision }, 200, null);
        }

        private static void CheckCatReadback(Dictionary<string, object> state, long expectedHz, int expectedWatts)
        {
            var cat = (Dictionary<string, object>)state["cat"];
            Equal(expectedHz, Convert.ToDouble(cat["frequencyHz"]));
            Equal(expectedWatts, Convert.ToDouble(cat["powerWatts"]));
            Check(!(bool)state["catBusy"], "CAT remained busy after the operation.");
        }
    }
}
