using System;
using System.Drawing;
using System.Diagnostics;
using System.IO.Ports;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AmplifierTuner
{
    public sealed partial class MainForm : Form
    {
        private static readonly Color Ink = Color.FromArgb(23, 51, 52);
        private static readonly Color Muted = Color.FromArgb(97, 117, 119);
        private static readonly Color Teal = Color.FromArgb(18, 107, 97);
        private static readonly Color Background = Color.FromArgb(242, 244, 239);
        private readonly TuningController controller;
        private readonly AppPreferences preferences;
        private readonly bool savePreferences;
        private readonly Timer uiTimer = new Timer { Interval = 100 };
        private readonly Timer ledTimer = new Timer { Interval = 15 };
        private readonly Stopwatch ledClock = Stopwatch.StartNew();
        private long lastKeyPulse;
        private double cwVisibleUntil;
        private PhoneServer phoneServer;
        private SerialKeyingOutput serialKeying;
        private bool suppress, dirty, holding, closing;
        private bool starting, startCancelled;
        private string uiError;
        private DateTime errorUntil;
        private readonly Label status = TextLabel("DISCONNECTED", 18, true);
        private readonly Label statusDetail = TextLabel("", 10, false);
        private readonly Label message = TextLabel("", 10, false);
        private readonly Label timing = TextLabel("", 11, false);
        private readonly Label countdown = TextLabel("Ready", 15, true);
        private readonly SignalLed pttLed = new SignalLed("PTT", Color.FromArgb(236, 150, 40));
        private readonly SignalLed cwLed = new SignalLed("CW", Color.FromArgb(37, 194, 118));
        private readonly Label pairingCode = TextLabel("Off", 18, true);
        private readonly Label phoneState = TextLabel("", 10, false);
        private readonly ComboBox ports = Choice();
        private readonly ComboBox pttLine = Choice("RTS", "DTR");
        private readonly ComboBox cwLine = Choice("DTR", "RTS");
        private readonly CheckBox simulation = new CheckBox { Text = "Simulate PTT and CW", AutoSize = true, Checked = true };
        private readonly CheckBox invertPtt = new CheckBox { Text = "Invert PTT", AutoSize = true };
        private readonly CheckBox invertCw = new CheckBox { Text = "Invert CW", AutoSize = true };
        private readonly NumericUpDown wpm = Number(5, TuningSettings.MaxWpm, 20, 1);
        private readonly NumericUpDown duty = Number(10, 90, 50, 1);
        private readonly NumericUpDown preDelay = Number(0, 3000, 300, 10);
        private readonly NumericUpDown pulseLimit = Number(1, 120, 30, 1);
        private readonly NumericUpDown keyLimit = Number(1, 15, 5, 1);
        private readonly NumericUpDown phonePort = Number(1024, 65535, 8073, 1);
        private readonly Button connect = ActionButton("Connect", Teal, Color.White);
        private readonly Button refreshPorts = PortRefreshButton();
        private readonly Button apply = ActionButton("Settings applied", Color.White, Ink);
        private readonly Button pulse = ActionButton("Start pulse tuning", Teal, Color.White);
        private readonly Button tune = ActionButton("Hold for key-down", Color.FromArgb(234, 241, 235), Ink);
        private readonly Button stop = ActionButton("STOP  /  Esc", Color.FromArgb(251, 237, 234), Color.FromArgb(184, 55, 50));
        private readonly Button enablePhone = ActionButton("Enable phone control", Teal, Color.White);
        private readonly Button takePc = ActionButton("Take PC control", Color.White, Ink);
        private readonly Button copyAddress = ActionButton("Copy address", Color.White, Ink);
        private readonly ComboBox addresses = Choice();
        private readonly PictureBox phoneQr = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.White, SizeMode = PictureBoxSizeMode.CenterImage, Cursor = Cursors.Hand, Margin = new Padding(0), AccessibleName = "Scan to open phone control" };
        private readonly Waveform waveform = new Waveform { Dock = DockStyle.Fill, Height = 62 };

        public MainForm(TuningController controller, bool loadPreferences)
        {
            this.controller = controller;
            savePreferences = loadPreferences;
            preferences = loadPreferences ? Preferences.Load() : new AppPreferences();
            Text = "Amplifier Tuner";
            BackColor = Background;
            ForeColor = Ink;
            Font = new Font("Segoe UI", 10F);
            Size = new Size(1120, 880);
            MinimumSize = new Size(1000, 820);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            Icon = SystemIcons.Application;
            SuspendLayout();
            BuildLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
            PerformAutoScale();
            Rectangle workArea = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(MinimumSize.Width, workArea.Width), Math.Min(MinimumSize.Height, workArea.Height));
            Size = new Size(Math.Min(Width, workArea.Width), Math.Min(Height, workArea.Height));
            PopulatePreferences();
            WireEvents();
            controller.UpdateSettings(preferences.Tuning, null);
            uiTimer.Tick += delegate { RefreshState(); };
            ledTimer.Tick += delegate { RefreshLeds(); };
            uiTimer.Start();
            ledTimer.Start();
            SystemEvents.PowerModeChanged += PowerModeChanged;
            SystemEvents.SessionEnding += SessionEnding;
            RefreshState();
        }

        private static Label TextLabel(string text, float size, bool bold)
        {
            return new Label { Text = text, AutoSize = true, Dock = DockStyle.Fill, Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular), ForeColor = bold ? Ink : Muted, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 3, 0, 3) };
        }

        private static Button ActionButton(string text, Color background, Color foreground)
        {
            return new Button { Text = text, Dock = DockStyle.Fill, AutoSize = false, Height = 40, FlatStyle = FlatStyle.Flat, BackColor = background, ForeColor = foreground, Font = new Font("Segoe UI", 10, FontStyle.Bold), Margin = new Padding(3), UseVisualStyleBackColor = false };
        }

        private static Button PortRefreshButton()
        {
            return new Button { Text = "Refresh", Dock = DockStyle.Fill, Margin = new Padding(3, 5, 3, 5), UseVisualStyleBackColor = true };
        }

        private static ComboBox Choice(params string[] items)
        {
            var result = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(3, 6, 3, 6) };
            result.Items.AddRange(items);
            if (items.Length > 0) result.SelectedIndex = 0;
            return result;
        }

        private static NumericUpDown Number(decimal min, decimal max, decimal value, decimal increment)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Value = value, Increment = increment, Dock = DockStyle.Fill, TextAlign = HorizontalAlignment.Right, Margin = new Padding(3, 8, 3, 4) };
        }

        private static TableLayoutPanel Table(int columns)
        {
            var result = new TableLayoutPanel { ColumnCount = columns, Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0) };
            for (int i = 0; i < columns; i++) result.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / columns));
            return result;
        }

        private static TableLayoutPanel ControlRow(params int[] widths)
        {
            var row = Table(widths.Length);
            row.RowCount = 1;
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int column = 0; column < widths.Length; column++) row.ColumnStyles[column].Width = widths[column];
            return row;
        }

        private static TableLayoutPanel Card()
        {
            var result = Table(1);
            result.BackColor = Color.White;
            result.Padding = new Padding(20, 13, 20, 13);
            result.Margin = new Padding(0, 0, 0, 14);
            return result;
        }

        private static void Row(TableLayoutPanel table, Control control, int height)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(height == 0 ? SizeType.Percent : SizeType.Absolute, height == 0 ? 100 : height));
            table.Controls.Add(control, 0, row);
        }

        private void BuildLayout()
        {
            var root = Table(1);
            root.RowCount = 3;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            Controls.Add(root);

            var header = Table(2);
            header.BackColor = Color.FromArgb(19, 43, 43);
            header.Padding = new Padding(25, 14, 25, 14);
            var titleBlock = Table(1);
            var eyebrow = TextLabel("STATION TOOLS  /  WINDOWS", 9, true); eyebrow.ForeColor = Color.FromArgb(166, 197, 185);
            var title = TextLabel("Amplifier Tuner", 25, true); title.ForeColor = Color.White;
            Row(titleBlock, eyebrow, 21); Row(titleBlock, title, 0);
            header.Controls.Add(titleBlock, 0, 0);
            var statusBlock = Table(1);
            status.TextAlign = ContentAlignment.MiddleRight; status.ForeColor = Color.White;
            statusDetail.TextAlign = ContentAlignment.MiddleRight; statusDetail.ForeColor = Color.FromArgb(180, 205, 192);
            Row(statusBlock, status, 36); Row(statusBlock, statusDetail, 0);
            header.Controls.Add(statusBlock, 1, 0);
            root.Controls.Add(header, 0, 0);

            var body = Table(2);
            body.Padding = new Padding(22, 20, 22, 0);
            body.ColumnStyles[0].Width = 60; body.ColumnStyles[1].Width = 40;
            var left = Table(1); left.Margin = new Padding(0, 0, 10, 0);
            var rightTabs = new TabControl { Dock = DockStyle.Fill, Margin = new Padding(10, 0, 0, 0), Padding = new Point(12, 4) };
            var keyingTab = new TabPage("Keying & phone") { BackColor = Background };
            var catTab = new TabPage("Radio CAT") { BackColor = Color.White };
            var right = Table(1);
            keyingTab.Controls.Add(right);
            catTab.Controls.Add(BuildCatLayout());
            rightTabs.TabPages.Add(keyingTab);
            rightTabs.TabPages.Add(catTab);
            body.Controls.Add(left, 0, 0);
            body.Controls.Add(rightTabs, 1, 0);
            var viewport = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
            body.Dock = DockStyle.None;
            body.MinimumSize = new Size(960, 650);
            viewport.Controls.Add(body);
            viewport.Resize += delegate
            {
                body.Size = new Size(Math.Max(viewport.ClientSize.Width, body.MinimumSize.Width),
                    Math.Max(viewport.ClientSize.Height, body.MinimumSize.Height));
            };
            root.Controls.Add(viewport, 0, 1);

            var signal = Card();
            Row(signal, TextLabel("CW PULSE TRAIN", 9, true), 22);
            Row(signal, waveform, 62);
            Row(signal, timing, 28);
            Row(left, signal, 152);

            var settings = Card();
            Row(settings, TextLabel("Pulse settings", 16, true), 35);
            var grid = Table(4);
            grid.ColumnStyles[0].Width = 30; grid.ColumnStyles[1].Width = 20;
            grid.ColumnStyles[2].Width = 30; grid.ColumnStyles[3].Width = 20;
            grid.RowCount = 3;
            for (int i = 0; i < 3; i++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            grid.Controls.Add(TextLabel("Speed (WPM)", 10, false), 0, 0); grid.Controls.Add(wpm, 1, 0);
            var dutyLabel = TextLabel("Weight / duty %", 10, false); dutyLabel.Padding = new Padding(12, 0, 0, 0);
            grid.Controls.Add(dutyLabel, 2, 0); grid.Controls.Add(duty, 3, 0);
            grid.Controls.Add(TextLabel("PTT pre-delay (ms)", 10, false), 0, 1); grid.Controls.Add(preDelay, 1, 1);
            var pulseLabel = TextLabel("Pulse limit (s)", 10, false); pulseLabel.Padding = new Padding(12, 0, 0, 0);
            grid.Controls.Add(pulseLabel, 2, 1); grid.Controls.Add(pulseLimit, 3, 1);
            grid.Controls.Add(TextLabel("Key-down limit (s)", 10, false), 0, 2); grid.Controls.Add(keyLimit, 1, 2);
            var limitsNote = TextLabel("Limits include pre-delay", 9, false); limitsNote.Padding = new Padding(12, 0, 0, 0);
            grid.Controls.Add(limitsNote, 2, 2); grid.SetColumnSpan(limitsNote, 2);
            Row(settings, grid, 129); Row(settings, apply, 40);
            Row(left, settings, 246);

            var transmit = Card();
            var txHeader = Table(2);
            txHeader.RowCount = 1;
            txHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            txHeader.Controls.Add(countdown, 0, 0);
            var ledPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0) };
            ledPanel.Controls.Add(cwLed); ledPanel.Controls.Add(pttLed); txHeader.Controls.Add(ledPanel, 1, 0);
            Row(transmit, txHeader, 37);
            var transmitButtons = Table(2);
            transmitButtons.Controls.Add(pulse, 0, 0); transmitButtons.Controls.Add(tune, 1, 0);
            Row(transmit, transmitButtons, 53); Row(transmit, stop, 45); Row(transmit, message, 0);
            Row(left, transmit, 0);

            var serial = Card();
            Row(serial, TextLabel("Keying connection", 16, true), 35);
            Row(serial, simulation, 26);
            var portRow = ControlRow(65, 35);
            portRow.Controls.Add(ports, 0, 0); portRow.Controls.Add(refreshPorts, 1, 0); Row(serial, portRow, 40);
            var pinGrid = Table(4); pinGrid.ColumnStyles[0].Width = 15; pinGrid.ColumnStyles[1].Width = 35; pinGrid.ColumnStyles[2].Width = 15; pinGrid.ColumnStyles[3].Width = 35;
            pinGrid.Controls.Add(TextLabel("PTT", 10, true), 0, 0); pinGrid.Controls.Add(pttLine, 1, 0);
            pinGrid.Controls.Add(TextLabel("CW", 10, true), 2, 0); pinGrid.Controls.Add(cwLine, 3, 0); Row(serial, pinGrid, 34);
            var polarities = Table(2); polarities.Controls.Add(invertPtt, 0, 0); polarities.Controls.Add(invertCw, 1, 0); Row(serial, polarities, 28);
            Row(serial, connect, 36);
            Row(right, serial, 239);

            var phone = Card();
            phone.Margin = new Padding(0);
            Row(phone, TextLabel("Tune from your phone", 16, true), 32);
            Row(phone, TextLabel("Scan to connect automatically. Same Wi-Fi.", 10, false), 22);
            var phoneButtons = Table(2); phoneButtons.ColumnStyles[0].Width = 32; phoneButtons.ColumnStyles[1].Width = 68;
            phoneButtons.Controls.Add(phonePort, 0, 0); phoneButtons.Controls.Add(enablePhone, 1, 0); Row(phone, phoneButtons, 40);
            var pairingRow = Table(2);
            pairingRow.RowCount = 1; pairingRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pairingRow.ColumnStyles[0].SizeType = SizeType.Absolute; pairingRow.ColumnStyles[0].Width = 130;
            pairingRow.ColumnStyles[1].Width = 100;
            pairingRow.Controls.Add(phoneQr, 0, 0);
            var pairingDetails = Table(1); pairingDetails.Padding = new Padding(8, 4, 0, 0);
            Row(pairingDetails, TextLabel("Or enter this code", 10, true), 24);
            pairingCode.Font = new Font("Consolas", 15, FontStyle.Bold);
            Row(pairingDetails, pairingCode, 35);
            Row(pairingDetails, TextLabel("Click QR to enlarge", 9, false), 23);
            Row(pairingDetails, copyAddress, 35);
            pairingRow.Controls.Add(pairingDetails, 1, 0); Row(phone, pairingRow, 134);
            Row(phone, addresses, 34);
            Row(phone, phoneState, 0); Row(phone, takePc, 35);
            Row(right, phone, 0);

            var footer = TextLabel("PTT stays on during pulse tuning.  •  Phone watchdog: 1 second  •  Settings can be changed while stopped.", 9, false);
            footer.Padding = new Padding(25, 0, 12, 0);
            root.Controls.Add(footer, 0, 2);
            var tips = new ToolTip { AutoPopDelay = 12000 };
            tips.SetToolTip(preDelay, "PTT is asserted first. CW starts after this delay. Default: 300 ms.");
            tips.SetToolTip(wpm, "Repeated-dot equivalent. At 20 WPM and 50% duty: 60 ms on, 60 ms off.");
            tips.SetToolTip(duty, "Percentage of each period with CW keyed. Changing weight keeps the repetition rate fixed.");
            tips.SetToolTip(invertPtt, "Checked: PTT is active when the selected serial signal is deasserted. Verify your interface wiring.");
            tips.SetToolTip(invertCw, "Checked: CW is active when the selected serial signal is deasserted.");
            tips.SetToolTip(tune, "Hold with the mouse or Space/Enter. Release to stop. PTT pre-delay and key-down limit apply.");
            tips.SetToolTip(phonePort, "Local HTTP port for phone control (default 8073).");
            tips.SetToolTip(phoneQr, "Scan to open the page and pair automatically. Click for a larger QR code.");
            tips.SetToolTip(addresses, "Select the PC address on your phone's network. The QR code updates to match.");
            tips.SetToolTip(pttLed, "PTT output: amber when asserted.");
            tips.SetToolTip(cwLed, "CW pulse activity: green when keyed. Brief flashes stay visible; this is not RF power feedback.");
        }

        private void PopulatePreferences()
        {
            suppress = true;
            RefreshPortList();
            if (!String.IsNullOrEmpty(preferences.Port.PortName))
            {
                if (!ports.Items.Contains(preferences.Port.PortName)) ports.Items.Add(preferences.Port.PortName);
                ports.SelectedItem = preferences.Port.PortName;
            }
            pttLine.SelectedItem = preferences.Port.PttLine; cwLine.SelectedItem = preferences.Port.CwLine;
            invertPtt.Checked = !preferences.Port.PttActiveHigh; invertCw.Checked = !preferences.Port.CwActiveHigh;
            simulation.Checked = preferences.Port.Simulation; phonePort.Value = preferences.PhonePort;
            SetSettingsInputs(preferences.Tuning);
            PopulateCatPreferences();
            suppress = false;
        }

        private void WireEvents()
        {
            refreshPorts.Click += delegate { RunUi(RefreshPortList); };
            connect.Click += delegate { RunUi(ToggleConnection); };
            simulation.CheckedChanged += delegate { RefreshState(); };
            pttLine.SelectedIndexChanged += delegate
            {
                if (!suppress) { suppress = true; cwLine.SelectedItem = (string)pttLine.SelectedItem == "DTR" ? "RTS" : "DTR"; suppress = false; }
            };
            cwLine.SelectedIndexChanged += delegate
            {
                if (!suppress) { suppress = true; pttLine.SelectedItem = (string)cwLine.SelectedItem == "DTR" ? "RTS" : "DTR"; suppress = false; }
            };
            foreach (var input in new[] { wpm, duty, preDelay, pulseLimit, keyLimit })
                input.ValueChanged += delegate { if (!suppress) { dirty = true; UpdatePreview(); RefreshState(); } };
            apply.Click += delegate { RunUi(delegate { controller.UpdateSettings(ReadSettings(), null); dirty = false; SavePreferences(); }); };
            pulse.Click += delegate { StartTuning("pulse"); };
            tune.MouseDown += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) BeginHold(); };
            tune.MouseUp += delegate { EndHold(); };
            tune.MouseCaptureChanged += delegate { if (!tune.Capture) EndHold(); };
            tune.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; BeginHold(); } };
            tune.KeyUp += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; EndHold(); } };
            tune.LostFocus += delegate { EndHold(); };
            Deactivate += delegate { EndHold(); };
            stop.Click += delegate { StopTuning("Stopped on PC."); };
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; StopTuning("Stopped on PC."); }
            };
            enablePhone.Click += delegate { RunUi(TogglePhone); };
            takePc.Click += delegate { controller.TakeLocalControl("PC took control. PTT released."); RefreshState(); };
            copyAddress.Click += delegate { RunUi(delegate { if (addresses.SelectedItem != null) Clipboard.SetText(addresses.SelectedItem.ToString()); }); };
            addresses.SelectedIndexChanged += delegate { UpdateQr(); };
            phoneQr.Click += delegate { RunUi(ShowLargeQr); };
            WireCatEvents();
            FormClosing += delegate { Shutdown(); };
        }

        private void RefreshPortList()
        {
            FillPortChoices(ports, ports.SelectedItem as string, true);
        }

        private static void FillPortChoices(ComboBox choices, string selected, bool selectFirst)
        {
            string[] names = SerialPort.GetPortNames().OrderBy(name => name.Length).ThenBy(name => name).ToArray();
            choices.Items.Clear();
            choices.Items.AddRange(names);
            if (!String.IsNullOrEmpty(selected))
            {
                if (!choices.Items.Contains(selected)) choices.Items.Add(selected);
                choices.SelectedItem = selected;
            }
            else if (selectFirst && choices.Items.Count > 0) choices.SelectedIndex = 0;
        }

        private PortSettings ReadPortSettings()
        {
            return new PortSettings { PortName = ports.SelectedItem as string ?? "", PttLine = (string)pttLine.SelectedItem, CwLine = (string)cwLine.SelectedItem, PttActiveHigh = !invertPtt.Checked, CwActiveHigh = !invertCw.Checked, Simulation = simulation.Checked };
        }

        private TuningSettings ReadSettings()
        {
            return new TuningSettings { Wpm = (double)wpm.Value, DutyPercent = (double)duty.Value, PreDelayMs = (int)preDelay.Value, PulseLimitSeconds = (int)pulseLimit.Value, KeyDownLimitSeconds = (int)keyLimit.Value };
        }

        private void SetSettingsInputs(TuningSettings value)
        {
            bool previous = suppress; suppress = true;
            wpm.Value = (decimal)value.Wpm; duty.Value = (decimal)value.DutyPercent; preDelay.Value = value.PreDelayMs;
            pulseLimit.Value = value.PulseLimitSeconds; keyLimit.Value = value.KeyDownLimitSeconds;
            suppress = previous;
            UpdatePreview();
        }

        private void UpdatePreview()
        {
            TuningSettings value = ReadSettings();
            waveform.Duty = value.DutyPercent;
            waveform.Invalidate();
            timing.Text = String.Format("{0:0.0} ms ON     {1:0.0} ms OFF     ·     {2:0.00} Hz", value.OnMs, value.OffMs, value.FrequencyHz);
        }

        private void ToggleConnection()
        {
            ControllerState state = controller.GetState();
            if (state.connected)
            {
                controller.Disconnect();
                serialKeying = null;
            }
            else
            {
                PortSettings value = ReadPortSettings(); value.Validate();
                if (!value.Simulation && state.cat != null && String.Equals(value.PortName, state.cat.port, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(catModels.SelectedIndex == (int)CatRadio.ElecraftK3
                        ? "To share the K3 COM port, disconnect CAT and connect keying first."
                        : "Select a separate COM port for Yaesu keying.");
                var serial = value.Simulation ? null : new SerialKeyingOutput(value);
                controller.Connect(serial == null ? (IKeyingOutput)new SimulationOutput() : serial);
                serialKeying = serial;
                SavePreferences();
            }
        }

        private void BeginHold()
        {
            if (holding || !tune.Enabled) return;
            StartTuning("keydown");
        }

        private async void StartTuning(string requestedMode)
        {
            if (starting) return;
            starting = true;
            startCancelled = false;
            SetHolding(requestedMode == "keydown");
            uiError = null;
            try
            {
                controller.LocalHeartbeat();
                ControllerState state = controller.GetState();
                if (state.cat == null) controller.Start(requestedMode, null, state.revision);
                else
                {
                    RefreshState();
                    await Task.Run(() => controller.Start(requestedMode, null, state.revision));
                }
            }
            catch (Exception ex)
            {
                if (closing) return;
                SetHolding(false);
                if (!startCancelled) { uiError = ex.Message; errorUntil = DateTime.UtcNow.AddSeconds(8); }
            }
            finally
            {
                starting = false;
                if (!closing) RefreshState();
            }
        }

        private void EndHold()
        {
            if (holding) StopTuning("Key-down released.");
        }

        private void SetHolding(bool value)
        {
            holding = value;
            tune.BackColor = value ? Color.FromArgb(248, 228, 216) : Color.FromArgb(234, 241, 235);
        }

        private void StopTuning(string reason)
        {
            if (starting) startCancelled = true;
            SetHolding(false);
            controller.Stop(reason);
            RefreshState();
        }

        private void TogglePhone()
        {
            if (phoneServer != null)
            {
                phoneServer.Dispose(); phoneServer = null;
                addresses.Items.Clear(); pairingCode.Text = "Off"; UpdateQr();
            }
            else
            {
                phoneServer = new PhoneServer(controller, (int)phonePort.Value, false);
                addresses.Items.Clear();
                addresses.Items.AddRange(phoneServer.Addresses.Where(address => !address.Contains("127.0.0.1")).ToArray());
                if (addresses.Items.Count == 0) addresses.Items.Add(phoneServer.Addresses.Last());
                addresses.SelectedIndex = 0;
                pairingCode.Text = phoneServer.PairingCode.Substring(0, 5) + " " + phoneServer.PairingCode.Substring(5);
                SavePreferences();
            }
        }

        private void UpdateQr()
        {
            Image previous = phoneQr.Image;
            phoneQr.Image = addresses.SelectedItem == null || phoneServer == null ? null : PhoneQr.Create(PhoneQr.PairingUrl(addresses.SelectedItem.ToString(), phoneServer.PairingCode), 3);
            if (previous != null) previous.Dispose();
        }

        private void ShowLargeQr()
        {
            if (addresses.SelectedItem == null || phoneServer == null) return;
            string address = addresses.SelectedItem.ToString();
            using (Bitmap image = PhoneQr.Create(PhoneQr.PairingUrl(address, phoneServer.PairingCode), 8))
            using (var dialog = new Form { Text = "Scan to open phone control", ClientSize = new Size(440, 460), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, BackColor = Color.White })
            {
                var layout = Table(1); layout.Padding = new Padding(15);
                Row(layout, TextLabel("Scan to connect your phone", 15, true), 35);
                Row(layout, new PictureBox { Image = image, SizeMode = PictureBoxSizeMode.CenterImage, Dock = DockStyle.Fill }, 0);
                Row(layout, TextLabel(address, 11, true), 30);
                Row(layout, TextLabel("Manual pairing code: " + pairingCode.Text, 11, false), 30);
                dialog.Controls.Add(layout); dialog.ShowDialog(this);
            }
        }

        private void RunUi(Action action)
        {
            try { action(); uiError = null; }
            catch (Exception ex) { uiError = ex.Message; errorUntil = DateTime.UtcNow.AddSeconds(8); }
            RefreshState();
        }

        private void RefreshState()
        {
            if (closing) return;
            controller.LocalHeartbeat();
            ControllerState state = controller.GetState();
            bool idle = state.mode == "idle", local = state.owner == "pc";
            status.Text = !state.connected ? "DISCONNECTED" : state.preDelay ? "PTT PRE-DELAY" : state.mode == "pulse" ? "PULSE TUNING" : state.mode == "keydown" ? "KEY DOWN" : "READY";
            status.ForeColor = !idle ? Color.FromArgb(255, 199, 165) : Color.White;
            statusDetail.Text = state.output + (state.simulation ? " · No radio output" : "") + "   |   " + (local ? "PC control" : "Phone control");
            if (!dirty || !local) { SetSettingsInputs(state.settings); if (!local) dirty = false; }
            foreach (var input in new[] { wpm, duty, preDelay, pulseLimit, keyLimit }) input.Enabled = idle && local && !starting;
            apply.Enabled = idle && local && dirty && !starting; apply.Text = dirty ? "Apply settings" : "Settings applied";
            bool catIdle = catJob == null && !state.catBusy && !starting;
            pulse.Enabled = idle && local && state.connected && !dirty && catIdle;
            tune.Enabled = holding || (idle && local && state.connected && !dirty && catIdle);
            connect.Enabled = catIdle;
            connect.Text = state.connected ? "Disconnect" : "Connect";
            foreach (Control input in new Control[] { simulation, pttLine, cwLine, invertPtt, invertCw }) input.Enabled = !state.connected;
            ports.Enabled = refreshPorts.Enabled = !state.connected && !simulation.Checked;
            countdown.Text = idle ? (starting && !startCancelled ? "Selecting CW…" : "Ready") : String.Format("{0:0.0} s remaining", state.remainingSeconds);
            RefreshLeds();
            bool showError = uiError != null && DateTime.UtcNow < errorUntil;
            message.Text = showError ? uiError : state.message;
            message.ForeColor = showError ? Color.FromArgb(184, 55, 50) : Muted;
            phonePort.Enabled = phoneServer == null;
            enablePhone.Text = phoneServer == null ? "Enable phone control" : "Disable phone control";
            copyAddress.Enabled = phoneServer != null;
            takePc.Enabled = !local;
            phoneState.Text = phoneServer == null ? "Enable to show your PC's address and a pairing code." : local ? "Waiting for phone. Allow access on Private networks if Windows Firewall prompts." : "Phone connected. If its heartbeat stops, PTT releases within about 1 second.";
            RefreshCatControls(state);
        }

        private void RefreshLeds()
        {
            if (closing) return;
            ControllerState state = controller.GetState();
            double now = ledClock.Elapsed.TotalMilliseconds;
            if (state.keyPulses != lastKeyPulse && state.mode == "pulse") cwVisibleUntil = now + 30;
            lastKeyPulse = state.keyPulses;
            pttLed.On = state.ptt;
            // Catch pulses shorter than a screen refresh without changing the
            // actual keying waveform or the connection watchdog.
            cwLed.On = state.ptt && !state.preDelay && (state.key || (state.mode == "pulse" && now < cwVisibleUntil));
        }

        private void SavePreferences()
        {
            if (!savePreferences) return;
            preferences.Tuning = controller.GetState().settings;
            preferences.Port = ReadPortSettings();
            preferences.Cat = ReadCatSettings();
            preferences.PhonePort = (int)phonePort.Value;
            Preferences.Save(preferences);
        }

        private void PowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend || e.Mode == PowerModes.Resume)
                controller.TakeLocalControl("PC power state changed. PTT released.");
        }

        private void SessionEnding(object sender, SessionEndingEventArgs e) { controller.TakeLocalControl("Windows session ending. PTT released."); }

        private void Shutdown()
        {
            if (closing) return;
            closing = true;
            uiTimer.Stop();
            ledTimer.Stop();
            SystemEvents.PowerModeChanged -= PowerModeChanged;
            SystemEvents.SessionEnding -= SessionEnding;
            controller.TakeLocalControl("Application closing. PTT released.");
            if (phoneServer != null) { phoneServer.Dispose(); phoneServer = null; }
            try { SavePreferences(); } catch { }
            controller.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Shutdown(); uiTimer.Dispose(); ledTimer.Dispose(); if (phoneQr.Image != null) { phoneQr.Image.Dispose(); phoneQr.Image = null; } }
            base.Dispose(disposing);
        }

        private sealed class SignalLed : Control
        {
            private readonly Color litColor;
            private bool on;
            public bool On
            {
                get { return on; }
                set { if (on != value) { on = value; AccessibleDescription = Text + (on ? " on" : " off"); Invalidate(); } }
            }
            public SignalLed(string caption, Color litColor)
            {
                Text = caption; this.litColor = litColor; Size = new Size(86, 34);
                Margin = new Padding(2, 0, 0, 0); DoubleBuffered = true;
                AccessibleName = caption + " indicator"; AccessibleRole = AccessibleRole.Indicator;
                Font = new Font("Segoe UI", 10, FontStyle.Bold);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var halo = new SolidBrush(on ? Color.FromArgb(38, litColor) : Color.FromArgb(238, 242, 238))) e.Graphics.FillEllipse(halo, 1, 2, 30, 30);
                using (var body = new SolidBrush(on ? litColor : Color.FromArgb(187, 201, 191))) e.Graphics.FillEllipse(body, 6, 7, 20, 20);
                using (var shine = new SolidBrush(on ? Color.FromArgb(155, Color.White) : Color.FromArgb(80, Color.White))) e.Graphics.FillEllipse(shine, 10, 10, 6, 5);
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(37, 0, Width - 37, Height), Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            }
        }

        private sealed class Waveform : Control
        {
            public double Duty = 50;
            public Waveform() { DoubleBuffered = true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int high = 13, low = Height - 13;
                using (var grid = new Pen(Color.FromArgb(228, 236, 229)))
                {
                    e.Graphics.DrawLine(grid, 0, high, Width, high); e.Graphics.DrawLine(grid, 0, low, Width, low);
                }
                using (var pen = new Pen(Color.FromArgb(35, 123, 104), 2F))
                {
                    float period = Width / 4F;
                    for (int i = 0; i < 4; i++)
                    {
                        float x = i * period, fall = x + period * (float)Duty / 100;
                        e.Graphics.DrawLines(pen, new[] { new PointF(x, low), new PointF(x, high), new PointF(fall, high), new PointF(fall, low), new PointF(x + period, low) });
                    }
                }
            }
        }
    }
}
