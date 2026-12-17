using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DshTrayMeter
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            string statePath = null;
            int parentPid = 0;
            bool showOnly = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--state" && i + 1 < args.Length)
                {
                    statePath = args[++i];
                }
                else if (args[i] == "--parent-pid" && i + 1 < args.Length)
                {
                    int.TryParse(args[++i], out parentPid);
                }
                else if (args[i] == "--show")
                {
                    showOnly = true;
                }
            }
            if (string.IsNullOrEmpty(statePath)) return;
            TrayContext.WriteLog(statePath, "launch args=" + string.Join("|", args));

            string mutexName = "Local\\DshTrayMeter_" + ((uint)statePath.ToLowerInvariant().GetHashCode()).ToString("x8");
            if (showOnly)
            {
                // Desktop / Start-menu shortcut mode: never start a second tray icon.
                // Signal the already-running helper to reveal the strip and details.
                bool ownsMutex = false;
                using (Mutex probe = new Mutex(true, mutexName, out ownsMutex))
                {
                    if (!ownsMutex)
                    {
                        try { ownsMutex = probe.WaitOne(0, false); }
                        catch (AbandonedMutexException) { ownsMutex = true; }
                    }
                    if (ownsMutex)
                    {
                        try { probe.ReleaseMutex(); } catch { }
                        MessageBox.Show(
                            "余额看板当前没有运行。\n\n请先打开 DeepSeek Harness，并在左侧「插件」中确认「任务栏余额与消耗」已启用，然后再双击这个快捷方式。",
                            "DSH 余额与消耗",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                        return;
                    }
                }
                try
                {
                    string dir = Path.GetDirectoryName(statePath);
                    File.WriteAllText(Path.Combine(dir, "show.request"), DateTime.UtcNow.Ticks.ToString());
                }
                catch (Exception ex)
                {
                    TrayContext.WriteLog(statePath, "show request failed: " + ex.Message);
                }
                return;
            }

            bool created = false;
            using (Mutex mutex = new Mutex(true, mutexName, out created))
            {
                if (!created)
                {
                    for (int attempt = 0; attempt < 40 && !created; attempt++)
                    {
                        Thread.Sleep(100);
                        try { created = mutex.WaitOne(0, false); }
                        catch (AbandonedMutexException) { created = true; }
                    }
                }
                if (!created)
                {
                    TrayContext.WriteLog(statePath, "another tray helper already owns this state path; exiting");
                    return;
                }
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    TrayContext.WriteLog(statePath, "message loop starting");
                    Application.Run(new TrayContext(statePath, parentPid));
                    TrayContext.WriteLog(statePath, "message loop ended");
                }
                catch (Exception ex)
                {
                    TrayContext.WriteLog(statePath, "fatal: " + ex);
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }
    }
}
