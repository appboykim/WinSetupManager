using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace WinSetup
{
    class Report
    {
        public string Shop = "", Customer = "", Ticket = "", Account = "", Model = "";
        public DateTime Time = DateTime.Now;
        public List<ResultRow> Rows = new List<ResultRow>();
        public DeviceScan Devices;      // 확인하지 않았으면 null
        private const string Note = "설정은 백업에서 되돌릴 수 있습니다. 설치한 프로그램과 드라이버는 복원으로 지워지지 않습니다.";

        // 저장한 HTML 경로를 돌려준다. 실패하면 예외.
        public string Save(string dir)
        {
            Directory.CreateDirectory(dir);
            string name = "세팅결과_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string html = Path.Combine(dir, name + ".html");
            File.WriteAllText(html, BuildHtml(), Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, name + ".txt"), BuildText(), Encoding.UTF8);
            return html;
        }

        private List<KeyValuePair<string, string>> Head()
        {
            var l = new List<KeyValuePair<string, string>>();
            Action<string, string> add = delegate(string k, string v) { if (v.Length > 0) l.Add(new KeyValuePair<string, string>(k, v)); };
            add("매장", Shop); add("고객", Customer); add("접수번호", Ticket); add("메인보드", Model); add("계정", Account);
            add("작성 시각", Time.ToString("yyyy-MM-dd HH:mm:ss"));
            add("장치 상태", DeviceText());
            return l;
        }

        internal string DeviceText()
        {
            if (Devices == null) return "확인하지 않음";
            if (Devices.Error != null) return "N/A";
            var l = Devices.Problems.ConvertAll(delegate(Device d) { return d.Name + " (" + d.StateText() + ")"; });
            return l.Count == 0 ? "문제 있는 장치 없음 (" + Devices.Total + "개 확인)" : string.Join(", ", l.ToArray());
        }

        internal string Summary()
        {
            int fail = Rows.FindAll(delegate(ResultRow r) { return r.Status == Done.Fail; }).Count, boot = Rows.FindAll(delegate(ResultRow r) { return r.Status == Done.Reboot; }).Count;
            int ok = Rows.FindAll(delegate(ResultRow r) { return r.Status == Done.Ok; }).Count + boot;
            return "완료 " + ok + "개, 실패 " + fail + "개" + (boot > 0 ? ". 재시작이 필요합니다" : "");
        }

        internal string BuildText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("[윈도우 세팅 결과] " + Summary());
            foreach (var p in Head()) sb.AppendLine(p.Key + ": " + p.Value);
            string group = null;
            foreach (ResultRow r in Rows)
            {
                if (r.Group != group) sb.AppendLine().AppendLine("■ " + (group = r.Group));
                sb.AppendLine("- [" + r.StatusText + "] " + r.Name + (r.Detail.Length > 0 ? ": " + r.Detail : "") + (r.Text.Length > 0 ? " / " + r.Text : ""));
            }
            sb.AppendLine().AppendLine("* " + Note).AppendLine().AppendLine("WinSetup Manager (무료) https://blog.naver.com/pcpara");
            return sb.ToString();
        }

        private static string H(string s) { return WebUtility.HtmlEncode(s); }

        internal string BuildHtml()
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang='ko'><head><meta charset='UTF-8'><title>윈도우 세팅 결과</title><style>")
              .Append("@page{size:A4;margin:14mm}body{font-family:'Malgun Gothic',sans-serif;color:#1c2128;max-width:760px;margin:24px auto;padding:0 16px;font-size:13px;line-height:1.55}")
              .Append("h1{font-size:20px;margin:0}h2{font-size:14px;margin:18px 0 4px}.top{display:flex;justify-content:space-between;align-items:flex-start;gap:16px}.sum{font-size:16px;font-weight:700;margin:14px 0}")
              .Append("table{border-collapse:collapse;width:100%}th,td{padding:3px 8px 3px 0;text-align:left;vertical-align:top;overflow-wrap:anywhere}th{width:110px;font-weight:400;color:#57606a}.list td{border-top:1px solid #d5dae0}.list td:first-child{width:90px}.list td:nth-child(2){width:210px}")
              .Append(".s0{color:#157347}.s1{color:#8a5a00}.s2{color:#57606a}.s3{color:#b42318}footer{border-top:1px solid #d5dae0;margin-top:16px;padding-top:8px;color:#57606a;font-size:11px}button{padding:8px 14px}@media print{button{display:none}body{margin:0;padding:0}}")
              .Append("</style></head><body><div class='top'><h1>윈도우 세팅 결과</h1><button onclick='window.print()'>인쇄 / PDF 저장</button></div><p class='sum'>").Append(H(Summary())).Append("</p><table>");
            foreach (var p in Head()) sb.Append("<tr><th>").Append(H(p.Key)).Append("</th><td>").Append(H(p.Value)).Append("</td></tr>");
            sb.Append("</table>");
            string group = null;
            foreach (ResultRow r in Rows)
            {
                if (r.Group != group) sb.Append(group == null ? "" : "</table>").Append("<h2>").Append(H(group = r.Group)).Append("</h2><table class='list'>");
                sb.Append("<tr><td class='s").Append((int)r.Status).Append("'>").Append(r.StatusText).Append("</td><td>").Append(H(r.Name)).Append("</td><td>").Append(H(r.Detail)).Append(r.Detail.Length > 0 && r.Text.Length > 0 ? "<br>" : "").Append(H(r.Text)).Append("</td></tr>");
            }
            if (group != null) sb.Append("</table>");
            sb.Append("<footer>").Append(Note).Append("<br>WinSetup Manager, 무료 프로그램 (상업적 재판매 금지). https://blog.naver.com/pcpara</footer></body></html>");
            return sb.ToString();
        }
    }
}
