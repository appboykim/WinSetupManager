using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WinSetup
{
    enum Done { Ok, Reboot, Info, Fail }
    class Reply { public int Index; public Done Status; public string Text; }

    // 관리자 권한이 필요한 일만 따로 실행하는 쪽. 같은 EXE 를 --elevated=<파이프> 로 다시 띄운다.
    // 화면 쪽은 손님 계정 그대로 남으므로, 다른 관리자 계정으로 승인해도 설정이 엉뚱한 계정에 들어가지 않는다.
    //   SET  (대상, 원래 값, 바꿀 값)...   전부 성공하거나 전부 되돌린다
    //   ADD  <inf 경로>                    드라이버 설치
    //   EXPORT <폴더>                      드라이버 백업
    //   WU   <업데이트 ID>                 Windows 업데이트의 드라이버 설치
    static class Elevated
    {
        private static string Pack(string[] f) { return string.Join("\t", Array.ConvertAll(f, delegate(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); })); }
        private static string[] Unpack(string l) { return Array.ConvertAll(l.Split('\t'), delegate(string s) { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }); }

        public static void Atomic(ISystem sys, List<Part> parts)
        {
            foreach (Part p in parts) if (sys.Read(p.Target) != p.Before) throw new InvalidOperationException("확인한 뒤에 값이 바뀌어 적용하지 않았습니다. 다시 확인하세요.");
            var done = new List<Part>();
            try
            {
                foreach (Part p in parts)
                {
                    done.Add(p);
                    sys.Write(p.Target, p.After);
                    if (sys.Read(p.Target) != p.After) throw new IOException("값을 썼지만 바뀌지 않았습니다.");
                }
            }
            catch (Exception ex)
            {
                done.Reverse();
                bool ok = true;
                foreach (Part p in done) try { if (sys.Read(p.Target) != p.Before) { sys.Write(p.Target, p.Before); ok &= sys.Read(p.Target) == p.Before; } } catch { ok = false; }
                throw new IOException(ex.Message + (ok ? " 원래 값으로 되돌렸습니다." : " 일부 값을 되돌리지 못했습니다. 복원 화면에서 확인하세요."), ex);
            }
        }

        internal static Reply Execute(int index, string[] f, ISystem sys, DriverTool tool)
        {
            try
            {
                switch (f[0])
                {
                    case "SET":
                        if (f.Length < 4 || f.Length % 3 != 1) throw new ArgumentException("잘못된 요청입니다.");
                        var parts = new List<Part>();
                        for (int i = 1; i < f.Length; i += 3)
                        {
                            if (!Catalog.AdminAllowed(f[i], f[i + 1]) || !Catalog.AdminAllowed(f[i], f[i + 2])) throw new ArgumentException("허용하지 않는 요청입니다.");
                            parts.Add(new Part { Target = f[i], Before = f[i + 1], After = f[i + 2] });
                        }
                        Atomic(sys, parts);
                        return new Reply { Index = index, Status = Done.Ok, Text = "" };
                    case "ADD": return Mark(index, tool.Add(f[1]));
                    case "EXPORT": return Mark(index, tool.Export(f[1]));
                    case "WU": return Mark(index, tool.InstallUpdate(new Guid(f[1]).ToString()));
                    default: throw new ArgumentException("알 수 없는 요청입니다.");
                }
            }
            catch (Exception ex) { return new Reply { Index = index, Status = Done.Fail, Text = ex.Message }; }
        }
        private static Reply Mark(int index, Reply r) { r.Index = index; return r; }

        // 관리자 쪽
        public static int Serve(string pipe, ISystem sys, DriverTool tool)
        {
            using (var c = new NamedPipeClientStream(".", pipe, PipeDirection.InOut))
            {
                c.Connect(10000);
                var r = new StreamReader(c, Encoding.UTF8);
                var w = new StreamWriter(c, new UTF8Encoding(false)) { AutoFlush = true };
                var work = new List<string[]>();
                for (string l; (l = r.ReadLine()) != "END"; )
                {
                    if (l == null) return 1;    // 요청이 끝까지 오지 않았으면 아무것도 하지 않는다
                    work.Add(Unpack(l));
                }
                for (int i = 0; i < work.Count; i++)
                {
                    Reply a = Execute(i, work[i], sys, tool);
                    w.WriteLine(a.Index + "\t" + (int)a.Status + "\t" + Pack(new[] { a.Text }));
                }
                w.WriteLine("END");
                c.WaitForPipeDrain();
            }
            return 0;
        }

        // 화면 쪽. 문제가 없으면 null, 시작하지 못했거나 중간에 끊기면 이유.
        public static string Request(List<string[]> work, Action<Reply> reply) { return Request(work, reply, true); }
        internal static string Request(List<string[]> work, Action<Reply> reply, bool runas)
        {
            string name = "WinSetupManager." + Guid.NewGuid().ToString("N");
            using (var s = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                Process p;
                try { p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--elevated=" + name) { UseShellExecute = runas, Verb = runas ? "runas" : "", CreateNoWindow = !runas }); }
                catch (Win32Exception ex) { return ex.NativeErrorCode == 1223 ? "관리자 권한 요청을 취소했습니다." : "관리자 권한으로 실행하지 못했습니다. " + ex.Message; }
                IAsyncResult wait = s.BeginWaitForConnection(null, null);
                for (int i = 0; !wait.AsyncWaitHandle.WaitOne(500); i++)
                    if (i > 40 || p != null && HasExited(p)) return "관리자 권한 쪽과 연결하지 못했습니다.";
                try
                {
                    s.EndWaitForConnection(wait);
                    var w = new StreamWriter(s, new UTF8Encoding(false)) { AutoFlush = true };
                    var r = new StreamReader(s, Encoding.UTF8);
                    foreach (string[] f in work) w.WriteLine(Pack(f));
                    w.WriteLine("END");
                    for (string l; (l = r.ReadLine()) != null; )
                    {
                        if (l == "END") return null;
                        string[] f = l.Split('\t');
                        reply(new Reply { Index = int.Parse(f[0]), Status = (Done)int.Parse(f[1]), Text = Unpack(f[2])[0] });
                    }
                }
                catch (IOException) { }
                return "관리자 권한 작업이 중간에 끊겼습니다.";
            }
        }
        private static bool HasExited(Process p) { try { return p.HasExited; } catch { return false; } }
    }
}
