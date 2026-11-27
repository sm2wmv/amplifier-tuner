using System;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("1.1.0")]

namespace AmplifierTuner
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool firstInstance;
            using (var mutex = new Mutex(true, @"Local\AmplifierTuner.Desktop", out firstInstance))
            {
                if (!firstInstance)
                {
                    MessageBox.Show("Amplifier Tuner is already running. Use the existing window.", "Amplifier Tuner", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var resolution = new TimerResolution())
                using (var controller = new TuningController())
                {
                    Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                    {
                        controller.TakeLocalControl("Application error. PTT released.");
                        MessageBox.Show(e.Exception.Message, "Amplifier Tuner", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    };
                    AppDomain.CurrentDomain.UnhandledException += delegate { controller.Dispose(); };
                    AppDomain.CurrentDomain.ProcessExit += delegate { controller.Dispose(); };
                    bool demo = Array.IndexOf(args, "--demo") >= 0;
                    if (demo) controller.Connect(new SimulationOutput());
                    using (var window = new MainForm(controller, !demo)) Application.Run(window);
                }
            }
        }
    }
}
