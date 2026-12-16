using System;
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
            }
            if (string.IsNullOrEmpty(statePath)) return;
            TrayContext.WriteLog(statePath, "launch args=" + string.Join("|", args));

            string mutexName = "Local\\DshTrayMeter_" + ((uint)statePath.ToLowerInvariant().GetHashCode()).ToString("x8");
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
