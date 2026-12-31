using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace WinSetup
{
    class Settings
    {
        public string Shop = "";
        private readonly string path;

        public Settings(string dir)
        {
            path = Path.Combine(dir, "settings.txt");
            try { foreach (string l in File.ReadAllLines(path, Encoding.UTF8)) if (l.StartsWith("SHOP=")) Shop = l.Substring(5); } catch { }
        }

        public void Save()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, "SHOP=" + Shop + "\r\n", Encoding.UTF8); } catch (Exception ex) { Program.LogException(ex); }
        }
    }

    class SettingsDialog : Form
    {
        public SettingsDialog(Settings st, float s)
        {
            Func<int, int, int, int, Rectangle> r = delegate(int x, int y, int w, int h) { return new Rectangle((int)(x * s), (int)(y * s), (int)(w * s), (int)(h * s)); };
            Text = "설정";
            Font = new Font("Malgun Gothic", 12 * s, GraphicsUnit.Pixel);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = r(0, 0, 360, 110).Size;
            var shop = new TextBox { Text = st.Shop, MaxLength = 40, Bounds = r(170, 17, 174, 24) };
            var ok = new Button { Text = "저장", DialogResult = DialogResult.OK, Bounds = r(168, 64, 84, 32) };
            var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, Bounds = r(260, 64, 84, 32) };
            var blog = new LinkLabel { Text = "공식 블로그", Bounds = r(16, 72, 100, 20) };
            ok.Click += delegate { st.Shop = shop.Text.Trim(); st.Save(); };
            blog.LinkClicked += delegate { try { Process.Start("https://blog.naver.com/pcpara"); } catch { } };
            Controls.AddRange(new Control[] { new Label { Text = "매장명 (보고서에 표시)", Bounds = r(16, 20, 150, 20) }, shop, ok, cancel, blog });
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }
}
