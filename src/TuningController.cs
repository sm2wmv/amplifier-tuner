using System;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;

namespace AmplifierTuner
{
    public interface IMonotonicClock { double NowMs { get; } }

    public sealed class MonotonicClock : IMonotonicClock
    {
        private readonly Stopwatch stopwatch = Stopwatch.StartNew();
        public double NowMs { get { return stopwatch.Elapsed.TotalMilliseconds; } }
    }

    public sealed class ControlException : Exception
    {
        public int StatusCode { get; private set; }
        public ControlException(string message, int statusCode) : base(message) { StatusCode = statusCode; }
    }

    public sealed class ControllerState
    {
        // Lower-case JSON field names are also consumed by the phone page.
        public bool connected;
        public bool simulation;
        public string output;
        public string mode;
        public string owner;
        public bool ptt;
        public bool key;
        public bool preDelay;
        public double transitionInMs;
        public long keyPulses;
        public double remainingSeconds;
        public long revision;
        public string message;
        public TuningSettings settings;
        public RadioCatState cat;
        public bool catBusy;
        public string catError;
    }

    public sealed class PhoneSession
    {
        public string token;
        public string challenge;
        public ControllerState state;
        public int watchdogMs;
    }

    public sealed partial class TuningController : IDisposable
    {
        public const int WatchdogMs = 1000;
        private readonly object gate = new object();
        private readonly IMonotonicClock clock;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly Thread worker;
        private IKeyingOutput output;
        private TuningSettings settings = new TuningSettings();
        private string mode = "idle", owner = "pc", message = "Connect a COM port or try simulation.";
        private string phoneToken, phoneChallenge;
        private double phoneDeadline, localDeadline, keyStartAt, txDeadline, edgeAt, healthAt, lastTick;
        private bool ptt, key, startedKey, preparingKeyDown, disposed;
        private long revision;
        private long keyPulses;

        public TuningController() : this(new MonotonicClock(), true) { }
        public TuningController(IMonotonicClock clock, bool runWorker)
        {
            this.clock = clock;
            lastTick = clock.NowMs;
            localDeadline = lastTick + WatchdogMs;
            if (runWorker)
            {
                worker = new Thread(Run) { IsBackground = true, Name = "PTT timing and watchdog", Priority = ThreadPriority.AboveNormal };
                worker.Start();
            }
        }

        public static string RandomToken(int bytes)
        {
            byte[] data = new byte[bytes];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return BitConverter.ToString(data).Replace("-", "").ToLowerInvariant();
        }

        public void Connect(IKeyingOutput newOutput)
        {
            if (newOutput == null) throw new ArgumentNullException("newOutput");
            lock (gate)
            {
                EnsureAlive();
                DropPhoneLocked("Output changed; phone control released.");
                DisconnectLocked();
                output = newOutput;
                try
                {
                    output.SetKey(false);
                    output.SetPtt(false);
                    output.CheckHealth();
                    message = output.IsSimulation ? "Simulation ready. No radio is connected." : "Ready on " + output.Name + ".";
                    healthAt = clock.NowMs + 250;
                }
                catch (Exception ex)
                {
                    FaultLocked(ex);
                    throw new ControlException(message, 503);
                }
                revision++;
                wake.Set();
            }
        }

        public void Disconnect()
        {
            lock (gate)
            {
                DropPhoneLocked("Disconnected.");
                DisconnectLocked();
                if (!message.StartsWith("Output error:", StringComparison.Ordinal)) message = "Disconnected. Outputs released.";
            }
        }

        private void DisconnectLocked()
        {
            StopLocked("Disconnected.");
            DetachSharedCatLocked();
            if (output != null) { output.Dispose(); output = null; }
        }

        public void UpdateSettings(TuningSettings value, string token)
        {
            if (value == null) throw new ArgumentException("Settings are required.");
            value.Validate();
            lock (gate)
            {
                EnsureOwnerLocked(token);
                if (mode != "idle") throw new ControlException("Stop transmitting before changing settings.", 409);
                settings = value.Copy();
                revision++;
                message = "Settings applied.";
            }
        }

        public void Start(string requestedMode, string token, long expectedRevision)
        {
            RadioCat radio;
            long preparingRevision;
            lock (gate)
            {
                ValidateStartLocked(token, expectedRevision);
                if (radioBusy) throw new ControlException("Wait for the radio CAT operation to finish.", 409);
                if (requestedMode != "pulse" && requestedMode != "keydown") throw new ArgumentException("Unknown transmit mode.");
                radio = catRadio;
                if (radio == null)
                {
                    StartOutputLocked(requestedMode);
                    return;
                }
                BeginCatLocked();
                preparingRevision = revision;
                preparingKeyDown = requestedMode == "keydown";
            }

            try
            {
                // Stop, disconnect and ownership changes invalidate this revision
                // while the CAT port is waiting for a reply.
                try { radio.SelectCw(() => { lock (gate) ValidateStartLocked(token, preparingRevision); }); }
                catch (ControlException) { throw; }
                catch (Exception ex) { throw new ControlException("Could not confirm CW. " + ex.Message, 409); }

                lock (gate)
                {
                    ValidateStartLocked(token, preparingRevision);
                    StartOutputLocked(requestedMode);
                }
            }
            finally { EndCat(); }
        }

        private void ValidateStartLocked(string token, long expectedRevision)
        {
            EnsureOwnerLocked(token);
            if (expectedRevision != revision) throw new ControlException("Controls changed. Try again using the current state.", 409);
            if (output == null) throw new ControlException("Connect an output on the PC first.", 409);
            if (mode != "idle") throw new ControlException("Stop the current transmission first.", 409);
            if (owner == "pc" && clock.NowMs >= localDeadline)
                throw new ControlException("PC control heartbeat expired. Try again.", 409);
        }

        private void StartOutputLocked(string requestedMode)
        {
            try
            {
                output.CheckHealth();
                output.SetKey(false);
                key = false;
                output.SetPtt(true);
                ptt = true;
                double now = clock.NowMs;
                keyStartAt = now + settings.PreDelayMs;
                // The time limit covers the entire PTT assertion, including pre-delay.
                txDeadline = now + 1000.0 * (requestedMode == "pulse" ? settings.PulseLimitSeconds : settings.KeyDownLimitSeconds);
                startedKey = false;
                mode = requestedMode;
                revision++;
                message = requestedMode == "pulse" ? "Pulse tuning." : "Continuous key-down.";
                wake.Set();
            }
            catch (Exception ex)
            {
                FaultLocked(ex);
                throw new ControlException(message, 503);
            }
        }

        // A local Stop always wins, regardless of the current owner.
        public void Stop(string reason)
        {
            lock (gate) StopLocked(reason);
        }

        public void StopFromPhone(string token)
        {
            lock (gate)
            {
                EnsurePhoneLocked(token);
                StopLocked("Stopped from phone.");
            }
        }

        private void StopLocked(string reason)
        {
            mode = "idle";
            startedKey = false;
            preparingKeyDown = false;
            revision++;
            message = reason;
            Exception error = null;
            if (output != null)
            {
                try { output.SetKey(false); } catch (Exception ex) { error = ex; }
                try { output.SetPtt(false); } catch (Exception ex) { error = ex; }
            }
            key = false;
            ptt = false;
            if (error != null) FaultLocked(error);
            wake.Set();
        }

        private void FaultLocked(Exception ex)
        {
            IKeyingOutput failed = output;
            output = null;
            DetachSharedCatLocked();
            mode = "idle";
            key = false;
            ptt = false;
            phoneToken = null;
            phoneChallenge = null;
            owner = "pc";
            revision++;
            message = "Output error: " + ex.Message + " Reconnect on the PC. Physical line state is unconfirmed.";
            if (failed != null)
            {
                try { failed.SetKey(false); } catch { }
                try { failed.SetPtt(false); } catch { }
                try { failed.Dispose(); } catch { }
            }
        }

        public PhoneSession PairPhone()
        {
            lock (gate)
            {
                EnsureAlive();
                ExpirePhoneLocked();
                if (phoneToken != null) throw new ControlException("Another phone has control. Release it or take control on the PC.", 409);
                if (mode != "idle") throw new ControlException("Stop transmitting before pairing a phone.", 409);
                if (radioBusy) throw new ControlException("Wait for the radio CAT operation to finish before pairing.", 409);
                if (output == null && catState == null) throw new ControlException("Connect a keying output or CAT radio on the PC first.", 409);
                phoneToken = RandomToken(32);
                phoneChallenge = RandomToken(16);
                phoneDeadline = clock.NowMs + WatchdogMs;
                owner = "phone";
                revision++;
                message = "Phone connected. Watchdog active.";
                return SessionLocked();
            }
        }

        public PhoneSession PhoneHeartbeat(string token, string challenge, bool keyDownHeld)
        {
            lock (gate)
            {
                EnsurePhoneLocked(token);
                if (challenge != phoneChallenge) throw new ControlException("Heartbeat is out of sequence. Pair again.", 409);
                // Every response carries a new one-use challenge. A one-way
                // connection cannot keep PTT alive by replaying old heartbeats.
                phoneChallenge = RandomToken(16);
                phoneDeadline = clock.NowMs + WatchdogMs;
                if ((mode == "keydown" || preparingKeyDown) && !keyDownHeld) StopLocked("Key-down released.");
                return SessionLocked();
            }
        }

        public void ReleasePhone(string token)
        {
            lock (gate)
            {
                EnsurePhoneLocked(token);
                DropPhoneLocked("Phone control released.");
            }
        }

        public void TakeLocalControl(string reason)
        {
            lock (gate) DropPhoneLocked(reason);
        }

        private void DropPhoneLocked(string reason)
        {
            StopLocked(reason);
            phoneToken = null;
            phoneChallenge = null;
            owner = "pc";
            revision++;
        }

        private void ExpirePhoneLocked()
        {
            if (phoneToken != null && clock.NowMs >= phoneDeadline)
                DropPhoneLocked("Phone connection lost. PTT released; pair again to resume.");
        }

        private void EnsurePhoneLocked(string token)
        {
            EnsureAlive();
            ExpirePhoneLocked();
            if (phoneToken == null || token != phoneToken)
                throw new ControlException("Phone session expired. Pair again on this page.", 401);
        }

        private void EnsureOwnerLocked(string token)
        {
            EnsureAlive();
            ExpirePhoneLocked();
            if (token != null) EnsurePhoneLocked(token);
            else if (owner != "pc") throw new ControlException("The phone has control. Use Take PC control first.", 409);
        }

        public void LocalHeartbeat()
        {
            lock (gate) localDeadline = clock.NowMs + WatchdogMs;
        }

        private PhoneSession SessionLocked()
        {
            return new PhoneSession { token = phoneToken, challenge = phoneChallenge, state = StateLocked(), watchdogMs = WatchdogMs };
        }

        public ControllerState GetState()
        {
            lock (gate)
            {
                ExpirePhoneLocked();
                return StateLocked();
            }
        }

        private ControllerState StateLocked()
        {
            return new ControllerState
            {
                connected = output != null, simulation = output != null && output.IsSimulation,
                output = output == null ? "Disconnected" : output.Name,
                mode = mode, owner = owner, ptt = ptt, key = key,
                preDelay = mode != "idle" && !startedKey,
                transitionInMs = mode == "idle" ? 0 : Math.Max(0, (startedKey ? edgeAt : keyStartAt) - clock.NowMs),
                keyPulses = keyPulses,
                remainingSeconds = mode == "idle" ? 0 : Math.Max(0, (txDeadline - clock.NowMs) / 1000.0),
                revision = revision, message = message, settings = settings.Copy(),
                cat = catState, catBusy = radioBusy, catError = catError
            };
        }

        // Public for deterministic tests; production calls this on its own thread.
        public void Tick()
        {
            lock (gate)
            {
                if (disposed) return;
                double now = clock.NowMs;
                if (now - lastTick > WatchdogMs && mode != "idle")
                    DropPhoneLocked("Timing interrupted. PTT released.");
                lastTick = now;
                ExpirePhoneLocked();
                if (mode != "idle" && owner == "pc" && now >= localDeadline)
                    StopLocked("PC controls stopped responding. PTT released.");
                if (mode != "idle" && now >= txDeadline)
                    StopLocked("Transmit time limit reached. PTT released.");
                if (output == null) return;
                try
                {
                    if (!radioBusy && now >= healthAt)
                    {
                        output.CheckHealth();
                        healthAt = now + 250;
                    }
                    if (mode == "idle" || now < keyStartAt) return;
                    if (!startedKey)
                    {
                        startedKey = true;
                        output.SetKey(true);
                        key = true;
                        keyPulses++;
                        edgeAt = clock.NowMs + settings.OnMs;
                    }
                    else if (mode == "pulse" && now >= edgeAt)
                    {
                        // Schedule from the actual edge, never burst through
                        // overdue edges after a delayed scheduler wakeup.
                        key = !key;
                        output.SetKey(key);
                        if (key) keyPulses++;
                        edgeAt = clock.NowMs + (key ? settings.OnMs : settings.OffMs);
                    }
                }
                catch (Exception ex) { FaultLocked(ex); }
            }
        }

        private void Run()
        {
            while (true)
            {
                lock (gate) if (disposed) return;
                try { Tick(); }
                catch (Exception ex) { lock (gate) FaultLocked(ex); }
                wake.WaitOne(2);
            }
        }

        private void EnsureAlive()
        {
            if (disposed) throw new ObjectDisposedException("TuningController");
        }

        public void Dispose()
        {
            RadioCat detached;
            lock (gate)
            {
                if (disposed) return;
                DropPhoneLocked("Application closed.");
                DisconnectLocked();
                detached = DetachCatLocked(null);
                disposed = true;
                wake.Set();
            }
            DisposeCat(detached);
            if (worker != null && Thread.CurrentThread != worker) worker.Join(1500);
            // The event remains valid if a driver delayed the worker's exit.
        }
    }
}
