using System;
using System.Collections.Generic;
using System.Globalization;

namespace WinSetup
{
    class Option
    {
        public string Text;
        public string[] Values;     // Item.Targets 와 같은 순서
        public Option(string text, params string[] values) { Text = text; Values = values; }
    }

    class Item
    {
        public string Id, Group, Name, Policy;      // Policy: 이 값이 있으면 회사 정책이 관리하므로 바꾸지 않는다
        public string[] Targets, Defaults;          // Defaults: 값이 없을 때 Windows 의 동작. 모르면 null
        public Option[] Options;
        public Func<string[], string> Describe;     // 선택지에 없는 값의 설명
        public bool Admin { get { return Targets[0].StartsWith("REG|HKLM|"); } }
        public Option Find(string text) { return Array.Find(Options, delegate(Option o) { return o.Text == text; }); }
    }

    class Preset
    {
        public string Name, Hint;
        public Dictionary<string, string> Choices = new Dictionary<string, string>();  // 항목 Id, 선택지 이름
        public string[] Programs;
    }

    class ProgramInfo
    {
        public string Id, Name, Site, Match;        // Match: 설치 목록의 이름에서 찾을 글자. | 로 구분, = 로 시작하면 이름 전체가 같아야 한다
        public ProgramInfo(string id, string name, string site, string match) { Id = id; Name = name; Site = site; Match = match; }
        public bool IsInstalled(List<string> names)
        {
            foreach (string n in names) foreach (string m in Match.Split('|')) if (m[0] == '=' ? n.Equals(m.Substring(1), StringComparison.OrdinalIgnoreCase) : n.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }

    // 바꿀 수 있는 것은 모두 여기에 있다. 보안 기능(Defender, UAC, 방화벽)과 업데이트 차단은 넣지 않는다.
    static class Catalog
    {
        private const string Exp = @"REG|HKCU|Software\Microsoft\Windows\CurrentVersion\Explorer\";
        internal const string Ux = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
        private const string WuPolicy = @"REG|HKLM|SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        internal const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        public static readonly Item[] Items = Build();

        private static Item Icon(string id, string name, string guid, bool shown)
        {
            return new Item { Id = id, Group = "바탕화면 아이콘", Name = name, Targets = new[] { Exp + @"HideDesktopIcons\NewStartPanel|" + guid }, Defaults = new[] { shown ? "dword:0" : "dword:1" }, Options = new[] { new Option("표시", "dword:0"), new Option("숨김", "dword:1") } };
        }

        private static Item[] Build()
        {
            Func<string[], string> minutes = delegate(string[] v) { return Minutes(v[0]); };
            return new[]
            {
                Icon("icon.pc", "내 PC", "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", false),
                Icon("icon.user", "사용자 폴더", "{59031a47-3f72-44a7-89c5-5595fe6b30ee}", false),
                Icon("icon.network", "네트워크", "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", false),
                Icon("icon.control", "제어판", "{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", false),
                Icon("icon.recycle", "휴지통", "{645FF040-5081-101B-9F08-00AA002F954E}", true),

                new Item { Id = "exp.ext", Group = "파일 탐색기", Name = "파일 확장자", Targets = new[] { Exp + "Advanced|HideFileExt" }, Defaults = new[] { "dword:1" }, Options = new[] { new Option("표시", "dword:0"), new Option("숨김", "dword:1") } },
                new Item { Id = "exp.hidden", Group = "파일 탐색기", Name = "숨김 파일", Targets = new[] { Exp + "Advanced|Hidden" }, Defaults = new[] { "dword:2" }, Options = new[] { new Option("표시", "dword:1"), new Option("숨김", "dword:2") } },
                new Item { Id = "exp.launch", Group = "파일 탐색기", Name = "탐색기 시작 위치", Targets = new[] { Exp + "Advanced|LaunchTo" }, Defaults = new[] { "dword:2" }, Options = new[] { new Option("내 PC", "dword:1"), new Option("홈", "dword:2") } },

                new Item { Id = "power.scheme", Group = "전원 (콘센트 연결 시)", Name = "전원 구성표", Targets = new[] { "POWER|active" }, Defaults = new string[1],
                    Options = new[] { new Option("균형", "guid:" + Power.Balanced), new Option("고성능", "guid:" + Power.High), new Option("절전", "guid:" + Power.Saver) },
                    Describe = delegate(string[] v) { return Power.Name(new Guid(v[0].Substring(5))); } },
                new Item { Id = "power.video", Group = "전원 (콘센트 연결 시)", Name = "모니터 끄기", Targets = new[] { "POWER|{scheme}|VIDEOIDLE" }, Defaults = new string[1], Describe = minutes,
                    Options = new[] { new Option("5분", "num:300"), new Option("10분", "num:600"), new Option("15분", "num:900"), new Option("30분", "num:1800"), new Option("60분", "num:3600"), new Option("안 함", "num:0") } },
                new Item { Id = "power.sleep", Group = "전원 (콘센트 연결 시)", Name = "절전 모드", Targets = new[] { "POWER|{scheme}|STANDBYIDLE" }, Defaults = new string[1], Describe = minutes,
                    Options = new[] { new Option("30분", "num:1800"), new Option("60분", "num:3600"), new Option("120분", "num:7200"), new Option("안 함", "num:0") } },

                new Item { Id = "wu.hours", Group = "윈도우 업데이트", Name = "사용 시간 (자동 재시작 안 함)", Policy = WuPolicy + "|SetActiveHours",
                    Targets = new[] { "REG|HKLM|" + Ux + "|ActiveHoursStart", "REG|HKLM|" + Ux + "|ActiveHoursEnd", "REG|HKLM|" + Ux + "|SmartActiveHoursState" }, Defaults = new string[3],
                    Options = new[] { Hours(8, 22), Hours(9, 21), Hours(9, 3), Hours(12, 6) }, Describe = DescribeHours },
                new Item { Id = "wu.other", Group = "윈도우 업데이트", Name = "다른 Microsoft 제품 업데이트", Policy = WuPolicy + @"\AU|AllowMUUpdateService", Targets = new[] { "REG|HKLM|" + Ux + "|AllowMUUpdateService" }, Defaults = new[] { "dword:0" }, Options = new[] { new Option("받기", "dword:1"), new Option("받지 않음", "dword:0") } },
                new Item { Id = "wu.notify", Group = "윈도우 업데이트", Name = "재시작 필요 알림", Policy = WuPolicy + "|SetAutoRestartNotificationDisable", Targets = new[] { "REG|HKLM|" + Ux + "|RestartNotificationsAllowed2" }, Defaults = new[] { "dword:0" }, Options = new[] { new Option("켜기", "dword:1"), new Option("끄기", "dword:0") } },
            };
        }

        private static string HourText(int a, int b) { return a.ToString("00") + "시~" + b.ToString("00") + "시"; }
        private static Option Hours(int a, int b) { return new Option(HourText(a, b), "dword:" + a, "dword:" + b, "dword:2"); }
        private static string DescribeHours(string[] v)
        {
            if (v[2] == "dword:1") return "자동 조정";
            int a, b;
            if (!Int(v[0], out a) || !Int(v[1], out b)) return v[0] == "none" && v[1] == "none" ? "Windows 기본값" : "알 수 없는 값";
            return HourText(a, b) + (v[2] == "none" ? " (자동 조정 여부 N/A)" : "");
        }

        private static bool Int(string v, out int n) { n = 0; return v != null && int.TryParse(v.Substring(v.IndexOf(':') + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }

        internal static string Minutes(string v)
        {
            int n;
            if (!Int(v, out n)) return "N/A";
            return n == 0 ? "안 함" : n % 60 == 0 ? n / 60 + "분" : n + "초";
        }

        public static Item Get(string id) { return Array.Find(Items, delegate(Item i) { return i.Id == id; }); }

        // 배포가 무료여도 회사에서 쓰려면 유료인 프로그램(원격 제어 등)은 넣지 않는다.
        public static readonly ProgramInfo[] Programs =
        {
            new ProgramInfo("Google.Chrome", "Chrome", "https://www.google.com/chrome/", "Google Chrome"),
            new ProgramInfo("Bandisoft.Bandizip", "반디집", "https://www.bandisoft.com/bandizip/", "Bandizip|반디집"),
            new ProgramInfo("7zip.7zip", "7-Zip", "https://www.7-zip.org/", "7-Zip"),
            new ProgramInfo("Kakao.KakaoTalk", "카카오톡", "https://www.kakaocorp.com/page/service/service/KakaoTalk", "카카오톡|KakaoTalk"),
            new ProgramInfo("Adobe.Acrobat.Reader.64-bit", "Acrobat Reader", "https://get.adobe.com/reader/", "Adobe Acrobat"),
            new ProgramInfo("TheDocumentFoundation.LibreOffice", "LibreOffice", "https://www.libreoffice.org/", "LibreOffice"),
            new ProgramInfo("Bandisoft.Honeyview", "꿀뷰", "https://www.bandisoft.com/honeyview/", "Honeyview|꿀뷰"),
            new ProgramInfo("Daum.PotPlayer", "팟플레이어", "https://potplayer.daum.net/", "PotPlayer|팟플레이어"),
            new ProgramInfo("VideoLAN.VLC", "VLC", "https://www.videolan.org/vlc/", "VLC media player"),
            new ProgramInfo("Notepad++.Notepad++", "Notepad++", "https://notepad-plus-plus.org/", "Notepad++"),
            new ProgramInfo("Microsoft.VCRedist.2015+.x64", "Visual C++ 런타임 (x64)", "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist", "Visual C++ v14 Redistributable (x64)|Visual C++ 2015-2022 Redistributable (x64)"),
            new ProgramInfo("Valve.Steam", "Steam", "https://store.steampowered.com/", "=Steam"),
            new ProgramInfo("Discord.Discord", "Discord", "https://discord.com/", "Discord"),
            new ProgramInfo("EpicGames.EpicGamesLauncher", "Epic Games Launcher", "https://store.epicgames.com/", "Epic Games Launcher"),
            new ProgramInfo("OBSProject.OBSStudio", "OBS Studio", "https://obsproject.com/", "OBS Studio"),
            new ProgramInfo("CPUID.CPU-Z", "CPU-Z", "https://www.cpuid.com/softwares/cpu-z.html", "CPU-Z"),
        };

        private static Preset P(string name, string hint, string scheme, string video, string sleep, params string[] programs)
        {
            var p = new Preset { Name = name, Hint = hint, Programs = programs };
            p.Choices["icon.pc"] = "표시";
            p.Choices["exp.ext"] = "표시";
            if (scheme != null) p.Choices["power.scheme"] = scheme;
            p.Choices["power.video"] = video;
            p.Choices["power.sleep"] = sleep;
            return p;
        }

        public static readonly Preset[] Presets =
        {
            P("매장용", "카운터, 전시 PC. 화면과 절전을 끄지 않습니다", null, "안 함", "안 함", "Google.Chrome", "Bandisoft.Bandizip"),
            P("사무용", "모니터 15분, 절전 안 함", null, "15분", "안 함", "Google.Chrome", "Bandisoft.Bandizip", "Kakao.KakaoTalk", "Adobe.Acrobat.Reader.64-bit"),
            P("게임용", "고성능, 모니터 30분, 절전 안 함", "고성능", "30분", "안 함", "Google.Chrome", "Bandisoft.Bandizip", "Valve.Steam", "Discord.Discord", "Microsoft.VCRedist.2015+.x64"),
            P("방송용", "고성능, 화면과 절전을 끄지 않습니다", "고성능", "안 함", "안 함", "Google.Chrome", "Bandisoft.Bandizip", "OBSProject.OBSStudio", "Discord.Discord"),
        };

        // 관리자 권한으로 실행된 쪽이 받아들이는 대상. 이 밖의 요청은 거절한다.
        public static bool AdminAllowed(string target, string value)
        {
            string[] p = target.Split(new[] { '|' }, 4);
            if (p.Length != 4 || p[0] != "REG" || p[1] != "HKLM" || p[3].Length == 0 || value == null) return false;
            if (p[2].Equals(Ux, StringComparison.OrdinalIgnoreCase))
            {
                uint n;
                bool known = false;
                foreach (Item i in Items) if (i.Admin && Array.IndexOf(i.Targets, target) >= 0) known = true;
                return known && (value == "none" || value.StartsWith("dword:") && uint.TryParse(value.Substring(6), NumberStyles.None, CultureInfo.InvariantCulture, out n));
            }
            if (p[2] != Approved + "Run" && p[2] != Approved + "Run32" && p[2] != Approved + "StartupFolder") return false;
            return value == "none" || System.Text.RegularExpressions.Regex.IsMatch(value, "\\Abin:([0-9A-F]{2}){1,64}\\z");
        }
    }
}
