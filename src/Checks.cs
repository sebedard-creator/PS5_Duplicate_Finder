#if DEBUG
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PS5_Duplicate_Finder;
static class Checks
{
    static byte[] Tile(string initials, string color)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var background = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
            context.DrawRectangle(background, null, new Rect(0, 0, 96, 96));
            var title = new FormattedText(initials, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), 39, Brushes.White, 1.0);
            context.DrawText(title, new Point((96 - title.Width) / 2, (94 - title.Height) / 2));
        }
        var bmp = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
    static Result Demo()
    {
        var result = new Result
        {
            Address = "192.0.2.10",
            Time = new DateTime(2026, 4, 18, 15, 40, 0),
            Available = 326L * 1024 * 1024 * 1024
        };
        var examples = new[]{
            ("Orbit Lab","OL","#5945AF",378L),
            ("Copper Ridge","CR","#BC6031",2014L),
            ("Driftline","DL","#23628C",18542L),
            ("Forest Atlas","FA","#258176",3690L),
            ("Night Signal","NS","#8D4979",802L)
        };
        int i = 0;
        foreach (var (title, abbr, color, size) in examples)
        {
            var icon = Tile(abbr, color);
            var id = "DEMO" + (++i).ToString("00000");
            var path = "/data/homebrew/" + id;
            result.Rows.Add(new Entry
            {
                Id = id,
                Name = title,
                Path = path,
                Size = size * 1048576,
                Kind = Kind.Linked,
                Linked = true,
                Art = icon,
                IsFolder = true,
                Reason = "The PS5 home screen uses this location. Keep this folder."
            });
            if (i == 1) result.Rows.Add(new Entry
            {
                Id = id,
                Name = title,
                Path = "/data/homebrew/Archive/" + id,
                Size = size * 1048576,
                Kind = Kind.Duplicate,
                Reference = path,
                Art = icon,
                IsFolder = true,
                Reason = "Every file in this folder matches the home screen copy (74 verified)."
            });
        }
        result.Rows.Add(new Entry
        {
            Id = "DEMO00006",
            Name = "Wave Notes",
            Art = Tile("WN", "#317183"),
            Kind = Kind.Unlinked,
            Path = "/data/homebrew/DEMO00006",
            IsFolder = true,
            Size = 128L * 1048576,
            Reason = "No home screen icon points to this folder."
        });
        return result;
    }

    public static async Task<int> Run(string action, string destination)
    {
        var dir = Path.GetFullPath(destination);
        Directory.CreateDirectory(dir);
        string log = Path.Combine(dir, "checks.txt");
        try
        {
            await Tests.Run();
            if (action == "--test") { File.WriteAllText(log, "PASS"); return 0; }
            Result data;
            if (action == "--check-live")
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                var ip = await PS5Upload.FindConsole(19113, stop.Token);
                if (ip == "") throw new Exception("No single saved console with a local IPv4 address.");
                using var api = new PS5Upload(ip, 19113, stop.Token);
                data = await Task.Run(() => new Scanner(api, stop.Token, s => { }).Run(ip));
            }
            else data = Demo();
            var window = new MainWindow(false)
            {
                Width = 1180,
                Height = 908,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -18000,
                Top = -18000
            };
            window.Show();
            window.Apply(data);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (action == "--preview")
            {
                var root = (FrameworkElement)window.Content;
                var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var file = File.Create(Path.Combine(dir, "preview.png"));
                encoder.Save(file);
            }
            window.CheckFilters();
            window.Close();
            File.WriteAllText(log, $"PASS   {data.Titles} titles   {data.Rows.Count} rows   {data.Potential} bytes   {data.Warnings.Count} warnings");
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(log, ex.ToString());
            return 1;
        }
    }
}
#endif
