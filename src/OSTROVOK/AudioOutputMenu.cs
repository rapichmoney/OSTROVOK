using System.Windows.Controls;
using System.Windows.Media;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private async void ChooseAudioOutput(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement anchor)return;
        var menu=new ContextMenu{PlacementTarget=anchor};TrackIslandMenu(menu);
        ContextMenuService.SetContextMenu(anchor,menu);
        try
        {
            var outputs=await AudioOutputs.ListAsync();
            PopulateAudioOutputChoices(menu,outputs);
        }
        catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException){menu.Items.Add(new MenuItem{Header="Список устройств недоступен",IsEnabled=false});}
        menu.Items.Add(new Separator());var settingsItem=new MenuItem{Header="Настройки звука Windows"};settingsItem.Click+=OpenSound;menu.Items.Add(settingsItem);
        AddMixerControls(menu);
        menu.IsOpen=true;
    }
    private void PopulateAudioOutputChoices(ContextMenu menu,AudioOutput[] outputs)
    {
            foreach(var output in outputs)
            {
                var item=new MenuItem{Header=output.Name,IsCheckable=true,IsChecked=output.Selected};
                item.Click+=async(_,_)=>
                {
                    if(IsolatedMode)return;
                    if(!await Task.Run(()=>AudioOutputs.Select(output.Id))){Status.Text="Не удалось переключить вывод. Выберите устройство в настройках звука Windows.";return;}
                    surfaceAudio.Restart();await audio.RefreshDeviceNameAsync();AudioDeviceText.Text=audio.DeviceName;RefreshVolume();
                };
                menu.Items.Add(item);
            }
            if(outputs.Length==0)menu.Items.Add(new MenuItem{Header="Нет устройств вывода",IsEnabled=false});
    }
}
