using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace WinSetup
{
    class ResultRow
    {
        public string Group = "", Name = "", Detail = "", Text = "";
        public Done Status;
        public string StatusText { get { return Status == Done.Ok ? "완료" : Status == Done.Reboot ? "재시작 필요" : Status == Done.Info ? "바꾸지 않음" : "실패"; } }
    }

    // 화면이 바깥과 만나는 곳. 시험에서는 전부 가짜로 바꾼다.
    class Env
    {
        public ISystem Sys;
        public string DataDir, DriverDir, PcId, UserId, HardwareId, Model, Account;
        public bool IsAdmin;
        public Func<List<StartupEntry>> Startups;
        public Func<List<string>> InstalledPrograms;
        public Func<DeviceScan> Devices;
        public Func<ProgramInfo, int> Install;
        public Func<bool> WingetReady;
        public Func<List<string[]>, Action<Reply>, string> Elevate;
        public Func<List<Device>, Dictionary<string, List<Candidate>>> SearchUpdates;
        public Action Refresh;
        public string BackupDir { get { return Path.Combine(DataDir, "backups"); } }

        private static string Hash(string s)
        {
            using (SHA256 h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(s)), 0, 8).Replace("-", "");
        }

        private static string Wmi(string cls, string prop)
        {
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT " + prop + " FROM " + cls))
                    foreach (ManagementObject o in q.Get()) return (Convert.ToString(o[prop]) ?? "").Trim();
            }
            catch { }
            return "";
        }

        public static Env Real(string dataDir)
        {
            WindowsIdentity me = WindowsIdentity.GetCurrent();
            var e = new Env { Sys = new RealSystem(), DataDir = dataDir, DriverDir = Path.Combine(Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath), "Drivers") };
            e.Account = Environment.UserName;
            e.IsAdmin = new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);
            e.UserId = Hash(me.User.Value);
            string guid = "";
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography")) if (k != null) guid = k.GetValue("MachineGuid") as string ?? "";
            e.PcId = Hash(guid);
            // 재설치해도 바뀌지 않는 메인보드 값. 제조사가 비워 둔 PC 는 같은 PC 인지 알 수 없다고 본다.
            string uuid = Wmi("Win32_ComputerSystemProduct", "UUID");
            e.HardwareId = uuid.Replace("-", "").Trim('F', '0').Length < 8 ? "" : Hash(uuid + Wmi("Win32_BaseBoard", "SerialNumber"));
            e.Model = (Wmi("Win32_BaseBoard", "Manufacturer") + " " + Wmi("Win32_BaseBoard", "Product")).Trim();
            if (e.Model.Length == 0) e.Model = "PC";
            e.Startups = Startup.Scan;
            e.InstalledPrograms = Winget.InstalledNames;
            e.Devices = DeviceScan.Run;
            e.Install = delegate(ProgramInfo p) { return Winget.Install(p, dataDir); };
            e.WingetReady = delegate { return File.Exists(Winget.Exe); };
            e.SearchUpdates = UpdateDrivers.Find;
            e.Refresh = Shell.Refresh;
            e.Elevate = delegate(List<string[]> work, Action<Reply> reply)
            {
                if (!e.IsAdmin) return Elevated.Request(work, reply);
                var tool = new DriverTool();
                for (int i = 0; i < work.Count; i++) reply(Elevated.Execute(i, work[i], e.Sys, tool));
                return null;
            };
            return e;
        }
    }

    static class Engine
    {
        // 백업을 먼저 저장한다. 저장하지 못하면 예외가 나고 아무것도 바뀌지 않는다.
        public static List<ResultRow> Apply(Env env, List<Change> changes, string kind, Action<string> say)
        {
            var rows = new List<ResultRow>();
            if (changes.Count == 0) return rows;
            say("원래 값을 백업하는 중");
            foreach (Change c in changes) foreach (Part p in c.Parts) if (env.Sys.Read(p.Target) != p.Before) throw new InvalidOperationException("확인한 뒤에 '" + c.Label + "' 값이 바뀌어 적용하지 않았습니다. 다시 확인하세요.");
            Backup.Save(env.BackupDir, kind, env.PcId, env.UserId, changes);

            var admin = new List<Change>();
            var command = new List<string> { "SET" };
            foreach (Change c in changes)
            {
                var row = new ResultRow { Group = kind == "복원" ? "설정 복원" : "설정", Name = c.Label, Detail = c.BeforeText + " → " + c.AfterText };
                rows.Add(row);
                if (c.Admin) { admin.Add(c); foreach (Part p in c.Parts) command.AddRange(new[] { p.Target, p.Before, p.After }); continue; }
                say(c.Label + " 적용 중");
                try { Elevated.Atomic(env.Sys, c.Parts); }
                catch (Exception ex) { row.Status = Done.Fail; row.Text = ex.Message; }
            }
            string error = null;
            if (admin.Count > 0)
            {
                say("관리자 권한을 기다리는 중");
                bool got = false;
                error = env.Elevate(new List<string[]> { command.ToArray() }, delegate(Reply r) { got = true; if (r.Status == Done.Fail) error = r.Text; }) ?? error;
                if (!got && error == null) error = "관리자 권한 작업의 결과를 받지 못했습니다.";
            }
            env.Refresh();
            // 실제로 바뀌었는지는 다시 읽은 값으로만 판단한다.
            for (int i = 0; i < changes.Count; i++)
            {
                if (rows[i].Status == Done.Fail) continue;
                if (changes[i].Parts.TrueForAll(delegate(Part p) { return env.Sys.Read(p.Target) == p.After; })) continue;
                rows[i].Status = Done.Fail;
                rows[i].Text = (changes[i].Admin ? error : null) ?? "적용 뒤에 다시 읽은 값이 다릅니다.";
            }
            return rows;
        }

        public static List<ResultRow> InstallPrograms(Env env, List<ProgramInfo> programs, Func<bool> cancelled, Action<string> say)
        {
            var rows = new List<ResultRow>();
            for (int i = 0; i < programs.Count; i++)
            {
                ProgramInfo p = programs[i];
                var row = new ResultRow { Group = "프로그램 설치", Name = p.Name, Detail = p.Id };
                rows.Add(row);
                if (cancelled()) { row.Status = Done.Info; row.Text = "중단해서 설치하지 않았습니다."; continue; }
                say(p.Name + " 설치 중 (" + (i + 1) + "/" + programs.Count + ")");
                try { row.Text = Winget.Explain(env.Install(p), out row.Status); }
                catch (Exception ex) { row.Status = Done.Fail; row.Text = ex.Message; }
            }
            return rows;
        }

        // names 와 commands 는 같은 순서. devices 는 설치 뒤 상태를 확인할 장치(없으면 null).
        public static List<ResultRow> InstallDrivers(Env env, List<string> names, List<string[]> commands, List<Device> devices, Action<string> say)
        {
            var rows = names.ConvertAll(delegate(string n) { return new ResultRow { Group = "드라이버 설치", Name = n, Status = Done.Fail }; });
            // 같은 드라이버가 여러 장치에 맞으면 한 번만 설치한다.
            var work = new List<string[]>();
            var map = new List<int>();
            foreach (string[] c in commands)
            {
                int at = work.FindIndex(delegate(string[] w) { return w[0] == c[0] && w[1] == c[1]; });
                if (at < 0) { at = work.Count; work.Add(c); }
                map.Add(at);
            }
            say("관리자 권한을 기다리는 중");
            string error = env.Elevate(work, delegate(Reply r)
            {
                for (int i = 0; i < rows.Count; i++) if (map[i] == r.Index) { rows[i].Status = r.Status; rows[i].Text = r.Text; }
                say("드라이버 설치 중 (" + (r.Index + 1) + "/" + work.Count + " 완료)");
            });
            foreach (ResultRow r in rows) if (r.Status == Done.Fail && r.Text.Length == 0) r.Text = error ?? "결과를 받지 못했습니다.";
            say("장치 상태를 다시 확인하는 중");
            DeviceScan scan = env.Devices();
            for (int i = 0; i < rows.Count; i++)
            {
                if (devices[i] == null || rows[i].Status == Done.Fail) continue;
                Device now = scan.Problems.Find(delegate(Device d) { return d.Id == devices[i].Id; });
                if (scan.Error != null) rows[i].Text += " 장치 상태는 N/A입니다.";
                else if (now != null && now.NeedsDriver && rows[i].Status != Done.Reboot) { rows[i].Status = Done.Fail; rows[i].Text += " 하지만 장치는 아직 '" + now.StateText() + "' 상태입니다."; }
            }
            return rows;
        }

        public static ResultRow BackupDrivers(Env env, string parent, DateTime time, Func<int> installed, Action<string> say)
        {
            var row = new ResultRow { Group = "드라이버 백업", Name = env.Model, Status = Done.Fail };
            try
            {
                string dir = Path.Combine(parent, DriverBackup.FolderName(env.Model, time));
                row.Detail = dir;
                Directory.CreateDirectory(dir);
                say("드라이버를 백업하는 중. 몇 분 걸릴 수 있습니다");
                Reply got = null;
                string error = env.Elevate(new List<string[]> { new[] { "EXPORT", dir } }, delegate(Reply r) { got = r; });
                int n = Inf.Files(dir, "*.inf").Count, want = installed();
                if (error != null || got == null || got.Status == Done.Fail || n == 0)
                {
                    row.Text = error ?? (got != null && got.Text.Length > 0 ? got.Text : "백업된 드라이버가 없습니다.");
                    if (n == 0) try { Directory.Delete(dir); } catch { }
                    else row.Text += " " + n + "개만 저장됐습니다.";
                    return row;
                }
                new DriverBackup { Dir = dir, Pc = env.HardwareId, Model = env.Model, Date = time.ToString("yyyy-MM-dd HH:mm"), Count = n }.Save();
                row.Status = n < want ? Done.Fail : Done.Ok;
                row.Text = n < want ? "설치된 " + want + "개 가운데 " + n + "개만 저장됐습니다." : n + "개를 저장했습니다.";
            }
            catch (Exception ex) { row.Text = ex.Message; }
            return row;
        }

        // Windows 에 추가로 설치된 드라이버 수
        public static int InstalledDrivers() { return Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF"), "oem*.inf").Length; }
    }

    static class Winget
    {
        public static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");

        public static List<string> InstalledNames()
        {
            const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            var l = new List<string>();
            foreach (RegistryKey root in new[] { Registry.LocalMachine, Registry.CurrentUser })
                foreach (string p in new[] { path, path.Replace("SOFTWARE\\", "SOFTWARE\\WOW6432Node\\") })
                    using (RegistryKey k = root.OpenSubKey(p))
                    {
                        if (k == null) continue;
                        foreach (string n in k.GetSubKeyNames())
                            try { using (RegistryKey s = k.OpenSubKey(n)) { string d = s.GetValue("DisplayName") as string; if (d != null) l.Add(d); } } catch { }
                    }
            return l;
        }

        internal static string Args(ProgramInfo p)
        {
            return "install --id \"" + p.Id + "\" --exact --source winget --silent --no-upgrade --accept-package-agreements --accept-source-agreements --disable-interactivity";
        }

        // 손님 계정 권한 그대로 실행한다. 관리자 권한이 필요한 설치 파일은 각자 권한을 묻는다.
        public static int Install(ProgramInfo p, string logDir)
        {
            Directory.CreateDirectory(logDir);
            using (var log = new StreamWriter(Path.Combine(logDir, "winget.log"), true, Encoding.UTF8))
            using (var proc = new Process())
            {
                log.WriteLine("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + p.Id);
                proc.StartInfo = new ProcessStartInfo(Exe, Args(p)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
                DataReceivedEventHandler h = delegate(object s, DataReceivedEventArgs e) { if (e.Data != null && e.Data.Trim().Length > 3 && e.Data.IndexOf('█') < 0 && e.Data.IndexOf('▒') < 0) lock (log) log.WriteLine(e.Data.Trim()); };
                proc.OutputDataReceived += h;
                proc.ErrorDataReceived += h;
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                proc.WaitForExit();
                lock (log) log.WriteLine("코드 0x" + proc.ExitCode.ToString("X8"));
                return proc.ExitCode;
            }
        }

        internal static string Explain(int code, out Done status)
        {
            status = Done.Fail;
            switch (unchecked((uint)code))
            {
                case 0: status = Done.Ok; return "설치했습니다.";
                case 0x8A150061: case 0x8A15010D: case 0x8A15002B: status = Done.Info; return "이미 설치되어 있습니다.";
                case 0x8A150109: case 0x8A15010B: status = Done.Reboot; return "설치했습니다. 재시작해야 끝납니다.";
                case 0x8A15010A: return "재시작한 뒤 다시 설치하세요.";
                case 0x8A15010C: return "설치 중에 취소했습니다.";
                case 0x8A150008: case 0x8A150107: return "내려받지 못했습니다. 인터넷 연결을 확인하세요.";
                case 0x8A150011: return "받은 파일이 winget에 등록된 것과 달라 설치하지 않았습니다. 제조사 사이트에서 받으세요.";
                case 0x8A150014: return "winget 목록에서 찾지 못했습니다.";
                case 0x8A150101: return "프로그램이 실행 중입니다. 끄고 다시 설치하세요.";
                case 0x8A150102: return "다른 설치가 진행 중입니다. 끝난 뒤 다시 하세요.";
                case 0x8A150105: return "디스크 공간이 부족합니다.";
                case 0x8A15010F: return "회사 정책이 설치를 막았습니다.";
                default: return "설치하지 못했습니다. winget 코드 0x" + code.ToString("X8");
            }
        }
    }

    static class Shell
    {
        [DllImport("shell32.dll")] private static extern void SHChangeNotify(int ev, int flags, IntPtr a, IntPtr b);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeoutW(IntPtr h, int msg, IntPtr w, string l, int flags, int timeout, out IntPtr result);

        public static void Refresh()
        {
            IntPtr r;
            SHChangeNotify(0x08000000, 0x1000, IntPtr.Zero, IntPtr.Zero);
            SendMessageTimeoutW(new IntPtr(0xffff), 0x1A, IntPtr.Zero, "ShellState", 2, 1000, out r);
        }
    }
}
