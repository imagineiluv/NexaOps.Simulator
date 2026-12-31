using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Desktop
{
    internal static class CsvText
    {
        public static string Build(IEnumerable<string?> header, IEnumerable<IEnumerable<string?>> rows) =>
            string.Join("\r\n",new[]{header}.Concat(rows).Select(row=>string.Join(",",row.Select(Quote))))+"\r\n";

        private static string Quote(string? value)
        {
            value ??= "";
            return "\""+value.Replace("\"","\"\"")+"\"";
        }
    }
}
