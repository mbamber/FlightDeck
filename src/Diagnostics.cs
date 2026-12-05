using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FlightDeck
{
    internal static class RestartTracker
    {
        private static readonly HashSet<string> Pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static void Mark(string id) { lock (Pending) Pending.Add(id); }
        internal static bool Contains(string id) { lock (Pending) return Pending.Contains(id); }
    }

    internal static class Diagnostics
    {
        private static readonly object Gate = new object();
        internal static string LogPath { get { return Path.Combine(Settings.DirectoryPath, "activity.log"); } }
        internal static string LastWriteError { get; private set; }
        internal static void Write(string text)
        {
            lock (Gate) {
                try {
                    Directory.CreateDirectory(Settings.DirectoryPath);
                    if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 1024 * 1024)
                        File.Move(LogPath, LogPath + "." + DateTime.UtcNow.Ticks);
                    File.AppendAllText(LogPath, DateTimeOffset.Now.ToString("o") + " " + text + Environment.NewLine, Encoding.UTF8);
                    LastWriteError = null;
                } catch (IOException ex) { LastWriteError = ex.Message; }
                  catch (UnauthorizedAccessException ex) { LastWriteError = ex.Message; }
            }
        }
        internal static string Describe(Device d)
        {
            if (d == null) return "not present in current enumeration";
            return d.Name + " product=" + d.Product + " id=" + d.Id +
                " present=" + d.Present + " state=" + Policy.State(d) +
                " problem=" + d.Problem + " status=0x" + d.Status.ToString("X8") +
                " statusQuery=0x" + d.StatusResult.ToString("X8") +
                " sessionRestartReported=" + d.RestartReported +
                " service=" + d.Service + " driver=" + d.DriverVersion + " inf=" + d.DriverInf +
                " lowerFilters=" + d.LowerFilters + " upperFilters=" + d.UpperFilters;
        }
        internal static string Redact(string text)
        {
            text = Regex.Replace(text ?? "", @"(?i)((?:USB|HID)\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}[^\\\s]*\\)[^\s""'\]\)]+", "$1[instance]");
            return Regex.Replace(text, @"(?i)[A-Z]:\\Users\\[^\\\r\n""']+", "[user-profile]");
        }
        internal static string ReadTail(string path, int maxBytes)
        {
            if (!File.Exists(path)) return "No log entries yet. Device operations and diagnostic snapshots appear here.";
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                bool truncated = stream.Length > maxBytes;
                if (truncated) stream.Seek(-maxBytes, SeekOrigin.End);
                using (var reader = new StreamReader(stream, Encoding.UTF8, true)) {
                    if (truncated) reader.ReadLine();
                    return (truncated ? "[Showing the end of this file; open the log folder for the full file.]\r\n" : "") + reader.ReadToEnd();
                }
            }
        }
        internal static string RecentSetupSections(string text)
        {
            var sections = Regex.Split(text, @"(?m)(?=^>>>  \[)")
                .Where(s => Regex.IsMatch(s, @"(?i)VID_(044F|4098)&PID_[0-9A-F]{4}"))
                .Reverse().Take(4).Reverse().Select(s => s.Length > 12000 ? s.Substring(0, 12000) + "\r\n[Section truncated]\r\n" : s);
            string result = string.Join(Environment.NewLine, sections);
            return result.Length == 0 ? "No matching sections in the recent Windows device-install log. This does not rule out a device/driver problem." : result;
        }
        internal static void CaptureSnapshot()
        {
            string id = Guid.NewGuid().ToString("N").Substring(0, 8);
            Write("SNAPSHOT " + id + " version=" + typeof(Program).Assembly.GetName().Version +
                " Windows=" + Environment.OSVersion.Version + " (read-only; no devices changed)");
            foreach (var d in Native.Scan()) Write("SNAPSHOT " + id + " " + Describe(d));
            try {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "inf", "setupapi.dev.log");
                Write("SNAPSHOT " + id + " recent Windows device-install sections (historical; inspect section timestamps, not proof of the latest operation):\r\n" +
                    RecentSetupSections(ReadTail(path, 2 * 1024 * 1024)));
            } catch (Exception ex) { Write("SNAPSHOT " + id + " Windows log unavailable: " + ex.Message); }
            foreach (string channel in new[] { "System", "Microsoft-Windows-Kernel-PnP/Configuration" }) {
                try {
                    string query = channel == "System" ?
                        "*[System[Provider[@Name='Microsoft-Windows-Kernel-PnP'] and TimeCreated[timediff(@SystemTime) <= 1800000]]]" :
                        "*[System[TimeCreated[timediff(@SystemTime) <= 1800000]]]";
                    int matching = 0;
                    using (var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, query) { ReverseDirection = true })) {
                        for (int i = 0; i < 100; i++) {
                            using (var entry = reader.ReadEvent()) {
                                if (entry == null) break;
                                string message = entry.FormatDescription() ?? "";
                                if (!Regex.IsMatch(message, @"(?i)VID_(044F|4098)&PID_")) continue;
                                Write("SNAPSHOT " + id + " Windows event channel=" + channel + " time=" + entry.TimeCreated +
                                    " eventId=" + entry.Id + "\r\n" + message);
                                matching++;
                            }
                        }
                    }
                    if (matching == 0) Write("SNAPSHOT " + id + " no matching recent events in " + channel + " (last 30 minutes; at most 100 entries inspected)");
                } catch (Exception ex) { Write("SNAPSHOT " + id + " event channel unavailable: " + channel + ": " + ex.Message); }
            }
            Write("SNAPSHOT " + id + " complete");
        }
    }

    internal sealed class LogViewer : Form
    {
        private readonly ComboBox files = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        private readonly TextBox text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 10) };
        private readonly CheckBox redact = new CheckBox { Text = "Hide USB instance IDs and user paths", Checked = true, AutoSize = true };
        private readonly CheckBox follow = new CheckBox { Text = "Follow latest", Checked = true, AutoSize = true };
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 32, Padding = new Padding(6) };
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2000 };
        private readonly Button snapshot = new Button { Text = "Capture diagnostics", AutoSize = true };
        private readonly Func<bool> canCapture;
        private readonly string logDirectory;
        private bool loading, capturing;
        private string raw = "";
        internal LogViewer(Func<bool> canCaptureSnapshot, string directory = null)
        {
            canCapture = canCaptureSnapshot; logDirectory = directory ?? Settings.DirectoryPath;
            Text = "FlightDeck — Logs and diagnostics"; Size = new Size(1040, 680); MinimumSize = new Size(820, 480);
            Font = new Font("Segoe UI", 10); AutoScaleMode = AutoScaleMode.Dpi; StartPosition = FormStartPosition.CenterParent;
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 100, Padding = new Padding(8), AutoScroll = true };
            var refresh = new Button { Text = "Refresh", AutoSize = true };
            var folder = new Button { Text = "Open log folder", AutoSize = true };
            var copy = new Button { Text = "Copy redacted log", AutoSize = true };
            toolbar.Controls.AddRange(new Control[] { files, refresh, folder, snapshot, copy, redact, follow });
            var hint = new Label { Dock = DockStyle.Top, Height = 52, Padding = new Padding(8), Text = "Diagnostics capture device states and recent Windows install-log sections without changing devices. Copied logs mask USB instance IDs and user-profile paths; review other details before sharing." };
            Controls.Add(text); Controls.Add(status); Controls.Add(hint); Controls.Add(toolbar);
            refresh.Click += async (s,e) => await Reload();
            files.SelectedIndexChanged += async (s,e) => await Reload();
            redact.CheckedChanged += (s,e) => Display();
            folder.Click += (s,e) => {
                try { Directory.CreateDirectory(logDirectory); Process.Start(new ProcessStartInfo("explorer.exe", "\"" + logDirectory + "\"") { UseShellExecute = true }); }
                catch (Exception ex) { status.Text = "Cannot open folder: " + ex.Message; }
            };
            copy.Click += (s,e) => { try { Clipboard.SetText(Diagnostics.Redact(raw)); status.Text = "Copied with USB instance IDs and user paths hidden. Review other details before sharing."; } catch (Exception ex) { status.Text = "Copy failed: " + ex.Message; } };
            snapshot.Click += async (s,e) => {
                if (capturing || !canCapture()) { status.Text = "Wait for the current device operation to finish."; return; }
                capturing = true; snapshot.Enabled = false; status.Text = "Capturing read-only diagnostics…";
                try { await Task.Run(() => Diagnostics.CaptureSnapshot()); }
                catch (Exception ex) { Diagnostics.Write("SNAPSHOT failed: " + ex.Message); }
                finally { capturing = false; if (!IsDisposed) snapshot.Enabled = true; }
                if (!IsDisposed) { files.SelectedItem = "activity.log"; await Reload(); }
            };
            timer.Tick += async (s,e) => { if (follow.Checked) await Reload(); };
            Shown += async (s,e) => { await Reload(); timer.Start(); };
        }
        private async Task Reload()
        {
            if (loading || IsDisposed) return; loading = true;
            try {
                string selected = files.SelectedItem as string ?? "activity.log";
                string[] available = Directory.Exists(logDirectory) ?
                    Directory.GetFiles(logDirectory, "activity.log*").OrderByDescending(File.GetLastWriteTimeUtc).Select(Path.GetFileName).ToArray() : new[] { "activity.log" };
                if (!available.Contains("activity.log")) available = new[] { "activity.log" }.Concat(available).ToArray();
                if (!available.SequenceEqual(files.Items.Cast<string>())) { files.Items.Clear(); files.Items.AddRange(available); }
                files.SelectedItem = available.Contains(selected) ? selected : "activity.log";
                string path = Path.Combine(logDirectory, (string)files.SelectedItem);
                string next = await Task.Run(() => Diagnostics.ReadTail(path, 256 * 1024));
                if (IsDisposed) return;
                if (next != raw) { raw = next; Display(); }
                status.Text = Diagnostics.LastWriteError == null ? "Local logs only. Restart flags and exit codes describe Windows' response; they do not by themselves identify its cause." : "Logging failed: " + Diagnostics.LastWriteError;
            } catch (Exception ex) { if (!IsDisposed) status.Text = "Cannot read log: " + ex.Message; }
            finally { loading = false; }
        }
        private void Display()
        {
            text.Text = redact.Checked ? Diagnostics.Redact(raw) : raw;
            if (follow.Checked) { text.SelectionStart = text.TextLength; text.ScrollToCaret(); }
        }
        protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
    }
}
