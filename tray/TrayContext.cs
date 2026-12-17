using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshTrayMeter
{
    internal sealed class PeakView
    {
        public bool Known;
        public bool IsPeak;
        public string Label;
        public bool HasRemaining;
        public double RemainingMs;
        public string RemainingText;
    }

    internal sealed class TrayContext : ApplicationContext
    {
        private readonly string statePath;
        private readonly string stateDir;
        private readonly int parentPid;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private readonly string hiddenFlagPath;
        private readonly string positionPath;
        private readonly string showRequestPath;

        private NotifyIcon notify;
        private Icon ownedIcon;
        private ContextMenuStrip menu;
        private ToolStripMenuItem balanceItem;
        private ToolStripMenuItem todayItem;
        private ToolStripMenuItem periodItem;
        private ToolStripMenuItem sessionItem;
        private ToolStripMenuItem refreshItem;
        private ToolStripMenuItem usageItem;
        private ToolStripMenuItem stripItem;
        private System.Windows.Forms.Timer pollTimer;
        private DashboardForm dashboard;
        private StripForm strip;

        private Dictionary<string, object> state;
        private DateTime lastWriteUtc = DateTime.MinValue;
        private DateTime lastReadUtc = DateTime.MinValue;
        private string lastIconKey = "";
        private bool offline;
        private bool disposed;
        private bool menuSuspended;

        public TrayContext(string statePath, int parentPid)
        {
            this.statePath = statePath;
            this.stateDir = Path.GetDirectoryName(statePath);
            this.parentPid = parentPid;
            this.hiddenFlagPath = Path.Combine(stateDir, "strip.hidden");
            this.positionPath = Path.Combine(stateDir, "strip-position.txt");
            this.showRequestPath = Path.Combine(stateDir, "show.request");
            serializer.MaxJsonLength = 2 * 1024 * 1024;

            BuildMenu();
            ownedIcon = TrayIcons.CreateTrayIcon(Color.FromArgb(52, 211, 153));
            notify = new NotifyIcon();
            notify.Icon = ownedIcon;
            notify.Text = "DSH 余额与消费";
            notify.ContextMenuStrip = menu;
            notify.MouseClick += OnNotifyMouseClick;
            notify.Visible = true;

            pollTimer = new System.Windows.Forms.Timer();
            pollTimer.Interval = 1000;
            pollTimer.Tick += OnPollTick;
            pollTimer.Start();

            LoadState(true);
            if (!File.Exists(hiddenFlagPath))
            {
                EnsureStrip();
                if (strip != null) strip.Show();
            }
            UpdateStripMenuText();
            UpdateTray();
            EnsureShortcuts();
        }

        internal string StateDir { get { return stateDir; } }
        internal string PositionPath { get { return positionPath; } }
        internal bool Offline { get { return offline; } }

        private ToolStripMenuItem InfoItem(string text)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text);
            item.Enabled = false;
            return item;
        }

        private void BuildMenu()
        {
            menu = new ContextMenuStrip();
            menu.ShowImageMargin = false;
            menu.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            Font boldFont = new Font(menu.Font, FontStyle.Bold);
            ToolStripMenuItem header = new ToolStripMenuItem("DSH 余额与消费");
            header.Enabled = false;
            header.Font = boldFont;
            balanceItem = InfoItem("余额　—");
            todayItem = InfoItem("今日已用　—");
            periodItem = InfoItem("峰谷　—");
            sessionItem = InfoItem("本会话　—");
            refreshItem = new ToolStripMenuItem("立即刷新");
            refreshItem.Click += delegate { RequestRefresh(); };
            usageItem = new ToolStripMenuItem("打开用量明细");
            usageItem.Click += delegate { OpenUsage(); };
            stripItem = new ToolStripMenuItem("隐藏任务栏条");
            stripItem.Click += delegate { ToggleStrip(); };
            menu.Items.Add(header);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(balanceItem);
            menu.Items.Add(todayItem);
            menu.Items.Add(periodItem);
            menu.Items.Add(sessionItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(refreshItem);
            menu.Items.Add(usageItem);
            menu.Items.Add(stripItem);
            menu.Opening += delegate { SuspendTopMostForMenu(); };
            menu.Closed += delegate { ResumeTopMostAfterMenu(); };
        }

        private void SuspendTopMostForMenu()
        {
            if (menuSuspended) return;
            menuSuspended = true;
            try { if (strip != null && !strip.IsDisposed) strip.SuspendTopMost(); } catch { }
            try { if (dashboard != null && !dashboard.IsDisposed) dashboard.SuspendTopMost(); } catch { }
        }

        private void ResumeTopMostAfterMenu()
        {
            if (!menuSuspended) return;
            menuSuspended = false;
            try { if (strip != null && !strip.IsDisposed) strip.ResumeTopMost(); } catch { }
            try { if (dashboard != null && !dashboard.IsDisposed) dashboard.ResumeTopMost(); } catch { }
        }

        private void EnsureStrip()
        {
            if (strip != null && !strip.IsDisposed) return;
            try
            {
                strip = new StripForm(this);
            }
            catch (Exception ex)
            {
                strip = null;
                WriteLog(statePath, "strip creation failed: " + ex);
            }
        }

        private void ToggleStrip()
        {
            try
            {
                if (strip != null && !strip.IsDisposed && strip.Visible)
                {
                    strip.Hide();
                    File.WriteAllText(hiddenFlagPath, "1");
                    UpdateStripMenuText();
                    if (notify != null)
                    {
                        try
                        {
                            notify.ShowBalloonTip(5000, "DSH 余额与消耗",
                                "任务栏条已收起。想重新打开，双击桌面的「DSH 余额与消耗」快捷方式即可。",
                                ToolTipIcon.Info);
                        }
                        catch { }
                    }
                }
                else
                {
                    ShowStrip();
                }
                UpdateStripMenuText();
            }
            catch (Exception ex)
            {
                WriteLog(statePath, "toggle strip failed: " + ex.Message);
            }
        }

        private void ShowStrip()
        {
            EnsureStrip();
            try { if (File.Exists(hiddenFlagPath)) File.Delete(hiddenFlagPath); } catch { }
            if (strip != null)
            {
                strip.Show();
                strip.EnforceTopMost();
            }
            UpdateStripMenuText();
        }

        private void EnsureShortcuts()
        {
            try
            {
                string exe = Application.ExecutablePath;
                string arguments = "--state \"" + statePath + "\" --show";
                string icon = exe + ",0";
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                if (!string.IsNullOrEmpty(desktop))
                    WriteShortcut(Path.Combine(desktop, "DSH 余额与消耗.lnk"), exe, arguments, icon);
                if (!string.IsNullOrEmpty(programs))
                    WriteShortcut(Path.Combine(programs, "DSH 余额与消耗.lnk"), exe, arguments, icon);
            }
            catch (Exception ex)
            {
                WriteLog(statePath, "shortcut setup failed: " + ex.Message);
            }
        }

        private void WriteShortcut(string path, string target, string arguments, string icon)
        {
            object shell = null;
            object shortcut = null;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                shell = Activator.CreateInstance(shellType);
                shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                Type shortcutType = shortcut.GetType();
                shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { target });
                shortcutType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { arguments });
                shortcutType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { stateDir });
                shortcutType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { icon });
                shortcutType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { "重新打开 DSH 任务栏余额与消耗看板" });
                shortcutType.InvokeMember("WindowStyle", BindingFlags.SetProperty, null, shortcut, new object[] { 1 });
                shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            catch (Exception ex)
            {
                WriteLog(statePath, "shortcut write failed: " + ex.Message);
            }
            finally
            {
                try { if (shortcut != null) Marshal.FinalReleaseComObject(shortcut); } catch { }
                try { if (shell != null) Marshal.FinalReleaseComObject(shell); } catch { }
            }
        }

        private void UpdateStripMenuText()
        {
            if (stripItem == null) return;
            bool visible = strip != null && !strip.IsDisposed && strip.Visible;
            stripItem.Text = visible ? "隐藏任务栏条" : "显示任务栏条";
        }

        internal void ShowMenuAtCursor()
        {
            try
            {
                menu.Show(new Point(Cursor.Position.X, Cursor.Position.Y));
            }
            catch (Exception ex)
            {
                ResumeTopMostAfterMenu();
                WriteLog(statePath, "menu show failed: " + ex.Message);
            }
        }

        private void OnNotifyMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            bool stripVisible = strip != null && !strip.IsDisposed && strip.Visible;
            if (stripVisible) ToggleDashboard();
            else ShowEverything();
        }

        internal void ToggleDashboard()
        {
            try
            {
                if (dashboard != null && !dashboard.IsDisposed && dashboard.Visible)
                {
                    dashboard.Hide();
                    return;
                }
                ShowDashboard();
            }
            catch (Exception ex)
            {
                WriteLog(statePath, "dashboard toggle failed: " + ex);
            }
        }

        private void ShowDashboard()
        {
            if (dashboard == null || dashboard.IsDisposed) dashboard = new DashboardForm(this);
            dashboard.PositionNearTray();
            if (strip != null && !strip.IsDisposed && strip.Visible && dashboard.Bounds.IntersectsWith(strip.Bounds))
            {
                Rectangle area = Screen.FromControl(strip).WorkingArea;
                int above = strip.Top - dashboard.Height - 8;
                if (above < area.Top) above = strip.Bottom + 8;
                dashboard.Location = new Point(dashboard.Left, above);
            }
            dashboard.Show();
            dashboard.EnforceTopMost();
        }

        private void ShowEverything()
        {
            try
            {
                bool stripVisible = strip != null && !strip.IsDisposed && strip.Visible;
                if (!stripVisible) ShowStrip();
                else if (strip != null) strip.EnforceTopMost();
                ShowDashboard();
            }
            catch (Exception ex)
            {
                WriteLog(statePath, "show everything failed: " + ex);
            }
        }

        internal void RequestRefresh()
        {
            try
            {
                File.WriteAllText(Path.Combine(stateDir, "refresh.request"), DateTime.UtcNow.Ticks.ToString());
                if (notify != null) notify.Text = "DSH 正在刷新余额…";
            }
            catch (Exception ex)
            {
                WriteLog(statePath, "refresh request failed: " + ex.Message);
            }
        }

        internal void OpenUsage()
        {
            string url = GetString("usageUrl");
            if (!IsHttpUrl(url)) return;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                WriteLog(statePath, "open usage url failed: " + ex.Message);
            }
        }

        internal string UsageUrl { get { return GetString("usageUrl"); } }

        internal static bool IsHttpUrl(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
        }

        private void OnPollTick(object sender, EventArgs e)
        {
            if (disposed) return;
            try
            {
                if (File.Exists(Path.Combine(stateDir, "stop.request")))
                {
                    ExitThread();
                    return;
                }
            }
            catch { }
            try
            {
                if (File.Exists(showRequestPath))
                {
                    File.Delete(showRequestPath);
                    ShowEverything();
                }
            }
            catch (Exception ex)
            {
                WriteLog(statePath, "show request handling failed: " + ex.Message);
            }
            LoadState(false);
            bool isOffline = lastReadUtc == DateTime.MinValue || (DateTime.UtcNow - lastReadUtc).TotalMilliseconds > 10000;
            if (isOffline != offline)
            {
                offline = isOffline;
                UpdateTray();
                if (dashboard != null && !dashboard.IsDisposed) dashboard.Invalidate();
                if (strip != null && !strip.IsDisposed) strip.Invalidate();
            }
            else if (isOffline && lastReadUtc == DateTime.MinValue)
            {
                UpdateTray();
            }
            if (strip != null && !strip.IsDisposed && strip.Visible) strip.Invalidate();
            if (dashboard != null && !dashboard.IsDisposed && dashboard.Visible)
            {
                dashboard.EnforceTopMost();
                dashboard.Invalidate();
            }
            CheckParent();
        }

        private void CheckParent()
        {
            if (parentPid <= 0) return;
            try
            {
                using (Process process = Process.GetProcessById(parentPid))
                {
                    if (process.HasExited)
                    {
                        ExitThread();
                    }
                }
            }
            catch
            {
                ExitThread();
            }
        }

        private static string ReadSharedText(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        private void LoadState(bool force)
        {
            try
            {
                FileInfo info = new FileInfo(statePath);
                if (!info.Exists) return;
                if (!force && info.LastWriteTimeUtc == lastWriteUtc) return;
                string text = ReadSharedText(statePath);
                Dictionary<string, object> parsed = serializer.DeserializeObject(text) as Dictionary<string, object>;
                if (parsed == null) return;
                state = parsed;
                lastWriteUtc = info.LastWriteTimeUtc;
                lastReadUtc = DateTime.UtcNow;
                if (offline)
                {
                    offline = false;
                }
                UpdateTray();
                if (dashboard != null && !dashboard.IsDisposed) dashboard.Invalidate();
                if (strip != null && !strip.IsDisposed) strip.Invalidate();
            }
            catch
            {
                // The host replaces state.json atomically; an occasional sharing race is harmless.
            }
        }

        private void UpdateTray()
        {
            if (notify == null) return;
            bool stripVisible = strip != null && !strip.IsDisposed && strip.Visible;
            if (stripItem != null) stripItem.Text = stripVisible ? "隐藏任务栏条" : "显示任务栏条";

            PeakView peak = GetPeakView();
            string balanceText = FormatAmount(GetNumber("balance"), false) + " 元";
            string todayText = FormatAmount(GetNumber("todaySpent"), true) + " 元";
            string periodText = peak.Label + " · " + (peak.HasRemaining ? "剩余 " + peak.RemainingText : "等待更新");
            if (balanceItem != null) balanceItem.Text = "余额　" + balanceText;
            if (todayItem != null) todayItem.Text = "今日已用　" + todayText;
            if (periodItem != null) periodItem.Text = "峰谷　" + periodText;
            if (sessionItem != null)
            {
                Dictionary<string, object> session = GetSession();
                string costText = SessionCostText(session);
                double? tokens = SessionNumber(session, "tokens");
                sessionItem.Text = "本会话　" + costText + " · " + FormatTokens(tokens) + " tokens";
                sessionItem.Visible = session != null;
            }
            if (usageItem != null) usageItem.Visible = IsHttpUrl(GetString("usageUrl"));

            string kind = StatusKind();
            string tip;
            if (offline)
            {
                tip = "DSH 暂停更新 · 余" + FormatAmount(GetNumber("balance"), false) + "元 今" + FormatAmount(GetNumber("todaySpent"), true) + "元 " + peak.Label;
            }
            else if (kind == "ok")
            {
                tip = "DSH 余" + FormatAmount(GetNumber("balance"), false) + "元 今已用" + FormatAmount(GetNumber("todaySpent"), true) + "元 " + peak.Label + " 剩" + peak.RemainingText;
            }
            else if (kind == "starting")
            {
                tip = "DSH 正在读取余额… 今日已用" + FormatAmount(GetNumber("todaySpent"), true) + "元 " + peak.Label;
            }
            else if (kind == "login_required")
            {
                tip = "DSH 未登录 · 请在设置→账号与余额登录";
            }
            else
            {
                tip = "DSH 余额暂不可用 · 今已用" + FormatAmount(GetNumber("todaySpent"), true) + "元 " + peak.Label;
            }
            notify.Text = Truncate(tip, 63);

            string iconKey = kind + "|" + (offline ? "offline" : "live");
            if (iconKey != lastIconKey)
            {
                Color dot = Color.FromArgb(52, 211, 153);
                if (kind == "starting") dot = Color.FromArgb(96, 165, 250);
                else if (kind == "login_required") dot = Color.FromArgb(251, 191, 36);
                else if (kind != "ok") dot = Color.FromArgb(248, 113, 113);
                if (offline) dot = Color.FromArgb(251, 191, 36);
                Icon next = TrayIcons.CreateTrayIcon(dot);
                Icon previous = ownedIcon;
                ownedIcon = next;
                notify.Icon = ownedIcon;
                if (previous != null) previous.Dispose();
                lastIconKey = iconKey;
            }
        }

        internal string StatusKind()
        {
            if (offline) return "offline";
            string value = GetString("status");
            return string.IsNullOrEmpty(value) ? "starting" : value;
        }

        internal string StatusLabel()
        {
            string kind = StatusKind();
            if (kind == "ok") return "实时";
            if (kind == "starting") return "正在读取";
            if (kind == "login_required") return "未登录";
            if (kind == "no_service") return "余额服务不可用";
            if (kind == "offline") return "已暂停更新";
            return "余额暂不可用";
        }

        internal string StatusMessage()
        {
            if (offline) return "DSH 未在更新数据，显示的是上次结果。";
            string kind = StatusKind();
            if (kind == "ok") return "";
            string message = GetString("message");
            if (!string.IsNullOrEmpty(message)) return message;
            if (kind == "starting") return "正在读取账户余额…";
            return "暂时无法读取余额。";
        }

        internal Color StatusColor(Palette p)
        {
            string kind = StatusKind();
            if (kind == "ok") return p.Good;
            if (kind == "starting") return p.Accent;
            if (kind == "login_required" || kind == "offline") return p.Warn;
            return p.Bad;
        }

        internal PeakView GetPeakView()
        {
            PeakView view = new PeakView();
            Dictionary<string, object> peak = GetDictionary("peak");
            if (peak == null)
            {
                view.Known = false;
                view.Label = "峰谷";
                view.HasRemaining = false;
                view.RemainingMs = 0;
                view.RemainingText = "等待更新";
                return view;
            }
            view.Known = true;
            view.IsPeak = GetBool(peak, "isPeak");
            view.Label = view.IsPeak ? "峰时" : "谷时";
            object rawNext;
            double next;
            if (peak.TryGetValue("nextChangeAt", out rawNext) && rawNext != null && TryNumber(rawNext, out next))
            {
                view.RemainingMs = Math.Max(0, next - NowMs());
                if (offline || lastReadUtc == DateTime.MinValue)
                {
                    view.HasRemaining = false;
                    view.RemainingText = "等待更新";
                }
                else
                {
                    view.HasRemaining = true;
                    view.RemainingText = view.RemainingMs <= 0 ? "不足1秒" : FormatRemaining(view.RemainingMs);
                }
            }
            else
            {
                view.HasRemaining = false;
                view.RemainingText = "等待更新";
            }
            return view;
        }

        internal Dictionary<string, object> GetDictionary(string key)
        {
            if (state == null) return null;
            object value;
            if (!state.TryGetValue(key, out value)) return null;
            return value as Dictionary<string, object>;
        }

        internal Dictionary<string, object> GetSession()
        {
            return GetDictionary("session");
        }

        internal double? GetNumber(string key)
        {
            if (state == null) return null;
            object value;
            if (!state.TryGetValue(key, out value) || value == null) return null;
            double result;
            return TryNumber(value, out result) ? (double?)result : null;
        }

        internal double? SessionNumber(Dictionary<string, object> session, string key)
        {
            if (session == null) return null;
            object value;
            if (!session.TryGetValue(key, out value) || value == null) return null;
            double result;
            return TryNumber(value, out result) ? (double?)result : null;
        }

        internal string GetString(string key)
        {
            if (state == null) return "";
            object value;
            if (!state.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        internal string GetSessionString(Dictionary<string, object> session, string key)
        {
            if (session == null) return "";
            object value;
            if (!session.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        internal bool GetBool(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return false;
            object value;
            if (!dict.TryGetValue(key, out value) || value == null) return false;
            try { return Convert.ToBoolean(value, CultureInfo.InvariantCulture); }
            catch { return false; }
        }

        internal bool SessionPartial(Dictionary<string, object> session)
        {
            return GetBool(session, "costPartial");
        }

        internal string SessionCostText(Dictionary<string, object> session)
        {
            if (session == null) return "—";
            object raw;
            if (!session.TryGetValue("cost", out raw) || raw == null) return "—";
            double cost;
            if (!TryNumber(raw, out cost)) return "—";
            return (SessionPartial(session) ? "≥" : "") + "¥" + FormatAmount(cost, true);
        }

        private static bool TryNumber(object raw, out double value)
        {
            value = 0;
            if (raw == null) return false;
            try
            {
                value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                return !double.IsNaN(value) && !double.IsInfinity(value);
            }
            catch
            {
                return false;
            }
        }

        internal static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        internal static string FormatRemaining(double remainingMs)
        {
            if (remainingMs <= 0) return "不足1秒";
            double seconds = Math.Ceiling(remainingMs / 1000.0);
            if (seconds < 60) return ((int)seconds).ToString(CultureInfo.InvariantCulture) + "秒";
            int totalMinutes = (int)Math.Ceiling(remainingMs / 60000.0);
            int hours = totalMinutes / 60;
            int minutes = totalMinutes % 60;
            if (hours > 0 && minutes > 0) return hours.ToString(CultureInfo.InvariantCulture) + "小时" + minutes.ToString(CultureInfo.InvariantCulture) + "分";
            if (hours > 0) return hours.ToString(CultureInfo.InvariantCulture) + "小时";
            return Math.Max(1, minutes).ToString(CultureInfo.InvariantCulture) + "分钟";
        }

        internal static string FormatAmount(double? value, bool preciseSmall)
        {
            if (!value.HasValue) return "—";
            double v = value.Value;
            if (double.IsNaN(v) || double.IsInfinity(v)) return "—";
            double abs = Math.Abs(v);
            string format = (preciseSmall && abs > 0 && abs < 0.01) ? "0.0000" : "N2";
            return v.ToString(format, CultureInfo.InvariantCulture);
        }

        internal static string FormatTokens(double? value)
        {
            if (!value.HasValue) return "—";
            double n = value.Value;
            if (n >= 1000000000.0) return (n / 1000000000.0).ToString("0.##", CultureInfo.InvariantCulture) + "B";
            if (n >= 1000000.0) return (n / 1000000.0).ToString("0.##", CultureInfo.InvariantCulture) + "M";
            if (n >= 1000.0) return (n / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            return Math.Round(n).ToString("N0", CultureInfo.InvariantCulture);
        }

        internal static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.Length <= max) return value;
            return value.Substring(0, Math.Max(0, max - 1)) + "…";
        }

        internal static void WriteLog(string statePath, string message)
        {
            try
            {
                string dir = Path.GetDirectoryName(statePath);
                if (string.IsNullOrEmpty(dir)) return;
                Directory.CreateDirectory(dir);
                string logPath = Path.Combine(dir, "tray.log");
                FileInfo info = new FileInfo(logPath);
                if (info.Exists && info.Length > 120000) File.WriteAllText(logPath, "");
                File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                try { if (pollTimer != null) { pollTimer.Stop(); pollTimer.Dispose(); } } catch { }
                try { if (strip != null) { strip.Dispose(); strip = null; } } catch { }
                try { if (dashboard != null) { dashboard.Dispose(); dashboard = null; } } catch { }
                try { if (notify != null) { notify.Visible = false; notify.Dispose(); notify = null; } } catch { }
                try { if (ownedIcon != null) { ownedIcon.Dispose(); ownedIcon = null; } } catch { }
                try { if (menu != null) { menu.Dispose(); menu = null; } } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
