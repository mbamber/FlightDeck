using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

namespace FlightDeck
{
    internal static class WindowsStartup
    {
        private const int InteractiveToken = 3;
        private const int CreateOrUpdate = 6;
        private const int LogonTrigger = 9;
        private const int HighestRunLevel = 1;
        private const int FileNotFound = unchecked((int)0x80070002);

        private static string UserSid()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return identity.User.Value;
        }

        private static dynamic Connect()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            return service;
        }

        internal static bool IsEnabled()
        {
            dynamic service = Connect();
            dynamic folder = service.GetFolder(@"\");
            try {
                dynamic task = folder.GetTask("FlightDeck-" + UserSid());
                return task.Enabled;
            } catch (FileNotFoundException) { return false; }
            catch (COMException ex) {
                if (ex.ErrorCode == FileNotFound) return false;
                throw;
            }
        }

        internal static void SetEnabled(bool enabled)
        {
            string sid = UserSid();
            string name = "FlightDeck-" + sid;
            dynamic service = Connect();
            dynamic folder = service.GetFolder(@"\");
            if (!enabled) {
                try { folder.DeleteTask(name, 0); }
                catch (FileNotFoundException) { }
                catch (COMException ex) { if (ex.ErrorCode != FileNotFound) throw; }
                return;
            }

            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Description = "Start FlightDeck when this Windows account signs in.";
            task.Principal.UserId = sid;
            task.Principal.LogonType = InteractiveToken;
            task.Principal.RunLevel = HighestRunLevel;
            task.Settings.ExecutionTimeLimit = "PT0S";
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            dynamic trigger = task.Triggers.Create(LogonTrigger);
            trigger.UserId = sid;
            dynamic action = task.Actions.Create(0);
            action.Path = Application.ExecutablePath;
            action.WorkingDirectory = Path.GetDirectoryName(Application.ExecutablePath);
            folder.RegisterTaskDefinition(name, task, CreateOrUpdate, sid, null, InteractiveToken, null);
        }
    }
}
