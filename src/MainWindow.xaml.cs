using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PS5_Duplicate_Finder;
sealed class LineItem
{
    public Entry Data { get; }
    public string Name => Data.Name;
    public string Id => Data.Id == "" ? "Unknown ID" : Data.Id;
    public string Location => Data.Path == "" ? "Path unavailable" : Data.Path;
    public string State => Data.Label;
    public string Explain => Data.Reason;
    public string Size => Data.Complete ? Entry.Bytes(Data.Size) : "—";
    public string Symbol => Data.Kind switch { Kind.Transfer => "\uE898", Kind.Saves => "\uE74E", Kind.Image => "\uE7C3", _ => "\uE8B7" };
    public string Tint => Data.Kind == Kind.Duplicate ? "#34202B" : "Transparent";
    public string Line => Data.Kind == Kind.Duplicate ? "#FF858F" : "Transparent";
    public string AmountColor => Data.Kind == Kind.Duplicate ? "#FF9AA7" : "#E2EAF7";
    public string Accent { get; }
    public string Chip { get; }
    public BitmapSource? Cover { get; }
    public LineItem(Entry e)
    {
        Data = e;
        (Accent, Chip) = e.Kind switch
        {
            Kind.Duplicate => ("#FF929E", "#542735"),
            Kind.Installed or Kind.Linked => ("#70E0C0", "#153B38"),
            Kind.Compare or Kind.Unlinked or Kind.Partial or Kind.Different => ("#FFD184", "#40321F"),
            Kind.Transfer => ("#92C1FF", "#203556"),
            Kind.Saves => ("#C5B4FF", "#33284B"),
            _ => ("#C1CCDF", "#293549")
        };
        if (e.Art != null) try
            {
                using var ms = new MemoryStream(e.Art);
                var img = new BitmapImage();
                img.BeginInit(); img.StreamSource = ms; img.CacheOption = BitmapCacheOption.OnLoad;
                img.DecodePixelWidth = 96; img.EndInit(); img.Freeze();
                Cover = img;
            }
            catch (Exception) { Cover = null; }
    }
}

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int len);
    readonly bool auto;
    bool ready;
    CancellationTokenSource? scan;
    string ip = "", extra = "", sort = "default", error = "";
    int port = 19113;
    bool compareLarge, descending;
    List<LineItem> lines = [];
    Result? last;
    int copyCount;
    public MainWindow(bool start)
    {
        auto = start;
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 36);
        Height = Math.Min(Height, area.Height - 36);
        ready = true;
    }
    void OnLoaded(object sender, RoutedEventArgs e)
    {
        int enabled = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref enabled, sizeof(int));
        if (auto) Analyze(this, new RoutedEventArgs());
    }
    void OnClosing(object? sender, CancelEventArgs e) { scan?.Cancel(); }
    void ShowSettings(object s, RoutedEventArgs e)
    {
        if (scan != null) return;
        Ip.Text = ip; Port.Text = port.ToString(); Extra.Text = extra; Large.IsChecked = compareLarge;
        Options.Visibility = Visibility.Visible; SettingsError.Text = "";
        Ip.Focus(); Ip.SelectAll();
    }
    void HideSettings(object s, RoutedEventArgs e) { Options.Visibility = Visibility.Collapsed; Settings.Focus(); }
    void ConfirmSettings(object s, RoutedEventArgs e)
    {
        string folder = Extra.Text.Trim().TrimEnd('/');
        if (!PS5Upload.ValidIp(Ip.Text.Trim()) || !int.TryParse(Port.Text, out int number) || number < 1 || number > 65535)
        {
            SettingsError.Text = "Enter a private IPv4 address and a port between 1 and 65535."; return;
        }
        if (Extra.Text.Trim() != "" && !Scanner.SafePath(folder))
        {
            SettingsError.Text = "Enter a folder under /data, /mnt/ext1 or /mnt/usb0."; return;
        }
        ip = Ip.Text.Trim(); port = number; extra = folder; compareLarge = Large.IsChecked == true;
        HideSettings(s, e); Analyze(s, e);
    }
    void KeyPressed(object sender, KeyEventArgs e)
    {
        if (Options.IsVisible)
        {
            if (e.Key == Key.Escape) HideSettings(this, e);
            if (e.Key == Key.Enter) ConfirmSettings(this, e);
            return;
        }
        if (e.Key == Key.F5 && scan == null) Analyze(this, e);
        if (e.Key == Key.Escape && scan != null) scan.Cancel();
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); Search.SelectAll(); }
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && !Search.IsKeyboardFocusWithin && Copy.IsEnabled) CopyPath(this, e);
    }
    void Online(string color, string text)
    {
        Light.Fill = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        Connection.Text = "PS5Upload   ·   " + (ip == "" ? "" : ip + "   ·   ") + text;
    }
    async void Analyze(object s, RoutedEventArgs e)
    {
        if (scan != null) { scan.Cancel(); return; }
        bool promptForHost = false;
        using var cts = new CancellationTokenSource();
        scan = cts;
        Settings.IsEnabled = false; RunGlyph.Text = "\uE711"; RunLabel.Text = "Stop";
        Progress.Visibility = Visibility.Visible;
        Online("#FFCE84", "Scanning");
        error = "";
        if (last != null && last.Address != ip)
        {
            last = null; lines.Clear();
            TitleCount.Text = DupeCount.Text = Space.Text = Free.Text = "—";
            All.Content = "All"; Dupes.Content = "Duplicates"; Review.Content = "Review"; Linked.Content = "Home screen";
            Notes.Visibility = Visibility.Collapsed;
        }
        Filter();
        var progress = new Progress<string>(s =>
        {
            if (scan != cts) return;
            StatusText.Text = s;
            if (last == null) EmptyText.Text = s;
        });
        try
        {
            if (ip == "")
            {
                Online("#FFCE84", "Finding your console…");
                ip = await PS5Upload.FindConsole(port, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (ip == "")
                {
                    promptForHost = true;
                    error = "Open PS5Upload and enter your PS5 IP address in Options.";
                    return;
                }
                Online("#FFCE84", "Scanning");
            }
            using var client = new PS5Upload(ip, port, cts.Token);
            var scanner = new Scanner(client, cts.Token, s => ((IProgress<string>)progress).Report(s));
            var data = await Task.Run(() => scanner.Run(ip, extra, compareLarge), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            Apply(data);
        }
        catch (OperationCanceledException) { error = "Scan stopped."; }
        catch (HttpRequestException) { error = $"Open PS5Upload on this PC and check the local port ({port}) in Options."; }
        catch (Exception ex) { error = ex.Message + " Check your console connection in PS5Upload."; }
        finally
        {
            scan = null; Settings.IsEnabled = true; RunGlyph.Text = "\uE72C"; RunLabel.Text = "Scan";
            Progress.Visibility = Visibility.Hidden;
            if (error != "") Online("#FDB778", cts.IsCancellationRequested ? "Scan stopped" : "Check connection");
            Filter();
            if (promptForHost)
            {
                ShowSettings(this, new RoutedEventArgs());
                SettingsError.Text = "Enter the IP shown in PS5Upload to choose your console.";
            }
        }
    }
    internal void Apply(Result data)
    {
        last = data;
        ip = data.Address;
        error = "";
        foreach (var row in data.Rows) row.Files.Clear();
        lines = data.Rows.Select(r => new LineItem(r)).ToList();
        var dupes = lines.Count(x => x.Data.Kind == Kind.Duplicate);
        TitleCount.Text = data.Titles.ToString();
        DupeCount.Text = dupes.ToString(); Space.Text = Entry.Bytes(data.Potential); Free.Text = Entry.Bytes(data.Available);
        All.Content = "All  " + lines.Count;
        Dupes.Content = "Duplicates  " + dupes;
        Linked.Content = "Home screen  " + lines.Count(r => r.Data.Linked);
        Review.Content = "Review  " + lines.Count(r => r.Data.Review);
        Notes.Visibility = data.Warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Notes.Content = data.Warnings.Count == 1 ? "1 warning" : data.Warnings.Count + " warnings";
        Online(data.Warnings.Count == 0 ? "#65E6C6" : "#FFD285", data.Warnings.Count == 0 ? "Scan complete" : "Partial scan");
        Filter();
    }
    void FilterChanged(object s, RoutedEventArgs e) { if (ready) Filter(); }
    void ClearSearch(object s, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }
    void Sort(object s, MouseButtonEventArgs e)
    {
        var key = (string)((FrameworkElement)s).Tag;
        descending = key == sort ? !descending : key == "size";
        sort = key; Filter();
    }
    void Filter()
    {
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = Search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var q = Search.Text.Trim();
        var source = lines.Where(x => All.IsChecked == true ||
            (Dupes.IsChecked == true && x.Data.Kind == Kind.Duplicate) ||
            (Linked.IsChecked == true && x.Data.Linked) ||
            (Review.IsChecked == true && x.Data.Review))
            .Where(x => q == "" || CultureInfo.CurrentCulture.CompareInfo.IndexOf(x.Name + " " + x.Id + " " + x.Data.Path + " " + x.State, q, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
        var ordered = sort switch
        {
            "name" => source.OrderBy(x => x.Name),
            "path" => source.OrderBy(x => x.Location),
            "state" => source.OrderBy(x => x.State),
            "size" => source.OrderBy(x => x.Data.Size ?? -1),
            _ => source.OrderBy(x => !lines.Any(y => y.Data.Kind == Kind.Duplicate && y.Id == x.Id))
                  .ThenBy(x => !x.Data.IsFolder).ThenBy(x => x.Name).ThenBy(x => x.Data.Kind != Kind.Duplicate)
        };
        var rows = (descending ? ordered.Reverse() : ordered).ToList();
        var sel = (ItemsView.SelectedItem as LineItem)?.Data;
        ItemsView.ItemsSource = rows;
        var pick = sel == null ? null : rows.Find(r => r.Id == sel.Id && r.Data.Path == sel.Path);
        if (rows.Count > 0) ItemsView.SelectedItem = pick ?? rows[0];
        else Detail.Visibility = Visibility.Collapsed;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (last == null)
        {
            EmptyTitle.Text = scan != null ? "Scanning folders…" : error == "" ? "Ready to scan" : "Scan unavailable";
            EmptyText.Text = error != "" ? error : "Reading folders and icons through PS5Upload.";
        }
        else
        {
            EmptyTitle.Text = "No results";
            EmptyText.Text = q != "" ? "Try a different name or clear the search." : Dupes.IsChecked == true ? "No verified duplicates in the scanned folders." : "No items in this view.";
        }
        Export.IsEnabled = rows.Count > 0 && scan == null;
        if (scan == null)
        {
            var info = last == null ? "" : $"Showing {rows.Count} of {lines.Count}   ·   Last scan {last.Time:yyyy-MM-dd HH:mm}";
            StatusText.Text = error != "" ? error + (last != null ? " Showing the previous results." : "") : info;
        }
    }

    void SelectedRow(object sender, SelectionChangedEventArgs e)
    {
        ++copyCount;
        CopyLabel.Text = "Copy path";
        if (ItemsView.SelectedItem is not LineItem x) { Detail.Visibility = Visibility.Collapsed; return; }
        Detail.Visibility = Visibility.Visible; Why.Text = x.Name + "   ·   " + x.Explain;
        FullPath.Text = x.Location + (x.Data.Version == "" ? "" : "    ·    v" + x.Data.Version);
        Copy.IsEnabled = x.Data.Path != "";
        Keep.Text = (x.Data.Kind == Kind.Duplicate ? "Keep   " : "Linked copy   ") + x.Data.Reference;
        Keep.Visibility = x.Data.Reference == "" ? Visibility.Collapsed : Visibility.Visible;
    }
    async void CopyPath(object sender, RoutedEventArgs e)
    {
        if (ItemsView.SelectedItem is not LineItem x || x.Data.Path == "") return;
        int key = ++copyCount;
        try { Clipboard.SetText(x.Data.Path); CopyLabel.Text = "Path copied"; }
        catch (ExternalException) { CopyLabel.Text = "Try again"; }
        await Task.Delay(1500);
        if (key == copyCount) CopyLabel.Text = "Copy path";
    }
    void SeeNotes(object sender, RoutedEventArgs e)
    {
        if (last == null) return;
        var w = new Window
        {
            Owner = this,
            Title = "Scan warnings",
            Width = 680,
            Height = 390,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background,
            Foreground = Foreground
        };
        w.Content = new ScrollViewer
        {
            Margin = new Thickness(18),
            Content = new TextBlock
            {
                Text = string.Join("\n\n", last.Warnings),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Foreground
            }
        };
        w.ShowDialog();
    }
    internal static string CsvField(string value)
    {
        var v = value.TrimStart();
        if (v.Length > 0 && "=+-@\t\r\n".Contains(v[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
    void ExportCsv(object sender, RoutedEventArgs e)
    {
        if (last == null) return;
        var save = new SaveFileDialog { Filter = "CSV file (*.csv)|*.csv", FileName = $"PS5_Duplicate_Finder-{last.Time:yyyy-MM-dd-HHmmss}.csv", DefaultExt = ".csv" };
        if (save.ShowDialog(this) != true) return;
        try
        {
            using var output = new StreamWriter(save.FileName, false, new UTF8Encoding(true));
            output.WriteLine("Title,Title ID,Version,Path,Status,Linked to home screen,Size (bytes),Estimated recoverable (bytes),Reference path,Notes,Scan time,Console");
            foreach (LineItem item in ItemsView.Items)
            {
                var r = item.Data;
                string[] fields = [r.Name,r.Id,r.Version,r.Path,r.Label,r.Linked?"Yes":"No",r.Complete?r.Size?.ToString()??"":"",
                           r.Potential.ToString(),r.Reference,r.Reason,last.Time.ToString("s"),last.Address];
                output.WriteLine(string.Join(",", fields.Select(CsvField)));
            }
            StatusText.Text = "Export complete   ·   " + save.FileName;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Export failed", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
#if DEBUG
    internal void CheckFilters()
    {
        var count = ItemsView.Items.Count;
        Dupes.IsChecked = true;
        if (ItemsView.Items.Count != lines.Count(x => x.Data.Kind == Kind.Duplicate)) throw new Exception("Duplicate filter");
        Linked.IsChecked = true;
        if (ItemsView.Items.Count != lines.Count(x => x.Data.Linked)) throw new Exception("Home screen filter");
        All.IsChecked = true;
        Search.Text = "DEMO00001";
        if (ItemsView.Items.Count != lines.Count(x => x.Id == "DEMO00001" || x.Location.Contains("DEMO00001"))) throw new Exception("Search");
        Search.Text = "no-test-result-845924";
        if (ItemsView.Items.Count > 0) throw new Exception("Empty filter");
        Search.Clear();
        if (ItemsView.Items.Count != count) throw new Exception("Reset filters");
    }
#endif
}
