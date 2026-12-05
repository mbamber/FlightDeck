using System;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace FlightDeck
{
    internal static class Tests
    {
        private static int assertions;
        private static void Check(bool condition, string message) { assertions++; if (!condition) throw new Exception(message); }
        [STAThread] public static void Main(string[] args)
        {
            if (args.Contains("--startup-status")) { Console.WriteLine("FlightDeck startup enabled: " + WindowsStartup.IsEnabled()); return; }
            Check(Policy.Product(@"USB\VID_044F&PID_0407\SAMPLE-SERIAL") == "044F:0407", "Known physical parent");
            Check(Policy.Product(@"usb\vid_4098&pid_bc1d\new-port") == "4098:BC1D", "Case and port independent");
            foreach (var id in new[] { @"HID\VID_044F&PID_0407\1", @"USB\VID_044F&PID_0407&MI_00\1", @"USB\VID_1234&PID_0407\1", @"USB\VID_044F&PID_0407\", "USB\\VID_044F&PID_0407\\bad\"argument", @"USB\VID_044F&PID_0407\one\two" }) Check(Policy.Product(id) == null, "Unsafe identifier accepted: " + id);
            Check(!Policy.Known.ContainsKey(Policy.Product(@"USB\VID_044F&PID_BEEF\1")), "Unknown product must not be automatically managed");
            var d = new Device { Present = true, Problem = 22 }; Check(Policy.Safe(d) && Policy.State(d) == "Disabled", "Disabled is a valid state");
            d.Problem = 14; Check(!Policy.Safe(d) && Policy.State(d) == "Restart required", "Restart blocked");
            d.Problem = 10; Check(!Policy.Safe(d), "Unexpected problem blocked");
            d.Problem = 0; Check(Policy.Safe(d) && Policy.State(d) == "Enabled", "Enabled state");
            d.Present = false; Check(!Policy.Safe(d) && Policy.State(d) == "Disconnected", "Disconnected blocked");
            CheckOperations();
            CheckDiagnostics();
            CheckEvidence();
            Console.WriteLine(assertions + " safety assertions passed.");
            foreach (string label in new[] { "0", "4", "10", "99+", "?" }) {
                using (var icon = IconArtwork.Create(label, Color.Teal)) {
                    if (icon.Handle == IntPtr.Zero) throw new Exception("Invalid tray icon: " + label);
                }
            }
            Console.WriteLine("Five tray count variants decoded successfully.");
            if (args.Contains("--capture-evidence")) { Diagnostics.CaptureSnapshot(); Console.WriteLine("Read-only evidence captured under the local FlightDeck diagnostics folder."); }
            if (args.Contains("--discover")) foreach (var device in Native.Scan()) Console.WriteLine(device.Product + " | " + device.Name + " | " + Policy.State(device) + " | " + device.Id);
            if (args.Contains("--logs-ui-smoke")) {
                string directory = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "log-preview-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(directory);
                System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "activity.log"),
                    "2026-01-01T12:00:00+00:00 OP example BEGIN action=disable\r\n" +
                    "BEFORE Test peripheral product=044F:0405 id=USB\\VID_044F&PID_0405\\SYNTHETIC-ID present=True problem=0\r\n" +
                    "COMMAND pnputil.exe /disable-device\r\nRESULT exit=3010\r\n" +
                    "Windows requested a restart. Further toggles blocked in this app session.\r\n");
                try {
                    Application.EnableVisualStyles();
                    using (var form = new LogViewer(() => true, directory)) {
                        form.Show();
                        var until = DateTime.UtcNow.AddSeconds(3);
                        while (DateTime.UtcNow < until) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                        using (var bitmap = new Bitmap(form.Width, form.Height)) {
                            form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                            bitmap.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs-preview.png"));
                        }
                    }
                } finally { System.IO.Directory.Delete(directory, true); }
                Console.WriteLine("Log viewer rendered with synthetic data; no real logs read or devices changed.");
            }
            if (args.Contains("--ui-smoke")) {
                Application.EnableVisualStyles();
                using (var form = new Dashboard(new Settings())) {
                    form.Show();
                    var until = DateTime.UtcNow.AddSeconds(5);
                    while (DateTime.UtcNow < until) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                    using (var bitmap = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bitmap, form.ClientRectangle); bitmap.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ui-preview.png")); }
                    form.Hide();
                }
                Console.WriteLine("Dashboard opened, refreshed and rendered successfully; no device mutations.");
            }
        }
        private static void CheckDiagnostics()
        {
            string sample = "USB\\VID_044F&PID_0405\\PRIVATE-INSTANCE and HID\\VID_4098&PID_BB36&MI_00\\OTHER-INSTANCE\r\nC:\\Users\\example-person\\logs";
            string redacted = Diagnostics.Redact(sample);
            Check(!redacted.Contains("PRIVATE-INSTANCE") && !redacted.Contains("OTHER-INSTANCE") && !redacted.Contains("example-person"), "Redaction masks instance suffixes and profile names");
            Check(redacted.Contains("VID_044F&PID_0405") && redacted.Contains("[instance]"), "Redaction preserves useful product identification");
            string sections = ">>>  [Other]\r\nVID_1234&PID_5678\r\n>>>  [Relevant]\r\nVID_044F&PID_0405\r\n";
            string filtered = Diagnostics.RecentSetupSections(sections);
            Check(filtered.Contains("[Relevant]") && !filtered.Contains("[Other]"), "Windows log filtering excludes unrelated sections");
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FlightDeck-test-" + Guid.NewGuid().ToString("N") + ".log");
            try {
                Check(Diagnostics.ReadTail(path, 20).Contains("No log entries"), "Missing log is handled");
                System.IO.File.WriteAllText(path, "first line\r\nsecond line\r\nlast line\r\n");
                string tail = Diagnostics.ReadTail(path, 22);
                Check(tail.Contains("last line") && !tail.Contains("first line"), "Log reads are bounded to the tail");
            } finally { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
            var d = new Device { Id = @"USB\VID_044F&PID_0405\TEST", Product = "044F:0405", Name = "Test peripheral", Present = true };
            var devices = new List<Device> { d }; var log = new List<string>(); int calls = 0;
            var products = new HashSet<string>(Policy.Known.Keys);
            Operations.Apply(false, null, products, () => devices, (device,enabled) => { calls++; return 3010; }, () => {}, log.Add, id => d.RestartReported = true);
            Check(d.RestartReported && !Policy.Safe(d) && Policy.State(d).Contains("Restart reported"), "Restart result is retained even when problem code stays zero");
            Check(log.Any(line => line.StartsWith("BEFORE")) && log.Any(line => line.StartsWith("AFTER")) && log.Any(line => line.Contains("exit=3010")), "Restart failure logs before and after state and exit code");
            Operations.Apply(false, null, products, () => devices, (device,enabled) => { calls++; return 0; }, () => {}, log.Add);
            Check(calls == 1, "Restart latch prevents another command");
            d.RestartReported = false;
            string result = Operations.Apply(false, null, products, () => devices, (device,enabled) => { device.Problem = 14; return 0; }, () => {}, log.Add, id => d.RestartReported = true);
            Check(result.Contains("problem 14") && d.RestartReported, "Problem 14 after a successful command is reported and latched");
            d.Problem = 0; d.RestartReported = false; int scans = 0; bool failedScan = false;
            try {
                Operations.Apply(false, null, products, () => { if (++scans == 3) throw new InvalidOperationException("Synthetic scan failure"); return devices; },
                    (device,enabled) => 3010, () => {}, log.Add, id => d.RestartReported = true);
            } catch (InvalidOperationException) { failedScan = true; }
            Check(failedScan && d.RestartReported, "Restart latch survives post-command discovery failure");
        }
        private static void CheckEvidence()
        {
            foreach (string phase in new[] { "restart", "failure", "unverified", "command-error", "blocked", "manual" })
                Check(EvidenceCapture.NeedsFullCapture(phase), "Extended evidence trigger: " + phase);
            Check(!EvidenceCapture.NeedsFullCapture("before") && !EvidenceCapture.NeedsFullCapture("after"), "Successful operations use lightweight captures");
            string parent = @"USB\VID_044F&PID_0405\FAKE";
            Check(EvidenceCapture.DeviceQueryArguments(parent, false).StartsWith("/enum-devices ") &&
                  EvidenceCapture.DeviceQueryArguments(parent, true).StartsWith("/enum-devicetree "), "Diagnostic commands only enumerate devices");
            bool rejected = false;
            try { EvidenceCapture.DeviceQueryArguments(@"HID\VID_044F&PID_0405\FAKE", false); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "Diagnostic query rejects non-parent targets");
            var d = new Device { Id = parent, Product = "044F:0405", Name = "Fixture", Present = true };
            var devices = new List<Device> { d }; var products = new HashSet<string>(Policy.Known.Keys); var phases = new List<string>();
            Operations.Apply(false, null, products, () => devices, (device,enabled) => 3010, () => {}, null, null, (phase,device) => phases.Add(phase));
            Check(phases.Contains("before") && phases.Contains("after") && phases.Contains("restart"), "Restart automatically captures before/after and extended context");
            phases.Clear();
            Operations.Apply(false, null, products, () => devices, (device,enabled) => 50, () => {}, null, null, (phase,device) => phases.Add(phase));
            Check(phases.Contains("failure"), "Nonzero command failure requests extended evidence");
            phases.Clear();
            try { Operations.Apply(false, null, products, () => devices, (device,enabled) => { throw new TimeoutException(); }, () => {}, null, null, (phase,device) => phases.Add(phase)); } catch (TimeoutException) { }
            Check(phases.Contains("command-error"), "Timeouts request extended evidence");
            int calls = 0;
            string result = Operations.Apply(false, null, products, () => devices, (device,enabled) => { calls++; device.Problem = 22; return 0; }, () => {}, null, null,
                (phase,device) => { throw new System.IO.IOException("Synthetic diagnostic failure"); });
            Check(calls == 1 && result.Contains("disabled"), "Diagnostic failure does not hide or prevent the requested operation");
            d.Problem = 0; calls = 0;
            Operations.Apply(false, null, products, () => devices, (device,enabled) => { calls++; return 0; }, () => {}, null, null,
                (phase,device) => { if (phase == "before") d.Present = false; });
            Check(calls == 0, "Device state is revalidated after potentially slow diagnostic queries");
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FlightDeck-unicode-" + Guid.NewGuid().ToString("N") + ".log");
            try {
                System.IO.File.WriteAllText(path, "first line\r\nsecond line\r\nlast Unicode line\r\n", System.Text.Encoding.Unicode);
                Check(Diagnostics.ReadTail(path, 48).Contains("last Unicode line"), "UTF-16 log tails retain their encoding");
            } finally { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
        }
        private static void CheckOperations()
        {
            var a = new Device { Id = @"USB\VID_044F&PID_0405\1", Product = "044F:0405", Name = "A", Present = true, Problem = 0 };
            var b = new Device { Id = @"USB\VID_4098&PID_BB36\2", Product = "4098:BB36", Name = "B", Present = true, Problem = 22 };
            var unrelated = new Device { Id = @"USB\VID_044F&PID_9999\3", Product = "044F:9999", Name = "Other", Present = true, Problem = 0 };
            var devices = new List<Device> { a, b, unrelated }; var products = new HashSet<string>(Policy.Known.Keys); int calls = 0;
            Func<Device, bool, int> success = (device, enabled) => { calls++; device.Problem = enabled ? 0u : 22u; return 0; };
            Operations.Apply(false, null, products, () => devices, success, () => {});
            Check(calls == 1 && a.Problem == 22 && unrelated.Problem == 0, "Bulk skips disabled and unapproved products");
            calls = 0; Operations.Apply(true, b.Id, products, () => devices, success, () => {});
            Check(calls == 1 && a.Problem == 22 && b.Problem == 0, "Individual selection isolation");
            calls = 0; a.Problem = 14; Operations.Apply(false, null, products, () => devices, success, () => {});
            Check(calls == 0 && b.Problem == 0, "Preflight blocks whole bulk action on restart");
            a.Problem = 0; calls = 0;
            string failed = Operations.Apply(false, null, products, () => devices, (device, enabled) => { calls++; return 5; }, () => {});
            Check(calls == 1 && failed.Contains("exit 5") && b.Problem == 0, "Failure stops remaining operations");
            calls = 0;
            string restart = Operations.Apply(false, null, products, () => devices, (device, enabled) => { calls++; return 3010; }, () => {});
            Check(calls == 1 && restart.Contains("restart required"), "Reboot result is not success");
            calls = 0;
            string unverified = Operations.Apply(false, null, products, () => devices, (device, enabled) => { calls++; return 0; }, () => {});
            Check(calls == 1 && unverified.Contains("could not be verified"), "Exit zero alone cannot claim success");
            int scans = 0; calls = 0;
            Operations.Apply(false, null, products, () => { scans++; return scans == 1 ? devices : new List<Device>(); }, success, () => {});
            Check(calls == 0, "Disconnect before command is safe");
            a.Present = false; b.Present = false; calls = 0;
            Operations.Apply(true, null, products, () => devices, success, () => {});
            Check(calls == 0, "Disconnected historical instances untouched");
        }
    }
}
