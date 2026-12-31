using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WinSetup
{
    class Part { public string Target, Before, After; }

    // 화면에 한 줄로 보이는 변경. 여러 값으로 된 항목은 함께 바꾸고 함께 되돌린다.
    class Change
    {
        public string Label = "", BeforeText = "", AfterText = "";
        public List<Part> Parts = new List<Part>();
        public bool Admin { get { return Parts.Exists(delegate(Part p) { return p.Target.StartsWith("REG|HKLM|"); }); } }
    }

    static class Planner
    {
        private static string[] Targets(Item it, string scheme) { return Array.ConvertAll(it.Targets, delegate(string t) { return t.Replace("{scheme}", scheme); }); }
        private static string[] ReadAll(ISystem sys, string[] targets) { return Array.ConvertAll(targets, delegate(string t) { return sys.Read(t); }); }
        private static string ActiveScheme(ISystem sys) { string v = sys.Read("POWER|active"); return v == null ? "" : v.Substring(5); }

        private static bool Same(Item it, string[] now, Option o)
        {
            for (int i = 0; i < now.Length; i++) if ((now[i] == "none" ? it.Defaults[i] : now[i]) != o.Values[i]) return false;
            return true;
        }

        private static string Text(Item it, string[] now)
        {
            if (Array.IndexOf(now, null) >= 0) return "N/A";
            foreach (Option o in it.Options) if (Same(it, now, o)) return o.Text;
            return it.Describe != null ? it.Describe(now) : "알 수 없는 값";
        }

        public static string NowText(ISystem sys, Item it) { return Text(it, ReadAll(sys, Targets(it, ActiveScheme(sys)))); }

        // 바꿀 수 없으면 이유, 바꿀 수 있으면 null
        public static string Locked(ISystem sys, Item it)
        {
            if (it.Policy != null && sys.Read(it.Policy) != "none") return "회사 정책이 관리함";
            return Array.IndexOf(ReadAll(sys, Targets(it, ActiveScheme(sys))), null) >= 0 ? "읽지 못해 바꾸지 않음" : null;
        }

        public static bool Available(ISystem sys, Item it, Option o)
        {
            return it.Id != "power.scheme" || sys.Read("POWER|" + o.Values[0].Substring(5) + "|VIDEOIDLE") != null;
        }

        public static List<Change> Build(ISystem sys, Dictionary<string, Option> choices, List<StartupEntry> startups, Dictionary<string, bool> startupChoices, DateTime time)
        {
            var list = new List<Change>();
            string active = ActiveScheme(sys), scheme = active;
            Option so;
            if (choices.TryGetValue("power.scheme", out so) && Available(sys, Catalog.Get("power.scheme"), so)) scheme = so.Values[0].Substring(5);

            foreach (Item it in Catalog.Items)
            {
                Option o;
                if (!choices.TryGetValue(it.Id, out o) || Locked(sys, it) != null || !Available(sys, it, o)) continue;
                string[] targets = Targets(it, scheme), now = ReadAll(sys, targets);
                if (Array.IndexOf(now, null) >= 0 || Same(it, now, o)) continue;
                bool other = it.Group.StartsWith("전원") && it.Id != "power.scheme" && scheme != active;
                var c = new Change { Label = it.Name + (other ? " (" + so.Text + " 구성표)" : ""), BeforeText = Text(it, now), AfterText = o.Text };
                for (int i = 0; i < targets.Length; i++) if (now[i] != o.Values[i]) c.Parts.Add(new Part { Target = targets[i], Before = now[i], After = o.Values[i] });
                // 구성표를 바꾸면 모니터와 절전 시간도 그 구성표의 값으로 바뀐다.
                if (it.Id == "power.scheme")
                    foreach (string id in new[] { "power.video", "power.sleep" })
                    {
                        Item t = Catalog.Get(id);
                        string[] v = ReadAll(sys, Targets(t, scheme));
                        Option picked;      // 따로 바꿀 줄이 생기는 항목은 거기서 보여준다
                        if (!choices.TryGetValue(id, out picked) || Array.IndexOf(v, null) >= 0 || Same(t, v, picked)) c.AfterText += ", " + t.Name + " " + Text(t, v);
                    }
                list.Add(c);
            }
            foreach (StartupEntry e in startups)
            {
                bool want;
                string now = sys.Read(e.Target);
                bool? on = Startup.Enabled(now);
                if (e.Locked || !startupChoices.TryGetValue(e.Target, out want) || on == null || on.Value == want) continue;
                var c = new Change { Label = "시작 프로그램 " + e.Name, BeforeText = Startup.Text(on), AfterText = Startup.Text(want) };
                c.Parts.Add(new Part { Target = e.Target, Before = now, After = Startup.Value(want, time) });
                list.Add(c);
            }
            return list;
        }
    }

    enum RestoreState { Ready, Already, Drifted, Unreadable }

    class Backup
    {
        public string Path, Kind, PcId, UserId;
        public DateTime Time;
        public List<Change> Changes = new List<Change>();

        private static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n"); }
        private static string Unesc(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '\\' || i + 1 == s.Length) { sb.Append(s[i]); continue; }
                char c = s[++i];
                sb.Append(c == 't' ? '\t' : c == 'r' ? '\r' : c == 'n' ? '\n' : c);
            }
            return sb.ToString();
        }

        // 값을 바꾸기 전에 부른다. 저장한 파일을 다시 읽어 확인하고, 저장하지 못하면 예외가 나서 아무것도 바뀌지 않는다.
        public static Backup Save(string dir, string kind, string pc, string user, List<Change> changes)
        {
            Directory.CreateDirectory(dir);
            var b = new Backup { Kind = kind, PcId = pc, UserId = user, Time = DateTime.Now, Changes = changes };
            b.Path = System.IO.Path.Combine(dir, "backup_" + b.Time.ToString("yyyyMMdd_HHmmss_fff") + ".txt");
            var sb = new StringBuilder("WINSETUP-BACKUP\t1\r\n");
            sb.Append("INFO\t" + b.Time.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + kind + "\t" + pc + "\t" + user + "\r\n");
            foreach (Change c in changes)
            {
                sb.Append("CHANGE\t" + Esc(c.Label) + "\t" + Esc(c.BeforeText) + "\t" + Esc(c.AfterText) + "\r\n");
                foreach (Part p in c.Parts) sb.Append("PART\t" + Esc(p.Target) + "\t" + Esc(p.Before) + "\t" + Esc(p.After) + "\r\n");
            }
            sb.Append("END\r\n");
            byte[] data = new UTF8Encoding(true).GetPreamble();
            using (var fs = new FileStream(b.Path, FileMode.CreateNew, FileAccess.Write))
            {
                fs.Write(data, 0, data.Length);
                data = Encoding.UTF8.GetBytes(sb.ToString());
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
            if (Load(b.Path) == null || File.ReadAllText(b.Path, Encoding.UTF8) != sb.ToString()) throw new IOException("백업 파일을 다시 읽지 못했습니다.");
            return b;
        }

        // 잘렸거나 형식이 다르면 null
        public static Backup Load(string path)
        {
            try
            {
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                if (lines.Length < 3 || lines[0] != "WINSETUP-BACKUP\t1" || lines[lines.Length - 1] != "END") return null;
                string[] h = lines[1].Split('\t');
                var b = new Backup { Path = path, Time = DateTime.ParseExact(h[1], "yyyy-MM-dd HH:mm:ss", null), Kind = h[2], PcId = h[3], UserId = h[4] };
                for (int i = 2; i < lines.Length - 1; i++)
                {
                    string[] f = Array.ConvertAll(lines[i].Split('\t'), Unesc);
                    if (f.Length != 4) return null;
                    if (f[0] == "CHANGE") b.Changes.Add(new Change { Label = f[1], BeforeText = f[2], AfterText = f[3] });
                    else if (f[0] == "PART") b.Changes[b.Changes.Count - 1].Parts.Add(new Part { Target = f[1], Before = f[2], After = f[3] });
                    else return null;
                }
                return b;
            }
            catch { return null; }
        }

        // 최신 것부터. 읽지 못한 파일 수는 bad 로 알린다.
        public static List<Backup> LoadAll(string dir, out int bad)
        {
            bad = 0;
            var l = new List<Backup>();
            if (!Directory.Exists(dir)) return l;
            string[] files = Directory.GetFiles(dir, "backup_*.txt");
            Array.Sort(files, StringComparer.Ordinal);
            Array.Reverse(files);
            foreach (string f in files) { Backup b = Load(f); if (b == null) bad++; else l.Add(b); }
            return l;
        }

        public static RestoreState State(ISystem sys, Change c)
        {
            bool before = true, after = true;
            foreach (Part p in c.Parts)
            {
                string now = sys.Read(p.Target);
                if (now == null) return RestoreState.Unreadable;
                before &= now == p.Before;
                after &= now == p.After;
            }
            return before ? RestoreState.Already : after ? RestoreState.Ready : RestoreState.Drifted;
        }

        // selected 는 최신 것부터. 같은 값이 여러 백업에 있으면 가장 오래된 원래 값으로 되돌린다.
        public static List<Change> PlanRestore(ISystem sys, List<Change> selected)
        {
            var result = new List<Change>();
            foreach (Change c in selected)
            {
                var n = new Change { Label = c.Label, AfterText = c.BeforeText };
                foreach (Part p in c.Parts) n.Parts.Add(new Part { Target = p.Target, After = p.Before });
                foreach (Change newer in result.ToArray())
                {
                    if (!newer.Parts.Exists(delegate(Part a) { return n.Parts.Exists(delegate(Part b) { return a.Target == b.Target; }); })) continue;
                    foreach (Part a in newer.Parts) if (!n.Parts.Exists(delegate(Part b) { return a.Target == b.Target; })) n.Parts.Add(a);
                    n.BeforeText = newer.BeforeText;
                    result.Remove(newer);
                }
                if (n.BeforeText.Length == 0) n.BeforeText = State(sys, c) == RestoreState.Ready ? c.AfterText : "다른 값";
                result.Add(n);
            }
            foreach (Change c in result.ToArray())
            {
                foreach (Part p in c.Parts) p.Before = sys.Read(p.Target);
                if (c.Parts.Exists(delegate(Part p) { return p.Before == null; })) { result.Remove(c); continue; }
                c.Parts.RemoveAll(delegate(Part p) { return p.Before == p.After; });
                if (c.Parts.Count == 0) result.Remove(c);
            }
            return result;
        }
    }
}
