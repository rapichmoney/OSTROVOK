using System.Windows.Controls;
using System.Threading;
using OSTROVOK.Services;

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
        Hint(content, "Для проверки заряда AirPods Pro откройте кейс рядом с ПК, оставив в нём наушники.");
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        var button = new Button { Content = "Проверить заряд AirPods Pro", HorizontalAlignment = HorizontalAlignment.Left };
        CancellationTokenSource? scan = null;
        button.Unloaded += (_, _) => scan?.Cancel();
        button.Click += async (_, _) =>
        {
            if (scan != null) return;
            using var request = new CancellationTokenSource();
            scan = request;
            button.IsEnabled = false;
            result.Text = "Ищем сигнал AirPods Pro…";
            try
            {
                var charge = await AirPodsBattery.ReadNearbyAsync(request.Token);
                request.Token.ThrowIfCancellationRequested();
                result.Text = charge?.Summary ?? "Сигнал не получен. Закройте кейс и откройте его снова рядом с ПК.";
                if (charge != null) island.ShowAirPodsCharge(charge);
            }
            catch (OperationCanceledException) { }
            catch (InvalidDataException ex) { result.Text = ex.Message; }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            { result.Text = "Поиск Bluetooth LE недоступен. Проверьте, включён ли Bluetooth."; }
            finally { scan = null; button.IsEnabled = true; }
        };
        content.Children.Add(button);
        content.Children.Add(result);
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
