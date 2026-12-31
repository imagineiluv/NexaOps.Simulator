using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            // An installed older WinForms client shares settings, records and physical I/O.
            // Use the exact legacy mutex/event names so only one client can own them.
            using var single=new SingleInstance("NexaScenarioTester");
            if(!single.IsFirst)
            {
                if(args.Length>0)BenchDialogs.Notice(null,"이미 실행 중","이미 테스터가 실행 중입니다. 기존 창에서 프로필을 열어 주세요.",VisualTone.Info);
                single.CallFirst();return;
            }
            var application = new Application();
            string folder=TesterFolder.Current;
            var errors=new ErrorLog(Path.Combine(folder,"errors"));
            var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder);
            var window=new MainWindow(model);
            application.DispatcherUnhandledException+=(_,e)=>{
                model.Stop();
                if(errors.Tell(e.Exception,model.ActiveSignals,ending:false) is string text)BenchDialogs.Notice(window,"예상하지 못한 오류",text,VisualTone.Danger);
                e.Handled=true;
            };
            AppDomain.CurrentDomain.UnhandledException+=(_,e)=>errors.Write(e.ExceptionObject as Exception??new InvalidOperationException($"{e.ExceptionObject}"),model.ActiveSignals);
            TaskScheduler.UnobservedTaskException+=(_,e)=>errors.Write(e.Exception,model.ActiveSignals);
            if(args.Length>0) model.OpenDropped(args[0]);
            single.Listen(()=>_ = window.Dispatcher.BeginInvoke(new Action(window.ComeForward)));
            application.Run(window);
        }
    }
}
