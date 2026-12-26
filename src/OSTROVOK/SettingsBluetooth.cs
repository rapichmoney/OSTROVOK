using System.Windows.Controls;

namespace OSTROVOK;

internal sealed partial class SettingsWindow
{
    private TextBlock? bluetoothSettingsStatus;

    private void AddBluetoothSettings(StackPanel content)
    {
        bluetoothSettingsStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) };
        bluetoothSettingsStatus.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
        content.Children.Add(bluetoothSettingsStatus);
        RefreshBluetoothSettings();
        Action(content, "Настройки Bluetooth Windows", island.OpenBluetoothSettings);
    }

    private void RefreshBluetoothSettings()
    {
        if (bluetoothSettingsStatus == null) return;
        var devices = island.BluetoothDevices.Where(x => x.IsConnected == true)
            .Select(x => x.BatteryPercent is int value ? $"{x.Name} · {value}%" : x.Name).ToArray();
        string status = devices.Length == 0 ? "Нет данных о подключённых Bluetooth-устройствах" : string.Join(Environment.NewLine, devices);
        if (bluetoothSettingsStatus.Text != status) bluetoothSettingsStatus.Text = status;
    }
}

public partial class MainWindow
{
    internal void OpenBluetoothSettings() => Open("ms-settings:bluetooth");
}
