using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace WinSetup
{
    static class Program
    {
        // 시험용 인자: --data-dir=<폴더>
        public static string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WinSetupManager");

        [STAThread]
        static int Main(string[] args)
        {
            foreach (string a in args)
            {
                if (a.StartsWith("--data-dir=")) DataDir = a.Substring(11);
                if (!a.StartsWith("--elevated=")) continue;
                DataDir = null;     // 관리자 쪽은 기록 파일을 만들지 않는다
                try { return Elevated.Serve(a.Substring(11), new RealSystem(), new DriverTool()); } catch { return 1; }
            }
            bool created;
            using (var mutex = new Mutex(true, "Local\\WinSetupManager.SingleInstance", out created))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (!created) { MessageBox.Show("이미 실행 중입니다.", "WinSetup Manager"); return 0; }
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    LogException(e.Exception);
                    MessageBox.Show("오류가 발생했습니다.\n" + e.Exception.Message, "WinSetup Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { LogException(e.ExceptionObject as Exception); };
                Application.Run(new MainForm(Env.Real(DataDir)));
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        public static void LogException(Exception ex)
        {
            if (ex == null || DataDir == null) return;
            try { Directory.CreateDirectory(DataDir); File.AppendAllText(Path.Combine(DataDir, "ErrorLog.txt"), "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + ex + "\r\n\r\n"); } catch { }
        }
    }
}
