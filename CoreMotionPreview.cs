using System.Windows.Controls;

namespace DesktopIsland;

public partial class MainWindow
{
    private async Task RunCoreMotionPreviewAsync()
    {
        MainWindow? preview=null;
        try
        {
            var track=await WelcomeCurrentTrackAsync();
            preview=new MainWindow(true){Owner=this,ShowActivated=true,Topmost=true,ShowInTaskbar=false,Opacity=1};
            preview.Show();preview.WelcomeExampleInitialize(track);preview.settings.PlayerHeight=560;preview.settings.ExpandedWidthOverride=440;
            preview.Left=SystemParameters.WorkArea.Left+(SystemParameters.WorkArea.Width-440)/2;preview.Top=SystemParameters.WorkArea.Top+100;
            preview.Closed+=(_,_)=>Application.Current.Shutdown();
            System.Windows.Automation.AutomationProperties.SetItemStatus(preview,"Готово");
            await Task.Delay(2000);
            foreach(int percent in new[]{0,18,42,68,87,100}){if(preview.closing)return;preview.WelcomeExampleUpdateProgress(percent);await Task.Delay(1500);}
            preview.WelcomeExampleStep(1);await Task.Delay(1000);
            for(int i=0;i<4;i++){preview.WelcomeExampleMute(i%2!=0);await Task.Delay(1700);}
            preview.WelcomeExampleLoading(true);await Task.Delay(3500);preview.WelcomeExampleLoading(false);await Task.Delay(3500);
            preview.WelcomeExampleLoadTrack(track);preview.OpenPreferences(5);
            await Task.Delay(600);
            preview.preferences!.Closed+=(_,_)=>preview.Close();
            var toggle=VisualDescendants<CheckBox>(preview.preferences!).First(x=>x.Content?.ToString()?.StartsWith("Read Along")==true);
            for(int i=0;i<4;i++){toggle.IsChecked=i%2==0;await Task.Delay(1200);}
        }
        catch(Exception ex){string? output=Environment.GetCommandLineArgs().SkipWhile(x=>x!="--output").Skip(1).FirstOrDefault();if(output!=null){Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"preview-error.txt"),ex.ToString());}preview?.Close();}
    }
}
