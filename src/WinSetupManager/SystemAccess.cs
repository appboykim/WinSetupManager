using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace WinSetup
{
    // 설정을 읽고 쓰는 유일한 통로. 시험에서는 가짜로 바꾼다.
    //   대상  REG|HKCU|경로|이름   POWER|active   POWER|<구성표>|VIDEOIDLE   POWER|<구성표>|STANDBYIDLE
    //   값    none(값이 없음)   dword:1   bin:0200..   sz:글자   guid:<구성표>   num:900
    // Read 는 읽지 못하면 null, Write 는 실패하면 예외.
    interface ISystem
    {
        string Read(string target);
        void Write(string target, string value);
    }

    class RealSystem : ISystem
    {
        private readonly string testRoot;   // 시험용. 지정하면 HKCU, HKLM 을 이 경로(HKCU 아래)로 돌린다.
        public RealSystem() { }
        public RealSystem(string testRoot) { this.testRoot = testRoot; }

        public string Read(string target)
        {
            try
            {
                string[] p = target.Split(new[] { '|' }, target.StartsWith("REG|") ? 4 : 3);
                if (p[0] == "REG")
                {
                    using (RegistryKey k = Open(p[1], p[2], false))
                    {
                        if (k == null) return "none";
                        object v = k.GetValue(p[3], null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (v == null) return "none";
                        switch (k.GetValueKind(p[3]))
                        {
                            case RegistryValueKind.DWord: return "dword:" + unchecked((uint)(int)v).ToString(CultureInfo.InvariantCulture);
                            case RegistryValueKind.Binary: return "bin:" + BitConverter.ToString((byte[])v).Replace("-", "");
                            case RegistryValueKind.String: return "sz:" + v;
                            default: return null;
                        }
                    }
                }
                if (p[1] == "active") { Guid g; return Power.Active(out g) ? "guid:" + g : null; }
                uint sec;
                return Power.ReadAc(new Guid(p[1]), p[2], out sec) ? "num:" + sec : null;
            }
            catch { return null; }
        }

        public void Write(string target, string value)
        {
            string[] p = target.Split(new[] { '|' }, target.StartsWith("REG|") ? 4 : 3);
            string body = value.Substring(value.IndexOf(':') + 1);
            if (p[0] == "REG")
            {
                if (value == "none")
                {
                    using (RegistryKey k = Open(p[1], p[2], true)) if (k != null) k.DeleteValue(p[3], false);
                    return;
                }
                using (RegistryKey k = Root(p[1]).CreateSubKey(Sub(p[1], p[2])))
                {
                    if (value.StartsWith("dword:")) k.SetValue(p[3], unchecked((int)uint.Parse(body, CultureInfo.InvariantCulture)), RegistryValueKind.DWord);
                    else if (value.StartsWith("bin:")) k.SetValue(p[3], Bytes(body), RegistryValueKind.Binary);
                    else if (value.StartsWith("sz:")) k.SetValue(p[3], body, RegistryValueKind.String);
                    else throw new ArgumentException("알 수 없는 값: " + value);
                }
                return;
            }
            if (testRoot != null) throw new InvalidOperationException("시험에서는 전원 설정을 바꾸지 않습니다.");
            if (p[1] == "active") { Power.SetActive(new Guid(body)); return; }
            Power.WriteAc(new Guid(p[1]), p[2], uint.Parse(body, CultureInfo.InvariantCulture));
        }

        private RegistryKey Root(string hive)
        {
            if (hive != "HKCU" && hive != "HKLM") throw new ArgumentException("알 수 없는 하이브: " + hive);
            return testRoot != null || hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
        }
        private string Sub(string hive, string path) { return testRoot == null ? path : testRoot + "\\" + hive + "\\" + path; }
        private RegistryKey Open(string hive, string path, bool write) { return Root(hive).OpenSubKey(Sub(hive, path), write); }

        internal static byte[] Bytes(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }
    }

    // 전원 설정(콘센트 연결 시). 일반 사용자 권한으로 바꿀 수 있다.
    static class Power
    {
        public static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"), High = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), Saver = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");
        private static Guid video = new Guid("7516b95f-f776-4464-8c53-06167f40cc99"), videoIdle = new Guid("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
        private static Guid sleep = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20"), sleepIdle = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");

        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr sub, uint access, uint index, byte[] buffer, ref uint size);
        [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, ref uint size);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

        private static void Ok(uint error) { if (error != 0) throw new Win32Exception((int)error); }

        public static bool Active(out Guid g)
        {
            IntPtr p;
            g = Guid.Empty;
            if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return false;
            g = (Guid)Marshal.PtrToStructure(p, typeof(Guid));
            LocalFree(p);
            return true;
        }

        public static List<Guid> Schemes()
        {
            var l = new List<Guid>();
            for (uint i = 0; ; i++)
            {
                var b = new byte[16];
                uint n = 16;
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16, i, b, ref n) != 0) return l;
                l.Add(new Guid(b));
            }
        }

        public static string Name(Guid g)
        {
            if (g == Balanced) return "균형";
            if (g == High) return "고성능";
            if (g == Saver) return "절전";
            var b = new byte[512];
            uint n = 512;
            if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, b, ref n) != 0 || n < 4) return "다른 구성표";
            return Encoding.Unicode.GetString(b, 0, (int)n).TrimEnd('\0');
        }

        private static void Ids(string name, out Guid sub, out Guid set)
        {
            if (name == "VIDEOIDLE") { sub = video; set = videoIdle; }
            else if (name == "STANDBYIDLE") { sub = sleep; set = sleepIdle; }
            else throw new ArgumentException("알 수 없는 전원 항목: " + name);
        }

        public static bool ReadAc(Guid scheme, string name, out uint value)
        {
            Guid a, b;
            Ids(name, out a, out b);
            value = 0;
            return Schemes().Contains(scheme) && PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref a, ref b, out value) == 0;
        }

        public static void WriteAc(Guid scheme, string name, uint value)
        {
            Guid a, b, active;
            Ids(name, out a, out b);
            Ok(PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref a, ref b, value));
            if (Active(out active) && active == scheme) Ok(PowerSetActiveScheme(IntPtr.Zero, ref scheme));  // 다시 켜야 바로 반영된다
        }

        public static void SetActive(Guid g)
        {
            if (!Schemes().Contains(g)) throw new InvalidOperationException("이 PC에 없는 전원 구성표입니다.");
            Ok(PowerSetActiveScheme(IntPtr.Zero, ref g));
        }
    }
}
