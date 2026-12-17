using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CodexQuotaBar
{
    sealed class ModernMenuItem
    {
        public string Text;
        public string Badge;
        public string Icon;
        public bool IsSeparator;
        public string SectionHeader;
        public bool IsToggle;
        public bool Checked;
        public bool Danger;
        public Action OnClick;
        public List<ModernMenuItem> Children;
        public RectangleF Bounds;
    }

    sealed class ModernSubMenu : Form
    {
        public bool Light;
        public double ScaleFactor = 1.25;
        public Action OnItemInvoked;
        public Action OnHoverEnter;
        List<ModernMenuItem> items = new List<ModernMenuItem>();
        int hoverIndex = -1;

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x00000080; return p; } }

        public ModernSubMenu()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            MouseEnter += delegate { if (OnHoverEnter != null) OnHoverEnter(); };
            MouseMove += delegate(object sender, MouseEventArgs e) {
                if (OnHoverEnter != null) OnHoverEnter();
                int next = HitIndex(e.Location);
                if (next != hoverIndex) { hoverIndex = next; Cursor = next >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            };
            MouseLeave += delegate {
                if (hoverIndex != -1) { hoverIndex = -1; Cursor = Cursors.Default; Invalidate(); }
            };
            MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left) return;
                int idx = HitIndex(e.Location);
                if (idx >= 0 && idx < items.Count && items[idx].OnClick != null) {
                    var cb = items[idx].OnClick;
                    Hide();
                    if (OnItemInvoked != null) OnItemInvoked();
                    cb();
                }
            };
        }

        int HitIndex(Point pt)
        {
            for (int i = 0; i < items.Count; i++) {
                if (!items[i].IsSeparator && items[i].Bounds.Contains(pt)) return i;
            }
            return -1;
        }

        public void ShowAt(Point anchorTopRight, Point anchorTopLeft, Rectangle workArea, List<ModernMenuItem> nextItems, bool light, double scale)
        {
            Light = light; ScaleFactor = Math.Max(1.0, Math.Min(3.0, scale));
            items = nextItems ?? new List<ModernMenuItem>();
            hoverIndex = -1;
            float s = (float)ScaleFactor;
            float pad = 6 * s, rowH = 30 * s;
            float maxTextW = 120 * s;
            using (var mb = new Bitmap(1, 1))
            using (var mg = Graphics.FromImage(mb))
            using (var f = new Font("Microsoft YaHei UI", 13 * s, FontStyle.Regular, GraphicsUnit.Pixel)) {
                foreach (var it in items) {
                    if (!String.IsNullOrEmpty(it.Text)) maxTextW = Math.Max(maxTextW, mg.MeasureString(it.Text, f).Width);
                }
            }
            int w = (int)Math.Ceiling(maxTextW + 52 * s);
            int h = (int)Math.Ceiling(pad * 2 + items.Count * rowH);
            float y = pad;
            foreach (var it in items) {
                it.Bounds = new RectangleF(pad, y, w - pad * 2, rowH);
                y += rowH;
            }
            int x = anchorTopRight.X - 2;
            if (x + w > workArea.Right) x = Math.Max(workArea.Left, anchorTopLeft.X - w + 2);
            int py = Math.Max(workArea.Top, Math.Min(anchorTopRight.Y, workArea.Bottom - h));
            Bounds = new Rectangle(x, py, w, h);
            using (var shape = BarDesign.Round(new RectangleF(0, 0, w, h), 12 * s)) {
                var prev = Region; Region = new Region(shape); if (prev != null) prev.Dispose();
            }
            if (!Visible) Show();
            Native.SetWindowPos(Handle, new IntPtr(-1), x, py, w, h, 0x0010);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = (float)ScaleFactor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            var bg = Light ? Color.FromArgb(252, 252, 254) : Color.FromArgb(34, 35, 40);
            var border = Light ? Color.FromArgb(214, 214, 218) : Color.FromArgb(68, 70, 78);
            var hoverBg = Light ? Color.FromArgb(236, 238, 243) : Color.FromArgb(52, 54, 62);
            var ink = Light ? Color.FromArgb(29, 29, 31) : Color.FromArgb(245, 245, 247);
            var accent = Light ? Color.FromArgb(52, 199, 89) : Color.FromArgb(48, 209, 88);

            g.Clear(bg);
            using (var shape = BarDesign.Round(new RectangleF(.5f, .5f, Width - 1f, Height - 1f), 12 * s))
            using (var bp = new Pen(border, Math.Max(1f, s))) g.DrawPath(bp, shape);

            using (var font = new Font("Microsoft YaHei UI", 13 * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone()) {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                for (int i = 0; i < items.Count; i++) {
                    var it = items[i];
                    if (i == hoverIndex) {
                        using (var hp = BarDesign.Round(it.Bounds, 7 * s))
                        using (var hb = new SolidBrush(hoverBg)) g.FillPath(hb, hp);
                    }
                    if (it.Checked) {
                        float cx = it.Bounds.X + 13 * s, cy = it.Bounds.Y + it.Bounds.Height / 2f;
                        using (var cp = new Pen(accent, Math.Max(1.6f, 1.6f * s))) {
                            cp.StartCap = cp.EndCap = LineCap.Round; cp.LineJoin = LineJoin.Round;
                            g.DrawLines(cp, new[] { new PointF(cx - 3.5f * s, cy + 0.5f * s), new PointF(cx - 0.8f * s, cy + 3.2f * s), new PointF(cx + 4.2f * s, cy - 2.8f * s) });
                        }
                    }
                    var sz = g.MeasureString(it.Text, font, PointF.Empty, format);
                    using (var tb = new SolidBrush(ink)) g.DrawString(it.Text, font, tb, new PointF(it.Bounds.X + 26 * s, it.Bounds.Y + (it.Bounds.Height - sz.Height) / 2f), format);
                }
            }
        }
    }

    sealed class ModernMenu : Form
    {
        public bool Light;
        public double ScaleFactor = 1.25;
        public Action OnMenuClosed;
        readonly ModernSubMenu subMenu = new ModernSubMenu();
        readonly System.Windows.Forms.Timer closeGuard = new System.Windows.Forms.Timer { Interval = 90 };
        readonly System.Windows.Forms.Timer subDelayTimer = new System.Windows.Forms.Timer { Interval = 240 };
        List<ModernMenuItem> items = new List<ModernMenuItem>();
        int hoverIndex = -1;
        int openSubIndex = -1;

        public ModernMenu()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            subMenu.OnItemInvoked = delegate { CloseAll(); };
            subMenu.OnHoverEnter = delegate { subDelayTimer.Stop(); };
            subDelayTimer.Tick += delegate {
                subDelayTimer.Stop();
                if (!Visible) return;
                if (subMenu.Visible && subMenu.Bounds.Contains(Cursor.Position)) return;
                if (hoverIndex >= 0 && hoverIndex < items.Count && items[hoverIndex].Children != null && items[hoverIndex].Children.Count > 0) {
                    if (openSubIndex != hoverIndex) {
                        openSubIndex = hoverIndex;
                        var r = items[hoverIndex].Bounds;
                        var work = Screen.FromPoint(Location).WorkingArea;
                        subMenu.ShowAt(new Point(Left + (int)r.Right, Top + (int)r.Top - 4), new Point(Left + (int)r.Left, Top + (int)r.Top - 4), work, items[hoverIndex].Children, Light, ScaleFactor);
                        Invalidate();
                    }
                } else if (openSubIndex != -1) {
                    openSubIndex = -1;
                    subMenu.Hide();
                    Invalidate();
                }
            };
            closeGuard.Tick += delegate {
                closeGuard.Stop();
                if (!Visible) return;
                var fg = Native.GetForegroundWindow();
                if (fg != Handle && fg != subMenu.Handle) CloseAll();
            };
            Deactivate += delegate { closeGuard.Start(); };
            MouseMove += delegate(object sender, MouseEventArgs e) {
                int next = HitIndex(e.Location);
                if (next != hoverIndex) {
                    hoverIndex = next;
                    Cursor = (next >= 0 && !items[next].IsSeparator && items[next].SectionHeader == null) ? Cursors.Hand : Cursors.Default;
                    if (openSubIndex != -1) {
                        if (next == openSubIndex) subDelayTimer.Stop();
                        else subDelayTimer.Start();
                    } else if (next >= 0 && items[next].Children != null && items[next].Children.Count > 0) {
                        openSubIndex = next;
                        var r = items[next].Bounds;
                        var work = Screen.FromPoint(Location).WorkingArea;
                        subMenu.ShowAt(new Point(Left + (int)r.Right, Top + (int)r.Top - 4), new Point(Left + (int)r.Left, Top + (int)r.Top - 4), work, items[next].Children, Light, ScaleFactor);
                    }
                    Invalidate();
                }
            };
            MouseLeave += delegate {
                if (openSubIndex == -1 && hoverIndex != -1) { hoverIndex = -1; Cursor = Cursors.Default; Invalidate(); }
            };
            MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left) return;
                int idx = HitIndex(e.Location);
                if (idx < 0 || idx >= items.Count) return;
                var it = items[idx];
                if (it.IsSeparator || it.SectionHeader != null) return;
                if (it.Children != null && it.Children.Count > 0) {
                    openSubIndex = idx;
                    var r = it.Bounds;
                    var work = Screen.FromPoint(Location).WorkingArea;
                    subMenu.ShowAt(new Point(Left + (int)r.Right, Top + (int)r.Top - 4), new Point(Left + (int)r.Left, Top + (int)r.Top - 4), work, it.Children, Light, ScaleFactor);
                    return;
                }
                if (it.OnClick != null) {
                    var cb = it.OnClick;
                    if (it.IsToggle) {
                        it.Checked = !it.Checked;
                        Invalidate();
                        cb();
                    } else {
                        CloseAll();
                        cb();
                    }
                }
            };
        }

        public bool IsAnyVisible { get { return Visible || subMenu.Visible; } }

        public void CloseAll()
        {
            closeGuard.Stop(); subDelayTimer.Stop();
            openSubIndex = -1; hoverIndex = -1;
            if (subMenu.Visible) subMenu.Hide();
            if (Visible) Hide();
            if (OnMenuClosed != null) OnMenuClosed();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            closeGuard.Dispose(); subDelayTimer.Dispose(); subMenu.Close(); subMenu.Dispose();
            base.OnFormClosed(e);
        }

        int HitIndex(Point pt)
        {
            for (int i = 0; i < items.Count; i++) {
                var it = items[i];
                if (!it.IsSeparator && it.SectionHeader == null && it.Bounds.Contains(pt)) return i;
            }
            return -1;
        }

        public void ShowAt(Point screenPt, Rectangle workArea, List<ModernMenuItem> nextItems, bool light, double scale)
        {
            Light = light;
            ScaleFactor = Math.Max(1.0, Math.Min(3.0, scale));
            items = nextItems ?? new List<ModernMenuItem>();
            hoverIndex = -1; openSubIndex = -1;
            subMenu.Hide();
            float s = (float)ScaleFactor;
            float pad = 7 * s, rowH = 32 * s, sepH = 9 * s, hdrH = 22 * s;
            int w = (int)Math.Ceiling(256 * s);
            float y = pad;
            foreach (var it in items) {
                if (it.IsSeparator) { it.Bounds = new RectangleF(pad, y, w - pad * 2, sepH); y += sepH; }
                else if (it.SectionHeader != null) { it.Bounds = new RectangleF(pad, y, w - pad * 2, hdrH); y += hdrH; }
                else { it.Bounds = new RectangleF(pad, y, w - pad * 2, rowH); y += rowH; }
            }
            int h = (int)Math.Ceiling(y + pad);
            int x = Math.Max(workArea.Left + 4, Math.Min(screenPt.X, workArea.Right - w - 4));
            int py = screenPt.Y + h <= workArea.Bottom - 4 ? screenPt.Y : Math.Max(workArea.Top + 4, screenPt.Y - h);
            Bounds = new Rectangle(x, py, w, h);
            using (var shape = BarDesign.Round(new RectangleF(0, 0, w, h), 14 * s)) {
                var prev = Region; Region = new Region(shape); if (prev != null) prev.Dispose();
            }
            if (!Visible) Show();
            Native.SetWindowPos(Handle, new IntPtr(-1), x, py, w, h, 0x0010);
            Native.SetForegroundWindow(Handle);
            Invalidate();
        }

        void DrawIcon(Graphics g, string icon, float x, float cy, float s, Color col)
        {
            using (var p = new Pen(col, Math.Max(1.4f, 1.4f * s))) {
                p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                float r = 5.5f * s;
                if (icon == "refresh") {
                    g.DrawArc(p, x, cy - r, r * 2, r * 2, 35, 285);
                } else if (icon == "bucket") {
                    g.DrawEllipse(p, x, cy - r, r * 2, r * 2);
                    g.DrawEllipse(p, x + 3 * s, cy - 2.5f * s, 5 * s, 5 * s);
                } else if (icon == "skin") {
                    using (var gp = BarDesign.Round(new RectangleF(x, cy - r, r * 2, r * 2), 3 * s)) g.DrawPath(p, gp);
                } else if (icon == "pet") {
                    g.DrawRectangle(p, x + 1 * s, cy - 4 * s, 9 * s, 7 * s);
                    g.DrawLine(p, x + 3.5f * s, cy + 3 * s, x + 3.5f * s, cy + 5.5f * s);
                    g.DrawLine(p, x + 7.5f * s, cy + 3 * s, x + 7.5f * s, cy + 5.5f * s);
                } else if (icon == "theme") {
                    g.DrawEllipse(p, x + 1 * s, cy - 4.5f * s, 9 * s, 9 * s);
                } else if (icon == "bell") {
                    g.DrawArc(p, x + 1.5f * s, cy - 5 * s, 8 * s, 8 * s, 180, 180);
                    g.DrawLine(p, x + 1 * s, cy + 3 * s, x + 10 * s, cy + 3 * s);
                } else if (icon == "power") {
                    g.DrawArc(p, x + 1 * s, cy - 4.5f * s, 9 * s, 9 * s, -55, 290);
                    g.DrawLine(p, x + 5.5f * s, cy - 6 * s, x + 5.5f * s, cy - 1 * s);
                } else if (icon == "eye") {
                    g.DrawEllipse(p, x, cy - 3.5f * s, 11 * s, 7 * s);
                } else if (icon == "reset") {
                    g.DrawArc(p, x + 1 * s, cy - 4.5f * s, 9 * s, 9 * s, 140, 260);
                } else if (icon == "info") {
                    g.DrawEllipse(p, x + 0.5f * s, cy - 5 * s, 10 * s, 10 * s);
                    g.DrawLine(p, x + 5.5f * s, cy - 1 * s, x + 5.5f * s, cy + 3 * s);
                } else if (icon == "exit") {
                    g.DrawLine(p, x + 2 * s, cy - 4.5f * s, x + 2 * s, cy + 4.5f * s);
                    g.DrawLine(p, x + 5 * s, cy, x + 11 * s, cy);
                    g.DrawLines(p, new[] { new PointF(x + 8.5f * s, cy - 2.5f * s), new PointF(x + 11 * s, cy), new PointF(x + 8.5f * s, cy + 2.5f * s) });
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = (float)ScaleFactor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var bg = Light ? Color.FromArgb(252, 252, 254) : Color.FromArgb(34, 35, 40);
            var border = Light ? Color.FromArgb(214, 214, 218) : Color.FromArgb(68, 70, 78);
            var hoverBg = Light ? Color.FromArgb(236, 238, 243) : Color.FromArgb(52, 54, 62);
            var ink = Light ? Color.FromArgb(29, 29, 31) : Color.FromArgb(245, 245, 247);
            var muted = Light ? Color.FromArgb(124, 126, 134) : Color.FromArgb(148, 150, 158);
            var sepCol = Light ? Color.FromArgb(230, 232, 237) : Color.FromArgb(54, 56, 64);
            var pillBg = Light ? Color.FromArgb(232, 240, 254) : Color.FromArgb(48, 62, 86);
            var pillFg = Light ? Color.FromArgb(37, 99, 235) : Color.FromArgb(147, 197, 253);
            var danger = Light ? Color.FromArgb(220, 53, 69) : Color.FromArgb(255, 92, 88);
            var toggleOn = Light ? Color.FromArgb(52, 199, 89) : Color.FromArgb(59, 130, 246);
            var toggleOff = Light ? Color.FromArgb(210, 212, 218) : Color.FromArgb(72, 74, 84);

            g.Clear(bg);
            using (var shape = BarDesign.Round(new RectangleF(.5f, .5f, Width - 1f, Height - 1f), 14 * s))
            using (var bp = new Pen(border, Math.Max(1f, s))) g.DrawPath(bp, shape);

            using (var font = new Font("Microsoft YaHei UI", 13f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var smallFont = new Font("Microsoft YaHei UI", 11f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone()) {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                for (int i = 0; i < items.Count; i++) {
                    var it = items[i];
                    if (it.IsSeparator) {
                        float sy = it.Bounds.Y + it.Bounds.Height / 2f;
                        using (var sp = new Pen(sepCol, 1f)) g.DrawLine(sp, it.Bounds.X + 8 * s, sy, it.Bounds.Right - 8 * s, sy);
                        continue;
                    }
                    if (it.SectionHeader != null) {
                        var hsz = g.MeasureString(it.SectionHeader, smallFont, PointF.Empty, format);
                        using (var hb = new SolidBrush(muted)) g.DrawString(it.SectionHeader, smallFont, hb, new PointF(it.Bounds.X + 10 * s, it.Bounds.Y + (it.Bounds.Height - hsz.Height) / 2f + 1 * s), format);
                        continue;
                    }
                    if (i == hoverIndex || i == openSubIndex) {
                        using (var hp = BarDesign.Round(it.Bounds, 7 * s))
                        using (var hb = new SolidBrush(hoverBg)) g.FillPath(hb, hp);
                    }
                    Color textCol = it.Danger ? danger : ink;
                    Color iconCol = it.Danger ? danger : muted;
                    float cy = it.Bounds.Y + it.Bounds.Height / 2f;
                    if (!String.IsNullOrEmpty(it.Icon)) DrawIcon(g, it.Icon, it.Bounds.X + 11 * s, cy, s, iconCol);

                    var sz = g.MeasureString(it.Text, font, PointF.Empty, format);
                    using (var tb = new SolidBrush(textCol)) g.DrawString(it.Text, font, tb, new PointF(it.Bounds.X + 30 * s, it.Bounds.Y + (it.Bounds.Height - sz.Height) / 2f), format);

                    if (it.IsToggle) {
                        float tw = 30 * s, th = 17 * s;
                        float tx = it.Bounds.Right - tw - 10 * s, ty = cy - th / 2f;
                        using (var tp = BarDesign.Round(new RectangleF(tx, ty, tw, th), th / 2f))
                        using (var tb = new SolidBrush(it.Checked ? toggleOn : toggleOff)) g.FillPath(tb, tp);
                        float ks = th - 4 * s;
                        float kx = it.Checked ? (tx + tw - ks - 2 * s) : (tx + 2 * s);
                        using (var kb = new SolidBrush(Color.White)) g.FillEllipse(kb, kx, ty + 2 * s, ks, ks);
                    } else {
                        float rightX = it.Bounds.Right - 10 * s;
                        if (it.Children != null && it.Children.Count > 0) {
                            using (var ap = new Pen(muted, Math.Max(1.4f, 1.4f * s))) {
                                ap.StartCap = ap.EndCap = LineCap.Round; ap.LineJoin = LineJoin.Round;
                                g.DrawLines(ap, new[] { new PointF(rightX - 4 * s, cy - 3.5f * s), new PointF(rightX, cy), new PointF(rightX - 4 * s, cy + 3.5f * s) });
                            }
                            rightX -= 12 * s;
                        }
                        if (!String.IsNullOrEmpty(it.Badge)) {
                            var bsz = g.MeasureString(it.Badge, smallFont, PointF.Empty, format);
                            float bw = bsz.Width + 12 * s, bh = 19 * s;
                            float bx = rightX - bw, by = cy - bh / 2f;
                            using (var bp = BarDesign.Round(new RectangleF(bx, by, bw, bh), bh / 2f))
                            using (var bb = new SolidBrush(pillBg)) g.FillPath(bb, bp);
                            using (var btb = new SolidBrush(pillFg)) g.DrawString(it.Badge, smallFont, btb, new PointF(bx + 6 * s, by + (bh - bsz.Height) / 2f), format);
                        }
                    }
                }
            }
        }
    }

}
