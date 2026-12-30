using System.Windows;

namespace NexaTestBench.Wpf;

public partial class MainWindow
{
    private void OpenPlanRehearsal(object sender,RoutedEventArgs e)
    {
        if(!Model.CanChangeSelection||Model.Plan is not { } plan)return;
        StopPreview();
        var rehearsal=new PlanRehearsalWindow(plan){Owner=this};
        rehearsal.MatchTheme(this);rehearsal.ShowDialog();
    }
}
