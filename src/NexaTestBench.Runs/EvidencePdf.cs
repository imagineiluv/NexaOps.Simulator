using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace NexaTestBench.Runs
{
    public static class EvidencePdf
    {
        // The summary deliberately omits device payloads, free-form notes and local paths.
        public static void Write(Stream target, EvidenceReport report)
        {
            using var doc = new PdfDocument();
            doc.Info.Title = "NexaTestBench 시험 결과";
            var options = new XPdfFontOptions(PdfFontEncoding.Unicode);
            XFont Font(int size, bool bold=false) => new XFont("Malgun Gothic",size,
                bold ? XFontStyleEx.Bold : XFontStyleEx.Regular,options);
            var small=Font(9);
            var body=Font(10);
            var section=Font(13,true);
            var title=Font(22,true);
            XSolidBrush Color(int r,int g,int b) => new XSolidBrush(XColor.FromArgb(r,g,b));
            var ink=Color(24,42,65);
            var muted=Color(67,89,112);
            var accent=Color(3,102,131);
            var bad=Color(178,42,53);
            var good=Color(0,112,84);
            var fill=Color(239,245,249);
            XGraphics g=null!;
            double y=0;
            void Text(string value, double x, double top, XFont font, XBrush brush)
            {
                if (value.Length>0) g.DrawString(value,font,brush,new XPoint(x,top+font.Size));
            }
            void Page()
            {
                g?.Dispose();
                var page=doc.AddPage();
                page.Size=PdfSharp.PageSize.A4;
                g=XGraphics.FromPdfPage(page);
                g.DrawRectangle(accent,40,30,5,14);
                Text("NEXA   /   TESTBENCH",53,30,small,accent);
                Text(report.Created.ToString("yyyy-MM-dd HH:mm zzz",CultureInfo.InvariantCulture),420,30,small,muted);
                g.DrawRectangle(fill,40,788,515,1);
                Text("시험 기록 요약    ·    "+report.Schema+"    ·    원문 데이터 제외",40,797,small,muted);
                Text(doc.PageCount.ToString("D2"),518,797,small,ink);
                y=60;
            }
            IEnumerable<string> Wrap(string value,double width,XFont font)
            {
                var parts=StringInfo.GetTextElementEnumerator(value.Replace("\r"," ").Replace("\n"," ").Replace("\t"," "));
                string line="";
                while(parts.MoveNext())
                {
                    string next=parts.GetTextElement();
                    if (line.Length!=0 && g.MeasureString(line+next,font).Width>width)
                    {
                        yield return line;
                        line="";
                    }
                    line+=next;
                }
                yield return line;
            }
            void Heading(string label)
            {
                if (y>708) Page();
                Text(label,40,y+8,section,ink);
                y+=34;
            }
            void Row(string[] cells,int[] widths,bool stripe,XBrush? verdict=null,Action? repeat=null)
            {
                var columns=cells.Select((c,i)=>Wrap(c,widths[i]-16,body).ToArray()).ToArray();
                int lines=columns.Max(c=>c.Length);
                if (y+lines*16+8>780 && lines<40) { Page(); repeat?.Invoke(); }
                for (int line=0;line<lines;line++)
                {
                    if (y+24>780) { Page(); repeat?.Invoke(); }
                    if (stripe) g.DrawRectangle(fill,40,y,515,lines==1?24:16);
                    double x=48;
                    for (int i=0;i<columns.Length;i++)
                    {
                        if (line<columns[i].Length)
                            Text(columns[i][line],x,y+(lines==1?5:2),body,i==2 && verdict!=null?verdict:ink);
                        x+=widths[i];
                    }
                    y+=lines==1?24:16;
                }
                if (lines>1) y+=6;
            }
            try
            {
                Page();
                Text("시나리오 시험 결과",40,y,title,ink);
                Text(report.Partial?"부분 결과":"전체 시나리오",445,y+6,section,report.Partial?bad:accent);
                y+=40;
                var summary=EvidenceWorkbook.Summary(report).Skip(1).ToArray();
                int index=0;
                foreach(var item in summary) Row(item,new[]{220,295},index++%2==0);
                int[] widths={219,62,98,74,62};
                void Attempts()
                {
                    Heading("회차별 판정");
                    Row(new[]{"시나리오 ID","회차","판정","시간(초)","단계 수"},widths,true);
                }
                Attempts();
                index=0;
                foreach(var trial in report.Trials)
                    Row(new[]{trial.Scenario,trial.Round==0?"–":trial.Round.ToString(),trial.Verdict,
                            trial.Seconds?.ToString("0.###",CultureInfo.InvariantCulture)??"–",trial.Steps.Count.ToString()},
                        widths,++index%2==0,trial.Verdict=="Pass"?good:trial.Verdict=="Fail"?bad:muted,Attempts);
                foreach(var pair in new[]{("분기",report.Branches),("단계",report.Nodes)})
                {
                    if (pair.Item2.Missing.Count==0 && pair.Item2.Unmatched.Count==0) continue;
                    string label=pair.Item1+" 실행 근거 확인";
                    Heading(label);
                    foreach(var id in pair.Item2.Missing)
                        Row(new[]{id,pair.Item2.Lost?"기록 유실":"실행 근거 없음"},new[]{375,140},false,repeat:()=>Heading(label));
                    foreach(var id in pair.Item2.Unmatched)
                        Row(new[]{id,"대상 불일치"},new[]{375,140},false,repeat:()=>Heading(label));
                }
            }
            finally { g?.Dispose(); }
            doc.Save(target,false);
        }
    }
}
