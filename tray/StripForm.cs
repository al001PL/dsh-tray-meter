using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DshTrayMeter
{
    // Always-visible slim strip, modeled on the supplied monochrome three-segment UI reference.
    internal sealed class StripForm : Form
    {
        private const int StripWidth = 680;
        private const int StripHeight = 62;
        private const float SecondSegmentX = 204f;
        private const float ThirdSegmentX = 408f;
        private const int EdgeMargin = 6;
        private static readonly IntPtr HwndTopMost = new IntPtr(-1);
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const uint SwpNoOwnerZOrder = 0x0200;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        private readonly TrayContext owner;
        private readonly Font captionFont;
        private readonly Font amountFont;
        private readonly Font periodFont;
        private readonly Font remainFont;
        private readonly ToolTip hint;
        private readonly Timer topmostTimer;
        private readonly Color ink = Color.FromArgb(18, 23, 32);
        private readonly Color paper = Color.White;

        private bool pointerDown;
        private bool moved;
        private bool topmostSuspended;
        private Point dragStartScreen;
        private Point formStart;

        public StripForm(TrayContext owner)
        {
            this.owner = owner;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(StripWidth, StripHeight);
            BackColor = paper;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Text = "DSH 用量状态条";
            captionFont = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            amountFont = new Font("Microsoft YaHei UI", 16.5F, FontStyle.Bold, GraphicsUnit.Point);
            periodFont = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold, GraphicsUnit.Point);
            remainFont = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Regular, GraphicsUnit.Point);
            hint = new ToolTip();
            hint.AutoPopDelay = 12000;
            hint.InitialDelay = 650;
            hint.ReshowDelay = 150;
            hint.ShowAlways = true;
            hint.SetToolTip(this, "单击查看明细 · 按住拖动移位 · 右键更多");
            topmostTimer = new Timer();
            topmostTimer.Interval = 350;
            topmostTimer.Tick += delegate
            {
                if (!Visible || !IsHandleCreated) return;
                EnforceTopMost();
            };
            topmostTimer.Start();
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW: keep out of Alt+Tab
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE: never steal focus from the work window
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            PositionStrip();
            UpdateWindowRegion();
            EnforceTopMost();
        }

        public void EnforceTopMost()
        {
            if (topmostSuspended || !Visible || !IsHandleCreated) return;
            try
            {
                EnsureOnScreen();
                // Re-assert membership at the top of the topmost band without activating
                // or moving the strip. This puts it back above the taskbar and other
                // always-on-top popups after they rebuild their z-order.
                SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder | SwpShowWindow);
            }
            catch { }
        }

        public void SuspendTopMost()
        {
            topmostSuspended = true;
            try { TopMost = false; } catch { }
        }

        public void ResumeTopMost()
        {
            topmostSuspended = false;
            try { TopMost = true; } catch { }
            EnforceTopMost();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateWindowRegion();
        }

        private void UpdateWindowRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            try
            {
                using (GraphicsPath path = GraphicsUtil.RoundRect(new RectangleF(0f, 0f, Width, Height), 12f))
                {
                    Region old = Region;
                    Region = new Region(path);
                    if (old != null) old.Dispose();
                }
            }
            catch { }
        }

        public void PositionStrip()
        {
            if (TryRestorePosition()) return;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            int x = area.Left + (area.Width - Width) / 2;
            int y = area.Bottom - Height - 8;
            Location = new Point(x, y);
        }

        private Point ClampToArea(Point point, Rectangle area)
        {
            int minX = area.Left + EdgeMargin;
            int minY = area.Top + EdgeMargin;
            int maxX = Math.Max(minX, area.Right - Width - EdgeMargin);
            int maxY = Math.Max(minY, area.Bottom - Height - EdgeMargin);
            return new Point(
                Math.Max(minX, Math.Min(maxX, point.X)),
                Math.Max(minY, Math.Min(maxY, point.Y)));
        }

        private void EnsureOnScreen()
        {
            try
            {
                // Use the full display bounds, not WorkingArea: the user may dock the
                // strip over the taskbar itself, including the notification area.
                Rectangle area = Screen.FromRectangle(Bounds).Bounds;
                Point clamped = ClampToArea(Location, area);
                if (clamped != Location) Location = clamped;
            }
            catch { }
        }

        private bool TryRestorePosition()
        {
            try
            {
                if (!File.Exists(owner.PositionPath)) return false;
                string raw = File.ReadAllText(owner.PositionPath).Trim();
                string[] parts = raw.Split(',');
                if (parts.Length != 2) return false;
                int x, y;
                if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out x)) return false;
                if (!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out y)) return false;
                Rectangle candidate = new Rectangle(x, y, Width, Height);
                foreach (Screen screen in Screen.AllScreens)
                {
                    Rectangle overlap = Rectangle.Intersect(screen.Bounds, candidate);
                    if (overlap.Width >= 80 && overlap.Height >= 20)
                    {
                        // Allow saving a position over the taskbar; keep it inside the
                        // physical display bounds only. Topmost enforcement keeps the
                        // strip visible above the taskbar after it is placed there.
                        Location = ClampToArea(new Point(x, y), screen.Bounds);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private void SavePosition()
        {
            try
            {
                File.WriteAllText(owner.PositionPath, Location.X.ToString(CultureInfo.InvariantCulture) + "," + Location.Y.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                TrayContext.WriteLog(Path.Combine(owner.StateDir, "state.json"), "save strip position failed: " + ex.Message);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            GraphicsUtil.Prepare(g);

            RectangleF outer = new RectangleF(0.8f, 0.8f, Width - 1.6f, Height - 1.6f);
            using (GraphicsPath card = GraphicsUtil.RoundRect(outer, 11.5f))
            using (SolidBrush background = new SolidBrush(paper))
            using (Pen border = new Pen(ink, 1.6f))
            {
                g.FillPath(background, card);
                g.DrawPath(border, card);
            }

            // Three short diagonal marks at the right edge, echoing the supplied reference.
            using (Pen slash = new Pen(ink, 4.4f))
            {
                slash.StartCap = LineCap.Flat;
                slash.EndCap = LineCap.Flat;
                for (int i = 0; i < 3; i++)
                {
                    float x = Width - 52f + i * 9.5f;
                    g.DrawLine(slash, x, Height - 8.5f, x + 10.5f, Height - 20.5f);
                }
            }

            using (Pen divider = new Pen(Color.FromArgb(35, 41, 52), 1.3f))
            {
                g.DrawLine(divider, SecondSegmentX, 13f, SecondSegmentX, Height - 13f);
                g.DrawLine(divider, ThirdSegmentX, 13f, ThirdSegmentX, Height - 13f);
            }

            DrawFirstSegment(g);
            DrawSecondSegment(g);
            DrawThirdSegment(g);
        }

        private void DrawFirstSegment(Graphics g)
        {
            string suffix = StateSuffix();
            bool current = owner.StatusKind() == "ok";
            Color valueColor = current ? ink : Color.FromArgb(102, 113, 128);
            Color captionColor = current ? ink : Color.FromArgb(92, 103, 118);
            TrayIcons.DrawWallet(g, new RectangleF(15f, 18f, 27f, 27f), ink, paper);
            DrawText(g, "余额" + suffix, captionFont, captionColor, 52f, 8.5f, 146f, 19f);
            string amount = TrayContext.FormatAmount(owner.GetNumber("balance"), false);
            DrawText(g, amount + " 元", amountFont, valueColor, 52f, 24.5f, 148f, 32f);
        }

        private void DrawSecondSegment(Graphics g)
        {
            string suffix = StateSuffix();
            bool current = owner.StatusKind() == "ok";
            Color valueColor = current ? ink : Color.FromArgb(102, 113, 128);
            Color captionColor = current ? ink : Color.FromArgb(92, 103, 118);
            float x = SecondSegmentX + 15f;
            TrayIcons.DrawCart(g, new RectangleF(x, 17f, 27f, 27f), ink);
            DrawText(g, "今日已用" + suffix, captionFont, captionColor, SecondSegmentX + 52f, 8.5f, 148f, 19f);
            string amount = TrayContext.FormatAmount(owner.GetNumber("todaySpent"), true);
            DrawText(g, amount + " 元", amountFont, valueColor, SecondSegmentX + 52f, 24.5f, 148f, 32f);
        }

        private string StateSuffix()
        {
            string kind = owner.StatusKind();
            if (kind == "ok") return "";
            if (kind == "offline") return " · 已暂停";
            if (kind == "starting") return " · 读取中";
            return " · 未更新";
        }

        private void DrawThirdSegment(Graphics g)
        {
            PeakView peak = owner.GetPeakView();
            RectangleF iconRect = new RectangleF(ThirdSegmentX + 15f, 17.5f, 27f, 27f);
            if (peak.Known && !peak.IsPeak)
                TrayIcons.DrawMoon(g, iconRect, ink, paper);
            else
                TrayIcons.DrawSun(g, iconRect, ink);

            DrawText(g, peak.Known ? peak.Label : "峰谷", periodFont, ink, ThirdSegmentX + 52f, 8f, 155f, 21f);
            string remaining = peak.HasRemaining ? "剩余 " + peak.RemainingText : "等待更新";
            DrawText(g, remaining, remainFont, ink, ThirdSegmentX + 52f, 28.5f, 156f, 24f);
        }

        private static void DrawText(Graphics g, string text, Font font, Color color, float x, float y, float width, float height)
        {
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat format = GraphicsUtil.EllipsisFormat())
            {
                g.DrawString(text ?? "", font, brush, new RectangleF(x, y, width, height), format);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                owner.ShowMenuAtCursor();
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                pointerDown = true;
                moved = false;
                dragStartScreen = Cursor.Position;
                formStart = Location;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!pointerDown) return;
            int dx = Cursor.Position.X - dragStartScreen.X;
            int dy = Cursor.Position.Y - dragStartScreen.Y;
            if (!moved && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
            {
                moved = true;
                Cursor = Cursors.SizeAll;
            }
            if (moved)
            {
                Rectangle area = Screen.FromPoint(Cursor.Position).Bounds;
                Location = ClampToArea(new Point(formStart.X + dx, formStart.Y + dy), area);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !pointerDown) return;
            pointerDown = false;
            Capture = false;
            Cursor = Cursors.Hand;
            if (moved)
            {
                moved = false;
                SavePosition();
            }
            else
            {
                owner.ToggleDashboard();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                topmostTimer.Stop();
                topmostTimer.Dispose();
                captionFont.Dispose();
                amountFont.Dispose();
                periodFont.Dispose();
                remainFont.Dispose();
                hint.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
