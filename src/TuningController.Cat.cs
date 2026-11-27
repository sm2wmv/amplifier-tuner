using System;

namespace AmplifierTuner
{
    internal enum CatCommand { Read, SetFrequency, StepFrequency, SetPower, StepPower }

    public sealed class RadioCatState
    {
        public readonly string model, port, notice;
        public readonly bool shared;
        public readonly long frequencyHz;
        public readonly decimal? powerWatts;
        public readonly int minPower, maxPower;

        internal RadioCatState(RadioCat radio, string portName, bool sharesKeying, CatReading reading)
        {
            model = radio.ModelName;
            port = portName;
            shared = sharesKeying;
            frequencyHz = reading.FrequencyHz;
            powerWatts = reading.PowerWatts;
            minPower = radio.MinPower;
            maxPower = radio.MaxPower;
            notice = reading.Notice;
        }
    }

    public sealed partial class TuningController
    {
        private RadioCat catRadio, catToDispose;
        private RadioCatState catState;
        private bool radioBusy;
        private string catError;

        internal void ConnectCat(RadioCat radio, string port, bool shared)
        {
            try
            {
                UseRadioCat(delegate
                {
                    IKeyingOutput keying;
                    lock (gate)
                    {
                        if (catRadio != null) throw new ControlException("Disconnect the existing CAT connection first.", 409);
                        keying = output;
                        if (shared && (keying == null || keying.IsSimulation || !String.Equals(keying.Name, port, StringComparison.OrdinalIgnoreCase)))
                            throw new ControlException("Connect the shared keying port first.", 409);
                    }
                    CatReading reading = radio.Connect();
                    lock (gate)
                    {
                        EnsureOwnerLocked(null);
                        if (shared && output != keying) throw new ControlException("The shared keying port closed.", 409);
                        catState = new RadioCatState(radio, port, shared, reading);
                        catRadio = radio;
                        radio = null;
                        catError = null;
                    }
                    return true;
                });
            }
            finally { DisposeCat(radio); }
        }

        internal ControllerState ChangeCat(CatCommand command, long value, string token = null, long? expectedRevision = null)
        {
            UseRadioCat(delegate
            {
                RadioCat radio;
                RadioCatState previous;
                lock (gate)
                {
                    radio = catRadio;
                    previous = catState;
                    if (radio == null) throw new ControlException("Connect the radio's CAT port on the PC first.", 409);
                }
                Action beforeSet = delegate
                {
                    lock (gate)
                    {
                        EnsureOwnerLocked(token);
                        if (radio != catRadio) throw new ControlException("The radio CAT connection closed.", 409);
                    }
                };
                CatReading reading;
                try
                {
                    switch (command)
                    {
                        case CatCommand.Read: reading = radio.Read(); break;
                        case CatCommand.SetFrequency: reading = radio.SetFrequency(value, beforeSet); break;
                        case CatCommand.StepFrequency: reading = radio.StepFrequency(value, beforeSet); break;
                        case CatCommand.SetPower:
                            if (value < radio.MinPower || value > radio.MaxPower) throw new ArgumentException("Power is outside this radio's range.");
                            reading = radio.SetPower((int)value, beforeSet); break;
                        case CatCommand.StepPower:
                            if (value != -10 && value != -5 && value != -1 && value != 1 && value != 5 && value != 10)
                                throw new ArgumentException("Use a 1, 5, or 10 W step.");
                            reading = radio.StepPower((int)value, beforeSet); break;
                        default: throw new ArgumentException("Unknown radio CAT action.");
                    }
                }
                catch (Exception ex)
                {
                    if (ex is ControlException || ex is ArgumentException) throw;
                    lock (gate) if (radio == catRadio) DetachCatLocked(ex.Message);
                    throw new ControlException(ex.Message, 503);
                }
                lock (gate)
                {
                    if (radio == catRadio) catState = new RadioCatState(radio, previous.port, previous.shared, reading);
                    EnsureOwnerLocked(token);
                }
                return true;
            }, token, expectedRevision);
            return GetState();
        }

        internal T UseRadioCat<T>(Func<T> operation, string token = null, long? expectedRevision = null)
        {
            lock (gate)
            {
                EnsureOwnerLocked(token);
                if (expectedRevision.HasValue && expectedRevision.Value != revision)
                    throw new ControlException("Controls changed. Try again using the current state.", 409);
                if (mode != "idle") throw new ControlException("Stop tuning before using radio CAT.", 409);
                BeginCatLocked();
            }
            try { return operation(); }
            finally { EndCat(); }
        }

        private void BeginCatLocked()
        {
            if (radioBusy) throw new ControlException("Wait for the current radio CAT operation.", 409);
            radioBusy = true;
            revision++;
        }

        private void EndCat()
        {
            RadioCat retired;
            lock (gate)
            {
                preparingKeyDown = false;
                radioBusy = false;
                revision++;
                retired = catToDispose;
                catToDispose = null;
            }
            DisposeCat(retired);
        }

        internal void DisconnectCat()
        {
            RadioCat detached;
            lock (gate) detached = DetachCatLocked(null);
            DisposeCat(detached);
        }

        private void DetachSharedCatLocked()
        {
            // A shared session borrows the keying port and never closes it.
            if (catState != null && catState.shared) DisposeCat(DetachCatLocked("Shared CAT connection closed with the keying port."));
        }

        private RadioCat DetachCatLocked(string error)
        {
            RadioCat detached = catRadio;
            catRadio = null;
            catState = null;
            catError = error;
            revision++;
            if (detached == null || !radioBusy) return detached;
            catToDispose = detached;
            return null;
        }

        private static void DisposeCat(RadioCat radio)
        {
            if (radio != null) try { radio.Dispose(); } catch { }
        }
    }
}
