using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace WinSetup
{
    class StartupEntry
    {
        public string Name, Command, Scope, Target;
        public bool Locked;     // 보안 프로그램은 끄지 않는다
    }

    // 작업 관리자의 "시작 앱"과 같은 값을 쓴다. 항목 자체는 지우지 않는다.
    static class Startup
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";

        public static List<StartupEntry> Scan()
        {
            var l = new List<StartupEntry>();
            Keys(l, Registry.CurrentUser, Run, "이 계정", "REG|HKCU|" + Catalog.Approved + "Run|");
            Keys(l, Registry.LocalMachine, Run, "모든 사용자", "REG|HKLM|" + Catalog.Approved + "Run|");
            Keys(l, Registry.LocalMachine, Run32, "모든 사용자", "REG|HKLM|" + Catalog.Approved + "Run32|");
            Folder(l, Environment.SpecialFolder.Startup, "이 계정", "REG|HKCU|" + Catalog.Approved + "StartupFolder|");
            Folder(l, Environment.SpecialFolder.CommonStartup, "모든 사용자", "REG|HKLM|" + Catalog.Approved + "StartupFolder|");
            return l;
        }

        private static void Keys(List<StartupEntry> l, RegistryKey root, string path, string scope, string target)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(path))
                {
                    if (k == null) return;
                    foreach (string n in k.GetValueNames())
                    {
                        string cmd = Convert.ToString(k.GetValue(n));
                        if (n.Length > 0 && cmd.Length > 0) l.Add(new StartupEntry { Name = n, Command = cmd, Scope = scope, Target = target + n, Locked = IsSecurity(n + " " + cmd) });
                    }
                }
            }
            catch (Exception ex) { Program.LogException(ex); }
        }

        private static void Folder(List<StartupEntry> l, Environment.SpecialFolder folder, string scope, string target)
        {
            try
            {
                string dir = Environment.GetFolderPath(folder);
                if (dir.Length == 0 || !Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir))
                {
                    string n = Path.GetFileName(f);
                    if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    l.Add(new StartupEntry { Name = n, Command = f, Scope = scope, Target = target + n, Locked = IsSecurity(n) });
                }
            }
            catch (Exception ex) { Program.LogException(ex); }
        }

        internal static bool IsSecurity(string text)
        {
            foreach (string s in new[] { "SecurityHealth", "Windows Defender", "AhnLab", "\\V3", "ALYac", "알약", "Kaspersky", "Avast", "AVG", "Norton", "McAfee", "ESET", "Bitdefender", "Malwarebytes" })
                if (text.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // 첫 바이트가 짝수면 켜짐, 홀수면 꺼짐. 값이 없으면 켜짐.
        public static bool? Enabled(string value)
        {
            if (value == "none") return true;
            if (value == null || !value.StartsWith("bin:") || value.Length < 6) return null;
            return (Convert.ToInt32(value.Substring(4, 2), 16) & 1) == 0;
        }

        public static string Text(bool? on) { return on == null ? "N/A" : on.Value ? "켜짐" : "꺼짐"; }

        public static string Value(bool on, DateTime now)
        {
            var b = new byte[12];
            b[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(now.ToFileTimeUtc()).CopyTo(b, 4);
            return "bin:" + BitConverter.ToString(b).Replace("-", "");
        }
    }
}
