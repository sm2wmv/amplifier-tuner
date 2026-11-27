using System;
using System.IO.Ports;

namespace AmplifierTuner
{
    public interface IKeyingOutput : IDisposable
    {
        string Name { get; }
        bool IsSimulation { get; }
        void SetPtt(bool active);
        void SetKey(bool active);
        void CheckHealth();
    }

    public sealed class SimulationOutput : IKeyingOutput
    {
        public string Name { get { return "Simulation"; } }
        public bool IsSimulation { get { return true; } }
        public void SetPtt(bool active) { }
        public void SetKey(bool active) { }
        public void CheckHealth() { }
        public void Dispose() { }
    }

    public sealed class SerialKeyingOutput : IKeyingOutput
    {
        private readonly SerialPort port;
        private readonly PortSettings settings;
        public string Name { get { return settings.PortName; } }
        public bool IsSimulation { get { return false; } }
        internal SerialPort CatPort { get { return port; } }

        public SerialKeyingOutput(PortSettings configuration)
        {
            configuration.Validate();
            settings = configuration.Copy();
            // No serial data is sent. Disable hardware/software handshaking so
            // DTR and RTS remain under our explicit control.
            port = new SerialPort(settings.PortName, 9600, Parity.None, 8, StopBits.One);
            port.Handshake = Handshake.None;
            port.DtrEnable = settings.PttLine == "DTR" ? !settings.PttActiveHigh : !settings.CwActiveHigh;
            port.RtsEnable = settings.PttLine == "RTS" ? !settings.PttActiveHigh : !settings.CwActiveHigh;
            try
            {
                port.Open();
                SetKey(false);
                SetPtt(false);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void SetLine(string line, bool asserted)
        {
            if (line == "DTR") port.DtrEnable = asserted;
            else port.RtsEnable = asserted;
        }

        public void SetPtt(bool active) { SetLine(settings.PttLine, active == settings.PttActiveHigh); }
        public void SetKey(bool active) { SetLine(settings.CwLine, active == settings.CwActiveHigh); }

        public void CheckHealth()
        {
            if (!port.IsOpen) throw new InvalidOperationException("The COM port closed.");
            // Read modem status to surface unplugged USB adapters even during
            // steady key-down, when no output edge would otherwise be written.
            bool ignored = port.CtsHolding;
        }

        public void Dispose()
        {
            // Attempt both lines independently: a CW failure must not prevent
            // the PTT release attempt. Close the handle even after a failure.
            try { if (port.IsOpen) SetKey(false); } catch { }
            try { if (port.IsOpen) SetPtt(false); } catch { }
            try { port.Dispose(); } catch { }
        }
    }
}
