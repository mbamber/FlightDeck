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
            Console.WriteLine(assertions + " safety assertions passed.");
            foreach (string label in new[] { "0", "4", "10", "99+", "?" }) {
                using (var icon = IconArtwork.Create(label, Color.Teal)) {
                    if (icon.Handle == IntPtr.Zero) throw new Exception("Invalid tray icon: " + label);
                }
            }
            Console.WriteLine("Five tray count variants decoded successfully.");
            if (args.Contains("--discover")) foreach (var device in Native.Scan()) Console.WriteLine(device.Product + " | " + device.Name + " | " + Policy.State(device) + " | " + device.Id);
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
