using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bolt.Shell.Remote;

namespace Bolt.Shell.UI;

/// <summary>Settings › Phone: switch it on, connect a phone with a code, see and remove phones.</summary>
public partial class SettingsWindow
{
    PhoneLink? _phones;

    public void UsePhones(PhoneLink link)
    {
        _phones = link;
        _loading = true;
        var s = _store.Current;
        PhoneOn.IsChecked = s.PhoneControl; PhoneRelayBox.Text = s.PhoneRelay == PhoneLink.Ours ? "" : s.PhoneRelay; PhoneAwake.IsChecked = s.PhoneKeepAwake; PhoneSees.IsChecked = s.PhoneScreen;
        _loading = false;
        void Again() => Dispatcher.BeginInvoke(() => ShowPhones());
        link.Changed += Again; Phones.Changed += Again;
        Closed += (_, _) => { link.Changed -= Again; Phones.Changed -= Again; link.StopPairing(); };
        ShowPhones();
    }

    void ShowPhones(string? note = null)
    {
        if (_phones is null) return;
        bool on = PhoneOn.IsChecked == true, relay = PhoneLink.Relay(_store.Current.PhoneRelay) is not null;
        PhoneMore.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        int picked = PhoneList.SelectedIndex;
        PhoneList.Items.Clear();
        foreach (var p in Phones.All()) PhoneList.Items.Add($"{p.Name} · since {p.Added:d MMM}");
        if (picked < PhoneList.Items.Count) PhoneList.SelectedIndex = picked;
        PhoneConnect.IsEnabled = relay && Phones.All().Count < Phones.Max;
        PhoneStatus.Text = note ?? (!relay ? "The address of your own relay isn't right. Leave it empty for Bolt's own." : _phones.Status + ".");

        bool pairing = _phones.PairCode is not null;
        PhonePair.Visibility = pairing ? Visibility.Visible : Visibility.Collapsed;
        if (!pairing) { PhoneQr.Source = null; return; }
        PhoneCode.Text = _phones.PairCode;
        PhoneCodeHow.Text = $"Scan this with your phone's camera, or open {PhoneAddress} and type the code. It works for one phone, until {_phones.PairUntil:t}.";
    }

    string PhoneAddress => PhoneLink.Relay(_store.Current.PhoneRelay)?.Authority ?? "";

    void Phone_Click(object sender, RoutedEventArgs e)
    {
        _store.Update(s => { s.PhoneControl = PhoneOn.IsChecked == true; s.PhoneKeepAwake = PhoneAwake.IsChecked == true; s.PhoneScreen = PhoneSees.IsChecked == true; });
        ShowPhones();
    }

    void PhoneRelay_Click(object sender, RoutedEventArgs e)
    {
        string text = PhoneRelayBox.Text.Trim().TrimEnd('/');
        if (text.Length > 0 && !text.Contains("://")) text = "https://" + text;
        if (text.Length > 0 && PhoneLink.Relay(text) is null) { ShowPhones("That isn't a relay address. It looks like https://bolt-phone.yourname.workers.dev"); return; }
        if (text == PhoneLink.Ours) text = "";
        PhoneRelayBox.Text = text;
        _store.Update(s => s.PhoneRelay = text);
        ShowPhones();
    }

    void PhoneConnect_Click(object sender, RoutedEventArgs e)
    {
        if (_phones?.StartPairing() is not { } address) { ShowPhones(); return; }
        ShowPhones();
        PhoneQr.Source = QrCode.Make(address) is { } q ? Picture(q) : null;
        PhonePair.BringIntoView();
    }

    void PhoneRemove_Click(object sender, RoutedEventArgs e)
    {
        var all = Phones.All();
        int i = PhoneList.SelectedIndex;
        if (i < 0 || i >= all.Count) { ShowPhones("Pick a phone in the list first."); return; }
        _phones?.Remove(all[i].Id);
        ShowPhones($"{all[i].Name} is removed and can't use this PC any more.");
    }

    static BitmapSource Picture(bool[,] q)
    {
        int n = q.GetLength(0), size = n + 8;                     // 4 white squares around it
        var px = new byte[size * size];
        Array.Fill(px, (byte)255);
        for (int r = 0; r < n; r++) for (int c = 0; c < n; c++) if (q[r, c]) px[(r + 4) * size + c + 4] = 0;
        return BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, px, size);
    }
}
