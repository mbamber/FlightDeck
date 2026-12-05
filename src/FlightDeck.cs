using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FlightDeck
{
    internal static class Policy
    {
        private static readonly Regex Parent = new Regex(@"^USB\\VID_(4098|044F)&PID_([0-9A-F]{4})\\[^\\""\r\n]+$", RegexOptions.IgnoreCase);
        internal static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "044F:0405", "T.A320 Pilot" }, { "044F:0407", "TCA Q-Eng 1&2" },
            { "4098:BB36", "WINCTRL BB36" }, { "4098:BC1D", "WINCTRL BC1D" }
        };
        internal static string Product(string id) { var m = Parent.Match(id ?? ""); return m.Success ? (m.Groups[1].Value + ":" + m.Groups[2].Value).ToUpperInvariant() : null; }
        internal static bool Safe(Device d) { return d.Present && !d.RestartReported && (d.Problem == 0 || d.Problem == 22); }
        internal static string State(Device d) { return !d.Present ? "Disconnected" : d.RestartReported ? "Restart reported (session)" : d.Problem == 22 ? "Disabled" : d.Problem == 0 ? "Enabled" : d.Problem == 14 ? "Restart required" : "Problem " + d.Problem; }
    }

    internal sealed class Device
    {
        internal string Id, Product, Name;
        internal bool Present, RestartReported;
        internal uint Problem, Status, StatusResult;
        internal string Service, DriverVersion, DriverInf, LowerFilters, UpperFilters;
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Info { internal uint Size; internal Guid ClassGuid; internal uint DevInst; internal IntPtr Reserved; }
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(IntPtr guid, string enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref Info info);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref Info info, StringBuilder id, uint size, out uint required);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceRegistryProperty(IntPtr set, ref Info info, uint property, out uint type, byte[] buffer, uint size, out uint required);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("cfgmgr32.dll")] static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);


        internal static List<Device> Scan()
        {
            var present = new HashSet<string>(Enumerate(true).Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
            var all = Enumerate(false);
            foreach (var d in all) d.Present = present.Contains(d.Id);
            return all.OrderBy(d => d.Name).ThenBy(d => d.Id).ToList();
        }
        private static List<Device> Enumerate(bool presentOnly)
        {
            var result = new List<Device>();
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero, 4u | (presentOnly ? 2u : 0u));
            if (set == new IntPtr(-1)) throw new Win32Exception();
            try {
                for (uint i = 0; ; i++) {
                    var info = new Info { Size = (uint)Marshal.SizeOf(typeof(Info)) };
                    if (!SetupDiEnumDeviceInfo(set, i, ref info)) { int error = Marshal.GetLastWin32Error(); if (error == 259) break; throw new Win32Exception(error); }
                    var id = new StringBuilder(1024); uint required;
                    if (!SetupDiGetDeviceInstanceId(set, ref info, id, (uint)id.Capacity, out required)) throw new Win32Exception();
                    string product = Policy.Product(id.ToString()); if (product == null) continue;
                    uint status, problem; uint cr = CM_Get_DevNode_Status(out status, out problem, info.DevInst, 0);
                    if (cr != 0) problem = uint.MaxValue;
                    else if ((status & 0x400) == 0) problem = 0;
                    string name = Property(set, ref info, 12) ?? Property(set, ref info, 0);
                    if (Policy.Known.ContainsKey(product)) name = Policy.Known[product];
                    var device = new Device { Id = id.ToString(), Product = product, Name = name ?? product, Problem = problem, Present = presentOnly,
                        Status = status, StatusResult = cr, RestartReported = RestartTracker.Contains(id.ToString()),
                        Service = Property(set, ref info, 4), LowerFilters = Property(set, ref info, 18), UpperFilters = Property(set, ref info, 17) };
                    string driverKey = Property(set, ref info, 9);
                    if (driverKey != null) {
                        try {
                            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driverKey)) {
                                if (key != null) { device.DriverVersion = key.GetValue("DriverVersion") as string; device.DriverInf = key.GetValue("InfPath") as string; }
                            }
                        } catch (System.Security.SecurityException) { } catch (UnauthorizedAccessException) { }
                    }
                    result.Add(device);
                }
            } finally { SetupDiDestroyDeviceInfoList(set); }
            return result;
        }
        private static string Property(IntPtr set, ref Info info, uint property)
        {
            byte[] bytes = new byte[4096]; uint type, required;
            return SetupDiGetDeviceRegistryProperty(set, ref info, property, out type, bytes, (uint)bytes.Length, out required) ? Encoding.Unicode.GetString(bytes, 0, (int)Math.Min(required, (uint)bytes.Length)).TrimEnd('\0').Replace('\0', ',') : null;
        }
    }

    internal sealed class Settings
    {
        internal static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlightDeck");
        internal readonly HashSet<string> Products = new HashSet<string>(Policy.Known.Keys, StringComparer.OrdinalIgnoreCase);
        private string FilePath { get { return Path.Combine(DirectoryPath, "managed-products.txt"); } }
        internal Settings() {
            if (!File.Exists(FilePath)) return;
            Products.Clear();
            foreach (string line in File.ReadAllLines(FilePath)) if (Regex.IsMatch(line, @"^(044F|4098):[0-9A-F]{4}$")) Products.Add(line);
        }
        internal void Save() {
            Directory.CreateDirectory(DirectoryPath);
            string temporary = FilePath + ".tmp"; File.WriteAllLines(temporary, Products.OrderBy(p => p));
            if (File.Exists(FilePath)) File.Replace(temporary, FilePath, null); else File.Move(temporary, FilePath);
        }
    }

    internal static class Operations
    {
        internal static string Apply(bool enable, string selected, HashSet<string> products)
        {
            string id = Guid.NewGuid().ToString("N").Substring(0, 8);
            EvidenceCapture evidence = null;
            Action<string> log = text => { Diagnostics.Write("OP " + id + " " + text); if (evidence != null) evidence.Note(text); };
            evidence = new EvidenceCapture(id, text => Diagnostics.Write("OP " + id + " " + text));
            bool exception = false;
            try {
                return Apply(enable, selected, products, Native.Scan, (d,e) => RunCommand(d,e,log), () => Thread.Sleep(200), log, RestartTracker.Mark,
                    (phase, device) => evidence.Capture(phase, device));
            } catch (Exception ex) { exception = true; log("STOP exception=" + ex); throw; }
            finally { try { evidence.Finish(exception); } catch (Exception ex) { log("Evidence finalization failed: " + ex.Message); } }
        }
        internal static string Apply(bool enable, string selected, HashSet<string> products, Func<List<Device>> scan, Func<Device, bool, int> run, Action pause, Action<string> log = null, Action<string> markRestart = null, Action<string, Device> capture = null)
        {
            log = log ?? (_ => {}); markRestart = markRestart ?? (_ => {});
            var collector = capture; capture = (phase, device) => { try { if (collector != null) collector(phase, device); } catch (Exception ex) { log("Evidence unavailable: " + ex.Message); } };
            log("BEGIN action=" + (enable ? "enable" : "disable") + " scope=" + (selected ?? "all managed products") +
                " products=" + string.Join(",", products.OrderBy(p => p)));
            var targets = scan().Where(d => d.Present && Policy.Product(d.Id) == d.Product && products.Contains(d.Product) && (selected == null || d.Id.Equals(selected, StringComparison.OrdinalIgnoreCase))).ToList();
            foreach (var target in targets) log("PREFLIGHT " + Diagnostics.Describe(target));
            if (targets.Count == 0) { log("STOP no connected targets"); return "No connected managed devices found. Refresh and try again."; }
            if (targets.Any(d => !Policy.Safe(d))) {
                string details = string.Join("; ", targets.Where(d => !Policy.Safe(d)).Select(d => d.Name + ": " + Policy.State(d) + " (problem " + d.Problem + ")"));
                foreach (var blocked in targets.Where(d => !Policy.Safe(d))) capture("blocked", blocked);
                log("STOP preflight " + details);
                return "No changes made: " + details + ". See Logs and diagnostics.";
            }
            var results = new List<string>();
            foreach (var target in targets) {
                capture("before", target);
                var current = scan().FirstOrDefault(d => d.Id.Equals(target.Id, StringComparison.OrdinalIgnoreCase) && d.Present);
                log("BEFORE " + Diagnostics.Describe(current));
                if (current == null || !Policy.Safe(current)) { results.Add(target.Name + ": disconnected or changed state; stopped."); break; }
                if (current.Problem == (enable ? 0u : 22u)) { log("SKIP already in requested state: " + current.Name); continue; }
                var clock = Stopwatch.StartNew();
                int exit;
                try { exit = run(current, enable); } catch { capture("command-error", current); throw; }
                log("RESULT exit=" + exit + " durationMs=" + clock.ElapsedMilliseconds);
                if (exit == 3010) { markRestart(current.Id); capture("restart", current); }
                Device after = null;
                // Even failure/restart results need a post-command snapshot, not just successful commands.
                for (int attempt = 0; attempt < (exit == 0 ? 10 : 1); attempt++) {
                    after = scan().FirstOrDefault(d => d.Present && d.Id.Equals(current.Id, StringComparison.OrdinalIgnoreCase));
                    log("AFTER attempt=" + (attempt + 1) + " " + Diagnostics.Describe(after));
                    if (after != null && (after.Problem == (enable ? 0u : 22u) || after.Problem == 14)) break;
                    if (exit == 0) pause();
                }
                capture("after", after ?? current);
                if (exit == 3010 || (after != null && after.Problem == 14)) {
                    capture("restart", after ?? current);
                    markRestart(current.Id);
                    results.Add(current.Name + ": Windows reports restart required (" + (exit == 3010 ? "PnPUtil exit 3010" : "device problem 14") + "). Further toggles are blocked in this app session. See Logs and diagnostics.");
                    log("STOP restart required; block further operations for this instance during this app session");
                    break;
                }
                if (exit != 0) { capture("failure", after ?? current); results.Add(current.Name + ": failed (exit " + exit + "). See Logs and diagnostics."); break; }
                if (after == null || after.Problem != (enable ? 0u : 22u)) { capture("unverified", after ?? current); results.Add(current.Name + ": requested state could not be verified; stopped."); break; }
                results.Add(current.Name + ": " + (enable ? "enabled." : "disabled."));
            }
            string result = results.Count == 0 ? "All selected devices are already in the requested state." : string.Join(Environment.NewLine, results);
            log("END " + result);
            return result;
        }
        private static int RunCommand(Device current, bool enable, Action<string> log)
        {
            if (Policy.Product(current.Id) == null) throw new InvalidOperationException("Not an eligible physical USB parent.");
            string arguments = (enable ? "/enable-device \"" : "/disable-device \"") + current.Id + "\"";
            log("COMMAND pnputil.exe " + arguments);
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var process = Process.Start(start)) {
                var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000)) {
                    process.Kill(); process.WaitForExit(); Task.WaitAll(stdout, stderr);
                    log("TIMEOUT stdout:\r\n" + stdout.Result + "\r\nstderr:\r\n" + stderr.Result);
                    throw new TimeoutException("PnPUtil timed out. Check the refreshed device states before retrying.");
                }
                Task.WaitAll(stdout, stderr);
                log("COMMAND exit=" + process.ExitCode + "\r\nstdout:\r\n" + stdout.Result + "\r\nstderr:\r\n" + stderr.Result);
                return process.ExitCode;
            }
        }
        internal static void Log(string text) { Diagnostics.Write(text); }
    }
    internal sealed class Dashboard : Form
    {
        private readonly Settings settings;
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 3000 };
        private readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
        private readonly Label summary = new Label { Dock = DockStyle.Top, Height = 66, Padding = new Padding(12), Font = new Font("Segoe UI", 14, FontStyle.Bold) };
        private readonly TextBox activity = new TextBox { Dock = DockStyle.Bottom, Height = 100, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Text = "Ready. Closing this window keeps FlightDeck in the system tray." };
        private readonly Button on = new Button { Text = "Flight Sim ON", Width = 130 }, off = new Button { Text = "Flight Sim OFF", Width = 130 }, enable = new Button { Text = "Enable selected", Width = 130 }, disable = new Button { Text = "Disable selected", Width = 130 }, manage = new Button { Text = "Manage / exclude product", Width = 190 };
        private readonly ToolStripMenuItem menuOn = new ToolStripMenuItem("Enable Flight Sim mode"), menuOff = new ToolStripMenuItem("Disable Flight Sim mode");
        private List<Device> devices = new List<Device>();
        private bool busy, refreshing, quitting, scanFailed = true;
        private Icon badge; private string badgeKey; private LogViewer logViewer; private string lastInventory;
        internal Dashboard(Settings config)
        {
            settings = config; Icon = IconArtwork.Create(null, Color.Teal); Text = "FlightDeck — Flight simulator peripherals"; Size = new Size(1000, 580); MinimumSize = new Size(820, 480); StartPosition = FormStartPosition.CenterScreen; Font = new Font("Segoe UI", 10); AutoScaleMode = AutoScaleMode.Dpi;
            list.Columns.Add("Peripheral", 230); list.Columns.Add("State", 140); list.Columns.Add("Managed", 85); list.Columns.Add("Product", 110); list.Columns.Add("USB instance (current port)", 380);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 90, Padding = new Padding(10) }; buttons.Controls.AddRange(new Control[] { on, off, enable, disable, manage });
            var logs = new Button { Text = "Logs and diagnostics", Width = 180 }; buttons.Controls.Add(logs); logs.Click += (s,e) => ShowLogs();
            var startup = new CheckBox { Text = "Start with Windows", AutoSize = true, AutoCheck = false, Margin = new Padding(8, 6, 3, 3) };
            buttons.Controls.Add(startup);
            try { startup.Checked = WindowsStartup.IsEnabled(); }
            catch (Exception ex) {
                startup.Enabled = false;
                activity.Text = "Windows startup setting unavailable: " + ex.Message;
                Diagnostics.Write(activity.Text);
            }
            startup.Click += (s, e) => {
                try {
                    WindowsStartup.SetEnabled(!startup.Checked);
                    startup.Checked = WindowsStartup.IsEnabled();
                    activity.Text = startup.Checked ? "FlightDeck will start when you sign in to Windows." : "FlightDeck startup is off.";
                } catch (Exception ex) {
                    activity.Text = "Could not change Windows startup: " + ex.Message;
                    Diagnostics.Write(activity.Text);
                    MessageBox.Show(this, activity.Text, "Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            var hint = new Label { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(10), Text = "Advanced: select a row to control a device. Product inclusion applies to every matching unit and USB port." };
            Controls.Add(list); Controls.Add(hint); Controls.Add(activity); Controls.Add(buttons); Controls.Add(summary);
            on.Click += async (s, e) => await Change(true, null); off.Click += async (s, e) => await Change(false, null);
            enable.Click += async (s, e) => { var d = Selected(); if (d != null) await Change(true, d.Id); }; disable.Click += async (s, e) => { var d = Selected(); if (d != null) await Change(false, d.Id); };
            manage.Click += (s, e) => ToggleManagement(); list.SelectedIndexChanged += (s, e) => UpdateButtons();
            var menu = new ContextMenuStrip(); menu.Items.Add(menuOn); menu.Items.Add(menuOff); menu.Items.Add(new ToolStripSeparator()); menu.Items.Add("Advanced device controls…", null, (s, e) => Reveal()); menu.Items.Add("Logs and diagnostics…", null, (s,e) => ShowLogs()); menu.Items.Add("Exit (leave devices as they are)", null, (s, e) => { if (!busy && !refreshing) { quitting = true; Close(); } });
            menuOn.Click += async (s, e) => await Change(true, null); menuOff.Click += async (s, e) => await Change(false, null);
            tray.ContextMenuStrip = menu; tray.Text = "FlightDeck — discovering devices"; tray.DoubleClick += (s, e) => Reveal(); SetBadge(0, true, false); tray.Visible = true;
            timer.Tick += async (s, e) => await RefreshDevices(); Shown += async (s, e) => { await RefreshDevices(); timer.Start(); };
            FormClosing += (s, e) => { if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        }
        private void ShowLogs() { if (logViewer == null || logViewer.IsDisposed) logViewer = new LogViewer(() => !busy); logViewer.Show(); logViewer.Activate(); }
        private void Reveal() { Show(); WindowState = FormWindowState.Normal; Activate(); }
        private Device Selected() { return list.SelectedItems.Count == 0 ? null : (Device)list.SelectedItems[0].Tag; }
        private async Task RefreshDevices()
        {
            if (busy || refreshing) return; refreshing = true;
            try {
                devices = await Task.Run(() => Native.Scan()); scanFailed = false;
                string inventory = string.Join("\r\n", devices.Select(Diagnostics.Describe));
                if (inventory != lastInventory) { Diagnostics.Write("DISCOVERY changed:\r\n" + inventory); lastInventory = inventory; }
                Render();
            }
            catch (Exception ex) { scanFailed = true; Diagnostics.Write("DISCOVERY failed: " + ex.Message); activity.Text = "Discovery failed: " + ex.Message; summary.Text = "Device state unavailable"; SetBadge(0, true, false); }
            finally { refreshing = false; UpdateButtons(); }
        }
        private void Render()
        {
            string selected = Selected() == null ? null : Selected().Id; list.BeginUpdate(); list.Items.Clear();
            foreach (var d in devices) { var item = new ListViewItem(new[] { d.Name, Policy.State(d), settings.Products.Contains(d.Product) ? "Yes" : "No", d.Product, d.Id }) { Tag = d }; list.Items.Add(item); if (d.Id == selected) item.Selected = true; }
            list.EndUpdate();
            var managed = devices.Where(d => d.Present && settings.Products.Contains(d.Product)).ToList(); int count = managed.Count(d => d.Problem == 0); bool error = managed.Any(d => !Policy.Safe(d));
            string mode = managed.Count == 0 ? "No managed devices connected" : error ? "Device needs attention" : count == managed.Count ? "Flight Sim mode ON" : count == 0 ? "Flight Sim mode OFF" : "Mixed device states";
            summary.Text = mode + "  ·  " + count + " / " + managed.Count + " enabled";
            tray.Text = ("FlightDeck: " + count + "/" + managed.Count + " enabled" + (error ? " — needs attention" : "")); SetBadge(count, error, count > 0 && count < managed.Count); UpdateButtons();
        }
        private void SetBadge(int count, bool error, bool mixed)
        {
            string label = scanFailed ? "?" : count > 99 ? "99+" : count.ToString();
            Color accent = error ? Color.FromArgb(181,48,61) : mixed ? Color.FromArgb(151,94,0) : count > 0 ? Color.FromArgb(0,114,93) : Color.FromArgb(77,91,111);
            string key = label + ":" + accent.ToArgb() + ":" + SystemInformation.SmallIconSize;
            if (key == badgeKey) return;
            Icon next = IconArtwork.Create(label, accent);
            tray.Icon = next;
            if (badge != null) badge.Dispose();
            badge = next; badgeKey = key;
        }
        private void UpdateButtons()
        {
            bool ready = !busy && !refreshing && !scanFailed;
            var connected = devices.Where(d => d.Present && settings.Products.Contains(d.Product)).ToList(); bool bulk = ready && connected.Count > 0 && connected.All(Policy.Safe);
            on.Enabled = menuOn.Enabled = bulk && connected.Any(d => d.Problem == 22); off.Enabled = menuOff.Enabled = bulk && connected.Any(d => d.Problem == 0);
            var selected = Selected(); bool single = ready && selected != null && settings.Products.Contains(selected.Product) && Policy.Safe(selected);
            enable.Enabled = single && selected.Problem == 22; disable.Enabled = single && selected.Problem == 0; manage.Enabled = ready && selected != null;
        }
        private void ToggleManagement()
        {
            var d = Selected(); if (d == null || busy) return; bool included = settings.Products.Contains(d.Product);
            if (!included && MessageBox.Show(this, "Include every device with product ID " + d.Product + " in Flight Sim mode? Only include flight simulator peripherals.", "Manage product", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (included) settings.Products.Remove(d.Product); else settings.Products.Add(d.Product);
            try { settings.Save(); activity.Text = (included ? "Excluded " : "Included ") + d.Product + ". Device power state was not changed."; }
            catch (Exception ex) { if (included) settings.Products.Add(d.Product); else settings.Products.Remove(d.Product); activity.Text = "Could not save product selection: " + ex.Message; }
            Render();
        }
        private static Process[] SimAppProProcesses()
        {
            return new[] { "SimAppPro", "SimAppPro2" }.SelectMany(Process.GetProcessesByName).ToArray();
        }

        private static bool SimAppProIsRunning()
        {
            var processes = SimAppProProcesses();
            try { return processes.Length > 0; }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        private static string SimAppProExecutable()
        {
            var processes = SimAppProProcesses();
            try {
                foreach (var process in processes) {
                    try {
                        string path = process.MainModule.FileName;
                        if (File.Exists(path) && string.Equals(Path.GetFileNameWithoutExtension(path), process.ProcessName, StringComparison.OrdinalIgnoreCase))
                            return path;
                    } catch (InvalidOperationException) { }
                      catch (Win32Exception) { }
                }
                return null;
            } finally { foreach (var process in processes) process.Dispose(); }
        }

        private static bool TryQuitSimAppPro()
        {
            var processes = SimAppProProcesses();
            try {
                foreach (var process in processes) {
                    try { process.CloseMainWindow(); }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            } finally { foreach (var process in processes) process.Dispose(); }

            var wait = Stopwatch.StartNew();
            while (SimAppProIsRunning() && wait.ElapsedMilliseconds < 8000) Thread.Sleep(200);
            return !SimAppProIsRunning();
        }

        private bool ConfirmSimAppProQuit()
        {
            using (var dialog = new Form {
                Text = "Quit SimAppPro", ClientSize = new Size(420, 145),
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterScreen, ShowInTaskbar = true,
                Font = Font, AutoScaleMode = AutoScaleMode.Dpi
            }) {
                var message = new Label { Left = 16, Top = 16, Width = 388, Height = 65,
                    Text = "To perform this action, you must quit SimAppPro.\r\n\r\nContinue will close SimAppPro and reopen it after the device change." };
                var proceed = new Button { Text = "Continue", DialogResult = DialogResult.OK, Left = 220, Top = 100, Width = 90, Height = 30 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 318, Top = 100, Width = 86, Height = 30, TabIndex = 0 };
                proceed.TabIndex = 1;
                dialog.Controls.AddRange(new Control[] { message, cancel, proceed });
                dialog.AcceptButton = proceed;
                dialog.CancelButton = cancel;
                dialog.ActiveControl = cancel;
                return dialog.ShowDialog() == DialogResult.OK;
            }
        }

        private async Task Change(bool enableDevices, string id)
        {
            if (busy || refreshing || scanFailed) return;
            busy = true;
            UpdateButtons();
            string reopenPath = null;
            try {
                if (SimAppProIsRunning()) {
                    if (!ConfirmSimAppProQuit()) return;
                    string executable = SimAppProExecutable();
                    if (executable == null) {
                        activity.Text = "Could not locate SimAppPro to reopen it. Quit it manually and try again.";
                        MessageBox.Show(activity.Text, "Device change cancelled", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    activity.Text = "Closing SimAppPro…";
                    if (!await Task.Run(() => TryQuitSimAppPro())) {
                        activity.Text = "SimAppPro is still running. Quit it from its tray menu and try again.";
                        MessageBox.Show(activity.Text, "Device change cancelled", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    reopenPath = executable;
                }
                activity.Text = enableDevices ? "Enabling peripherals…" : "Disabling peripherals…";
                var products = new HashSet<string>(settings.Products, StringComparer.OrdinalIgnoreCase);
                activity.Text = await Task.Run(() => Operations.Apply(enableDevices, id, products));
            }
            catch (Exception ex) { activity.Text = "Operation stopped: " + ex.Message; Operations.Log(activity.Text); }
            finally {
                if (reopenPath != null) {
                    try {
                        if (!SimAppProIsRunning()) {
                            // Ask the desktop shell to launch the app at its normal privilege level.
                            using (Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                                "\"" + reopenPath + "\"") { UseShellExecute = false })) { }
                            Diagnostics.Write("Requested SimAppPro reopen after device operation.");
                        }
                    } catch (Exception ex) {
                        activity.AppendText(Environment.NewLine + "Could not reopen SimAppPro: " + ex.Message);
                        Diagnostics.Write("SimAppPro reopen failed: " + ex.Message);
                    }
                }
                busy = false;
                UpdateButtons();
            }
            await RefreshDevices();
            tray.ShowBalloonTip(5000, "FlightDeck", activity.Text, ToolTipIcon.Info);
        }
        protected override void Dispose(bool disposing) { if (disposing) { if (logViewer != null) logViewer.Dispose(); timer.Dispose(); tray.Visible = false; tray.Dispose(); if (badge != null) badge.Dispose(); } base.Dispose(disposing); }
    }

    internal static class Program
    {
        [STAThread] private static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "Local\\FlightDeck.TrayUtility", out created)) {
                if (!created) { MessageBox.Show("FlightDeck is already running. Open it from the system tray.", "FlightDeck"); return; }
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                Diagnostics.Write("SESSION started version=" + typeof(Program).Assembly.GetName().Version + " Windows=" + Environment.OSVersion.Version);
                try { using (var window = new Dashboard(new Settings())) Application.Run(window); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "FlightDeck could not start", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }
    }
}
