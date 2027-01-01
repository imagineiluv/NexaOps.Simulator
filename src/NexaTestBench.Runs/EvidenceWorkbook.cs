using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace NexaTestBench.Runs
{
    public static class EvidenceWorkbook
    {
        const string Main="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Relationships="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        public static string CoverageText(EvidenceCoverage coverage) => coverage.Percent is double value
            ? $"{coverage.Executed.Count}/{coverage.Total} ({value.ToString("0.##",CultureInfo.InvariantCulture)}%)"
            : "산정 불가";

        public static IEnumerable<string[]> Summary(EvidenceReport report)
        {
            yield return new[]{"시험 결과",report.Schema};
            yield return new[]{"프로필",report.Profile};
            yield return new[]{"프로필 버전",report.ProfileVersion??"기록 없음"};
            yield return new[]{"시험 방식",report.Mode};
            yield return new[]{"기록 범위",report.Partial?"부분 결과":"전체 시나리오"};
            yield return new[]{"필터",report.Filter};
            yield return new[]{"대상 시나리오",report.ScenarioCount.ToString()};
            yield return new[]{"표시 시나리오",report.Trials.Select(t=>t.Scenario).Distinct().Count().ToString()};
            yield return new[]{"재시험 횟수",report.Retests.ToString()};
            yield return new[]{"실패 횟수 (재시험 포함)",report.FailedAttempts.ToString()};
            foreach (var status in new[]{"Pass","Fail","Stopped","Incomplete","Unchecked","NotRun"})
                yield return new[]{status,report.Trials.Count(t=>t.Verdict==status).ToString()};
            yield return new[]{"단계 실행",CoverageText(report.Nodes)};
            yield return new[]{"분기 실행",CoverageText(report.Branches)};
            yield return new[]{"평균 시간(초)",report.AverageSeconds?.ToString("0.###",CultureInfo.InvariantCulture)??"미측정"};
            yield return new[]{"최대 시간(초)",report.MaximumSeconds?.ToString("0.###",CultureInfo.InvariantCulture)??"미측정"};
        }

        static IEnumerable<IReadOnlyList<string?>> Attempts(EvidenceReport report)
        {
            yield return new[]{"시나리오","회차","판정","시작 시각","시간(초)","실행 단계 수","시험 그룹"};
            foreach (var t in report.Trials)
                yield return new[]{t.Scenario,t.Round==0?"":t.Round.ToString(),t.Verdict,t.Started?.ToString("O"),
                    t.Seconds?.ToString(CultureInfo.InvariantCulture),t.Steps.Count.ToString(),report.Groups.TryGetValue(t.Scenario,out var group)?group:null};
        }

        static IEnumerable<IReadOnlyList<string?>> Coverage(EvidenceReport report)
        {
            yield return new[]{"종류","항목","실행 근거"};
            foreach (var pair in new[]{("단계",report.Nodes),("분기",report.Branches)})
            {
                foreach (var id in pair.Item2.Executed) yield return new[]{pair.Item1,id,"실행"};
                foreach (var id in pair.Item2.Missing) yield return new[]{pair.Item1,id,pair.Item2.Lost?"기록 유실":"실행 근거 없음"};
                foreach (var id in pair.Item2.Unmatched) yield return new[]{pair.Item1,id,"대상 불일치"};
            }
        }

        public static void Write(Stream target,EvidenceReport report,bool includePayload=false)
        {
            using var archive=new ZipArchive(target,ZipArchiveMode.Create,true);
            void Part(string path,string xml)
            {
                using var writer=new StreamWriter(archive.CreateEntry(path).Open(),new UTF8Encoding(false));
                writer.Write(xml);
            }
            var names=new[]{"요약","회차별 판정","단계 상세","실행 범위"};
            string Each(Func<int,string> format)=>string.Concat(Enumerable.Range(1,names.Length).Select(format));
            const string rel="http://schemas.openxmlformats.org/package/2006/relationships";
            Part("[Content_Types].xml","<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Default Extension='xml' ContentType='application/xml'/><Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/>"+
                Each(i=>$"<Override PartName='/xl/worksheets/sheet{i}.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/>")+"</Types>");
            Part("_rels/.rels",$"<Relationships xmlns='{rel}'><Relationship Id='rId1' Type='{Relationships}/officeDocument' Target='xl/workbook.xml'/></Relationships>");
            Part("xl/workbook.xml",$"<workbook xmlns='{Main}' xmlns:r='{Relationships}'><sheets>"+Each(i=>$"<sheet name='{names[i-1]}' sheetId='{i}' r:id='rId{i}'/>")+"</sheets></workbook>");
            Part("xl/_rels/workbook.xml.rels",$"<Relationships xmlns='{rel}'>"+Each(i=>$"<Relationship Id='rId{i}' Type='{Relationships}/worksheet' Target='worksheets/sheet{i}.xml'/>")+"</Relationships>");
            void Sheet(int index,IEnumerable<IReadOnlyList<string?>> rows)
            {
                using var stream=archive.CreateEntry($"xl/worksheets/sheet{index}.xml").Open();
                using var xml=XmlWriter.Create(stream,new XmlWriterSettings{Encoding=new UTF8Encoding(false)});
                xml.WriteStartElement("worksheet",Main);
                xml.WriteStartElement("sheetViews",Main);
                xml.WriteStartElement("sheetView",Main); xml.WriteAttributeString("workbookViewId","0");
                xml.WriteStartElement("pane",Main); xml.WriteAttributeString("ySplit","1");xml.WriteAttributeString("topLeftCell","A2");xml.WriteAttributeString("state","frozen");
                xml.WriteEndElement();xml.WriteEndElement();xml.WriteEndElement();
                xml.WriteStartElement("sheetFormatPr",Main);xml.WriteAttributeString("defaultColWidth","30");xml.WriteAttributeString("defaultRowHeight","18");xml.WriteEndElement();
                xml.WriteStartElement("sheetData",Main);
                int n=0;
                foreach (var row in rows)
                {
                    if (++n>1048576) throw new InvalidDataException("Excel 행 제한을 초과했습니다.");
                    xml.WriteStartElement("row",Main);
                    for (int col=0;col<row.Count;col++)
                    {
                        string text=row[col]??"";
                        if (!includePayload && index==3 && n>1 && col is 1 or 5 or 6 or 7 or 13 && text.Length!=0) text="[가림]";
                        if (text.Length>32767) throw new InvalidDataException("Excel 셀 길이 제한을 초과했습니다.");
                        xml.WriteStartElement("c",Main);xml.WriteAttributeString("t","inlineStr");
                        xml.WriteStartElement("is",Main);xml.WriteStartElement("t",Main);xml.WriteAttributeString("xml","space",null,"preserve");
                        xml.WriteString(text);xml.WriteEndElement();xml.WriteEndElement();xml.WriteEndElement();
                    }
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();xml.WriteEndElement();
            }
            Sheet(1,Summary(report));
            Sheet(2,Attempts(report));
            Sheet(3,new[]{ResultTable.CsvHeaders}.Concat(report.Details));
            Sheet(4,Coverage(report));
        }
    }
}
