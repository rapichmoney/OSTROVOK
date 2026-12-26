using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Controls;

namespace OSTROVOK;

internal sealed partial class SettingsWindow
{
    private TextBlock? localSendSettingsStatus;

    private void RefreshLocalSendSettings()
    {
        if (localSendSettingsStatus != null && localSendSettingsStatus.Text != island.LocalSendStatus)
            localSendSettingsStatus.Text = island.LocalSendStatus;
    }

    private void AddLocalSendSettings(StackPanel parent)
    {
        Section(parent, "Передача файлов по LocalSend");
        Toggle(parent, "Разрешить передачу в локальной сети", settings.LocalSendEnabled, x => settings.LocalSendEnabled = x);
        var firstDependent = parent.Children.Count;
        var addresses = MainWindow.LocalSendAddresses();
        string[] labels = addresses.Count > 0 ? ["Выберите подключение", ..addresses.Keys] : ["Нет адреса локальной сети"];
        var current = addresses.FirstOrDefault(x => x.Value == settings.LocalSendAddress).Key ?? labels[0];
        Choice(parent, "Подключение", current, labels, label =>
        {
            settings.LocalSendAddress = addresses.TryGetValue(label, out string? address) ? address : "";
        });

        Hint(parent, string.IsNullOrEmpty(settings.LocalSendFolder) ? "Выберите папку для принятых файлов." : settings.LocalSendFolder);
        Action(parent, "Выбрать папку для файлов", () =>
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Папка для файлов LocalSend", UseDescriptionForTitle = true };
            if (Directory.Exists(settings.LocalSendFolder)) dialog.SelectedPath = settings.LocalSendFolder;
            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            settings.LocalSendFolder = dialog.SelectedPath;
            Changed();
            BuildPage();
        });
        if (settings.HiddenTabs.Contains(1)) Hint(parent, "Включите вкладку «Файлы», чтобы подтверждать входящие запросы.");
        localSendSettingsStatus = new TextBlock { Text = island.LocalSendStatus, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        localSendSettingsStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        parent.Children.Add(localSendSettingsStatus);
        Hint(parent, "Откройте LocalSend на iPhone в той же сети. Входящий файл сохраняется только после подтверждения.");
        BindDependents(parent, firstDependent, false);
    }
}

public partial class MainWindow
{
    internal static Dictionary<string, string> LocalSendAddresses()
    {
        var addresses = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)) continue;
                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || !IsPrivateLanAddress(unicast.Address)) continue;
                    string ip = unicast.Address.ToString();
                    addresses.TryAdd($"{adapter.Name} · {ip}", ip);
                }
            }
        }
        catch (NetworkInformationException) { }
        return addresses;
    }

    private static bool IsPrivateLanAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168;
    }
}
