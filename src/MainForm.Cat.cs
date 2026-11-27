using System;
using System.Drawing;
using System.IO.Ports;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AmplifierTuner
{
    public sealed partial class MainForm
    {
        private static readonly string[] CatBands = { "Band", "160 m", "80 m", "60 m", "40 m", "30 m", "20 m", "17 m", "15 m", "12 m", "10 m", "6 m" };
        private static readonly long[] CatBandFrequencies = { 1835000, 3550000, 5357000, 7030000, 10120000, 14030000, 18080000, 21030000, 24910000, 28030000, 50100000 };
        private static readonly int[] CatPowerSteps = { 1, 5, 10 };

        private readonly ComboBox catModels = Choice("Yaesu FTDX101", "Elecraft K3");
        private readonly ComboBox catPorts = Choice();
        private readonly ComboBox catBaud = Choice(CatSettings.BaudRates.Select(rate => rate.ToString()).ToArray());
        private readonly ComboBox catStopBits = Choice("1", "2");
        private readonly ComboBox catFlow = Choice("None", "RTS/CTS");
        private readonly ComboBox catBands = Choice(CatBands);
        private readonly ComboBox catPowerSteps = Choice("1 W", "5 W", "10 W");
        private readonly TextBox catFrequency = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(3, 7, 3, 4), TextAlign = HorizontalAlignment.Right, AccessibleName = "Set frequency in MHz" };
        private readonly TrackBar catPower = new TrackBar { Dock = DockStyle.Fill, TickStyle = TickStyle.None, AutoSize = false, Margin = new Padding(0), AccessibleName = "Set RF power in watts" };
        private readonly Label catStatus = TextLabel("Select the radio's CAT COM port.", 10, false);
        private readonly Label catFrequencyReadback = TextLabel("— MHz", 19, true);
        private readonly Label catPowerReadback = TextLabel("— W", 19, true);
        private readonly Button catRefreshPorts = PortRefreshButton();
        private readonly Button catConnect = ActionButton("Connect CAT", Teal, Color.White);
        private readonly Button catRead = ActionButton("Read radio", Color.White, Ink);
        private readonly Button catSetFrequency = ActionButton("Set frequency", Teal, Color.White);
        private readonly Button catSetPower = ActionButton("Set power", Teal, Color.White);
        private readonly Button catDecrease = ActionButton("−", Color.White, Ink);
        private readonly Button catIncrease = ActionButton("+", Color.White, Ink);
        private readonly Button[] catFrequencySteps = new Button[6];
        private RadioCatState catReading;
        private Task catJob;
        private string lastCatError;

        private Control BuildCatLayout()
        {
            var card = Card();
            card.Margin = new Padding(0);
            Row(card, TextLabel("CAT connection", 16, true), 35);
            var model = ControlRow(27, 73);
            model.Controls.Add(TextLabel("Radio", 10, false), 0, 0); model.Controls.Add(catModels, 1, 0);
            Row(card, model, 35);
            var port = ControlRow(27, 46, 27);
            port.Controls.Add(TextLabel("COM port", 10, false), 0, 0); port.Controls.Add(catPorts, 1, 0); port.Controls.Add(catRefreshPorts, 2, 0);
            Row(card, port, 40);

            var serial = Table(3); serial.RowCount = 2;
            serial.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            serial.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            serial.Controls.Add(TextLabel("Baud rate", 10, false), 0, 0); serial.Controls.Add(catBaud, 0, 1);
            serial.Controls.Add(TextLabel("Stop bits", 10, false), 1, 0); serial.Controls.Add(catStopBits, 1, 1);
            serial.Controls.Add(TextLabel("Flow control", 10, false), 2, 0); serial.Controls.Add(catFlow, 2, 1);
            Row(card, serial, 58);
            var connection = ControlRow(50, 50); connection.Controls.Add(catConnect, 0, 0); connection.Controls.Add(catRead, 1, 0);
            Row(card, connection, 40);
            Row(card, catStatus, 56);

            Row(card, TextLabel("VFO A frequency", 13, true), 26);
            Row(card, catFrequencyReadback, 38);
            var frequency = ControlRow(24, 36, 40);
            frequency.Controls.Add(catBands, 0, 0); frequency.Controls.Add(catFrequency, 1, 0); frequency.Controls.Add(catSetFrequency, 2, 0);
            Row(card, frequency, 41);
            Row(card, TextLabel("Frequency steps (kHz)", 10, false), 22);
            var steps = Table(6);
            steps.RowCount = 1;
            steps.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            int[] frequencySteps = { -100, -50, -25, 25, 50, 100 };
            for (int i = 0; i < frequencySteps.Length; i++)
            {
                int khz = frequencySteps[i];
                string label = (khz < 0 ? "−" : "+") + Math.Abs(khz);
                var button = ActionButton(label, Color.White, Ink);
                button.AccessibleName = label + " kHz";
                button.Click += delegate { RunCatChange(CatCommand.StepFrequency, khz * 1000, true); };
                catFrequencySteps[i] = button;
                steps.Controls.Add(button, i, 0);
            }
            Row(card, steps, 40);

            Row(card, TextLabel("RF power setting", 13, true), 31);
            Row(card, catPowerReadback, 38);
            Row(card, catPower, 31);
            var power = ControlRow(24, 23, 23, 30);
            power.Controls.Add(catPowerSteps, 0, 0); power.Controls.Add(catDecrease, 1, 0); power.Controls.Add(catIncrease, 2, 0);
            power.Controls.Add(catSetPower, 3, 0);
            Row(card, power, 42);
            Row(card, new Panel(), 0);

            catModels.AccessibleName = "Radio model";
            catPorts.AccessibleName = "CAT COM port";
            catBaud.AccessibleName = "CAT baud rate";
            catStopBits.AccessibleName = "CAT stop bits";
            catFlow.AccessibleName = "CAT flow control";
            catBands.AccessibleName = "Amateur band preset";
            catPowerSteps.AccessibleName = "Power adjustment step";
            catDecrease.AccessibleName = "Decrease power";
            catIncrease.AccessibleName = "Increase power";
            return card;
        }

        private void PopulateCatPreferences()
        {
            CatSettings settings = preferences.Cat;
            catModels.SelectedIndex = (int)settings.Radio;
            FillPortChoices(catPorts, settings.PortName, false);
            catBaud.SelectedIndex = Array.IndexOf(CatSettings.BaudRates, settings.BaudRate);
            catStopBits.SelectedIndex = settings.StopBits - 1;
            catFlow.SelectedIndex = settings.RtsCts ? 1 : 0;
        }

        private CatSettings ReadCatSettings()
        {
            return new CatSettings
            {
                Radio = (CatRadio)catModels.SelectedIndex,
                PortName = catPorts.SelectedItem as string ?? "",
                BaudRate = CatSettings.BaudRates[catBaud.SelectedIndex],
                StopBits = catStopBits.SelectedIndex + 1,
                RtsCts = catFlow.SelectedIndex == 1
            };
        }

        private void WireCatEvents()
        {
            catModels.SelectedIndexChanged += delegate
            {
                bool k3 = catModels.SelectedIndex == (int)CatRadio.ElecraftK3;
                catStopBits.SelectedIndex = k3 ? 0 : 1;
                catFlow.SelectedIndex = k3 ? 0 : 1;
                RefreshState();
            };
            catRefreshPorts.Click += delegate
            {
                try { FillPortChoices(catPorts, catPorts.SelectedItem as string, false); }
                catch (Exception ex) { SetCatStatus(ex.Message, true); }
            };
            catConnect.Click += delegate { ToggleCat(); };
            catRead.Click += delegate { RunCatChange(CatCommand.Read, 0, true); };
            catBands.SelectedIndexChanged += delegate
            {
                if (catBands.SelectedIndex > 0) catFrequency.Text = RadioCat.FormatMhz(CatBandFrequencies[catBands.SelectedIndex - 1]);
            };
            catSetFrequency.Click += delegate { ApplyCatFrequency(); };
            catFrequency.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter && catSetFrequency.Enabled) { e.SuppressKeyPress = true; ApplyCatFrequency(); }
            };
            catPower.ValueChanged += delegate { UpdatePowerButton(); };
            catSetPower.Click += delegate
            {
                int watts = catPower.Value;
                RunCatChange(CatCommand.SetPower, watts, false);
            };
            catIncrease.Click += delegate { StepCatPower(1); };
            catDecrease.Click += delegate { StepCatPower(-1); };
        }

        private void ApplyCatFrequency()
        {
            try
            {
                long hz = RadioCat.ParseMhz(catFrequency.Text);
                RunCatChange(CatCommand.SetFrequency, hz, true);
            }
            catch (ArgumentException ex) { SetCatStatus(ex.Message, true); }
        }

        private void StepCatPower(int direction)
        {
            int step = CatPowerSteps[catPowerSteps.SelectedIndex] * direction;
            RunCatChange(CatCommand.StepPower, step, false);
        }

        private void ToggleCat()
        {
            ControllerState state = controller.GetState();
            if (state.cat != null) { controller.DisconnectCat(); RefreshState(); return; }
            try
            {
                CatSettings settings = ReadCatSettings();
                settings.Validate(true);
                SerialPort shared = null;
                if (state.connected && serialKeying != null && String.Equals(serialKeying.Name, settings.PortName, StringComparison.OrdinalIgnoreCase))
                {
                    if (settings.Radio != CatRadio.ElecraftK3) throw new ArgumentException("Use a separate CAT COM port for the FTDX101. With USB, select its Enhanced COM Port.");
                    shared = serialKeying.CatPort;
                }
                RunCat(delegate
                {
                    var radio = new RadioCat(settings.Radio, new SerialCatTransport(settings, shared));
                    controller.ConnectCat(radio, settings.PortName, shared != null);
                }, true, true);
            }
            catch (Exception ex) { SetCatStatus(ex.Message, true); }
        }

        private void RunCatChange(CatCommand command, long value, bool updateFrequency)
        {
            RunCat(() => controller.ChangeCat(command, value), updateFrequency);
        }

        private async void RunCat(Action operation, bool updateFrequency, bool connecting = false)
        {
            if (catJob != null) return;
            SetCatStatus(connecting ? "Connecting to the radio…" : "Communicating with the radio…", false);
            catJob = Task.Run(operation);
            RefreshState();
            try
            {
                await catJob;
                if (closing) return;
                RefreshState();
                if (updateFrequency && catReading != null) SetFrequencyInput(RadioCat.FormatMhz(catReading.frequencyHz));
                if (connecting)
                {
                    try { SavePreferences(); }
                    catch (Exception ex) { SetCatStatus("CAT connected. Could not save settings. " + ex.Message, true); }
                }
            }
            catch (Exception ex)
            {
                if (closing) return;
                RefreshState();
                SetCatStatus(ex.Message, true);
            }
            finally
            {
                catJob = null;
                if (!closing) RefreshState();
            }
        }

        private void SetFrequencyInput(string frequency)
        {
            catBands.SelectedIndex = 0;
            catFrequency.Text = frequency;
        }

        private void ShowCatReading(bool updateFrequency)
        {
            string frequency = RadioCat.FormatMhz(catReading.frequencyHz);
            catFrequencyReadback.Text = frequency + " MHz";
            if (updateFrequency) SetFrequencyInput(frequency);
            catPowerReadback.Text = catReading.powerWatts.HasValue ? catReading.powerWatts.Value.ToString("0.#") + " W" : "— W";
            catPower.Minimum = catReading.minPower;
            catPower.Maximum = catReading.maxPower;
            int watts = (int)Math.Round(catReading.powerWatts ?? catPower.Minimum, MidpointRounding.AwayFromZero);
            catPower.Value = Math.Max(catPower.Minimum, Math.Min(catPower.Maximum, watts));
            UpdatePowerButton();
            string connection = catReading.model + " on " + catReading.port + (catReading.shared ? " (shared)" : "");
            SetCatStatus(catReading.notice == null ? connection : connection + Environment.NewLine + catReading.notice, false);
        }

        private void UpdatePowerButton()
        {
            catSetPower.Text = catReading != null && catReading.powerWatts.HasValue ? "Set " + catPower.Value + " W" : "Set power";
        }

        private void RefreshCatControls(ControllerState state)
        {
            bool busy = catJob != null || state.catBusy || starting;
            if (state.cat != catReading)
            {
                bool updateFrequency = catReading == null || state.cat == null || state.cat.frequencyHz != catReading.frequencyHz;
                catReading = state.cat;
                if (catReading != null) ShowCatReading(updateFrequency);
                else
                {
                    SetFrequencyInput("");
                    catFrequencyReadback.Text = "— MHz";
                    catPowerReadback.Text = "— W";
                    UpdatePowerButton();
                    SetCatStatus("CAT disconnected.", false);
                }
            }
            if (state.catError != lastCatError)
            {
                lastCatError = state.catError;
                if (lastCatError != null) SetCatStatus(lastCatError, true);
            }
            bool connected = catReading != null;
            bool available = !busy && state.mode == "idle" && state.owner == "pc";
            bool canChange = available && connected;
            bool canSetPower = canChange && catReading.powerWatts.HasValue;
            catConnect.Enabled = !busy && (connected || available);
            catConnect.Text = connected ? "Disconnect CAT" : "Connect CAT";
            catModels.Enabled = catPorts.Enabled = catBaud.Enabled = catRefreshPorts.Enabled = !connected && !busy;
            catStopBits.Enabled = catFlow.Enabled = catModels.Enabled && catModels.SelectedIndex == (int)CatRadio.YaesuFtdx101;
            catRead.Enabled = catFrequency.Enabled = catBands.Enabled = catSetFrequency.Enabled = canChange;
            foreach (Button button in catFrequencySteps) button.Enabled = canChange;
            catPower.Enabled = catPowerSteps.Enabled = catDecrease.Enabled = catIncrease.Enabled = catSetPower.Enabled = canSetPower;
        }

        private void SetCatStatus(string message, bool error)
        {
            catStatus.Text = message;
            catStatus.ForeColor = error ? Color.FromArgb(184, 55, 50) : Muted;
        }

    }
}
