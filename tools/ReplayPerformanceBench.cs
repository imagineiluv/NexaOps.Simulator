using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using NexaSimulator.Secs;
class Bench {
  static void Main(string[] args) {
    var n=int.Parse(args[0]); var count=int.Parse(args[1]); if((n!=1000 && n!=10000)||count<1||count>100)throw new ArgumentException("Only synthetic 1000/10000 history and 1..100 cycles are allowed."); var root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bench-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root); var path=Path.Combine(root,"receipt.json");
    // Preload realistic resolved history to measure steady-state and avoid N-squared prefill writes.
    var rows=Enumerable.Range(0,n).Select(i=>new ReplayReceipt{Id=Guid.NewGuid(),Endpoint="synthetic-host",RequestHash=new string('x',44),CreatedUtc=DateTime.UtcNow.AddSeconds(-n+i),Stream=6,Function=11,Wait=true,ConnectionId="historic",SystemBytes=(uint)i,SessionId=0,WireWritten=true,PeerReplyObserved=true,State="Acknowledged",AckCode=0}).ToList();
    File.WriteAllText(path,JsonSerializer.Serialize(rows));
    var req=SecsLog.Read("SEND S6F11 W <U4 1>").Single();
    AppDomain.MonitoringIsEnabled=true; var allocationBefore=AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize; var elapsed=new List<double>(); var process=Process.GetCurrentProcess(); double firstMs=0; var total=Stopwatch.StartNew();
    using(var ledger=new ReplayLedger(path)) {
      for(int i=0;i<count;i++) {
        var start=Stopwatch.StartNew(); var id=Guid.NewGuid(); ledger.Begin(id,"synthetic-host",req);
        ledger.MarkAttempt(id,SecsLog.Read("SEND S6F11 W SB="+(100000+i).ToString("X")+" CONN=bench SID=0 <U4 1>").Single());
        ledger.MarkWritten(id); var receipt=ledger.ObserveReply(SecsLog.Read("RECV S6F12 SB="+(100000+i).ToString("X")+" CONN=bench SID=0 <B 0>").Single()); if(receipt==null||receipt.Id!=id||!receipt.Resolved)throw new Exception("receipt not resolved");
        ledger.EndOperation(id); elapsed.Add(start.Elapsed.TotalMilliseconds); if(i==0) firstMs=start.Elapsed.TotalMilliseconds;
        if(total.Elapsed.TotalSeconds>90)break;
      }
      if(ledger.PendingAny()!=null)throw new Exception("unresolved");
    }
    elapsed.Sort(); Console.WriteLine("history="+n+" actual="+elapsed.Count+" first_ms="+firstMs.ToString("F1")+" allocated_mb="+((AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize-allocationBefore)/1048576.0).ToString("F1")+" median_ms="+elapsed[elapsed.Count/2].ToString("F1")+" p95_ms="+elapsed[(int)Math.Ceiling(elapsed.Count*.95)-1].ToString("F1")+" total_ms="+total.ElapsedMilliseconds+" current_bytes="+new FileInfo(path).Length+" peak_working_mb="+(process.PeakWorkingSet64/1048576.0).ToString("F1")+" total_disk_bytes="+Directory.GetFiles(root,"*",SearchOption.AllDirectories).Sum(p=>new FileInfo(p).Length));
        var reopen=Stopwatch.StartNew(); using(var ledger=new ReplayLedger(path)){
      if(ledger.PendingAny()!=null) throw new Exception("pending on reopen");
      var info=typeof(ReplayLedger).GetMethod("Summary"); if(info!=null){var summary=info.Invoke(ledger,null); var type=summary.GetType(); Console.WriteLine("active="+type.GetProperty("Active").GetValue(summary,null)+" archived="+type.GetProperty("Archived").GetValue(summary,null)+" unresolved="+type.GetProperty("Unresolved").GetValue(summary,null)+" archive_bytes="+type.GetProperty("ArchiveBytes").GetValue(summary,null)+" reopen_ms="+reopen.ElapsedMilliseconds);}
      var all=typeof(ReplayLedger).GetMethod("ReadHistory"); if(all!=null){var sw2=Stopwatch.StartNew(); var result=(System.Collections.IEnumerable)all.Invoke(ledger,null); int actual=result.Cast<object>().Count(); if(actual!=n+elapsed.Count)throw new Exception("history count "+actual); Console.WriteLine("history_count="+actual+" full_read_ms="+sw2.ElapsedMilliseconds);}
    }
    var b=new StringBuilder();
    for(int i=0;i<n;i++){b.Append("SEND S6F11 W SB=").Append(i.ToString("X")).Append(" CONN=bench SID=0\nSEND S6F11 W 본문 SB=").Append(i.ToString("X")).Append(" CONN=bench SID=0 <U4 ").Append(i).Append(">\n");}
    var sw=Stopwatch.StartNew();var parsed=SecsLog.Read(b.ToString()); Console.WriteLine("split_lines="+(2*n)+" parsed="+parsed.Count+" parse_ms="+sw.ElapsedMilliseconds+" correct="+parsed.All(e=>e.Body!=null && e.Problem==null));
  }
}
