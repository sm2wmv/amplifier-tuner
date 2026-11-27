using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;

namespace AmplifierTuner
{
    public enum CatRadio { YaesuFtdx101, ElecraftK3 }

    public sealed class CatSettings
    {
        internal static readonly int[] BaudRates = { 4800, 9600, 19200, 38400 };

        public CatRadio Radio { get; set; }
        public string PortName { get; set; }
        public int BaudRate { get; set; }
        public int StopBits { get; set; }
        public bool RtsCts { get; set; }

        public CatSettings()
        {
            PortName = "";
            BaudRate = 4800;
            StopBits = 2;
            RtsCts = true;
        }

        internal void Validate(bool requirePort)
        {
            if (!Enum.IsDefined(typeof(CatRadio), Radio)) throw new ArgumentException("Select a supported radio.");
            if ((requirePort || !String.IsNullOrEmpty(PortName)) && !Regex.IsMatch(PortName ?? "", @"\ACOM[1-9][0-9]*\z", RegexOptions.IgnoreCase))
                throw new ArgumentException("Select a CAT COM port.");
            if (Array.IndexOf(BaudRates, BaudRate) < 0) throw new ArgumentException("Select a supported CAT baud rate.");
            if (StopBits != 1 && StopBits != 2) throw new ArgumentException("Select one or two stop bits.");
            if (Radio == CatRadio.ElecraftK3 && (StopBits != 1 || RtsCts))
                throw new ArgumentException("The K3 uses one stop bit and no flow control.");
        }
    }

    internal interface ICatTransport : IDisposable
    {
        void Open();
        void DiscardInput();
        void Write(string commands);
        int ReadByte(int timeoutMs);
    }

    internal sealed class SerialCatTransport : ICatTransport
    {
        private readonly SerialPort port;
        private readonly bool ownsPort;
        private readonly int baudRate;

        internal SerialCatTransport(CatSettings settings, SerialPort keyingPort)
        {
            settings.Validate(true);
            ownsPort = keyingPort == null;
            baudRate = settings.BaudRate;
            if (ownsPort)
            {
                port = new SerialPort(settings.PortName, baudRate, Parity.None, 8, settings.StopBits == 1 ? StopBits.One : StopBits.Two);
                port.Handshake = settings.RtsCts ? Handshake.RequestToSend : Handshake.None;
            }
            else port = keyingPort;
        }

        public void Open()
        {
            port.WriteTimeout = 1000;
            if (ownsPort) port.Open();
            else port.BaudRate = baudRate;
        }

        public void DiscardInput() { port.DiscardInBuffer(); }
        public void Write(string commands) { port.Write(commands); }
        public int ReadByte(int timeoutMs)
        {
            port.ReadTimeout = timeoutMs;
            return port.ReadByte();
        }
        public void Dispose() { if (ownsPort) port.Dispose(); }
    }

    internal sealed class CatReading
    {
        internal long FrequencyHz;
        internal decimal? PowerWatts;
        internal string Notice;
    }

    internal sealed class RadioCat : IDisposable
    {
        private const int TimeoutMs = 1800;
        private const int HzPerMhz = 1000000;
        private const long MinFrequencyHz = 1800000, MaxFrequencyHz = 54000000;
        private readonly CatRadio radio;
        private readonly ICatTransport transport;
        private readonly int frequencyDigits;

        internal string ModelName { get; private set; }
        internal int MinPower { get { return radio == CatRadio.ElecraftK3 ? 0 : 5; } }
        internal int MaxPower { get; private set; }

        internal RadioCat(CatRadio radio, ICatTransport transport)
        {
            this.radio = radio;
            this.transport = transport;
            frequencyDigits = radio == CatRadio.ElecraftK3 ? 11 : 9;
        }

        internal CatReading Connect()
        {
            transport.Open();
            if (radio == CatRadio.YaesuFtdx101)
            {
                string id = Query("ID");
                if (id != "0681" && id != "0682") throw new IOException("The CAT port did not identify a Yaesu FTDX101D or FTDX101MP.");
                ModelName = id == "0681" ? "FTDX101D" : "FTDX101MP";
                MaxPower = id == "0681" ? 100 : 200;
            }
            else
            {
                string options = Query("OM");
                // K3 and K3S option replies reserve the last two positions; KX models return a model number there.
                if (!Regex.IsMatch(options, @"\A [A-][P-][X-][S-][D-][F-][f-][L-][V-][R-]--\z"))
                    throw new IOException("The CAT port did not identify an Elecraft K3 or K3S.");
                ModelName = options[10] == 'R' ? "Elecraft K3S" : "Elecraft K3";
                MaxPower = options[2] == 'P' ? 110 : 12;
            }
            SelectCw();
            return Read();
        }

        internal CatReading Read()
        {
            return ReadAtFrequency(ReadFrequency());
        }

        private long ReadFrequency() { return ParseDigits("FA", Query("FA"), frequencyDigits); }

        internal void SelectCw(Action beforeSet = null)
        {
            SelectTransmitCw(Query("FT"), beforeSet);
        }

        private void SelectTransmitCw(string transmitVfo, Action beforeSet)
        {
            if (transmitVfo != "0" && transmitVfo != "1") throw new IOException("Unexpected transmit VFO reply.");

            string modeCommand = radio == CatRadio.YaesuFtdx101 ? "MD" + transmitVfo : (transmitVfo == "0" ? "MD" : "MD$");
            if (Query(modeCommand, modeCommand + "3", beforeSet) != "3")
                throw new IOException("The transmit VFO did not report CW mode.");
        }

        internal CatReading StepFrequency(long deltaHz, Action beforeSet = null)
        {
            if (deltaHz != -100000 && deltaHz != -50000 && deltaHz != -25000 && deltaHz != 25000 && deltaHz != 50000 && deltaHz != 100000)
                throw new ArgumentException("Use a 25, 50, or 100 kHz frequency step.");
            return SetFrequency(ReadFrequency() + deltaHz, beforeSet);
        }

        internal CatReading SetFrequency(long frequencyHz, Action beforeSet = null)
        {
            ValidateFrequency(frequencyHz);
            string value = frequencyHz.ToString("D" + frequencyDigits, CultureInfo.InvariantCulture);
            // A band change can recall a different mode on the transmit VFO.
            SelectTransmitCw(Query("FT", "FA" + value, beforeSet), beforeSet);
            CatReading reading = Read();
            if (reading.FrequencyHz != frequencyHz) reading.Notice = "Radio selected " + FormatMhz(reading.FrequencyHz) + " MHz.";
            return reading;
        }

        internal CatReading SetPower(int watts, Action beforeSet = null) { return ChangePower(watts, false, beforeSet); }
        internal CatReading StepPower(int watts, Action beforeSet = null) { return ChangePower(watts, true, beforeSet); }

        private CatReading ChangePower(int watts, bool relative, Action beforeSet)
        {
            long frequency = ReadFrequency();
            if (!PowerUsesWatts()) return ReadAtFrequencyWithoutWatts(frequency);

            string currentPower = Query("PC");
            decimal currentWatts = ParsePower(currentPower);
            decimal requested = relative ? currentWatts + watts : watts;
            int target = (int)Math.Round(Math.Max(MinPower, Math.Min(MaxPower, requested)), MidpointRounding.AwayFromZero);
            string command = "PC" + target.ToString("D3", CultureInfo.InvariantCulture);
            decimal confirmed;
            if (currentPower.Length == 4)
            {
                // Extended PC setters also change the KPA3 mode. Use the basic setter to keep that configuration.
                string mode = Query("K2");
                if (mode != "2" && mode != "3") throw new IOException("Unexpected K3 power command mode.");
                if (beforeSet != null) beforeSet();
                try { confirmed = ParsePower(Query("PC", "K2" + (mode == "2" ? "0" : "1") + ";" + command)); }
                finally { transport.Write("K2" + mode + ";"); }
            }
            else confirmed = ParsePower(Query("PC", command, beforeSet));

            return new CatReading
            {
                FrequencyHz = frequency,
                PowerWatts = confirmed,
                Notice = confirmed == target ? null : "Radio selected " + confirmed.ToString("0.#") + " W."
            };
        }

        private CatReading ReadAtFrequency(long frequency)
        {
            if (!PowerUsesWatts()) return ReadAtFrequencyWithoutWatts(frequency);
            return new CatReading { FrequencyHz = frequency, PowerWatts = ParsePower(Query("PC")) };
        }

        private bool PowerUsesWatts()
        {
            if (radio != CatRadio.ElecraftK3) return true;
            string flags = Query("IC");
            if (flags.Length != 5 || flags[0] < 128) throw new IOException("Unexpected K3 power status reply.");
            return (flags[0] & 0x10) == 0;
        }

        private static CatReading ReadAtFrequencyWithoutWatts(long frequency)
        {
            return new CatReading { FrequencyHz = frequency, Notice = "The K3 is in milliwatt output mode." };
        }

        private decimal ParsePower(string value)
        {
            if (radio == CatRadio.ElecraftK3 && value.Length == 4 && (value[3] == '0' || value[3] == '1'))
            {
                long amount = ParseDigits("PC", value.Substring(0, 3), 3);
                return value[3] == '0' ? amount / 10m : amount;
            }
            return ParseDigits("PC", value, 3);
        }

        private string Query(string command, string set = null, Action beforeSet = null)
        {
            transport.DiscardInput();
            if (beforeSet != null) beforeSet();
            transport.Write((set == null ? "" : set + ";") + command + ";");
            var elapsed = Stopwatch.StartNew();
            var frame = new StringBuilder();
            try
            {
                while (elapsed.ElapsedMilliseconds < TimeoutMs)
                {
                    int value = transport.ReadByte(Math.Max(1, TimeoutMs - (int)elapsed.ElapsedMilliseconds));
                    if (value == ';')
                    {
                        string response = frame.ToString();
                        if (response == "?" || response == "E" || response == "O")
                            throw new IOException("Radio rejected the " + command + " CAT command.");
                        if (response.Length > command.Length && response.StartsWith(command, StringComparison.Ordinal))
                            return response.Substring(command.Length);
                        frame.Clear();
                    }
                    else if (value >= 0x20 && frame.Length < 256) frame.Append((char)value);
                }
            }
            catch (TimeoutException) { }
            throw new TimeoutException("No " + command + " reply. Check the radio, COM port and serial settings.");
        }

        private static long ParseDigits(string command, string value, int digits)
        {
            long number;
            if (value.Length != digits || !Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number))
                throw new IOException("Unexpected " + command + " CAT reply.");
            return number;
        }

        internal static long ParseMhz(string text)
        {
            decimal mhz;
            if (!Decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out mhz) ||
                mhz < (decimal)MinFrequencyHz / HzPerMhz || mhz > (decimal)MaxFrequencyHz / HzPerMhz ||
                Decimal.Truncate(mhz * HzPerMhz) != mhz * HzPerMhz)
                throw new ArgumentException("Enter 1.8 to 54 MHz with up to six decimal places.");
            return (long)(mhz * HzPerMhz);
        }

        private static void ValidateFrequency(long frequencyHz)
        {
            if (frequencyHz < MinFrequencyHz || frequencyHz > MaxFrequencyHz)
                throw new ArgumentException("Frequency must be between 1.8 and 54 MHz.");
        }

        internal static string FormatMhz(long hz) { return ((decimal)hz / HzPerMhz).ToString("0.000000"); }

        public void Dispose() { transport.Dispose(); }
    }
}
