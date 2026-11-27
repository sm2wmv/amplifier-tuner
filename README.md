# Amplifier Tuner

A native Windows application for tuning a ham-radio amplifier with a repeating CW pulse train instead of continuous key-down. The same controls are available from a phone browser on your local network.

## Run

Download the portable Windows ZIP from [GitHub Releases](https://github.com/sm2wmv/amplifier-tuner/releases/latest), extract it, and run `AmplifierTuner.exe` from the extracted folder.

Open **`bin/AmplifierTuner.exe`**, or double-click **`Run.cmd`**. Keep the executable, its `.config` file, and the bundled `QRCoder.dll` together. No installer, Python, Node.js, or internet connection is needed to run it. It targets Windows 10/11 with .NET Framework 4.8 or later.

The application always starts disconnected, with phone access disabled. It never resumes a previous transmission. On first launch, **Simulation** is selected.

## Connect your radio interface

1. In **Keying & phone**, try **Simulate PTT and CW → Connect** to explore the tuner with no COM port open.
2. Disconnect, turn off Simulation, and select the COM port connected to your keying interface. Use **Refresh** after plugging in an adapter.
3. Assign **PTT** and **CW** to **DTR** and **RTS**. They must use different lines; changing one automatically assigns the other. The defaults are PTT = RTS, CW = DTR.
4. The default is asserted/high = active. Select **Invert PTT** or **Invert CW** only if your interface requires deasserted/low = active.
5. Click **Connect**. Port assignments and polarity cannot change while connected.

Keying drives the DTR and RTS modem-control signals. Configure the transceiver for the key/PTT input your interface uses. If using the radio's external key and PTT jacks, use an interface that translates the serial signals to the levels those inputs expect.

Verify polarity and startup/close behavior with the transmitter inhibited first. Some USB serial adapters can briefly change DTR/RTS while a port opens or closes; software cannot eliminate all driver/hardware transients. An inverted signal can also have an active default when the adapter loses power.

## Set frequency and power over CAT

1. Open **Radio CAT**, choose **Yaesu FTDX101** or **Elecraft K3**, and select the radio's COM port. Click **Refresh** after connecting a USB adapter.
2. Set the baud rate to match the radio and click **Connect CAT**. The app reads the radio's main/VFO A frequency and RF power setting.
3. Choose a band preset from **160 m through 6 m**, or enter a frequency in MHz from **1.8 through 54** and click **Set frequency**. Use the **±25**, **±50**, and **±100 kHz** buttons to step from the current VFO A frequency. The radio may round or limit the frequency.
4. Choose a **1 W**, **5 W**, or **10 W** step and click **−** or **+** to adjust the current setting. To set an absolute value, move the slider and click **Set … W**. Use **Read radio** after changing a setting on the front panel. The displayed power is the radio's configured setpoint. Use a wattmeter to measure RF output.

- **Yaesu FTDX101D and FTDX101MP.** With USB, choose the **Enhanced COM Port** for CAT and the **Standard COM Port** for keying. Match the radio's **CAT RATE** and **CAT RTS** settings. Use **232C RATE** for the physical RS-232 jack. The app starts with 4800 baud, 8 data bits, no parity, two stop bits and RTS/CTS. Select **None** if CAT RTS is disabled. [Yaesu CAT reference](https://www.yaesu.com/Files/4CB893D7-1018-01AF-FA97E9E9AD48B50C/FTDX101MP_D_CAT_OM_ENG_2308-L.pdf)
- **Elecraft K3.** Match **CONFIG:RS232**. The app uses 8 data bits, no parity, one stop bit and no flow control. To share the radio's RS-232 port with keying, set **CONFIG:PTT-KEY** to match the app's line assignments, connect that port under **Keying & phone** first, then connect CAT on the same COM port. A separate keying interface can also be used. [K3 owner's manual and programmer's reference](https://elecraft.com/pages/k3-non-s-version-manuals)

The app remembers the COM settings and starts with CAT disconnected. Once connected, the PC or paired phone can change frequency and power while tuning is stopped. The app selects CW on the radio's transmit VFO when CAT connects, after a frequency change, and before pulse tuning or continuous key-down. The Yaesu uses CW-U. When using a keying output on its own, select CW on the radio before tuning.

## Tune

| Setting | Default | Range / behavior |
| --- | --- | --- |
| Speed | 20 WPM | 5–100 WPM, repeated-dot equivalent |
| Weight / duty | 50% | 10–90% of each period keyed |
| PTT pre-delay | **300 ms** | 0–3000 ms, for both pulse tuning and key-down |
| Pulse session limit | 30 seconds | 1–120 seconds |
| Key-down limit | 5 seconds | 1–15 seconds |

**Apply settings**, then click **Start pulse tuning**. PTT is asserted first. The app waits the pre-delay, then switches the CW line at the selected speed and duty cycle. PTT remains asserted through the on and off intervals. **Stop** or **Escape** releases CW first, then PTT.

**Hold for key-down** asserts a continuous CW signal after the same pre-delay, for checking actual output on your wattmeter. Release the mouse/finger, Space, or Enter to stop. Losing focus stops a held key-down. The separate key-down timer also stops it even if the button is still held.

Both time limits start when PTT is asserted, so they **include pre-delay**. A pre-delay longer than the time limit will result in no CW output. Settings can be changed while stopped; transmitting is disabled until edits are applied.

At 50% duty, the on interval is one nominal CW dot and the off interval is one dot:

```text
period_ms = 2400 / WPM
on_ms     = period_ms × duty_percent / 100
off_ms    = period_ms − on_ms
rate_Hz   = WPM / 2.4
```

For example, **20 WPM / 50% = 60 ms on, 60 ms off**, or 8.33 pulses per second. At 25% the same repetition rate becomes 30 ms on, 90 ms off. Changing weight preserves the repetition rate.

The **amber PTT LED** shows PTT assertion; the **green CW LED** shows keying activity. LEDs update at screen-refresh speeds. Very short flashes are extended visually by about 30 ms so they can be seen. The phone animates the commanded pulse timing between PC updates. These indicators are not a measurement of the RF waveform; the visual extension never changes serial output timing.

## Use your phone

1. Keep the PC app running. Connect a keying output for remote tuning, or connect **Radio CAT** for remote frequency and power control.
2. Click **Enable phone control**. If Windows Firewall prompts, allow the application on your **Private** network.
3. Connect your phone to the same network. **Scan the QR code with the phone camera** to open the correct page and **pair automatically**. Click the QR code on the PC for a larger version. The default address prefers an active Wi-Fi/Ethernet route. If several addresses appear, select the one for your local network; the QR code updates to match.
4. The phone now owns the controls. When CAT is connected, its **Radio CAT** card shows the radio's frequency and power, with the same step sizes as the PC. No code entry is needed after scanning. If you type or copy the plain `http://PC-address:8073` address instead, enter the displayed manual pairing code. The PC's **Stop**, **Disconnect**, and **Take PC control** remain available.
5. Keep the page visible and the phone awake while tuning. Locking the phone, switching away, closing the page, or losing Wi-Fi ends phone control. Pair again to resume; transmission never restarts automatically.

No cloud service or phone installation is involved. The QR code is generated entirely on the PC and includes the current pairing code in a URL fragment (`#pair=...`). The page removes that fragment from the address bar/history entry before pairing; the code is not sent as an HTTP URL or Referer. A scan is consumed once, so reloading or reconnecting does not silently reclaim control. The server uses IPv4 HTTP and a fresh pairing code each time phone control is enabled. Only one phone can own the controls. Disabling phone control invalidates its session and stops transmission. You can select another TCP port before enabling it.

If the phone cannot connect, check the address, the PC's Private-network firewall permission, and whether the Wi-Fi has guest/client isolation. `127.0.0.1` works only on the PC itself. Phone access requires a usable network address; changes to the PC's network address require disabling and re-enabling phone control.

Use this on a **trusted local network**. HTTP traffic is not encrypted, and anyone with the current QR code or pairing code can control the connected radio interface. Do not expose or forward this port to the internet.

## What stops transmission

The PC has a dedicated timing/watchdog thread, independent of browser requests and desktop painting. Phone heartbeats run about every 200 ms. Each heartbeat must answer a fresh, one-use challenge from the PC. Missing valid heartbeats for **1 second** releases CW and PTT and invalidates the phone session, even if the connection fails in only one direction. Normal release is immediate when a Stop or page-close message arrives; a silent failure is detected approximately one second after the last valid heartbeat.

The engine also stops for the transmit limit, an unresponsive PC interface during PC-controlled transmission, a long scheduling interruption, a reported COM error, PC suspend/resume, shutdown, or application exit. A stale Start received after Stop cannot restart the output. The PC cannot accidentally start a local session while the phone owns it.

This is a **software watchdog**, not a hardware interlock. Windows scheduling and USB adapter latency add timing jitter. A hung serial driver, frozen OS, forced process termination, hardware fault, or power loss can prevent software from changing the physical lines. Use the radio/amplifier's independent protection or an external hardware timeout for those failure modes. The app attempts both release operations even if one fails, closes a faulty output, and reports that physical line state is unconfirmed.

## Build and test

Run from PowerShell:

```powershell
.\build.ps1 -Test
```

Or double-click `Build.cmd` to build the application without running tests. The build uses the C# compiler included with the Windows .NET Framework and the checksum-verified QRCoder library in `vendor/`; no package restore or internet access is required. Source uses C# 5 to stay compatible with that compiler. QRCoder is MIT licensed; its license accompanies the app.

Tests use a simulated output and deterministic clock. They cover pulse timing, pre-delay, LED activity, serial-error cleanup, ownership, watchdog behavior, CAT exchanges with simulated radios, and a real loopback HTTP server. A live browser fixture is available with:

```powershell
.\bin\AmplifierTuner.Tests.exe --serve 18073 test-results\phone-test.json
```

The fixture binds only to `127.0.0.1`, prints a temporary pairing code, and exits when Enter is pressed. The desktop supports `--demo` to connect to Simulation without loading or saving preferences.

Create the portable ZIP after building/testing:

```powershell
.\package.ps1
```

Preferences are stored in `%LOCALAPPDATA%\AmplifierTuner\settings.json`. Only configuration is saved, never connection state, session tokens, or active transmission. Source lives in `src/`, the embedded phone page in `web/`, and tests in `tests/`.

Microsoft references: [DTR control](https://learn.microsoft.com/en-us/dotnet/api/system.io.ports.serialport.dtrenable), [RTS control](https://learn.microsoft.com/en-us/dotnet/api/system.io.ports.serialport.rtsenable), [.NET Framework on Windows](https://learn.microsoft.com/en-us/dotnet/framework/install/on-windows-10).
