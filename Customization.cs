using System.Windows.Controls;

namespace DesktopIsland;

public partial class MainWindow
{
    internal static readonly (int Id, string Title)[] CustomTabs = [(1,"Файлы"),(2,"Буфер"),(3,"Заметки"),(4,"Задачи"),(5,"Календарь"),(6,"Загрузки"),(7,"Монитор"),(8,"События"),(10,"Погода"),(11,"Уведомления")];
    private bool TabEnabled(int id) => id == 0 || !settings.HiddenTabs.Contains(id);
    private readonly Dictionary<int,bool> tabVisibilityTargets=[];
    private readonly Dictionary<int,int> tabVisibilityRevisions=[];
    private readonly HashSet<int> tabVisibilityMoving=[];
    private bool toolbarStructureChanged;
    internal void ApplyTabVisibility()
    {
        settings.HiddenTabs = Services.DisplayLayout.NormalizeHidden(settings.HiddenTabs);
        bool animate=IsLoaded&&TopNavigation.IsVisible&&Motion.Enabled;
        foreach (var (id, item) in toolbar)
        {
            bool visible=TabEnabled(id);var button=item.Button;
            if(tabVisibilityTargets.TryGetValue(id,out bool previous)&&previous==visible)continue;
            tabVisibilityTargets[id]=visible;toolbarStructureChanged=true;
            int revision=tabVisibilityRevisions.GetValueOrDefault(id)+1;tabVisibilityRevisions[id]=revision;
            if(!animate){button.BeginAnimation(WidthProperty,null);button.Width=visible?double.NaN:0;button.Opacity=1;button.Visibility=visible?Visibility.Visible:Visibility.Collapsed;tabVisibilityMoving.Remove(id);continue;}
            tabVisibilityMoving.Add(id);button.ClipToBounds=true;
            if(visible&&button.Visibility==Visibility.Collapsed){button.Width=0;button.Opacity=0;button.Visibility=Visibility.Visible;}
            double width=visible?ToolbarIconWidth:0;
            if(visible&&Navigation.SelectedIndex==id){item.Label.Visibility=Visibility.Visible;item.Label.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));width+=8+item.Label.DesiredSize.Width;}
            if(double.IsNaN(button.Width))button.Width=button.ActualWidth;
            var shift=button.RenderTransform as System.Windows.Media.TranslateTransform??new System.Windows.Media.TranslateTransform(0,visible?-7:0);button.RenderTransform=shift;
            Motion.Tween(shift,System.Windows.Media.TranslateTransform.YProperty,visible?0:-7,320);
            Motion.Tween(button,OpacityProperty,visible?1:0,visible?240:160);
            Motion.Tween(button,WidthProperty,width,360,completed:()=>
            {
                if(tabVisibilityRevisions.GetValueOrDefault(id)!=revision)return;
                tabVisibilityMoving.Remove(id);if(!tabVisibilityTargets[id])button.Visibility=Visibility.Collapsed;
                UpdateToolbar();
            });
        }
        if (!TabEnabled(Navigation.SelectedIndex)) Navigation.SelectedIndex = 0;
        UpdateToolbar();
    }
}
