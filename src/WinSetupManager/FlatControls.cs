using System.Drawing;
using System.Windows.Forms;

namespace WinSetup
{
    // 기본 Flat 버튼은 비활성 글자를 검게 그려 어두운 배경에서 보이지 않으므로 직접 그린다.
    static class FlatPaint
    {
        public static readonly Color DisabledInk = Color.FromArgb(92, 100, 111);

        public static void Draw(Graphics g, Control c, Color back, Color ink, bool focus)
        {
            using (var b = new SolidBrush(back)) g.FillRectangle(b, c.ClientRectangle);
            TextRenderer.DrawText(g, c.Text, c.Font, c.ClientRectangle, ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            if (focus)
                using (var p = new Pen(ink)) g.DrawRectangle(p, 1, 1, c.Width - 3, c.Height - 3);
        }
    }

    class FlatTextButton : Button
    {
        private bool hover;
        public Color HoverColor;
        protected override void OnMouseEnter(System.EventArgs e) { hover = true; base.OnMouseEnter(e); }
        protected override void OnMouseLeave(System.EventArgs e) { hover = false; base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            FlatPaint.Draw(e.Graphics, this, !Enabled && BackColor == Theme.Accent ? Theme.Track : hover && Enabled ? HoverColor : BackColor, Enabled ? ForeColor : FlatPaint.DisabledInk, Focused && ShowFocusCues);
        }
    }
}
