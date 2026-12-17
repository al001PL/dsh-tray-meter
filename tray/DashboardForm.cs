using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DshTrayMeter
{
    internal sealed class DashboardForm : Form
    {
        private const int CardWidth = 384;
        private const int CardHeight = 378;
        private static readonly IntPtr HwndTopMost = new IntPtr(-1);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        private readonly TrayContext owner;
        private readonly Font titleFont;
        private readonly Font statusFont;
        private readonly Font captionFont;
        private readonly Font bigFont;
        private readonly Font noteFont;
        private readonly Font rowLabelFont;
        private readonly Font rowValueFont;
        private readonly Font periodLabelFont;
        private readonly Font periodRemainFont;
        private readonly Font cardLabelFont;
        private readonly Font cardValueFont;
        private readonly Font tokensFont;
        private readonly Font smallFont;
        private readonly Font footerFont;
        private readonly Font linkFont;

        private Rectangle refreshRect;
        private Rectangle usageRect;
        private string hover = "";
        private bool topmostSuspended;

        public DashboardForm(TrayContext owner)
        {
            this.owner = owner;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(CardWidth, CardHeight);
            DoubleBuffered = true;
            KeyPreview = true;
            Text = "DSH 余额与消费";
            titleFont = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold, GraphicsUnit.Point);
            statusFont = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular, GraphicsUnit.Point);
            captionFont = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular, GraphicsUnit.Point);
            bigFont = new Font("Microsoft YaHei UI", 24F, FontStyle.Bold, GraphicsUnit.Point);
            noteFont = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            rowLabelFont = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
            rowValueFont = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold, GraphicsUnit.Point);
            periodLabelFont = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold, GraphicsUnit.Point);
            periodRemainFont = new Font("Microsoft YaHei UI", 10F, FontStyle.Regular, GraphicsUnit.Point);
            cardLabelFont = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            cardValueFont = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold, GraphicsUnit.Point);
            tokensFont = new Font("Microsoft YaHei UI", 9.3F, FontStyle.Bold, GraphicsUnit.Point);
            smallFont = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            footerFont = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            linkFont = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Bold, GraphicsUnit.Point);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE: keep the work window focused
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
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
                using (GraphicsPath path = GraphicsUtil.RoundRect(new RectangleF(0f, 0f, Width, Height), 16f))
                {
                    Region old = Region;
                    Region = new Region(path);
                    if (old != null) old.Dispose();
                }
            }
            catch { }
        }

        public void PositionNearTray()
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            int x = area.Right - Width - 12;
            int y = area.Bottom - Height - 10;
            if (x < area.Left) x = area.Left;
            if (y < area.Top) y = area.Top;
            Location = new Point(x, y);
        }

        public void EnforceTopMost()
        {
            if (topmostSuspended || !Visible || !IsHandleCreated) return;
            try
            {
                SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040 | 0x0200);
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

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                Hide();
                e.Handled = true;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            GraphicsUtil.Prepare(g);
            bool light = TrayTheme.IsLightSystem();
            Palette p = TrayTheme.ForDashboard(light);
            using (SolidBrush background = new SolidBrush(p.Background))
                g.FillRectangle(background, ClientRectangle);

            DrawHeader(g, p);
            DrawBalance(g, p);
            DrawToday(g, p);
            DrawPeriod(g, p);
            DrawSession(g, p);
            DrawFooter(g, p);
        }

        private void DrawHeader(Graphics g, Palette p)
        {
            DrawText(g, "DSH 余额与消费", titleFont, p.Text, 24f, 13f, 230f, 24f);
            string status = owner.StatusLabel();
            Color statusColor = owner.StatusColor(p);
            SizeF size = g.MeasureString(status, statusFont);
            float right = CardWidth - 24f;
            float textX = right - size.Width;
            using (SolidBrush dot = new SolidBrush(statusColor))
                g.FillEllipse(dot, textX - 11f, 23f, 6.5f, 6.5f);
            DrawText(g, status, statusFont, statusColor, textX - 1f, 16f, size.Width + 2f, 20f);
        }

        private void DrawBalance(Graphics g, Palette p)
        {
            DrawText(g, "账户余额", captionFont, p.SubText, 24f, 46f, 200f, 18f);
            string value = TrayContext.FormatAmount(owner.GetNumber("balance"), false) + " 元";
            DrawText(g, value, bigFont, p.Text, 22f, 58f, CardWidth - 46f, 44f);
            double? recharge = owner.GetNumber("recharge");
            double? bonus = owner.GetNumber("bonus");
            List<string> parts = new List<string>();
            if (recharge.HasValue && recharge.Value > 0) parts.Add("充值余额 ¥" + TrayContext.FormatAmount(recharge, false));
            if (bonus.HasValue && bonus.Value > 0) parts.Add("赠金 ¥" + TrayContext.FormatAmount(bonus, false));
            if (parts.Count > 0)
                DrawText(g, string.Join("  ·  ", parts.ToArray()), noteFont, p.Muted, 24f, 100f, CardWidth - 48f, 15f);
            using (Pen divider = new Pen(p.Divider, 1f))
                g.DrawLine(divider, 24f, 117f, CardWidth - 24f, 117f);
        }

        private void DrawToday(Graphics g, Palette p)
        {
            DrawText(g, "今日已用", rowLabelFont, p.SubText, 24f, 128f, 180f, 21f);
            string value = TrayContext.FormatAmount(owner.GetNumber("todaySpent"), true) + " 元";
            DrawText(g, value, rowValueFont, p.Text, 180f, 122f, CardWidth - 204f, 30f, true);
            DrawText(g, "按账户余额实际下降统计，充值不计入", noteFont, p.Muted, 24f, 150f, CardWidth - 48f, 15f);
        }

        private void DrawPeriod(Graphics g, Palette p)
        {
            PeakView peak = owner.GetPeakView();
            RectangleF iconRect = new RectangleF(24f, 169f, 24f, 24f);
            if (peak.Known && !peak.IsPeak)
                TrayIcons.DrawMoon(g, iconRect, p.Text, p.Background);
            else
                TrayIcons.DrawSun(g, iconRect, p.Text);
            DrawText(g, peak.Known ? peak.Label : "峰谷", periodLabelFont, p.Text, 56f, 166f, 140f, 24f);
            string remaining = peak.HasRemaining ? "剩余 " + peak.RemainingText : "等待更新";
            DrawText(g, remaining, periodRemainFont, p.Text, 186f, 168f, CardWidth - 210f, 23f, true);
            DrawText(g, "高峰 09:00–12:00、14:00–18:00（北京时间）", smallFont, p.Muted, 56f, 191f, CardWidth - 80f, 16f);
            using (Pen divider = new Pen(p.Divider, 1f))
                g.DrawLine(divider, 24f, 214f, CardWidth - 24f, 214f);
        }

        private void DrawSession(Graphics g, Palette p)
        {
            RectangleF card = new RectangleF(20f, 224f, CardWidth - 40f, 106f);
            using (GraphicsPath path = GraphicsUtil.RoundRect(card, 12f))
            using (SolidBrush fill = new SolidBrush(p.Card))
            using (Pen border = new Pen(p.CardBorder, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            Dictionary<string, object> session = owner.GetSession();
            DrawText(g, "本会话估算", cardLabelFont, p.SubText, 36f, 235f, 92f, 20f);
            string costText = owner.SessionCostText(session);
            DrawText(g, costText, cardValueFont, p.Text, 126f, 230f, 180f, 27f);
            double? tokens = owner.SessionNumber(session, "tokens");
            DrawText(g, TrayContext.FormatTokens(tokens) + " tokens", tokensFont, p.Text, 36f, 258f, 200f, 19f);

            if (session == null || !tokens.HasValue || tokens.Value <= 0)
            {
                DrawText(g, "等待本会话产生模型用量…", smallFont, p.Muted, 36f, 278f, CardWidth - 72f, 17f);
                DrawText(g, "输入、输出与缓存用量会在这里实时累计", smallFont, p.Muted, 36f, 296f, CardWidth - 72f, 17f);
                return;
            }
            double input = owner.SessionNumber(session, "inputTokens") ?? 0;
            double output = owner.SessionNumber(session, "outputTokens") ?? 0;
            double cache = (owner.SessionNumber(session, "cacheReadTokens") ?? 0) + (owner.SessionNumber(session, "cacheWriteTokens") ?? 0);
            string breakdown = "输入 " + TrayContext.FormatTokens(input) + "  ·  输出 " + TrayContext.FormatTokens(output) + "  ·  缓存 " + TrayContext.FormatTokens(cache);
            DrawText(g, breakdown, smallFont, p.SubText, 36f, 277f, CardWidth - 72f, 17f);

            string model = owner.GetSessionString(session, "model");
            string title = owner.GetSessionString(session, "title");
            string context = string.IsNullOrEmpty(model) ? "模型未知" : model;
            if (!string.IsNullOrEmpty(title)) context += "  ·  " + title;
            DrawText(g, context, smallFont, p.Muted, 36f, 296f, CardWidth - 72f, 17f);
        }

        private void DrawFooter(Graphics g, Palette p)
        {
            string kind = owner.StatusKind();
            string leftText;
            Color leftColor;
            if (kind == "ok")
            {
                double? updated = owner.GetNumber("balanceUpdatedAt");
                if (updated.HasValue) leftText = "更新于 " + EpochToLocalTime(updated.Value).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                else leftText = "等待首次余额刷新";
                leftColor = p.Muted;
            }
            else
            {
                leftText = owner.StatusMessage();
                leftColor = owner.StatusColor(p);
            }
            DrawText(g, leftText, footerFont, leftColor, 24f, 342f, 222f, 19f);

            bool hasUsage = TrayContext.IsHttpUrl(owner.UsageUrl);
            refreshRect = new Rectangle(CardWidth - (hasUsage ? 126 : 76), 338, 48, 24);
            usageRect = hasUsage ? new Rectangle(CardWidth - 72, 338, 52, 24) : Rectangle.Empty;
            DrawLink(g, "刷新", refreshRect, p, "refresh");
            if (hasUsage) DrawLink(g, "明细 ↗", usageRect, p, "usage");
        }

        private void DrawLink(Graphics g, string text, Rectangle rect, Palette p, string key)
        {
            if (hover == key)
            {
                using (GraphicsPath path = GraphicsUtil.RoundRect(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), 7f))
                using (SolidBrush fill = new SolidBrush(p.Hover))
                    g.FillPath(fill, path);
            }
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                using (SolidBrush brush = new SolidBrush(p.Accent))
                    g.DrawString(text, linkFont, brush, new RectangleF(rect.X, rect.Y - 0.5f, rect.Width, rect.Height), format);
            }
        }

        private static DateTime EpochToLocalTime(double ms)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime();
        }

        private static void DrawText(Graphics g, string text, Font font, Color color, float x, float y, float width, float height)
        {
            DrawText(g, text, font, color, x, y, width, height, false);
        }

        private static void DrawText(Graphics g, string text, Font font, Color color, float x, float y, float width, float height, bool alignRight)
        {
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat format = alignRight ? GraphicsUtil.FarFormat() : GraphicsUtil.EllipsisFormat())
            {
                g.DrawString(text ?? "", font, brush, new RectangleF(x, y, width, height), format);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string next = "";
            if (refreshRect.Contains(e.Location)) next = "refresh";
            else if (usageRect.Width > 0 && usageRect.Contains(e.Location)) next = "usage";
            if (next != hover)
            {
                hover = next;
                Cursor = next == "" ? Cursors.Default : Cursors.Hand;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != "")
            {
                hover = "";
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (refreshRect.Contains(e.Location))
            {
                owner.RequestRefresh();
            }
            else if (usageRect.Width > 0 && usageRect.Contains(e.Location))
            {
                owner.OpenUsage();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                titleFont.Dispose();
                statusFont.Dispose();
                captionFont.Dispose();
                bigFont.Dispose();
                noteFont.Dispose();
                rowLabelFont.Dispose();
                rowValueFont.Dispose();
                periodLabelFont.Dispose();
                periodRemainFont.Dispose();
                cardLabelFont.Dispose();
                cardValueFont.Dispose();
                tokensFont.Dispose();
                smallFont.Dispose();
                footerFont.Dispose();
                linkFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
