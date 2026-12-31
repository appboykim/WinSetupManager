using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinSetup
{
    class Device
    {
        public string Id = "", Name = "", Class = "";
        public int Code;
        public bool Basic;                              // 기본 디스플레이 드라이버로 동작 중
        public string[] HardwareIds = new string[0];    // 앞쪽이 더 정확한 ID
        public bool NeedsDriver { get { return Basic || Code != 0 && Code != 22 && Code != 45 && Code != 14; } }

        // 드라이버는 대개 제조사와 장치 번호(VEN+DEV, VID+PID)까지만 적는다. 그 ID 가 호환 ID 쪽에 있는 PC 가 많아 함께 본다.
        // 종류만 나타내는 호환 ID(CC_0200 등)는 다른 장치의 드라이버가 걸릴 수 있어 뺀다.
        public static string[] Ids(string[] hardware, string[] compatible)
        {
            var l = new List<string>(hardware ?? new string[0]);
            foreach (string c in compatible ?? new string[0]) if (Regex.IsMatch(c, @"[\\&](VEN_[^&]+&DEV_|VID_[^&]+&PID_)", RegexOptions.IgnoreCase) && !l.Contains(c)) l.Add(c);
            return l.ToArray();
        }

        public string StateText()
        {
            if (Basic && Code == 0) return "그래픽 드라이버 없음";
            switch (Code)
            {
                case 1: case 18: return "드라이버 다시 설치 필요";
                case 10: return "시작할 수 없음";
                case 14: return "재시작 필요";
                case 22: return "사용 안 함으로 설정됨";
                case 28: return "드라이버 없음";
                case 31: case 32: case 37: case 39: return "드라이버를 불러오지 못함";
                case 43: return "장치가 문제를 보고함";
                case 52: return "서명을 확인할 수 없는 드라이버";
                default: return "문제 있음";
            }
        }
    }

    class DeviceScan
    {
        public int Total;
        public string Error;
        public List<Device> Problems = new List<Device>();

        public static DeviceScan Run()
        {
            var r = new DeviceScan();
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT DeviceID, Name, PNPClass, ConfigManagerErrorCode, HardwareID, CompatibleID, Service FROM Win32_PnPEntity"))
                    foreach (ManagementObject o in q.Get())
                    {
                        r.Total++;
                        var d = new Device { Id = o["DeviceID"] as string ?? "", Name = o["Name"] as string ?? "", Class = o["PNPClass"] as string ?? "", Code = Convert.ToInt32(o["ConfigManagerErrorCode"] ?? 0), HardwareIds = Device.Ids(o["HardwareID"] as string[], o["CompatibleID"] as string[]) };
                        d.Basic = d.Class == "Display" && "BasicDisplay".Equals(o["Service"] as string, StringComparison.OrdinalIgnoreCase);
                        if (d.Name.Length == 0) d.Name = "알 수 없는 장치";
                        if (d.Code != 0 || d.Basic) r.Problems.Add(d);
                        o.Dispose();
                    }
                if (r.Total == 0) r.Error = "장치 목록이 비어 있습니다.";
            }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }
    }

    // INF 는 후보를 고르는 데만 읽는다. 맞는지, 서명이 있는지는 설치할 때 Windows 가 판단한다.
    class Inf
    {
        public string Path = "", Class = "", Provider = "", Version = "";
        public DateTime Date;
        public HashSet<string> Ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 펌웨어는 잘못 쓰면 장치가 고장 날 수 있어 설치하지 않는다.
        public bool Firmware { get { return Class.Equals("Firmware", StringComparison.OrdinalIgnoreCase); } }

        public static string Arch()
        {
            string a = (Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "").ToLowerInvariant();
            return a;
        }

        public static int Build()
        {
            int n;
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                return k != null && int.TryParse(k.GetValue("CurrentBuildNumber") as string, out n) ? n : 0;
        }

        // 예: NTamd64.10.0...22000 = NT[구조].[주].[부].[제품].[묶음].[빌드]
        internal static bool Applies(string deco, string arch, int build)
        {
            if (!deco.StartsWith("NT", StringComparison.OrdinalIgnoreCase)) return false;
            string[] p = deco.Substring(2).Split('.');
            string a = p[0].ToLowerInvariant();
            if (a != arch && !(a == "" && arch == "x86")) return false;
            int major = Num(p, 1), minor = Num(p, 2), product = Num(p, 3), b = Num(p, 5);
            if (major > 10 || major == 10 && minor > 0) return false;
            return product <= 1 && (b <= 0 || build == 0 || b <= build);
        }
        private static int Num(string[] p, int i)
        {
            if (i >= p.Length || p[i].Length == 0) return 0;
            int n;
            bool hex = p[i].StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            return int.TryParse(hex ? p[i].Substring(2) : p[i], hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        private static string Clean(string l)
        {
            bool q = false;
            for (int i = 0; i < l.Length; i++) { if (l[i] == '"') q = !q; else if (l[i] == ';' && !q) return l.Substring(0, i).Trim(); }
            return l.Trim();
        }

        public static Inf Parse(string text, string arch, int build)
        {
            var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            List<string> cur = null;
            string carry = "";
            foreach (string raw in text.Split('\n'))
            {
                string l = carry + Clean(raw);
                carry = "";
                if (l.EndsWith("\\")) { carry = l.Substring(0, l.Length - 1); continue; }
                if (l.StartsWith("[") && l.IndexOf(']') > 0)
                {
                    string n = l.Substring(1, l.IndexOf(']') - 1).Trim();
                    if (!sections.TryGetValue(n, out cur)) sections[n] = cur = new List<string>();
                }
                else if (l.Length > 0 && cur != null) cur.Add(l);
            }
            var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in Pairs(sections, "Strings")) strings[kv.Key] = kv.Value.Trim('"');
            var inf = new Inf();
            foreach (var kv in Pairs(sections, "Version"))
            {
                string v = kv.Value.Trim('"');
                if (v.Length > 2 && v[0] == '%' && v[v.Length - 1] == '%') { string s; if (strings.TryGetValue(v.Trim('%'), out s)) v = s; }
                if (kv.Key.Equals("Class", StringComparison.OrdinalIgnoreCase)) inf.Class = v;
                else if (kv.Key.Equals("Provider", StringComparison.OrdinalIgnoreCase)) inf.Provider = v;
                else if (kv.Key.Equals("DriverVer", StringComparison.OrdinalIgnoreCase))
                {
                    string[] p = v.Split(',');
                    DateTime.TryParseExact(p[0].Trim(), new[] { "M/d/yyyy", "M-d-yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out inf.Date);
                    if (p.Length > 1) inf.Version = p[1].Trim();
                }
            }
            List<string> makers;
            if (!sections.TryGetValue("Manufacturer", out makers)) return inf;
            foreach (string m in makers)
            {
                string[] p = Array.ConvertAll(m.Substring(m.IndexOf('=') + 1).Split(','), delegate(string s) { return s.Trim().Trim('"'); });
                for (int i = 0; i < p.Length; i++)
                {
                    if (i == 0 ? p.Length > 1 || arch != "x86" : !Applies(p[i], arch, build)) continue;
                    List<string> models;
                    if (!sections.TryGetValue(i == 0 ? p[0] : p[0] + "." + p[i], out models)) continue;
                    foreach (string l in models)
                    {
                        string[] f = l.Substring(l.LastIndexOf('=') + 1).Split(',');
                        for (int j = 1; j < f.Length; j++) { string id = f[j].Trim().Trim('"'); if (id.Length > 0) inf.Ids.Add(id); }
                    }
                }
            }
            return inf;
        }

        private static IEnumerable<KeyValuePair<string, string>> Pairs(Dictionary<string, List<string>> s, string name)
        {
            List<string> l;
            if (!s.TryGetValue(name, out l)) yield break;
            foreach (string x in l) { int i = x.IndexOf('='); if (i > 0) yield return new KeyValuePair<string, string>(x.Substring(0, i).Trim(), x.Substring(i + 1).Trim()); }
        }

        private static string ReadText(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            if (b.Length > 3 && b[0] != 0 && b[1] == 0) return Encoding.Unicode.GetString(b);   // BOM 없는 UTF-16
            using (var r = new StreamReader(new MemoryStream(b), Encoding.Default, true)) return r.ReadToEnd();
        }

        public static List<Inf> Scan(string root)
        {
            var l = new List<Inf>();
            string arch = Arch();
            int build = Build();
            foreach (string f in Files(root, "*.inf"))
                try
                {
                    if (!f.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) || new FileInfo(f).Length > 20 * 1024 * 1024) continue;
                    Inf i = Parse(ReadText(f), arch, build);
                    i.Path = f;
                    l.Add(i);
                }
                catch (Exception ex) { Program.LogException(ex); }
            return l;
        }

        // 읽지 못하는 폴더는 건너뛴다. 정션은 따라가지 않는다.
        public static List<string> Files(string root, string pattern)
        {
            var l = new List<string>();
            try
            {
                l.AddRange(Directory.GetFiles(root, pattern));
                foreach (string d in Directory.GetDirectories(root))
                    if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0) l.AddRange(Files(d, pattern));
            }
            catch (Exception) { }
            return l;
        }
    }

    // 장치 하나에 설치할 수 있는 드라이버
    class Candidate
    {
        public string Title = "", Source = "";
        public string[] Command;
        public int Rank;            // 장치 하드웨어 ID 의 순서. 작을수록 정확하다.
        public DateTime Date;

        public static List<Candidate> Match(Device d, List<Inf> infs)
        {
            var l = new List<Candidate>();
            var seen = new HashSet<string>();
            foreach (Inf i in infs)
            {
                if (i.Firmware) continue;
                int rank = Array.FindIndex(d.HardwareIds, delegate(string id) { return i.Ids.Contains(id); });
                if (rank < 0) continue;
                string title = (i.Provider.Length > 0 ? i.Provider : "제조사 N/A") + " " + (i.Version.Length > 0 ? i.Version : "버전 N/A") + (i.Date.Year > 1 ? " (" + i.Date.ToString("yyyy-MM-dd") + ")" : "");
                if (!seen.Add(System.IO.Path.GetFileName(i.Path).ToLowerInvariant() + title)) continue;     // 여러 백업에 든 같은 드라이버
                l.Add(new Candidate { Title = title, Source = i.Path, Rank = rank, Date = i.Date, Command = new[] { "ADD", i.Path } });
            }
            Sort(l);
            return l;
        }

        public static void Sort(List<Candidate> l)
        {
            l.Sort(delegate(Candidate a, Candidate b) { int c = a.Rank.CompareTo(b.Rank); return c != 0 ? c : b.Date.CompareTo(a.Date); });
        }
    }

    // 드라이버 백업 폴더에 남기는 표지. 재설치 뒤 같은 PC 의 백업인지 알아본다.
    class DriverBackup
    {
        public const string File = "winsetup-drivers.txt";
        public string Dir = "", Pc = "", Model = "", Date = "";
        public int Count;

        public void Save() { System.IO.File.WriteAllText(System.IO.Path.Combine(Dir, File), "PC=" + Pc + "\r\nMODEL=" + Model + "\r\nDATE=" + Date + "\r\nCOUNT=" + Count + "\r\n", Encoding.UTF8); }

        public static List<DriverBackup> Find(string root)
        {
            var l = new List<DriverBackup>();
            foreach (string f in Inf.Files(root, File))
            {
                var b = new DriverBackup { Dir = System.IO.Path.GetDirectoryName(f) };
                try
                {
                    foreach (string s in System.IO.File.ReadAllLines(f, Encoding.UTF8))
                        if (s.StartsWith("PC=")) b.Pc = s.Substring(3); else if (s.StartsWith("MODEL=")) b.Model = s.Substring(6); else if (s.StartsWith("DATE=")) b.Date = s.Substring(5); else if (s.StartsWith("COUNT=")) int.TryParse(s.Substring(6), out b.Count);
                    l.Add(b);
                }
                catch (Exception ex) { Program.LogException(ex); }
            }
            l.Sort(delegate(DriverBackup a, DriverBackup b) { return string.CompareOrdinal(b.Date, a.Date); });
            return l;
        }

        public static string FolderName(string model, DateTime t) { return Regex.Replace(model, "[^0-9A-Za-z가-힣_.-]+", "_").Trim('_', '.') + "_" + t.ToString("yyyyMMdd_HHmmss"); }
    }

    // Windows 업데이트 검색은 관리자 권한이 필요 없다. 설치는 관리자 쪽에서 한다.
    static class UpdateDrivers
    {
        internal static dynamic Search(dynamic session, string criteria)
        {
            dynamic s = session.CreateUpdateSearcher();
            dynamic r = s.Search(criteria);
            if ((int)r.ResultCode != 2) throw new InvalidOperationException("Windows 업데이트 검색에 실패했습니다. 코드 " + (int)r.ResultCode);
            return r.Updates;
        }
        internal static dynamic Session() { return Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", true)); }

        // 장치 Id 별 후보
        public static Dictionary<string, List<Candidate>> Find(List<Device> devices)
        {
            var map = new Dictionary<string, List<Candidate>>();
            dynamic updates = Search(Session(), "IsInstalled=0 and Type='Driver'");
            for (int i = 0; i < (int)updates.Count; i++)
            {
                dynamic u = updates.Item(i);
                string id = Convert.ToString(u.DriverHardwareID), cls = Convert.ToString(u.DriverClass);
                if (cls.Equals("Firmware", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (Device d in devices)
                {
                    int rank = Array.FindIndex(d.HardwareIds, delegate(string h) { return h.Equals(id, StringComparison.OrdinalIgnoreCase); });
                    if (rank < 0) continue;
                    if (!map.ContainsKey(d.Id)) map[d.Id] = new List<Candidate>();
                    map[d.Id].Add(new Candidate { Title = Convert.ToString(u.Title), Source = "Windows 업데이트", Rank = rank, Date = (DateTime)u.DriverVerDate, Command = new[] { "WU", (string)Convert.ToString(u.Identity.UpdateID) } });
                }
            }
            return map;
        }
    }

    // 관리자 쪽에서 실행한다. 시험에서는 Run 을 바꿔 실제 설치를 하지 않는다.
    class DriverTool
    {
        public Func<string, int> Run = delegate(string args)
        {
            var si = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), args) { UseShellExecute = false, CreateNoWindow = true };
            using (Process p = Process.Start(si))
            {
                if (!p.WaitForExit(15 * 60000)) throw new TimeoutException("15분 안에 끝나지 않았습니다. 계속 진행 중일 수 있으니 장치 관리자에서 확인하세요.");
                return p.ExitCode;
            }
        };

        private static void CheckPath(string path) { if (!Path.IsPathRooted(path) || path.IndexOf('"') >= 0) throw new ArgumentException("잘못된 경로입니다."); }

        public Reply Add(string inf)
        {
            CheckPath(inf);
            if (!inf.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) || !File.Exists(inf)) throw new FileNotFoundException("INF 파일이 없습니다.");
            int code = Run("/add-driver \"" + inf + "\" /install");
            switch (code)
            {
                case 0: return new Reply { Status = Done.Ok, Text = "설치했습니다." };
                case 3010: case 1641: return new Reply { Status = Done.Reboot, Text = "설치했습니다. 재시작해야 끝납니다." };
                case 259: return new Reply { Status = Done.Info, Text = "더 알맞은 드라이버를 이미 쓰고 있거나 맞는 장치가 없습니다." };
                default: return new Reply { Status = Done.Fail, Text = "설치하지 못했습니다. pnputil 코드 " + code + " (0x" + code.ToString("X8") + ")" };
            }
        }

        public Reply Export(string dir)
        {
            CheckPath(dir);
            dir = dir.TrimEnd('\\');
            if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("백업할 폴더가 없습니다.");
            int code = Run("/export-driver * \"" + dir + "\"");
            return code == 0 ? new Reply { Status = Done.Ok, Text = "" } : new Reply { Status = Done.Fail, Text = "드라이버를 모두 백업하지 못했습니다. pnputil 코드 " + code + " (0x" + code.ToString("X8") + ")" };
        }

        public Reply InstallUpdate(string id)
        {
            dynamic session = UpdateDrivers.Session();
            dynamic found = UpdateDrivers.Search(session, "UpdateID='" + id + "' and IsInstalled=0");
            if ((int)found.Count == 0) throw new InvalidOperationException("Windows 업데이트에서 이 드라이버를 다시 찾지 못했습니다.");
            if (!(bool)found.Item(0).EulaAccepted) throw new InvalidOperationException("약관 동의가 필요한 드라이버입니다. Windows 업데이트 화면에서 설치하세요.");
            dynamic down = session.CreateUpdateDownloader();
            down.Updates = found;
            if ((int)down.Download().ResultCode != 2) throw new InvalidOperationException("드라이버를 내려받지 못했습니다.");
            dynamic inst = session.CreateUpdateInstaller();
            inst.Updates = found;
            dynamic r = inst.Install();
            if ((int)r.ResultCode != 2) throw new InvalidOperationException("설치하지 못했습니다. Windows 업데이트 코드 0x" + ((int)r.GetUpdateResult(0).HResult).ToString("X8"));
            return (bool)r.RebootRequired ? new Reply { Status = Done.Reboot, Text = "설치했습니다. 재시작해야 끝납니다." } : new Reply { Status = Done.Ok, Text = "설치했습니다." };
        }
    }
}
