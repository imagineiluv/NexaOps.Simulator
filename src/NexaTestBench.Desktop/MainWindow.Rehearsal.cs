using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace NexaTestBench.Desktop
{
    public partial class MainWindow
    {
        private void OpenPlanRehearsal(object sender,RoutedEventArgs e)
        {
            if(!Model.CanChangeSelection||Model.Plan is not { } plan)return;
            StopPreview();
            var rehearsal=new PlanRehearsalWindow(plan){Owner=this};
            rehearsal.ShowDialog();
        }
    }
}
