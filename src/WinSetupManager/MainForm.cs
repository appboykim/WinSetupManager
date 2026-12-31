using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace WinSetup
{
    // 800×600 고정 화면. 좌표는 96dpi 기준이고 화면 배율(s)만큼 확대한다.
    class MainForm : Form
    {
        internal enum Page { Settings, Programs, Startup, Drivers, Restore }
        private static readonly string[] PageNames = { "설정", "프로그램", "시작 프로그램", "드라이버", "복원" };

        private readonly float s;
        private readonly Env env;
        private readonly Settings settings;
        private readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        private readonly List<Button> tabs = new List<Button>(), presetButtons = new List<Button>(), driverButtons = new List<Button>();
        private RowList list;
        private Button main, save;
        private TextBox customer, ticket;
        private Page page;
        private bool busy;
        private volatile bool cancel;
        private string message = "";
        private Color messageColor = Theme.Muted;

        // 고른 것
        private readonly Dictionary<string, Option> choices = new Dictionary<string, Option>();
        private readonly HashSet<string> programs = new HashSet<string>();
        private readonly Dictionary<string, bool> startupChoices = new Dictionary<string, bool>();
        private readonly Dictionary<string, Candidate> driverChoices = new Dictionary<string, Candidate>();
        private readonly HashSet<string> fullBackups = new HashSet<string>();
        private readonly HashSet<Change> restore = new HashSet<Change>();

        // 읽은 것
        private List<StartupEntry> startups = new List<StartupEntry>();
        private List<string> installed = new List<string>();
        private DeviceScan devices;
        private Dictionary<string, List<Candidate>> candidates = new Dictionary<string, List<Candidate>>();
        private List<DriverBackup> driverBackups = new List<DriverBackup>();
        private List<Backup> backups = new List<Backup>();
        private int badBackups;
        private readonly List<ResultRow> history = new List<ResultRow>();

        internal Func<string, string, List<Row>, string, string, bool> Confirm;     // 시험에서 바꾼다

        public MainForm(Env env)
        {
            this.env = env;
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
            settings = new Settings(env.DataDir);
            Confirm = delegate(string title, string note, List<Row> rows, string agree, string ok) { using (var d = new ListDialog(title, note, rows, agree, ok, s)) return d.ShowDialog(this) == DialogResult.OK; };
            BuildUi();
            Reload();
            Show(Page.Settings);
        }

        // 목록을 지우고 그리는 사이가 깜빡여 보이지 않게 한 번에 그린다. WS_EX_COMPOSITED 는 최상위 창에만 쓸 수 있다.
        protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; p.ExStyle |= 0x02000000; return p; } }

        private Rectangle R(float x, float y, float w, float h) { return Rectangle.Round(new RectangleF(x * s, y * s, w * s, h * s)); }
        private Font F(float px, FontStyle style)
        {
            string key = px + "" + style;
            Font f;
            if (!fonts.TryGetValue(key, out f)) fonts[key] = f = new Font("Malgun Gothic", px * s, style, GraphicsUnit.Pixel);
            return f;
        }

        private void BuildUi()
        {
            Text = "WinSetup Manager";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size((int)(800 * s), (int)(600 * s));
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            DoubleBuffered = true;
            Font = F(12, FontStyle.Regular);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            int x = 18;
            for (int i = 0; i < PageNames.Length; i++)
            {
                Page p = (Page)i;
                int w = i == 2 ? 104 : 80;
                Button b = Flat(PageNames[i], x, 40, w, 32, Theme.Bg, Theme.Ink);
                b.Click += delegate { Show(p); };
                tabs.Add(b);
                x += w + 4;
            }
            x = 70;
            foreach (Preset preset in Catalog.Presets)
            {
                Preset p = preset;
                Button b = Flat(p.Name, x, 82, 76, 28, Theme.Track, Theme.Ink);
                b.Click += delegate { UsePreset(p); };
                presetButtons.Add(b);
                x += 82;
            }
            Button clear = Flat("선택 지우기", x, 82, 92, 28, Theme.Bg, Theme.Muted);
            clear.Click += delegate { ClearChoices(); Say("고른 것을 모두 지웠습니다.", Theme.Muted); ShowRows(); };
            presetButtons.Add(clear);

            driverButtons.Add(Flat("이 PC 드라이버 백업", 18, 82, 144, 28, Theme.Track, Theme.Ink));
            driverButtons.Add(Flat("폴더에서 찾기", 168, 82, 104, 28, Theme.Track, Theme.Ink));
            driverButtons.Add(Flat("Windows 업데이트에서 찾기", 278, 82, 176, 28, Theme.Track, Theme.Ink));
            driverButtons.Add(Flat("폴더 바꾸기", 460, 82, 92, 28, Theme.Bg, Theme.Muted));
            driverButtons.Add(Flat("폴더 열기", 556, 82, 80, 28, Theme.Bg, Theme.Muted));
            driverButtons[0].Click += delegate { BackupDrivers(); };
            driverButtons[1].Click += delegate { ScanDrivers(false); };
            driverButtons[2].Click += delegate { ScanDrivers(true); };
            driverButtons[3].Click += delegate { string d = PickFolder("드라이버를 모아 둔 폴더를 고르세요", env.DriverDir); if (d != null) { env.DriverDir = d; ScanDrivers(false); } };
            driverButtons[4].Click += delegate { OpenFolder(env.DriverDir); };

            list = new RowList(s) { Bounds = R(18, 140, 764, 366) };
            Controls.Add(list);

            customer = Input("고객", 50, 557, 110);
            ticket = Input("접수번호", 228, 557, 100);
            Flat("매장명", 346, 550, 50, 36, Theme.Bg, Theme.Muted).Click += delegate { using (var d = new SettingsDialog(settings, s)) d.ShowDialog(this); };
            Flat("보고서 폴더", 400, 550, 88, 36, Theme.Bg, Theme.Muted).Click += delegate { OpenFolder(env.DataDir); };
            save = Flat("보고서 저장", 492, 550, 110, 36, Theme.Track, Theme.Ink);
            save.Enabled = false;
            save.Click += delegate { SaveReport(); };
            main = Flat("", 612, 550, 170, 36, Theme.Accent, Color.White);
            main.Click += delegate { Main(); };
        }

        private Button Flat(string text, int x, int y, int w, int h, Color back, Color ink)
        {
            var b = new FlatTextButton { Text = text, Bounds = R(x, y, w, h), HoverColor = back == Theme.Accent ? Color.FromArgb(70, 130, 235) : back == Theme.Track ? Color.FromArgb(58, 67, 80) : Theme.Panel, BackColor = back, ForeColor = ink, Font = F(12, back == Theme.Accent ? FontStyle.Bold : FontStyle.Regular) };
            Controls.Add(b);
            return b;
        }

        private TextBox Input(string name, int x, int y, int w)
        {
            var t = new TextBox { AccessibleName = name, MaxLength = 30, BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Panel, ForeColor = Theme.Ink, Bounds = R(x, y, w, 24) };
            Controls.Add(t);
            return t;
        }

        private void Ui(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { } }
        private void Say(string text, Color c) { message = text; messageColor = c; Invalidate(); }

        // ---------------- 읽기와 화면 ----------------
        private void Reload()
        {
            startups = env.Startups();
            installed = env.InstalledPrograms();
            backups = Backup.LoadAll(env.BackupDir, out badBackups);
            restore.Clear();
            // 가장 최근 백업에서 그대로 되돌릴 수 있는 것만 미리 고른다. 그 뒤 다시 바뀐 값은 고르지 않는다.
            if (backups.Count > 0 && Mine(backups[0])) foreach (Change c in backups[0].Changes) if (Backup.State(env.Sys, c) == RestoreState.Ready) restore.Add(c);
        }
        private bool Mine(Backup b) { return b.PcId == env.PcId && b.UserId == env.UserId; }
        private void ToggleAll(Backup b)
        {
            List<Change> ready = b.Changes.FindAll(delegate(Change c) { return Backup.State(env.Sys, c) == RestoreState.Ready; });
            bool all = ready.TrueForAll(restore.Contains);
            foreach (Change c in ready) if (all) restore.Remove(c); else restore.Add(c);
            ShowRows();
        }

        internal void Show(Page p)
        {
            page = p;
            for (int i = 0; i < tabs.Count; i++) { tabs[i].BackColor = i == (int)p ? Theme.Track : Theme.Bg; tabs[i].Font = F(12, i == (int)p ? FontStyle.Bold : FontStyle.Regular); }
            foreach (Button b in presetButtons) b.Visible = p == Page.Settings || p == Page.Programs;
            foreach (Button b in driverButtons) b.Visible = p == Page.Drivers;
            list.AccessibleName = PageNames[(int)p];
            list.SelectedIndex = -1;
            if (!busy) Say("", Theme.Muted);
            if (p == Page.Drivers && devices == null && !busy) ScanDrivers(false);
            ShowRows();
        }

        private void ShowRows()
        {
            list.Col1 = page == Page.Drivers ? 0.36f : 0.40f;
            list.Col2 = page == Page.Drivers ? 0.58f : page == Page.Settings ? 0.68f : 0.66f;
            list.Fill(page == Page.Settings ? SettingRows() : page == Page.Programs ? ProgramRows() : page == Page.Startup ? StartupRows() : page == Page.Drivers ? DriverRows() : RestoreRows());
            main.Text = busy ? (main.Text == "설치 중단" ? main.Text : "작업 중") : page == Page.Drivers ? "설치할 드라이버 확인" : page == Page.Restore ? "복원할 내용 확인" : "바뀔 내용 확인";
            Enable();
            Invalidate();
        }

        private void Enable()
        {
            list.Enabled = !busy;
            main.Enabled = !busy || main.Text == "설치 중단" && !cancel;
            save.Enabled = !busy && history.Count > 0;
            foreach (Button b in presetButtons) b.Enabled = !busy;
            foreach (Button b in driverButtons) b.Enabled = !busy;
            foreach (Control c in Controls) if (c is FlatTextButton) c.Invalidate();
        }

        private void OpenMenu(List<KeyValuePair<string, Action>> items)
        {
            var m = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()), ShowImageMargin = false, Font = F(12, FontStyle.Regular) };
            foreach (var kv in items)
            {
                var a = kv.Value;
                var i = new ToolStripMenuItem(kv.Key.Replace("&", "&&")) { ForeColor = a == null ? Theme.Muted : Theme.Ink, Enabled = a != null };
                i.Click += delegate { a(); ShowRows(); };
                m.Items.Add(i);
            }
            m.Closed += delegate { Ui(delegate { m.Dispose(); }); };
            m.Show(list, list.MenuPoint());
        }
        private static KeyValuePair<string, Action> M(string text, Action a) { return new KeyValuePair<string, Action>(text, a); }

        private List<Row> SettingRows()
        {
            var rows = new List<Row>();
            string group = null;
            foreach (Item item in Catalog.Items)
            {
                Item it = item;
                if (it.Group != group) rows.Add(Row.Head((group = it.Group) + (it.Admin ? " · 관리자 권한 필요" : "")));
                string now = Planner.NowText(env.Sys, it), locked = Planner.Locked(env.Sys, it);
                Option o;
                choices.TryGetValue(it.Id, out o);
                var r = new Row { Name = it.Name, Now = now, Next = locked ?? (o == null ? "그대로 두기 ▾" : o.Text == now && it.Group.IndexOf("전원") < 0 ? o.Text + " (이미 같음) ▾" : "→ " + o.Text + " ▾"), NextColor = o != null && locked == null ? Theme.Pick : Theme.Muted };
                if (locked == null) r.Act = delegate
                {
                    var m = new List<KeyValuePair<string, Action>> { M("그대로 두기", delegate { choices.Remove(it.Id); }) };
                    foreach (Option op in it.Options) { Option c = op; bool ok = Planner.Available(env.Sys, it, c); m.Add(M(c.Text + (ok ? "" : " (이 PC에 없음)"), ok ? delegate { choices[it.Id] = c; } : (Action)null)); }
                    OpenMenu(m);
                };
                rows.Add(r);
            }
            return rows;
        }

        private List<Row> ProgramRows()
        {
            var rows = new List<Row>();
            bool ready = env.WingetReady();
            if (!ready) rows.Add(new Row { Name = "winget이 없어 설치할 수 없습니다", Sub = "Microsoft Store에서 '앱 설치 관리자'를 설치하거나 업데이트한 뒤 다시 실행하세요." });
            foreach (ProgramInfo info in Catalog.Programs)
            {
                ProgramInfo p = info;
                bool has = p.IsInstalled(installed), on = programs.Contains(p.Id);
                var r = new Row { Name = p.Name, Now = has ? "설치됨" : "없음", NowColor = has ? Theme.Ok : Theme.Muted, Next = has ? "" : on ? "☑ 설치" : "☐ 설치 안 함", NextColor = on ? Theme.Pick : Theme.Muted };
                if (!has && ready) r.Act = delegate { if (!programs.Remove(p.Id)) programs.Add(p.Id); ShowRows(); };
                rows.Add(r);
            }
            return rows;
        }

        private List<Row> StartupRows()
        {
            var rows = new List<Row>();
            string scope = null;
            foreach (string sc in new[] { "이 계정", "모든 사용자" })
                foreach (StartupEntry entry in startups)
                {
                    StartupEntry e = entry;
                    if (e.Scope != sc) continue;
                    if (scope != sc) rows.Add(Row.Head((scope = sc) + (sc == "모든 사용자" ? " · 관리자 권한 필요" : "")));
                    bool? on = Startup.Enabled(env.Sys.Read(e.Target));
                    bool want, picked = startupChoices.TryGetValue(e.Target, out want);
                    var r = new Row { Name = e.Name, Sub = e.Command, Now = Startup.Text(on), NowColor = on == true ? Theme.Ok : Theme.Muted, Next = e.Locked ? "보안 프로그램이라 바꾸지 않음" : on == null ? "읽지 못해 바꾸지 않음" : picked ? "→ " + Startup.Text(want) : "그대로 두기", NextColor = picked ? Theme.Pick : Theme.Muted };
                    if (!e.Locked && on != null) r.Act = delegate { if (!startupChoices.Remove(e.Target)) startupChoices[e.Target] = !on.Value; ShowRows(); };
                    rows.Add(r);
                }
            if (rows.Count == 0) rows.Add(new Row { Name = "시작 프로그램이 없습니다" });
            return rows;
        }

        private List<Row> DriverRows()
        {
            var rows = new List<Row>();
            if (devices == null) return rows;
            rows.Add(Row.Head("문제 있는 장치"));
            if (devices.Error != null) rows.Add(new Row { Name = "장치 상태 N/A", Sub = devices.Error });
            else if (devices.Problems.Count == 0) rows.Add(new Row { Name = "문제 있는 장치가 없습니다", Sub = devices.Total + "개를 확인했습니다" });
            foreach (Device device in devices.Problems)
            {
                Device d = device;
                var r = new Row { Name = d.Name, Now = d.StateText(), NowColor = d.NeedsDriver ? Theme.Bad : Theme.Warn, Sub = d.HardwareIds.Length > 0 ? d.HardwareIds[0] : d.Id };
                List<Candidate> cs;
                if (d.NeedsDriver && candidates.TryGetValue(d.Id, out cs) && cs.Count > 0)
                {
                    Candidate c;
                    driverChoices.TryGetValue(d.Id, out c);
                    r.Next = (c == null ? "설치 안 함" : c.Title) + " ▾";
                    r.NextColor = c == null ? Theme.Muted : Theme.Pick;
                    if (c != null) r.Sub = c.Source;
                    r.Act = delegate
                    {
                        var m = new List<KeyValuePair<string, Action>> { M("설치 안 함", delegate { driverChoices.Remove(d.Id); }) };
                        foreach (Candidate x in cs.GetRange(0, Math.Min(12, cs.Count))) { Candidate y = x; m.Add(M(y.Title + (y.Source == "Windows 업데이트" ? " · Windows 업데이트" : ""), delegate { driverChoices[d.Id] = y; })); }
                        OpenMenu(m);
                    };
                }
                else r.Next = d.NeedsDriver ? "맞는 드라이버를 찾지 못함" : "";
                rows.Add(r);
            }
            rows.Add(Row.Head("이 PC의 드라이버 백업"));
            List<DriverBackup> mine = driverBackups.FindAll(delegate(DriverBackup b) { return env.HardwareId.Length > 0 && b.Pc == env.HardwareId; });
            foreach (DriverBackup backup in mine)
            {
                DriverBackup b = backup;
                bool on = fullBackups.Contains(b.Dir);
                rows.Add(new Row { Name = b.Model, Now = b.Date + ", " + b.Count + "개", Next = on ? "☑ 전체 설치" : "☐ 설치 안 함", NextColor = on ? Theme.Pick : Theme.Muted, Sub = b.Dir, Act = delegate { if (!fullBackups.Remove(b.Dir)) { fullBackups.Clear(); fullBackups.Add(b.Dir); } ShowRows(); } });
            }
            if (mine.Count == 0) rows.Add(new Row { Name = env.HardwareId.Length == 0 ? "메인보드 정보가 없어 같은 PC의 백업인지 알 수 없습니다" : "드라이버 폴더에 이 PC의 백업이 없습니다" });
            return rows;
        }

        private List<Row> RestoreRows()
        {
            var rows = new List<Row>();
            if (badBackups > 0) rows.Add(new Row { Name = "읽을 수 없는 백업 파일 " + badBackups + "개는 건너뛰었습니다" });
            foreach (Backup backup in backups)
            {
                Backup b = backup;
                bool mine = Mine(b);
                Row head = Row.Head(b.Time.ToString("yyyy-MM-dd HH:mm") + " " + b.Kind + " 전" + (mine ? " · 눌러서 모두 고르기" : " · 다른 PC나 계정의 백업이라 복원할 수 없음"));
                if (mine) head.Act = delegate { ToggleAll(b); };
                rows.Add(head);
                foreach (Change change in b.Changes)
                {
                    Change c = change;
                    var r = new Row { Name = c.Label, Now = c.AfterText + " → " + c.BeforeText };
                    if (mine)
                    {
                        RestoreState st = Backup.State(env.Sys, c);
                        bool on = restore.Contains(c);
                        r.Next = st == RestoreState.Already ? "이미 원래 값" : st == RestoreState.Unreadable ? "읽지 못해 복원할 수 없음" : (on ? "☑ 복원" : "☐ 그대로") + (st == RestoreState.Drifted ? " · 그 뒤 다시 바뀜" : "");
                        r.NextColor = on ? Theme.Pick : st == RestoreState.Drifted ? Theme.Warn : Theme.Muted;
                        if (st == RestoreState.Ready || st == RestoreState.Drifted) r.Act = delegate { if (!restore.Remove(c)) restore.Add(c); ShowRows(); };
                    }
                    rows.Add(r);
                }
            }
            if (rows.Count == 0) rows.Add(new Row { Name = "백업이 없습니다", Sub = "설정을 적용하면 원래 값이 자동으로 백업됩니다." });
            return rows;
        }

        // ---------------- 고르기 ----------------
        private void ClearChoices() { choices.Clear(); programs.Clear(); startupChoices.Clear(); }

        internal void UsePreset(Preset p)
        {
            choices.Clear();
            programs.Clear();
            string missing = "";
            foreach (var kv in p.Choices)
            {
                Item it = Catalog.Get(kv.Key);
                Option o = it.Find(kv.Value);
                if (Planner.Available(env.Sys, it, o)) choices[it.Id] = o; else missing += " " + o.Text + " 구성표는 이 PC에 없어 뺐습니다.";
            }
            foreach (string id in p.Programs) if (!Array.Find(Catalog.Programs, delegate(ProgramInfo i) { return i.Id == id; }).IsInstalled(installed)) programs.Add(id);
            Say(p.Name + ": " + p.Hint + ". 프로그램 " + programs.Count + "개를 골랐습니다." + missing, Theme.Pick);
            ShowRows();
        }

        // ---------------- 적용 ----------------
        private void Main()
        {
            if (busy) { cancel = true; Say("지금 설치하는 프로그램까지만 끝내고 멈춥니다.", Theme.Warn); Enable(); return; }
            if (page == Page.Drivers) ConfirmDrivers(); else if (page == Page.Restore) ConfirmRestore(); else ConfirmChanges();
        }

        private static List<Row> Rows(List<Change> changes)
        {
            var rows = new List<Row>();
            foreach (Change c in changes) rows.Add(new Row { Name = c.Label + (c.Admin ? " (관리자)" : ""), Now = c.BeforeText, Next = "→ " + c.AfterText, NextColor = Theme.Pick });
            return rows;
        }

        internal void ConfirmChanges()
        {
            List<Change> changes = Planner.Build(env.Sys, choices, startups, startupChoices, DateTime.UtcNow);
            var install = new List<ProgramInfo>();
            foreach (ProgramInfo p in Catalog.Programs) if (programs.Contains(p.Id) && env.WingetReady()) install.Add(p);
            if (changes.Count + install.Count == 0) { Say(choices.Count + startupChoices.Count + programs.Count == 0 ? "바꿀 것을 먼저 고르세요." : "고른 값이 지금 값과 같아 바꿀 것이 없습니다.", Theme.Muted); return; }
            var rows = new List<Row>();
            if (changes.Count > 0) { rows.Add(Row.Head("바뀔 설정 " + changes.Count + "개 · 원래 값을 백업합니다")); rows.AddRange(Rows(changes)); }
            if (install.Count > 0) { rows.Add(Row.Head("설치할 프로그램 " + install.Count + "개 · 복원으로 지워지지 않습니다")); foreach (ProgramInfo p in install) rows.Add(new Row { Name = p.Name, Sub = p.Site }); }
            string note = "계정 '" + env.Account + "'에 적용합니다." + (changes.Exists(delegate(Change c) { return c.Admin; }) ? " (관리자) 항목은 권한을 한 번 묻습니다." : "") + (install.Count > 0 ? "\n설치 파일은 winget이 인터넷에서 받습니다. 프로그램마다 관리자 권한을 물을 수 있습니다." : "");
            if (!Confirm("바뀔 내용 확인", note, rows, install.Count > 0 ? "위 프로그램들의 이용 약관에 동의합니다 (각 사이트에서 확인)" : null, "적용")) return;
            Work(install.Count > 0 ? "설치 중단" : "작업 중", delegate(Action<string> say)
            {
                List<ResultRow> r = Engine.Apply(env, changes, "적용", say);
                r.AddRange(Engine.InstallPrograms(env, install, delegate { return cancel; }, say));
                return r;
            }, ClearChoices);
        }

        internal void ConfirmRestore()
        {
            var selected = new List<Change>();
            foreach (Backup b in backups) foreach (Change c in b.Changes) if (restore.Contains(c)) selected.Add(c);
            if (selected.Count == 0) { Say("복원할 항목을 먼저 고르세요.", Theme.Muted); return; }
            List<Change> plan = Backup.PlanRestore(env.Sys, selected);
            if (plan.Count == 0) { Say("이미 원래 값이라 복원할 것이 없습니다.", Theme.Muted); return; }
            if (!Confirm("복원할 내용 확인", "계정 '" + env.Account + "'의 설정을 되돌립니다. 지금 값도 백업하므로 다시 바꿀 수 있습니다.", Rows(plan), null, "복원")) return;
            Work("작업 중", delegate(Action<string> say) { return Engine.Apply(env, plan, "복원", say); }, null);
        }

        private void ConfirmDrivers()
        {
            var names = new List<string>();
            var commands = new List<string[]>();
            var targets = new List<Device>();
            var rows = new List<Row>();
            foreach (Device d in devices == null ? new List<Device>() : devices.Problems)
            {
                Candidate c;
                if (!driverChoices.TryGetValue(d.Id, out c)) continue;
                names.Add(d.Name + " · " + c.Title); commands.Add(c.Command); targets.Add(d);
                rows.Add(new Row { Name = d.Name, Now = d.StateText(), Next = "→ " + c.Title, NextColor = Theme.Pick, Sub = c.Source });
            }
            int skipped = 0;
            foreach (string dir in fullBackups)
            {
                List<Inf> infs = Inf.Scan(dir);
                foreach (Inf i in infs)
                {
                    if (i.Firmware) { skipped++; continue; }
                    string n = Path.GetFileName(i.Path);
                    names.Add(n); commands.Add(new[] { "ADD", i.Path }); targets.Add(null);
                    rows.Add(new Row { Name = n, Now = i.Class, Next = i.Provider + " " + i.Version });
                }
            }
            if (commands.Count == 0) { Say("설치할 드라이버를 먼저 고르세요.", Theme.Muted); return; }
            string note = "드라이버 설치는 이 프로그램으로 되돌릴 수 없습니다. 문제가 생기면 장치 관리자의 '드라이버 롤백'을 쓰세요.\n설치 중에 화면이 깜빡이거나 네트워크가 끊길 수 있습니다. 관리자 권한을 한 번 묻습니다." + (skipped > 0 ? "\n펌웨어 " + skipped + "개는 설치하지 않습니다." : "");
            if (!Confirm("설치할 드라이버 확인", note, rows, null, "설치")) return;
            Work("작업 중", delegate(Action<string> say) { return Engine.InstallDrivers(env, names, commands, targets, say); }, delegate { devices = null; fullBackups.Clear(); driverChoices.Clear(); });
        }

        private void BackupDrivers()
        {
            string parent = PickFolder("드라이버를 백업할 폴더를 고르세요. 재설치할 PC라면 USB나 다른 드라이브를 고르세요", Path.Combine(env.DriverDir, "Backup"));
            if (parent == null) return;
            string sys = Path.GetPathRoot(Environment.SystemDirectory);
            bool same = string.Equals(Path.GetPathRoot(Path.GetFullPath(parent)), sys, StringComparison.OrdinalIgnoreCase);
            var rows = new List<Row> { new Row { Name = "저장할 곳", Sub = parent }, new Row { Name = "드라이버", Sub = "Windows에 추가로 설치된 드라이버 " + Engine.InstalledDrivers() + "개" } };
            string note = (same ? "주의: Windows가 깔린 드라이브(" + sys + ")입니다. 재설치하면서 포맷하면 백업도 지워집니다.\n" : "") + "드라이버 파일을 복사만 하며 설정은 바꾸지 않습니다. 관리자 권한을 한 번 묻습니다.";
            if (!Confirm("드라이버 백업", note, rows, null, "백업")) return;
            Work("작업 중", delegate(Action<string> say) { return new List<ResultRow> { Engine.BackupDrivers(env, parent, DateTime.Now, Engine.InstalledDrivers, say) }; }, delegate { devices = null; });
        }

        private void Work(string label, Func<Action<string>, List<ResultRow>> job, Action success)
        {
            busy = true;
            cancel = false;
            main.Text = label;
            Enable();
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<ResultRow> r = null;
                string error = null;
                try { r = job(delegate(string t) { Ui(delegate { if (!cancel) Say(t, Theme.Pick); }); }); }
                catch (Exception ex) { Program.LogException(ex); error = ex.Message; }
                Ui(delegate { Finish(r, error, success); });
            });
        }

        private void Finish(List<ResultRow> r, string error, Action success)
        {
            busy = false;
            if (r != null) { history.AddRange(r); if (success != null) success(); }
            Reload();
            ShowRows();
            if (r == null) { Say(error, Theme.Bad); return; }
            var rep = new Report { Rows = r };
            Say(rep.Summary(), r.Exists(delegate(ResultRow x) { return x.Status == Done.Fail; }) ? Theme.Bad : Theme.Ok);
            var rows = new List<Row>();
            foreach (ResultRow x in r) rows.Add(new Row { Name = x.Name, Now = x.StatusText, NowColor = Theme.Of(x.Status), Next = x.Detail, Sub = x.Text });
            Confirm("결과: " + rep.Summary(), "보고서 저장을 누르면 이 결과를 파일로 남길 수 있습니다. 열려 있던 탐색기 창은 닫았다 열어야 바뀐 설정이 보일 수 있습니다.", rows, null, "닫기");
            if (page == Page.Drivers && devices == null) ScanDrivers(false);
        }

        // ---------------- 드라이버 찾기 ----------------
        private void ScanDrivers(bool online)
        {
            if (busy) return;
            busy = true;
            main.Text = "작업 중";
            Say(online ? "Windows 업데이트에서 찾는 중입니다. 몇 분 걸릴 수 있습니다." : "장치와 드라이버 폴더를 확인하는 중입니다.", Theme.Muted);
            Enable();
            string dir = env.DriverDir;
            ThreadPool.QueueUserWorkItem(delegate
            {
                DeviceScan scan = env.Devices();
                List<Inf> infs = Inf.Scan(dir);
                List<DriverBackup> found = DriverBackup.Find(dir);
                Dictionary<string, List<Candidate>> wu = null;
                string error = null;
                if (online) try { wu = env.SearchUpdates(scan.Problems); } catch (Exception ex) { Program.LogException(ex); error = "Windows 업데이트에서 찾지 못했습니다. " + ex.Message; }
                Ui(delegate
                {
                    busy = false;
                    devices = scan;
                    driverBackups = found;
                    candidates.Clear();
                    driverChoices.Clear();
                    foreach (Device d in scan.Problems)
                    {
                        if (!d.NeedsDriver) continue;
                        List<Candidate> cs = Candidate.Match(d, infs), more;
                        if (wu != null && wu.TryGetValue(d.Id, out more)) { cs.AddRange(more); Candidate.Sort(cs); }
                        candidates[d.Id] = cs;
                        if (cs.Count > 0) driverChoices[d.Id] = cs[0];
                    }
                    int need = scan.Problems.FindAll(delegate(Device d) { return d.NeedsDriver; }).Count;
                    if (error != null) Say(error, Theme.Bad);
                    else Say("드라이버가 필요한 장치 " + need + "개, 맞는 드라이버를 찾은 장치 " + driverChoices.Count + "개. 폴더의 INF " + infs.Count + "개 확인.", need > driverChoices.Count ? Theme.Warn : Theme.Muted);
                    ShowRows();
                });
            });
        }

        // ---------------- 파일 ----------------
        private string PickFolder(string text, string start)
        {
            using (var d = new FolderBrowserDialog { Description = text })
            {
                try { if (start.EndsWith("Backup")) Directory.CreateDirectory(start); } catch { }
                if (Directory.Exists(start)) d.SelectedPath = start;
                return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null;
            }
        }

        private void SaveReport()
        {
            try
            {
                var r = new Report { Rows = history, Devices = devices, Shop = settings.Shop, Customer = customer.Text.Trim(), Ticket = ticket.Text.Trim(), Account = env.Account, Model = env.Model };
                string path = r.Save(env.DataDir);
                Say("저장했습니다: " + Path.GetFileName(path), Theme.Ok);
                Process.Start(path);
            }
            catch (Exception ex) { Program.LogException(ex); Say("보고서를 저장하지 못했습니다. " + ex.Message, Theme.Bad); }
        }

        private void OpenFolder(string dir)
        {
            try { Directory.CreateDirectory(dir); Process.Start("explorer.exe", "\"" + dir + "\""); }
            catch (Exception ex) { Say("폴더를 열지 못했습니다. " + ex.Message, Theme.Bad); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Say("작업이 끝난 뒤에 닫을 수 있습니다.", Theme.Warn); }
            base.OnFormClosing(e);
        }

        // ---------------- 그리기 ----------------
        private void T(Graphics g, string text, Font f, Color c, float x, float y, float w, float h)
        {
            TextRenderer.DrawText(g, text, f, R(x, y, w, h), c, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Font f = F(12, FontStyle.Regular);
            T(g, "WinSetup Manager", F(14, FontStyle.Bold), Theme.Ink, 18, 11, 150, 22);
            T(g, env.IsAdmin ? "관리자 권한으로 실행됨. 설정은 계정 '" + env.Account + "'에 적용됩니다" : "적용할 계정: " + env.Account, f, env.IsAdmin ? Theme.Warn : Theme.Muted, 170, 13, 612, 20);
            string hint = page == Page.Startup ? "누르면 켜짐과 꺼짐을 바꿉니다. 항목은 지우지 않습니다." : page == Page.Restore ? "되돌릴 항목을 누르세요. 설치한 프로그램과 드라이버는 복원으로 지워지지 않습니다." : "";
            if (hint.Length > 0) T(g, hint, f, Theme.Muted, 18, 88, 764, 20);
            if (page == Page.Settings || page == Page.Programs) T(g, "프리셋", f, Theme.Muted, 18, 88, 50, 20);
            string[] head = page == Page.Drivers ? new[] { "장치", "상태", "설치할 드라이버" } : page == Page.Restore ? new[] { "항목", "바뀐 값 → 원래 값", "복원" } : page == Page.Programs ? new[] { "프로그램", "지금", "선택" } : new[] { "항목", "지금 값", "바꿀 값" };
            float[] at = { 0.0157f, list.Col1, list.Col2 };
            for (int i = 0; i < 3; i++) T(g, head[i], F(11, FontStyle.Regular), Theme.Muted, 18 + 764 * at[i], 121, 230, 16);
            if (page == Page.Drivers) T(g, "드라이버 폴더: " + env.DriverDir, F(11, FontStyle.Regular), Theme.Muted, 18, 531, 764, 16);
            T(g, message, f, messageColor, 18, 512, 764, 18);
            T(g, "고객", f, Theme.Muted, 18, 560, 30, 18);
            T(g, "접수번호", f, Theme.Muted, 174, 560, 52, 18);
        }
    }
}
