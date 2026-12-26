using System.Windows.Controls;

namespace OSTROVOK;

internal sealed partial class SettingsWindow
{
    private void AddActivitySettings(StackPanel parent)
    {
        var enable = new CheckBox { Content = "Принимать операции от разрешённых приложений", IsChecked = settings.ExternalActivities,
            Style = (Style)Application.Current.FindResource("SettingsSwitch") };
        parent.Children.Add(enable);
        var permissions = new StackPanel();
        parent.Children.Add(permissions);
        void DrawPermissions()
        {
            permissions.Children.Clear();
            if (enable.IsChecked != true) return;
            Hint(permissions,"Каждый источник получает отдельный ключ. Приём работает только на этом ПК.");
            var name = new TextBox { MaxLength = 48, Margin = new Thickness(0, 6, 0, 2) };
            System.Windows.Automation.AutomationProperties.SetName(name, "Название приложения или скрипта");
            permissions.Children.Add(new TextBlock { Text = "Название приложения или скрипта" });
            permissions.Children.Add(name);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            Action(permissions,"Выдать ключ",() =>
            {
                if (string.IsNullOrWhiteSpace(name.Text))
                { status.Text = "Введите название источника."; return; }
                if (island.GrantActivityPermission(name.Text) is string path)
                {
                    DrawPermissions();
                    Hint(permissions, "Ключ сохранён в " + System.IO.Path.GetFileName(path) + ".");
                }
                else status.Text = "Не удалось создать ключ. Проверьте доступ к папке данных и число источников.";
            });
            permissions.Children.Add(status);
            if (island.ActivityPermissions.Count == 0) return;
            Action(permissions,"Открыть папку ключей",island.OpenActivityKeyFolder);
            foreach (var permission in island.ActivityPermissions)
            {
                var row = new DockPanel { Margin = new Thickness(0,6,0,0) };
                var revoke = new Button { Content = "Отозвать", Margin = new Thickness(8,0,0,0) };
                System.Windows.Automation.AutomationProperties.SetName(revoke,"Отозвать ключ для " + permission.Name);
                DockPanel.SetDock(revoke,Dock.Right);
                revoke.Click += (_, _) => { island.RevokeActivityPermission(permission.Source); DrawPermissions(); };
                row.Children.Add(revoke);
                row.Children.Add(new TextBlock { Text = permission.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                permissions.Children.Add(row);
            }
        }
        enable.Click += (_, _) =>
        {
            settings.ExternalActivities = enable.IsChecked == true;
            Changed();
            DrawPermissions();
        };
        DrawPermissions();
    }
}
