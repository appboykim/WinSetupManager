using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WinSetup
{
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(20, 23, 28), Panel = Color.FromArgb(28, 33, 40), Track = Color.FromArgb(42, 49, 59);
        public static readonly Color Ink = Color.FromArgb(232, 234, 237), Muted = Color.FromArgb(154, 163, 174);
        public static readonly Color Ok = Color.FromArgb(76, 195, 138), Bad = Color.FromArgb(242, 106, 94), Warn = Color.FromArgb(232, 176, 75), Accent = Color.FromArgb(47, 111, 222), Pick = Color.FromArgb(126, 172, 255);
        public static Color Of(Done d) { return d == Done.Ok ? Ok : d == Done.Reboot ? Warn : d == Done.Fail ? Bad : Muted; }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr h, string app, string ids);
        // 어두운 스크롤바. 지원하지 않는 Windows 에서는 기본 모양으로 남는다.
        public static void DarkScroll(Control c) { c.HandleCreated += delegate { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } }; }
    }

    class Row
    {
        public string Name = "", Sub = "", Now = "", Next = "";
        public Color NowColor = Theme.Muted, NextColor = Theme.Muted;
        public bool Header;
        public Action Act;      // 누르면 할 일. 없으면 보기만 하는 줄
        public Row() { }
        public static Row Head(string text) { return new Row { Name = text, Header = true }; }
        // 화면 읽기 프로그램이 읽는 글
        public override string ToString() { return Name + (Now.Length > 0 ? ", 지금 " + Now : "") + (Next.Length > 0 ? ", " + Next : "") + (Sub.Length > 0 ? ", " + Sub : ""); }
    }

    // 이름 | 지금 값 | 바꿀 값
    class RowList : ListBox
    {
        private readonly float s;
        private readonly Font small, bold;
        private readonly ToolTip tip = new ToolTip();
        private int tipIndex = -1;
        public float Col1 = 0.40f, Col2 = 0.64f;

        public RowList(float scale)
        {
            s = scale;
            small = new Font("Malgun Gothic", 11 * s, GraphicsUnit.Pixel);
            bold = new Font("Malgun Gothic", 11.5f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            Font = new Font("Malgun Gothic", 12.5f * s, GraphicsUnit.Pixel);
            DrawMode = DrawMode.OwnerDrawVariable;
            BorderStyle = BorderStyle.None;
            IntegralHeight = false;
            BackColor = Theme.Panel;
            ForeColor = Theme.Ink;
            Theme.DarkScroll(this);
        }

        public void Fill(List<Row> rows)
        {
            int top = TopIndex, sel = SelectedIndex;
            BeginUpdate();
            Items.Clear();
            foreach (Row r in rows) Items.Add(r);
            if (sel >= 0 && sel < Items.Count) SelectedIndex = sel;
            if (top >= 0 && top < Items.Count) TopIndex = top;
            EndUpdate();
        }

        public Point MenuPoint()
        {
            Rectangle r = GetItemRectangle(Math.Max(0, SelectedIndex));
            return new Point(r.X + (int)(r.Width * Col2), r.Bottom);
        }

        private void Act() { var r = SelectedItem as Row; if (r != null && r.Act != null) r.Act(); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = IndexFromPoint(e.Location);
            if (e.Button == MouseButtons.Left && i >= 0 && i < Items.Count && GetItemRectangle(i).Contains(e.Location)) { SelectedIndex = i; Act(); }
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; Act(); }
            base.OnKeyDown(e);
        }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || base.IsInputKey(k); }

        // 잘린 글은 마우스를 올려서 볼 수 있다.
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = IndexFromPoint(e.Location);
            if (i == tipIndex) return;
            tipIndex = i;
            var r = i >= 0 && i < Items.Count ? (Row)Items[i] : null;
            tip.SetToolTip(this, r == null || r.Header ? "" : r.Name + (r.Now.Length > 0 ? "\n" + r.Now : "") + (r.Next.Length > 0 ? "\n" + r.Next : "") + (r.Sub.Length > 0 ? "\n" + r.Sub : ""));
        }

        protected override void OnMeasureItem(MeasureItemEventArgs e)
        {
            var r = (Row)Items[e.Index];
            e.ItemHeight = (int)((r.Header ? 28 : r.Sub.Length > 0 ? 42 : 26) * s);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            var r = (Row)Items[e.Index];
            Rectangle b = e.Bounds;
            bool on = (e.State & DrawItemState.Selected) != 0 && !r.Header && Focused;
            using (var br = new SolidBrush(on ? Theme.Track : Theme.Panel)) e.Graphics.FillRectangle(br, b);
            if (on) using (var br = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(br, b.X, b.Y, (int)(3 * s), b.Height);
            const TextFormatFlags f = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int x = b.X + (int)(12 * s), x1 = b.X + (int)(b.Width * Col1), x2 = b.X + (int)(b.Width * Col2), gap = (int)(10 * s), h = (int)(18 * s), y = b.Y + (int)(4 * s);
            if (r.Header) { TextRenderer.DrawText(e.Graphics, r.Name, bold, new Rectangle(x, b.Y + (int)(8 * s), b.Width - 2 * gap, h), Theme.Muted, f); return; }
            bool wide = r.Now.Length == 0 && r.Next.Length == 0;
            TextRenderer.DrawText(e.Graphics, r.Name, Font, new Rectangle(x, y, (wide ? b.Right : x1) - x - gap, h), Theme.Ink, f);
            TextRenderer.DrawText(e.Graphics, r.Now, Font, new Rectangle(x1, y, x2 - x1 - gap, h), r.NowColor, f);
            TextRenderer.DrawText(e.Graphics, r.Next, Font, new Rectangle(x2, y, b.Right - x2 - gap, h), r.NextColor, f);
            if (r.Sub.Length > 0) TextRenderer.DrawText(e.Graphics, r.Sub, small, new Rectangle(x, b.Y + (int)(22 * s), b.Width - x - gap, (int)(16 * s)), Theme.Muted, f);
        }
    }

    class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Track; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Track; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Track; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Track; } }
        public override Color MenuItemSelected { get { return Theme.Accent; } }
        public override Color MenuItemBorder { get { return Theme.Accent; } }
        public override Color MenuBorder { get { return Theme.Muted; } }
    }

    // 적용 전 확인과 적용 결과에 함께 쓴다.
    class ListDialog : Form
    {
        // 목록을 지우고 그리는 사이가 깜빡여 보이지 않게 한 번에 그린다. WS_EX_COMPOSITED 는 최상위 창에만 쓸 수 있다.
        protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; p.ExStyle |= 0x02000000; return p; } }

        public ListDialog(string title, string note, List<Row> rows, string agree, string ok, float s)
        {
            Func<int, int, int, int, Rectangle> r = delegate(int x, int y, int w, int h) { return new Rectangle((int)(x * s), (int)(y * s), (int)(w * s), (int)(h * s)); };
            Text = title;
            Font = new Font("Malgun Gothic", 12 * s, GraphicsUnit.Pixel);
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = r(0, 0, 700, 470).Size;
            var list = new RowList(s) { Bounds = r(14, 14, 672, 322), AccessibleName = title };
            list.Fill(rows);
            var text = new Label { Text = note, Bounds = r(14, 344, 672, 54), ForeColor = Theme.Muted, UseMnemonic = false };
            var yes = new FlatTextButton { Text = ok, DialogResult = DialogResult.OK, Bounds = r(562, 424, 124, 34), BackColor = Theme.Accent, HoverColor = Color.FromArgb(70, 130, 235), ForeColor = Color.White, Font = new Font(Font, FontStyle.Bold) };
            Controls.AddRange(new Control[] { list, text, yes });
            if (ok == "닫기") { AcceptButton = CancelButton = yes; ActiveControl = yes; return; }
            var no = new FlatTextButton { Text = "취소", DialogResult = DialogResult.Cancel, Bounds = r(470, 424, 84, 34), BackColor = Theme.Bg, HoverColor = Theme.Panel, ForeColor = Theme.Ink };
            Controls.Add(no);
            CancelButton = no;
            ActiveControl = no;
            if (agree == null) return;
            var check = new CheckBox { Text = agree, Bounds = r(16, 398, 560, 22), ForeColor = Theme.Ink };
            yes.Enabled = false;
            check.CheckedChanged += delegate { yes.Enabled = check.Checked; yes.Invalidate(); };
            Controls.Add(check);
        }
    }
}
