using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace FlightDeck
{
    // Diagnostic collection is best-effort and must never change device state or hide an operation's result.
    internal sealed class EvidenceCapture
    {
        [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
        internal static string Root { get { return Path.Combine(Settings.DirectoryPath, "diagnostics"); } }
        private readonly DateTime started = DateTime.UtcNow;
        private readonly string directory;
        private readonly Action<string> log;
        private bool full;
        private int sequence;

        internal EvidenceCapture(string id, Action<string> activity)
        {
            log = activity;
            try {
                directory = Path.Combine(Root, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + id);
                Directory.CreateDirectory(directory);
                Note("CAPTURE started UTC=" + started.ToString("o") +
                    " build=" + typeof(Program).Assembly.ManifestModule.ModuleVersionId +
                    " version=" + typeof(Program).Assembly.GetName().Version +
                    " Windows=" + Environment.OSVersion.Version);
                Note("PRIVATE LOCAL EVIDENCE. May contain serials, computer/user names and process names. Nothing is uploaded. Process lists do not prove which process held a device.");
                Context("before");
                log("Evidence folder: " + directory);
            } catch (Exception ex) { Diagnostics.Write("Evidence initialization unavailable: " + ex.Message); }
        }
        internal void Note(string message)
        {
            try {
                if (directory != null) File.AppendAllText(Path.Combine(directory, "report.log"), DateTimeOffset.Now.ToString("o") + " " + message + Environment.NewLine, Encoding.UTF8);
            } catch (Exception ex) { Diagnostics.Write("Evidence write unavailable: " + ex.Message); }
        }
        private void Attempt(string label, Action action)
        {
            try { action(); } catch (Exception ex) { Note(label + " unavailable: " + ex.GetType().Name + ": " + ex.Message); }
        }
        internal static bool NeedsFullCapture(string phase)
        {
            return phase == "restart" || phase == "failure" || phase == "unverified" ||
                phase == "command-error" || phase == "blocked" || phase == "manual";
        }
        internal void Capture(string phase, Device device)
        {
            full |= NeedsFullCapture(phase);
            Note("PHASE " + phase + " " + Diagnostics.Describe(device));
            if (directory == null || device == null || Policy.Product(device.Id) == null) return;
            if (phase != "before" && phase != "after" && phase != "manual") return;
            string prefix = (++sequence).ToString("D2") + "-" + phase;
            Attempt(prefix, () => {
                File.WriteAllText(Path.Combine(directory, prefix + "-device.log"),
                    QueryDevice(device.Id, false), Encoding.UTF8);
                File.WriteAllText(Path.Combine(directory, prefix + "-tree.log"),
                    QueryDevice(device.Id, true), Encoding.UTF8);
            });
        }
        internal static string DeviceQueryArguments(string id, bool tree)
        {
            if (Policy.Product(id) == null) throw new ArgumentException("Expected a physical USB parent instance.");
            return tree ? "/enum-devicetree \"" + id + "\" /services /stack /drivers /interfaces" :
                "/enum-devices /instanceid \"" + id + "\" /relations /services /stack /drivers /properties /interfaces";
        }
        private static string QueryDevice(string id, bool tree)
        {
            string args = DeviceQueryArguments(id, tree);
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), args) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var process = Process.Start(start)) {
                var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(5000)) { process.Kill(); process.WaitForExit(); return "Read-only diagnostic command timed out: " + args; }
                System.Threading.Tasks.Task.WaitAll(output, error);
                return "UTC=" + DateTime.UtcNow.ToString("o") + "\r\npnputil.exe " + args +
                    "\r\nexit=" + process.ExitCode + "\r\n" + output.Result + "\r\nstderr:\r\n" + error.Result;
            }
        }
        private void Context(string phase)
        {
            if (directory == null) return;
            Attempt("boot context", () => Note(phase + " uptimeMs=" + GetTickCount64() +
                " approximateBootUtc=" + DateTime.UtcNow.AddMilliseconds(-(double)GetTickCount64()).ToString("o")));
            Attempt("process list", () => {
                var lines = new List<string> { "UTC=" + DateTime.UtcNow.ToString("o"), "PID\tName (no arguments, titles or executable paths collected)" };
                foreach (var process in Process.GetProcesses()) {
                    using (process) { try { lines.Add(process.Id + "\t" + process.ProcessName); } catch (Exception) { } }
                }
                File.WriteAllLines(Path.Combine(directory, phase + "-processes.log"), lines.OrderBy(s => s), Encoding.UTF8);
            });
            Attempt("reboot indicators", () => {
                foreach (string path in new[] {
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired" })
                    using (var key = Registry.LocalMachine.OpenSubKey(path)) Note(phase + " registry indicator " + path + " present=" + (key != null));
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager")) {
                    var pending = key == null ? null : key.GetValue("PendingFileRenameOperations") as string[];
                    Note(phase + " PendingFileRenameOperations entries=" + (pending == null ? 0 : pending.Length) +
                        " (global indicator, not proof that a controller caused it)");
                }
            });
            foreach (string file in new[] { "setupapi.dev.log", "setupapi.app.log" })
                Attempt("setup log metadata", () => {
                    string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "inf", file);
                    var info = new FileInfo(path);
                    Note(phase + " " + file + " exists=" + info.Exists +
                        (info.Exists ? " bytes=" + info.Length + " lastWriteUtc=" + info.LastWriteTimeUtc.ToString("o") : ""));
                });
        }
        internal void Finish(bool forceFull = false)
        {
            full |= forceFull;
            if (directory == null) return;
            Context("after");
            if (full) {
                // Allow asynchronously written Windows events a short grace period before collecting.
                Thread.Sleep(1500);
                foreach (string file in new[] { "setupapi.dev.log", "setupapi.app.log" })
                    Attempt(file, () => {
                        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "inf", file);
                        File.WriteAllText(Path.Combine(directory, file), Diagnostics.ReadTail(path, 8 * 1024 * 1024), Encoding.UTF8);
                    });
                foreach (string channel in new[] { "System", "Microsoft-Windows-Kernel-PnP/Configuration",
                    "Microsoft-Windows-DeviceSetupManager/Admin", "Microsoft-Windows-DeviceSetupManager/Operational",
                    "Microsoft-Windows-DriverFrameworks-UserMode/Operational", "Microsoft-Windows-UserPnp/DeviceInstall" })
                    Attempt(channel, () => SaveEvents(channel, forceFull ? started.AddHours(-12) : started.AddMinutes(-2)));
                Attempt("activity log", () => File.WriteAllText(Path.Combine(directory, "activity-tail.log"), Diagnostics.ReadTail(Diagnostics.LogPath, 1024 * 1024), Encoding.UTF8));
            }
            Note("CAPTURE complete UTC=" + DateTime.UtcNow.ToString("o") + " extended=" + full +
                ". Missing/disabled event channels and diagnostic timeouts are recorded; they do not establish absence of a fault.");
            log("Evidence saved: " + directory + " extended=" + full);
        }
        private void SaveEvents(string channel, DateTime since)
        {
            Attempt("channel configuration " + channel, () => {
                using (var config = new EventLogConfiguration(channel))
                    Note("CHANNEL " + channel + " enabled=" + config.IsEnabled + " maximumBytes=" + config.MaximumSizeInBytes);
            });
            string time = since.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string providers = "Provider[@Name='Microsoft-Windows-Kernel-PnP'] or Provider[@Name='Microsoft-Windows-UserPnp'] or Provider[@Name='Microsoft-Windows-DriverFrameworks-UserMode'] or Provider[@Name='Microsoft-Windows-DeviceSetupManager'] or Provider[@Name='Service Control Manager']";
            string query = channel == "System" ?
                "*[System[(" + providers + ") and TimeCreated[@SystemTime >= '" + time + "']]]" :
                "*[System[TimeCreated[@SystemTime >= '" + time + "']]]";
            string filename = channel.Replace('/', '-') + ".xml";
            int count = 0; bool capped = false;
            using (var writer = new StreamWriter(Path.Combine(directory, filename), false, Encoding.UTF8)) {
                writer.WriteLine("<Events>");
                try {
                    using (var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, query) { ReverseDirection = true })) {
                        while (count < 1000) {
                            using (var entry = reader.ReadEvent(TimeSpan.FromSeconds(3))) {
                                if (entry == null) break;
                                writer.WriteLine(entry.ToXml()); count++;
                                // Preserve XML even when localized message resources are missing.
                                try {
                                    string description = entry.FormatDescription();
                                    if (!string.IsNullOrEmpty(description)) Note("EVENT " + channel + " record=" + entry.RecordId +
                                        " time=" + entry.TimeCreated + " id=" + entry.Id + "\r\n" + description);
                                } catch (Exception ex) { Note("Event message unavailable; raw XML retained: " + ex.Message); }
                            }
                        }
                        capped = count == 1000;
                    }
                } finally { writer.WriteLine("</Events>"); }
            }
            Note("EVENTS channel=" + channel + " sinceUtc=" + time + " records=" + count + " limitReached=" + capped +
                " (provider-wide context; not every event relates to the selected device)");
        }
    }
}
