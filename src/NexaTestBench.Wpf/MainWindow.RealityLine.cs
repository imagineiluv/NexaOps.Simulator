using System.Windows;
namespace NexaTestBench.Wpf
{
    public partial class MainWindow
    {
        private void OpenRealityLine(object sender, RoutedEventArgs args)
        {
            if (!Model.CanChangeSelection || Model.Scenario?.Id != "label-test" ||
                Model.Profile?.Profile is not { Id: "label-combined" } profile) return;
            var window = new RealityLineWindow(profile,_dark){Owner=this};
            window.ShowDialog();
        }
    }
}
