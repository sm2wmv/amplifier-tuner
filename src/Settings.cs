using System;

namespace AmplifierTuner
{
    public sealed class TuningSettings
    {
        public const int MaxWpm = 100;
        public double Wpm { get; set; }
        public double DutyPercent { get; set; }
        public int PreDelayMs { get; set; }
        public int PulseLimitSeconds { get; set; }
        public int KeyDownLimitSeconds { get; set; }

        public TuningSettings()
        {
            Wpm = 20;
            DutyPercent = 50;
            PreDelayMs = 300;
            PulseLimitSeconds = 30;
            KeyDownLimitSeconds = 5;
        }

        // A repeated 50% dot train has one dot on, one dot off. Changing
        // weight changes that split without changing the repetition rate.
        public double PeriodMs { get { return 2400.0 / Wpm; } }
        public double OnMs { get { return PeriodMs * DutyPercent / 100.0; } }
        public double OffMs { get { return PeriodMs - OnMs; } }
        public double FrequencyHz { get { return 1000.0 / PeriodMs; } }

        public void Validate()
        {
            if (double.IsNaN(Wpm) || double.IsInfinity(Wpm) || Wpm < 5 || Wpm > MaxWpm)
                throw new ArgumentException("Speed must be between 5 and " + MaxWpm + " WPM.");
            if (double.IsNaN(DutyPercent) || double.IsInfinity(DutyPercent) || DutyPercent < 10 || DutyPercent > 90)
                throw new ArgumentException("Duty cycle must be between 10 and 90 percent.");
            if (PreDelayMs < 0 || PreDelayMs > 3000)
                throw new ArgumentException("PTT pre-delay must be between 0 and 3000 ms.");
            if (PulseLimitSeconds < 1 || PulseLimitSeconds > 120)
                throw new ArgumentException("Pulse time limit must be between 1 and 120 seconds.");
            if (KeyDownLimitSeconds < 1 || KeyDownLimitSeconds > 15)
                throw new ArgumentException("Key-down time limit must be between 1 and 15 seconds.");
        }

        public TuningSettings Copy() { return (TuningSettings)MemberwiseClone(); }
    }

    public sealed class PortSettings
    {
        public string PortName { get; set; }
        public string PttLine { get; set; }
        public string CwLine { get; set; }
        public bool PttActiveHigh { get; set; }
        public bool CwActiveHigh { get; set; }
        public bool Simulation { get; set; }

        public PortSettings()
        {
            PortName = "";
            PttLine = "RTS";
            CwLine = "DTR";
            PttActiveHigh = true;
            CwActiveHigh = true;
            Simulation = true;
        }

        public void Validate()
        {
            if ((PttLine != "DTR" && PttLine != "RTS") || (CwLine != "DTR" && CwLine != "RTS") || PttLine == CwLine)
                throw new ArgumentException("PTT and CW must use different lines: one DTR and one RTS.");
            if (!Simulation && !System.Text.RegularExpressions.Regex.IsMatch(PortName ?? "", @"^COM[1-9][0-9]*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new ArgumentException("Select a COM port first.");
        }

        public PortSettings Copy() { return (PortSettings)MemberwiseClone(); }
    }

    public sealed class AppPreferences
    {
        public TuningSettings Tuning { get; set; }
        public PortSettings Port { get; set; }
        public CatSettings Cat { get; set; }
        public int PhonePort { get; set; }

        public AppPreferences()
        {
            Tuning = new TuningSettings();
            Port = new PortSettings();
            Cat = new CatSettings();
            PhonePort = 8073;
        }
    }
}
