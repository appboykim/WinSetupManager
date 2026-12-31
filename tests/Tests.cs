using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WinSetup
{
    class FakeSystem : ISystem
    {
        public Dictionary<string, string> V = new Dictionary<string, string>();
        public string FailOn, DenyRead;     // 이 글자가 든 대상은 쓰기 실패, 읽기 실패
        public int Writes;
        public string Read(string t)
        {
            if (DenyRead != null && t.Contains(DenyRead)) return null;
            string v;
            return V.TryGetValue(t, out v) ? v : t.StartsWith("REG|") ? "none" : null;
        }
        public void Write(string t, string v)
        {
            if (FailOn != null && t.Contains(FailOn)) throw new UnauthorizedAccessException("쓰기 거부");
            Writes++;
            if (v == "none") V.Remove(t); else V[t] = v;
        }
        public static FakeSystem New()
        {
            var f = new FakeSystem();
            f.V["POWER|active"] = "guid:" + Power.Balanced;
            foreach (Guid g in new[] { Power.Balanced, Power.High }) { f.V["POWER|" + g + "|VIDEOIDLE"] = "num:600"; f.V["POWER|" + g + "|STANDBYIDLE"] = "num:1800"; }
            return f;
        }
    }

    static class Tests
    {
        private static int fails, count;
        private static string work;
        private static void Check(bool ok, string name) { count++; if (!ok) { fails++; Console.WriteLine("FAIL " + name); } }
        private static bool Throws(Action a) { try { a(); return false; } catch { return true; } }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 0 || !args[0].StartsWith("--elevated=")) Console.OutputEncoding = Encoding.UTF8;
            work = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "data-" + (args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "all"));
            Program.DataDir = work;
            if (args.Length > 0 && args[0].StartsWith("--elevated="))      // 파이프 시험의 상대편
                try { return Elevated.Serve(args[0].Substring(11), new RealSystem(Environment.GetEnvironmentVariable("WINSETUP_TEST_ROOT")), new DriverTool { Run = delegate { return 3010; } }); }
                catch (Exception ex) { File.AppendAllText(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "child-error.log"), DateTime.Now + " " + ex + "\r\n"); return 1; }
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            string which = args.Length > 0 ? args[0] : "";
            if (which == "" || which == "logic") { CatalogRules(); Plans(); Applies(); Restores(); Files(); RealRegistry(); AdminGate(); Infs(); Drivers(); Programs(); StartupValues(); Reports(); }
            if (which == "" || which == "ui") Ui();
            if (which == "" || which == "system") Sys();
            if (which == "wu") Wu();
            if (which == "pipe") for (var w = Stopwatch.StartNew(); w.Elapsed.TotalSeconds < 40; ) RealRegistry();
            Console.WriteLine(count + " checks, " + fails + " failed");
            return fails == 0 ? 0 : 1;
        }

        // ---------------- 도우미 ----------------
        private static Dictionary<string, Option> Pick(params string[] kv)
        {
            var d = new Dictionary<string, Option>();
            for (int i = 0; i < kv.Length; i += 2) { Option o = Catalog.Get(kv[i]).Find(kv[i + 1]); if (o == null) throw new Exception(kv[i] + " " + kv[i + 1]); d[kv[i]] = o; }
            return d;
        }
        private static List<Change> Plan(ISystem s, params string[] kv) { return Planner.Build(s, Pick(kv), new List<StartupEntry>(), new Dictionary<string, bool>(), DateTime.UtcNow); }
        private static int env;
        private static Env NewEnv(ISystem s)
        {
            var e = new Env { Sys = s, DataDir = Path.Combine(work, "env" + env++), PcId = "PC1", UserId = "U1", HardwareId = "HW1", Model = "Example B650", Account = "손님" };
            e.DriverDir = Path.Combine(e.DataDir, "Drivers");
            e.Refresh = delegate { };
            e.Startups = delegate { return new List<StartupEntry>(); };
            e.InstalledPrograms = delegate { return new List<string>(); };
            e.WingetReady = delegate { return true; };
            e.Devices = delegate { return new DeviceScan { Total = 100 }; };
            e.Install = delegate { throw new Exception("설치하면 안 됨"); };
            e.Elevate = delegate(List<string[]> w, Action<Reply> r) { for (int i = 0; i < w.Count; i++) r(Elevated.Execute(i, w[i], s, new DriverTool { Run = delegate { return 0; } })); return null; };
            return e;
        }
        private static void Quiet(string s) { }
        private static Backup Latest(Env e) { int bad; return Backup.LoadAll(e.BackupDir, out bad)[0]; }
        private const string Ext = @"REG|HKCU|Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced|HideFileExt";
        private static string Wu1(string n) { return "REG|HKLM|" + Catalog.Ux + "|" + n; }

        // ---------------- 시험 ----------------
        static void CatalogRules()
        {
            var ids = new HashSet<string>();
            foreach (Item i in Catalog.Items)
            {
                Check(ids.Add(i.Id), "unique " + i.Id);
                Check(i.Defaults.Length == i.Targets.Length, "defaults " + i.Id);
                foreach (Option o in i.Options) Check(o.Values.Length == i.Targets.Length, "values " + i.Id + " " + o.Text);
                foreach (string t in i.Targets)
                {
                    Check(!i.Admin || Catalog.AdminAllowed(t, "dword:1") && Catalog.AdminAllowed(t, "none"), "admin target allowed " + t);
                    foreach (string bad in new[] { "Defender", "Firewall", "EnableLUA", "NoAutoUpdate", "Policies", "wuauserv", "Pause" }) Check(t.IndexOf(bad, StringComparison.OrdinalIgnoreCase) < 0, "no security target " + t);
                }
            }
            foreach (Preset p in Catalog.Presets)
            {
                foreach (var kv in p.Choices) Check(Catalog.Get(kv.Key) != null && Catalog.Get(kv.Key).Find(kv.Value) != null, p.Name + " " + kv.Key);
                foreach (string id in p.Programs) Check(Array.Exists(Catalog.Programs, delegate(ProgramInfo x) { return x.Id == id; }), p.Name + " " + id);
            }
        }

        static void Plans()
        {
            var s = FakeSystem.New();
            Check(Planner.NowText(s, Catalog.Get("exp.ext")) == "숨김", "missing value uses Windows default");
            Check(Plan(s, "exp.ext", "숨김").Count == 0, "same as default is no change");
            var c = Plan(s, "exp.ext", "표시");
            Check(c.Count == 1 && c[0].Parts[0].Before == "none" && c[0].BeforeText == "숨김" && !c[0].Admin, "change from missing");
            Check(s.Writes == 0, "planning never writes");

            c = Plan(s, "wu.hours", "08시~22시");
            Check(c.Count == 1 && c[0].Admin && c[0].Parts.Count == 3 && c[0].BeforeText == "Windows 기본값", "active hours is one change");
            s.V[Wu1("ActiveHoursStart")] = "dword:8"; s.V[Wu1("ActiveHoursEnd")] = "dword:22";
            Check(Planner.NowText(s, Catalog.Get("wu.hours")).Contains("N/A") && Plan(s, "wu.hours", "08시~22시")[0].Parts.Count == 1, "unknown smart state is not guessed");
            s.V[Wu1("SmartActiveHoursState")] = "dword:1";
            Check(Planner.NowText(s, Catalog.Get("wu.hours")) == "자동 조정", "smart hours");
            s.V[@"REG|HKLM|SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate|SetActiveHours"] = "dword:1";
            Check(Planner.Locked(s, Catalog.Get("wu.hours")) != null && Plan(s, "wu.hours", "08시~22시").Count == 0, "policy is left alone");

            // 전원: 값은 바꿀 구성표에 쓴다
            s = FakeSystem.New();
            c = Plan(s, "power.scheme", "고성능", "power.video", "30분");
            Check(c.Count == 2 && c[1].Parts[0].Target == "POWER|" + Power.High + "|VIDEOIDLE" && c[1].Label.Contains("고성능"), "value goes to chosen scheme");
            Check(c[0].AfterText.Contains("절전 모드 30분") && !c[0].AfterText.Contains("모니터"), "scheme change shows side effect");
            Check(Plan(s, "power.scheme", "고성능", "power.sleep", "30분")[0].AfterText.Contains("절전 모드 30분"), "value the new scheme already has is still shown");
            Check(!Planner.Available(s, Catalog.Get("power.scheme"), Catalog.Get("power.scheme").Find("절전")), "missing scheme");
            Check(Plan(s, "power.scheme", "절전").Count == 0, "missing scheme is not applied");
            s.V["POWER|" + Power.Balanced + "|VIDEOIDLE"] = "num:45";
            Check(Planner.NowText(s, Catalog.Get("power.video")) == "45초", "odd value described");
            s.DenyRead = "HideFileExt";
            Check(Planner.NowText(s, Catalog.Get("exp.ext")) == "N/A" && Plan(s, "exp.ext", "표시").Count == 0, "unreadable is N/A and untouched");
        }

        static void Applies()
        {
            var s = FakeSystem.New();
            Env e = NewEnv(s);
            var c = Plan(s, "exp.ext", "표시", "power.scheme", "고성능", "power.sleep", "안 함", "wu.other", "받기", "wu.hours", "09시~21시");
            var r = Engine.Apply(e, c, "적용", Quiet);
            Check(r.Count == 5 && r.TrueForAll(delegate(ResultRow x) { return x.Status == Done.Ok; }), "apply all");
            Check(s.V[Ext] == "dword:0" && s.V["POWER|active"] == "guid:" + Power.High && s.V[Wu1("ActiveHoursEnd")] == "dword:21", "values written");

            // 하나가 실패해도 나머지는 적용하고 실패를 알린다
            s = FakeSystem.New(); e = NewEnv(s); s.FailOn = "HideFileExt";
            r = Engine.Apply(e, Plan(s, "icon.pc", "표시", "exp.ext", "표시"), "적용", Quiet);
            Check(r[0].Status == Done.Ok && r[1].Status == Done.Fail && r[1].Text.Contains("쓰기 거부"), "partial failure reported");

            // 여러 값으로 된 항목은 중간에 실패하면 전부 되돌린다
            s = FakeSystem.New(); e = NewEnv(s); s.FailOn = "SmartActive";
            r = Engine.Apply(e, Plan(s, "wu.hours", "09시~21시"), "적용", Quiet);
            Check(r[0].Status == Done.Fail && r[0].Text.Contains("되돌렸습니다") && !s.V.ContainsKey(Wu1("ActiveHoursStart")), "admin batch rolled back");

            // 권한 요청을 취소하면 일반 설정만 적용된다
            s = FakeSystem.New(); e = NewEnv(s); e.Elevate = delegate { return "관리자 권한 요청을 취소했습니다."; };
            r = Engine.Apply(e, Plan(s, "exp.ext", "표시", "wu.other", "받기"), "적용", Quiet);
            Check(r[0].Status == Done.Ok && r[1].Status == Done.Fail && r[1].Text.Contains("취소"), "uac cancelled");

            // 확인한 뒤에 값이 바뀌면 멈춘다
            s = FakeSystem.New(); e = NewEnv(s);
            var c2 = Plan(s, "exp.ext", "표시", "icon.pc", "표시");
            s.V[Ext] = "dword:7";
            Check(Throws(delegate { Engine.Apply(e, c2, "적용", Quiet); }) && s.Writes == 0 && !Directory.Exists(e.BackupDir), "stale plan refused");

            // 백업하지 못하면 아무것도 바꾸지 않는다
            s = FakeSystem.New(); e = NewEnv(s);
            Directory.CreateDirectory(e.DataDir);
            File.WriteAllText(e.BackupDir, "폴더 자리에 파일");
            Check(Throws(delegate { Engine.Apply(e, Plan(s, "exp.ext", "표시"), "적용", Quiet); }) && s.Writes == 0, "no backup, no change");
        }

        static void Restores()
        {
            var s = FakeSystem.New();
            var original = new Dictionary<string, string>(s.V);
            Env e = NewEnv(s);
            Engine.Apply(e, Plan(s, "icon.pc", "표시", "exp.ext", "표시", "power.scheme", "고성능", "power.video", "안 함", "wu.hours", "09시~21시", "wu.notify", "켜기"), "적용", Quiet);
            Backup b = Latest(e);
            Check(b.Changes.Count == 6 && b.Changes.TrueForAll(delegate(Change c) { return Backup.State(s, c) == RestoreState.Ready; }), "all restorable");
            var r = Engine.Apply(e, Backup.PlanRestore(s, b.Changes), "복원", Quiet);
            bool same = s.V.Count == original.Count;
            foreach (var kv in original) same &= s.V.ContainsKey(kv.Key) && s.V[kv.Key] == kv.Value;
            Check(same && r.TrueForAll(delegate(ResultRow x) { return x.Status == Done.Ok; }), "restore returns exact original, missing values removed");
            Check(Backup.State(s, b.Changes[0]) == RestoreState.Already, "already original");
            Check(Latest(e).Kind == "복원", "restore is backed up too");
            Engine.Apply(e, Backup.PlanRestore(s, Latest(e).Changes), "복원", Quiet);
            Check(s.V[Ext] == "dword:0" && s.V["POWER|active"] == "guid:" + Power.High, "restore can be undone");

            // 적용한 뒤 다른 곳에서 바뀐 값
            s.V[Ext] = "dword:5";
            Check(Backup.State(s, b.Changes.Find(delegate(Change c) { return c.Label == "파일 확장자"; })) == RestoreState.Drifted, "drifted");
            s.DenyRead = "HideFileExt";
            Check(Backup.State(s, b.Changes.Find(delegate(Change c) { return c.Label == "파일 확장자"; })) == RestoreState.Unreadable, "unreadable");

            // 두 번 바꾼 값을 함께 고르면 가장 처음 값으로
            s = FakeSystem.New(); e = NewEnv(s);
            string video = "POWER|" + Power.Balanced + "|VIDEOIDLE";
            Engine.Apply(e, Plan(s, "power.video", "15분"), "적용", Quiet);
            Thread.Sleep(5);
            Engine.Apply(e, Plan(s, "power.video", "30분"), "적용", Quiet);
            int bad;
            var all = Backup.LoadAll(e.BackupDir, out bad);
            Check(all.Count == 2 && all[0].Changes[0].AfterText == "30분", "newest first");
            Check(Backup.State(s, all[1].Changes[0]) == RestoreState.Drifted, "older one is drifted");
            var plan = Backup.PlanRestore(s, new List<Change> { all[0].Changes[0], all[1].Changes[0] });
            Check(plan.Count == 1 && plan[0].Parts[0].After == "num:600" && plan[0].Parts[0].Before == "num:1800" && plan[0].BeforeText == "30분", "merged to oldest");
            Engine.Apply(e, plan, "복원", Quiet);
            Check(s.V[video] == "num:600", "oldest value restored");
        }

        static void Files()
        {
            string dir = Path.Combine(work, "files");
            var c = new Change { Label = "탭\t줄\r\n역\\슬래시\\t", BeforeText = "a", AfterText = "b" };
            c.Parts.Add(new Part { Target = @"REG|HKCU|x\new\test|이름|둘", Before = "none", After = "sz:\t" });
            Backup b = Backup.Save(dir, "적용", "PC", "U", new List<Change> { c }), l = Backup.Load(b.Path);
            Check(l != null && l.Changes[0].Label == c.Label && l.Changes[0].Parts[0].Target == c.Parts[0].Target && l.Changes[0].Parts[0].After == "sz:\t", "escape round trip");
            string text = File.ReadAllText(b.Path);
            File.WriteAllText(Path.Combine(dir, "backup_cut.txt"), text.Substring(0, text.Length - 8));
            File.WriteAllText(Path.Combine(dir, "backup_empty.txt"), "");
            int bad;
            Check(Backup.LoadAll(dir, out bad).Count == 1 && bad == 2, "damaged backups skipped");
        }

        static void RealRegistry()
        {
            string root = @"Software\WinSetupManagerTests\" + Guid.NewGuid().ToString("N");
            try
            {
                var s = new RealSystem(root);
                Check(s.Read(Ext) == "none", "real missing");
                foreach (string v in new[] { "dword:0", "dword:4294967295", "bin:0300000000FF", "sz:글자", "none" }) { s.Write(Ext, v); Check(s.Read(Ext) == v, "real " + v); }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(root + @"\HKCU\multi")) k.SetValue("m", new[] { "a" }, RegistryValueKind.MultiString);
                Check(s.Read("REG|HKCU|multi|m") == null, "unknown kind is unreadable");
                Check(s.Read("REG|HKLM|" + Catalog.Ux + "|ActiveHoursStart") == "none", "HKLM is redirected");

                // 별도 프로세스와 파이프로 관리자 쪽을 흉내 낸다 (권한 상승 없음)
                Environment.SetEnvironmentVariable("WINSETUP_TEST_ROOT", root);
                Env e = NewEnv(s);
                e.Elevate = delegate(List<string[]> w, Action<Reply> r) { return Elevated.Request(w, r, false); };
                var plan = Planner.Build(s, Pick("exp.ext", "표시", "wu.hours", "12시~06시", "wu.other", "받기"), new List<StartupEntry>(), new Dictionary<string, bool>(), DateTime.UtcNow);
                Check(Engine.Apply(e, plan, "적용", Quiet).TrueForAll(delegate(ResultRow x) { return x.Status == Done.Ok; }) && s.Read(Wu1("ActiveHoursStart")) == "dword:12", "apply through pipe");
                var back = Engine.Apply(e, Backup.PlanRestore(s, Latest(e).Changes), "복원", Quiet);
                Check(s.Read(Wu1("ActiveHoursStart")) == "none" && s.Read(Ext) == "none", "restore through pipe: " + string.Join(" / ", back.ConvertAll(delegate(ResultRow x) { return x.Name + " " + x.StatusText + " " + x.Text; }).ToArray()));
                var got = new List<Reply>();
                string inf = Path.Combine(work, "한글 경로.inf");
                File.WriteAllText(inf, "");
                string error = Elevated.Request(new List<string[]> { new[] { "SET", @"REG|HKLM|SOFTWARE\Evil|x", "none", "dword:1" }, new[] { "ADD", inf }, new[] { "RUN", "cmd" } }, got.Add, false);
                Check(error == null && got.Count == 3 && got[0].Status == Done.Fail && got[1].Status == Done.Reboot && got[2].Status == Done.Fail, "pipe replies");
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(root, false);
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\WinSetupManagerTests")) if (k != null && k.SubKeyCount == 0) Registry.CurrentUser.DeleteSubKey(@"Software\WinSetupManagerTests", false);
            }
        }

        static void AdminGate()
        {
            string run = "REG|HKLM|" + Catalog.Approved + "Run|App";
            Check(Catalog.AdminAllowed(run, "none") && Catalog.AdminAllowed(run, "bin:030000000000000000000000"), "startup allowed");
            foreach (var kv in new[] {
                new[] { run, "sz:x" }, new[] { run, "bin:" }, new[] { run, "bin:0" }, new[] { run, "bin:03\n" }, new[] { run, null },
                new[] { @"REG|HKLM|Software\Microsoft\Windows\CurrentVersion\Run|App", "sz:evil.exe" },
                new[] { "REG|HKLM|" + Catalog.Approved + @"Run\..\..|x", "none" },
                new[] { Ext, "dword:0" }, new[] { "POWER|active", "guid:x" }, new[] { Wu1("PauseUpdatesExpiryTime"), "dword:1" }, new[] { Wu1("ActiveHoursStart"), "dword:-1" }, new[] { Wu1("ActiveHoursStart"), "sz:1" },
                new[] { @"REG|HKLM|SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System|EnableLUA", "dword:0" } })
                Check(!Catalog.AdminAllowed(kv[0], kv[1]), "refused " + kv[0] + " " + kv[1]);
            var s = FakeSystem.New();
            Check(Elevated.Execute(0, new[] { "SET", Wu1("ActiveHoursStart"), "none", "dword:9", Ext, "none", "dword:0" }, s, null).Status == Done.Fail && s.Writes == 0, "one bad target refuses all");
            var t = new DriverTool { Run = delegate { throw new Exception("실행하면 안 됨"); } };
            foreach (string p in new[] { "x.inf", @"C:\없는 파일.inf", "C:\\a\" /x.inf", @"C:\Windows\notepad.exe" }) Check(Elevated.Execute(0, new[] { "ADD", p }, s, t).Status == Done.Fail, "bad inf path " + p);
        }

        private const string LanInf = "; 예시\r\n[Version]\r\nClass=Net\r\nProvider=%Maker%\r\nDriverVer = 03/15/2026,12.1.2.3 ; 설명\r\n[Manufacturer]\r\n%Maker% = Lan, NTamd64.10.0, NTamd64.10.0...99999, NTx86\r\n"
            + "[Lan.NTamd64.10.0]\r\n%Dev% = Inst, PCI\\VEN_1234&DEV_0001&SUBSYS_00010002, \\\r\n PCI\\VEN_1234&DEV_0001\r\n[Lan.NTamd64.10.0...99999]\r\n%Dev% = Inst, PCI\\VEN_1234&DEV_FFFF\r\n[Lan.NTx86]\r\n%Dev% = Inst, PCI\\VEN_1234&DEV_0086\r\n[Strings]\r\nMaker = \"Example; LAN\"\r\nDev = \"Example 2.5G\"\r\n";

        static void Infs()
        {
            Inf i = Inf.Parse(LanInf, "amd64", 26100);
            Check(i.Class == "Net" && i.Provider == "Example; LAN" && i.Version == "12.1.2.3" && i.Date == new DateTime(2026, 3, 15), "inf version: " + i.Class + "/" + i.Provider + "/" + i.Version + "/" + i.Date);
            Check(i.Ids.Count == 2 && i.Ids.Contains("pci\\ven_1234&dev_0001"), "inf ids for this arch and build " + i.Ids.Count);
            Check(Inf.Parse(LanInf, "x86", 19045).Ids.Contains("PCI\\VEN_1234&DEV_0086"), "x86");
            Check(Inf.Applies("NTamd64", "amd64", 1) && Inf.Applies("NTamd64.6.1", "amd64", 1) && !Inf.Applies("NTarm64.10.0", "amd64", 1) && !Inf.Applies("NT.6.1", "amd64", 1) && !Inf.Applies("NTamd64.10.0.3", "amd64", 1), "decorations");
            Check(Inf.Parse("", "amd64", 1).Ids.Count == 0 && Inf.Parse("[Version\r\n=\r\n[Manufacturer]\r\n=,,\r\nx", "amd64", 1).Ids.Count == 0, "broken inf");

            var d = new Device { Id = "D", Code = 28, HardwareIds = new[] { "PCI\\VEN_1234&DEV_0001&SUBSYS_00010002&REV_01", "PCI\\VEN_1234&DEV_0001&SUBSYS_00010002", "PCI\\VEN_1234&DEV_0001" } };
            Func<string, string, int, string, Inf> mk = delegate(string path, string id, int year, string cls) { var x = new Inf { Path = path, Class = cls, Provider = "P", Version = "1", Date = new DateTime(year, 1, 1) }; x.Ids.Add(id); return x; };
            var cs = Candidate.Match(d, new List<Inf> { mk("a.inf", d.HardwareIds[2], 2026, "Net"), mk("b.inf", d.HardwareIds[1], 2020, "Net"), mk("c.inf", d.HardwareIds[1], 2024, "Net"), mk(@"copy\c.inf", d.HardwareIds[1], 2024, "Net"), mk("f.inf", d.HardwareIds[0], 2026, "Firmware"), mk("n.inf", "PCI\\VEN_9999", 2026, "Net") });
            Check(cs.Count == 3 && cs[0].Source == "c.inf" && cs[1].Source == "b.inf" && cs[2].Source == "a.inf", "exact id first, then newest, no firmware, no duplicates");
            Check(new Device { Code = 28 }.NeedsDriver && !new Device { Code = 22 }.NeedsDriver && new Device { Basic = true }.NeedsDriver, "which devices need drivers");
            var ids = Device.Ids(new[] { "PCI\\VEN_1&DEV_2&SUBSYS_3" }, new[] { "PCI\\VEN_1&DEV_2", "PCI\\VEN_1&CC_0200", "PCI\\VEN_1", "PCI\\CC_0200", "HDAUDIO\\FUNC_01&CTLR_VEN_1&CTLR_DEV_2" });
            Check(ids.Length == 2 && ids[1] == "PCI\\VEN_1&DEV_2", "vendor+device compatible id only");
            Check(Device.Ids(null, new[] { "USB\\VID_1&PID_2", "USB\\Class_ff" }).Length == 1, "usb ids");
        }

        static void Drivers()
        {
            Env e = NewEnv(FakeSystem.New());
            string root = Path.Combine(e.DataDir, "Drivers");
            Directory.CreateDirectory(root);
            // 백업: 관리자 쪽이 파일을 내보낸 것처럼 흉내 낸다
            e.Elevate = delegate(List<string[]> w, Action<Reply> r)
            {
                Check(w[0][0] == "EXPORT", "export command");
                foreach (string n in new[] { "lan.inf_amd64_1", "gpu.inf_amd64_2" }) { string p = Path.Combine(w[0][1], n); Directory.CreateDirectory(p); File.WriteAllText(Path.Combine(p, n.Substring(0, 7)), LanInf, Encoding.Unicode); }
                r(new Reply { Status = Done.Ok, Text = "" });
                return null;
            };
            ResultRow row = Engine.BackupDrivers(e, root, new DateTime(2026, 5, 1, 9, 0, 0), delegate { return 2; }, Quiet);
            Check(row.Status == Done.Ok, "driver backup " + row.Text);
            var found = DriverBackup.Find(root);
            Check(found.Count == 1 && found[0].Pc == "HW1" && found[0].Count == 2 && found[0].Model == e.Model, "backup recognised after reinstall");
            Check(Inf.Scan(root).Count == 2 && Inf.Scan(root)[0].Class == "Net", "utf-16 inf scanned");
            Check(Engine.BackupDrivers(e, root, new DateTime(2026, 5, 2), delegate { return 5; }, Quiet).Status == Done.Fail, "short backup is a failure");
            e.Elevate = delegate { return "관리자 권한 요청을 취소했습니다."; };
            row = Engine.BackupDrivers(e, root, new DateTime(2026, 5, 3), delegate { return 2; }, Quiet);
            Check(row.Status == Done.Fail && row.Text.Contains("취소") && !Directory.Exists(row.Detail), "cancelled backup leaves nothing");

            // 설치: 같은 INF 는 한 번만, 설치 뒤에도 문제가 남으면 실패
            var a = new Device { Id = "A", Code = 28 }; var b = new Device { Id = "B", Code = 28 };
            int runs = 0;
            e.Elevate = delegate(List<string[]> w, Action<Reply> r) { runs = w.Count; for (int i = 0; i < w.Count; i++) r(new Reply { Index = i, Status = Done.Ok, Text = "설치했습니다." }); return null; };
            e.Devices = delegate { return new DeviceScan { Total = 9, Problems = new List<Device> { b } }; };
            var rows = Engine.InstallDrivers(e, new List<string> { "a", "b", "c" }, new List<string[]> { new[] { "ADD", "x.inf" }, new[] { "ADD", "x.inf" }, new[] { "ADD", "y.inf" } }, new List<Device> { a, b, null }, Quiet);
            Check(runs == 2 && rows[0].Status == Done.Ok && rows[1].Status == Done.Fail && rows[2].Status == Done.Ok, "install verified against device state");
            e.Elevate = delegate { return "끊김"; };
            Check(Engine.InstallDrivers(e, new List<string> { "a" }, new List<string[]> { new[] { "WU", "x" } }, new List<Device> { a }, Quiet)[0].Text == "끊김", "broken elevation reported");

            string inf = Path.Combine(root, "t.inf"), args = null;
            File.WriteAllText(inf, "");
            foreach (var kv in new Dictionary<int, Done> { { 0, Done.Ok }, { 3010, Done.Reboot }, { 259, Done.Info }, { 5, Done.Fail } })
                Check(new DriverTool { Run = delegate(string x) { args = x; return kv.Key; } }.Add(inf).Status == kv.Value, "pnputil code " + kv.Key);
            Check(args == "/add-driver \"" + inf + "\" /install", "pnputil args");
        }

        static void Programs()
        {
            var names = new List<string> { "Google Chrome", "카카오톡", "SteamVR", "Microsoft Visual C++ v14 Redistributable (x64) - 14.50" };
            Func<string, bool> has = delegate(string id) { return Array.Find(Catalog.Programs, delegate(ProgramInfo p) { return p.Id == id; }).IsInstalled(names); };
            Check(has("Google.Chrome") && has("Kakao.KakaoTalk") && !has("Valve.Steam") && has("Microsoft.VCRedist.2015+.x64") && !has("7zip.7zip"), "installed match");
            string a = Winget.Args(Catalog.Programs[0]);
            Check(a.Contains("--exact") && a.Contains("--source winget") && a.Contains("--no-upgrade"), "winget args");
            Done d;
            Winget.Explain(0, out d); Check(d == Done.Ok, "winget ok");
            Winget.Explain(unchecked((int)0x8A150061), out d); Check(d == Done.Info, "winget already");
            Winget.Explain(unchecked((int)0x8A150109), out d); Check(d == Done.Reboot, "winget reboot");
            Check(Winget.Explain(5, out d).Contains("0x00000005") && d == Done.Fail, "winget unknown code shown");
            Env e = NewEnv(FakeSystem.New());
            bool stop = false;
            e.Install = delegate { stop = true; return 0; };
            var r = Engine.InstallPrograms(e, new List<ProgramInfo> { Catalog.Programs[0], Catalog.Programs[1] }, delegate { return stop; }, Quiet);
            Check(r[0].Status == Done.Ok && r[1].Status == Done.Info, "cancel stops the rest");
        }

        static void StartupValues()
        {
            Check(Startup.Enabled("none") == true && Startup.Enabled("bin:020000") == true && Startup.Enabled("bin:030000") == false && Startup.Enabled("bin:01") == false && Startup.Enabled(null) == null && Startup.Enabled("sz:x") == null, "enabled");
            Check(Startup.Enabled(Startup.Value(true, DateTime.UtcNow)) == true && Startup.Enabled(Startup.Value(false, DateTime.UtcNow)) == false && Startup.Value(false, DateTime.UtcNow).Length == 28, "written value");
            Check(Startup.IsSecurity("SecurityHealth x") && !Startup.IsSecurity("Discord"), "security programs");
            var s = FakeSystem.New();
            var list = new List<StartupEntry> { new StartupEntry { Name = "A", Target = "REG|HKLM|" + Catalog.Approved + "Run|A" }, new StartupEntry { Name = "S", Locked = true, Target = "REG|HKLM|" + Catalog.Approved + "Run|S" } };
            var c = Planner.Build(s, Pick(), list, new Dictionary<string, bool> { { list[0].Target, false }, { list[1].Target, false } }, DateTime.UtcNow);
            Check(c.Count == 1 && c[0].Label.EndsWith("A") && c[0].Admin, "security startup never changed");
            Env e = NewEnv(s);
            Check(Engine.Apply(e, c, "적용", Quiet)[0].Status == Done.Ok && Startup.Enabled(s.Read(list[0].Target)) == false, "startup off");
            Engine.Apply(e, Backup.PlanRestore(s, Latest(e).Changes), "복원", Quiet);
            Check(s.Read(list[0].Target) == "none", "startup restored");
        }

        private static List<ResultRow> SampleRows()
        {
            return new List<ResultRow>
            {
                new ResultRow { Group = "설정", Name = "내 PC", Detail = "숨김 → 표시" }, new ResultRow { Group = "설정", Name = "모니터 끄기", Detail = "10분 → 15분" },
                new ResultRow { Group = "프로그램 설치", Name = "Chrome", Detail = "Google.Chrome", Text = "설치했습니다." }, new ResultRow { Group = "프로그램 설치", Name = "<b>", Text = "실패 이유", Status = Done.Fail },
                new ResultRow { Group = "드라이버 설치", Name = "이더넷 컨트롤러", Text = "설치했습니다. 재시작해야 끝납니다.", Status = Done.Reboot },
            };
        }

        static void Reports()
        {
            var r = new Report { Rows = SampleRows(), Shop = "예시 매장", Customer = "<i>고객" };
            string h = r.BuildHtml(), t = r.BuildText();
            Check(r.Summary() == "완료 4개, 실패 1개. 재시작이 필요합니다", "summary " + r.Summary());
            Check(h.Contains("&lt;b&gt;") && !h.Contains("<i>고객") && t.Contains("실패 이유") && t.Contains("확인하지 않음"), "report text");
            Check(new Report { Devices = new DeviceScan { Error = "x" } }.DeviceText() == "N/A", "device N/A");
            Check(File.ReadAllText(r.Save(Path.Combine(work, "reports"))) == h, "saved");
            File.WriteAllText(Path.Combine(work, "..", "sample.html"), h, Encoding.UTF8);
        }

        // ---------------- 화면 ----------------
        private static void Shot(Form f, string name)
        {
            Application.DoEvents();
            using (var b = new Bitmap(f.Width, f.Height))
            {
                using (Graphics g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); PrintWindow(f.Handle, dc, 2); g.ReleaseHdc(dc); }
                b.Save(Path.Combine(work, "..", name + ".png"), ImageFormat.Png);
            }
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr h, IntPtr dc, int flags);

        private static void Pump(Func<bool> until)
        {
            var w = Stopwatch.StartNew();
            while (!until() && w.ElapsedMilliseconds < 10000) { Application.DoEvents(); Thread.Sleep(10); }
            Check(until(), "ui finished in time");
        }

        static void Ui()
        {
            Application.EnableVisualStyles();
            var s = FakeSystem.New();
            Env e = NewEnv(s);
            string run = "REG|HKCU|" + Catalog.Approved + "Run|", hklm = "REG|HKLM|" + Catalog.Approved + "Run|";
            s.V[run + "Example Chat"] = "bin:030000000000000000000000";
            e.Startups = delegate { return new List<StartupEntry> {
                new StartupEntry { Name = "Example Update", Command = @"C:\Program Files\Example\update.exe /background", Scope = "이 계정", Target = run + "Example Update" },
                new StartupEntry { Name = "Example Chat", Command = @"C:\Users\guest\AppData\Local\Chat\chat.exe", Scope = "이 계정", Target = run + "Example Chat" },
                new StartupEntry { Name = "SecurityHealth", Command = @"%windir%\system32\SecurityHealthSystray.exe", Scope = "모든 사용자", Target = hklm + "SecurityHealth", Locked = true } }; };
            e.InstalledPrograms = delegate { return new List<string> { "Google Chrome" }; };
            int installs = 0;
            e.Install = delegate { installs++; return 0; };
            string drv = Path.Combine(e.DriverDir, "LAN", "Example");
            Directory.CreateDirectory(drv);
            File.WriteAllText(Path.Combine(drv, "lan.inf"), LanInf);
            string old = Path.Combine(e.DriverDir, "Backup", "Example_B650_20260501");
            Directory.CreateDirectory(old);
            new DriverBackup { Dir = old, Pc = "HW1", Model = "Example B650", Date = "2026-05-01 09:00", Count = 42 }.Save();
            e.DriverDir = Path.GetFullPath(e.DriverDir);
            e.Devices = delegate { return new DeviceScan { Total = 143, Problems = new List<Device> {
                new Device { Id = "1", Name = "이더넷 컨트롤러", Code = 28, HardwareIds = new[] { "PCI\\VEN_1234&DEV_0001&SUBSYS_00010002" } },
                new Device { Id = "2", Name = "Microsoft 기본 디스플레이 어댑터", Class = "Display", Basic = true, HardwareIds = new[] { "PCI\\VEN_5678&DEV_0002" } },
                new Device { Id = "3", Name = "Example Bluetooth", Code = 22, HardwareIds = new[] { "USB\\VID_1234" } } } }; };

            using (var form = new MainForm(e))
            {
                var titles = new List<string>();
                bool accept = true;
                form.Confirm = delegate(string title, string note, List<Row> rows, string agree, string ok)
                {
                    titles.Add(title);
                    if (titles.Count == 1) using (var d = new ListDialog(title, note, rows, agree, ok, form.DeviceDpi / 96f)) { d.StartPosition = FormStartPosition.Manual; d.Location = new Point(60, 60); d.Show(); Shot(d, "confirm"); }
                    return accept;
                };
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(40, 40);
                form.Show();
                form.UsePreset(Catalog.Presets[1]);
                Shot(form, "main");
                form.Show(MainForm.Page.Programs); Shot(form, "programs");
                form.Show(MainForm.Page.Startup); Shot(form, "startup");
                accept = false;
                form.ConfirmChanges();
                Check(s.Writes == 0 && installs == 0, "cancel changes nothing");
                accept = true;
                form.ConfirmChanges();
                Pump(delegate { return titles.Count == 3; });
                Check(s.V[Ext] == "dword:0" && installs == 3 && titles[2].Contains("실패 0개"), "apply from screen, " + installs + " installs");
                form.Show(MainForm.Page.Settings); Shot(form, "applied");
                form.Show(MainForm.Page.Restore); Shot(form, "restore");
                form.Show(MainForm.Page.Drivers);
                Thread.Sleep(300);
                Shot(form, "drivers");
                e.Devices = delegate { return new DeviceScan { Total = 150 }; };
                e.HardwareId = "HW2";
                using (var empty = new MainForm(e)) { empty.StartPosition = FormStartPosition.Manual; empty.Location = new Point(80, 80); empty.Show(); empty.Show(MainForm.Page.Drivers); for (int i = 0; i < 100; i++) { Application.DoEvents(); Thread.Sleep(10); } Shot(empty, "drivers-empty"); }
            }
        }

        // ---------------- 이 PC 를 읽기만 한다 ----------------
        static void Sys()
        {
            Env e = Env.Real(Path.Combine(work, "system"));
            foreach (Item i in Catalog.Items) { string now = Planner.NowText(e.Sys, i); Console.WriteLine(i.Name + ": " + now + " " + Planner.Locked(e.Sys, i)); Check(now != "N/A", "read " + i.Id); }
            foreach (StartupEntry x in e.Startups()) Console.WriteLine("시작 [" + Startup.Text(Startup.Enabled(e.Sys.Read(x.Target))) + "] " + x.Name + (x.Locked ? " (보안)" : ""));
            List<string> names = e.InstalledPrograms();
            foreach (ProgramInfo p in Catalog.Programs) if (p.IsInstalled(names)) Console.WriteLine("설치됨 " + p.Name);
            DeviceScan d = e.Devices();
            Check(d.Error == null && d.Total > 20, "devices " + d.Total + " " + d.Error);
            Console.WriteLine(new Report { Devices = d }.DeviceText());
            Console.WriteLine("메인보드 " + e.Model + ", 같은 PC 확인 " + (e.HardwareId.Length > 0 ? "가능" : "불가") + ", 추가 드라이버 " + Engine.InstalledDrivers() + "개, 관리자 " + e.IsAdmin);
            // 지금 동작하는 장치의 드라이버를 Windows 의 INF 폴더에서 같은 방법으로 찾을 수 있어야 한다.
            var w = Stopwatch.StartNew();
            List<Inf> infs = Inf.Scan(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF"));
            Console.WriteLine("INF " + infs.Count + "개 읽기 " + w.ElapsedMilliseconds + "ms");
            int total = 0, hit = 0;
            using (var q = new System.Management.ManagementObjectSearcher("SELECT DeviceID, HardWareID, InfName FROM Win32_PnPSignedDriver WHERE InfName LIKE 'oem%'"))
                foreach (System.Management.ManagementObject o in q.Get())
                {
                    string id = o["DeviceID"] as string, inf = o["InfName"] as string;
                    using (var q2 = new System.Management.ManagementObjectSearcher("SELECT HardwareID, CompatibleID FROM Win32_PnPEntity WHERE DeviceID='" + id.Replace("\\", "\\\\").Replace("'", "\\'") + "'"))
                        foreach (System.Management.ManagementObject o2 in q2.Get())
                        {
                            var hw = Device.Ids(o2["HardwareID"] as string[], o2["CompatibleID"] as string[]);
                            Inf used = infs.Find(delegate(Inf i) { return Path.GetFileName(i.Path).Equals(inf, StringComparison.OrdinalIgnoreCase); });
                            if (hw.Length == 0 || used == null || used.Firmware) continue;
                            total++;
                            if (Candidate.Match(new Device { HardwareIds = hw }, new List<Inf> { used }).Count > 0) hit++; else Console.WriteLine("  못 찾음 " + inf + " " + hw[0]);
                        }
                }
            Console.WriteLine("설치된 드라이버와 장치 ID 대조 " + hit + "/" + total);
            Check(hit == total, "installed drivers are found by device id");
        }

        static void Wu()
        {
            var all = new List<Device>();
            using (var q = new System.Management.ManagementObjectSearcher("SELECT DeviceID, HardwareID, CompatibleID FROM Win32_PnPEntity"))
                foreach (System.Management.ManagementObject o in q.Get()) all.Add(new Device { Id = (string)o["DeviceID"], HardwareIds = Device.Ids(o["HardwareID"] as string[], o["CompatibleID"] as string[]) });
            var w = Stopwatch.StartNew();
            var r = UpdateDrivers.Find(all);
            Console.WriteLine("검색 " + w.Elapsed.TotalSeconds.ToString("0") + "초, 후보가 있는 장치 " + r.Count);
            foreach (var kv in r) foreach (Candidate c in kv.Value) Console.WriteLine("  " + c.Title + " " + c.Date.ToString("yyyy-MM-dd"));
        }
    }
}
