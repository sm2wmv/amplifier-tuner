using System;
using System.Runtime.InteropServices;

namespace AmplifierTuner
{
    internal sealed class TimerResolution : IDisposable
    {
        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
        private readonly bool active;
        public TimerResolution() { active = timeBeginPeriod(1) == 0; }
        public void Dispose() { if (active) timeEndPeriod(1); }
    }
}
