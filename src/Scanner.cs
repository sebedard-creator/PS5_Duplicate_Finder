using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PS5_Duplicate_Finder;
enum Kind { Linked, Duplicate, Compare, Different, Unlinked, Unknown, Transfer, Saves, Installed, Image, Partial }

sealed class Entry
{
    public string Id = "", Name = "", Path = "", Version = "", Reason = "";
    public Kind Kind;
    public bool Linked, Protected, Complete = true, IsFolder, Eligible;
    public string Reference = "";
    public long? Size;
    public long Potential => Kind == Kind.Duplicate ? Size ?? 0 : 0;
    public byte[]? Art;
    public Dictionary<string, Item> Files = new(StringComparer.Ordinal);
    public string Label => Kind switch
    {
        Kind.Linked => "Home screen",
        Kind.Duplicate => "Duplicate",
        Kind.Compare => "Unverified",
        Kind.Different => "Different copy",
        Kind.Unlinked => "Unlinked",
        Kind.Transfer => "Transfer",
        Kind.Saves => "Save data",
        Kind.Partial => "Incomplete",
        Kind.Image => "File",
        Kind.Installed => "Installed",
        _ => "Unknown path"
    };
    public bool Review => Kind is Kind.Partial or Kind.Compare or Kind.Unlinked or Kind.Different or Kind.Unknown;
    public static string Bytes(long? n)
    {
        if (n == null) return "—";
        double d = n.Value; int i = 0;
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
        while (d >= 1024 && i < units.Length - 1) { d /= 1024; i++; }
        return d.ToString("0.##", CultureInfo.GetCultureInfo("en-US")) + " " + units[i];
    }
}
sealed class Result
{
    public List<Entry> Rows = new();
    public List<string> Warnings = new();
    public long? Available;
    public string Address = "";
    public DateTime Time;
    public long Potential => Rows.Sum(r => r.Potential);
    public int Titles => Rows.Where(r => r.Kind is not (Kind.Saves or Kind.Transfer))
        .Select(r => r.Id == "" ? r.Path : r.Id).Distinct().Count();
    public void Warn(string text) { if (!Warnings.Contains(text) && Warnings.Count < 80) Warnings.Add(text); }
}

sealed class Scanner
{
    readonly IConsole api;
    readonly CancellationToken cancel;
    readonly Action<string> progress;
    readonly Result report = new();
    readonly HashSet<string> visited = new(StringComparer.Ordinal);
    readonly HashSet<string> busy = new(StringComparer.Ordinal);
    List<Installed> apps = new();
    bool reliable;
    int folders;
    static readonly Regex titleId = new(@"^[A-Z0-9]{4}[0-9]{5}$");
    static readonly Regex idInName = new(@"(?<![A-Za-z0-9])([A-Za-z]{4}[0-9]{5})(?![0-9])");
    static readonly HashSet<string> roots = new(StringComparer.OrdinalIgnoreCase) { "homebrew", "games", "games_ps5", "PS5_GAMES", "exfat", "app0", "ps5games", "ps5" };
    static readonly HashSet<string> skips = new(StringComparer.OrdinalIgnoreCase) { "saves", "savedata", "save", "savegames", "userdata", "playden-data", "profiles", "user-data", "user_data" };
    static readonly HashSet<string> extensions = new(StringComparer.OrdinalIgnoreCase) { ".ffpfs", ".ffpfsc", ".ffpkg", ".exfat", ".pkg" };
    static bool Transient(string name) => name.EndsWith(".ava-part", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase);
    internal static bool SafePath(string path) => Regex.IsMatch(path, @"^/(data|mnt/(usb|ext)\d{1,2})/[^\\\x00-\x1f]+$")
        && path.Split('/').Skip(1).All(s => s is not ("." or ".." or ""));
    static string FallbackId(string path) => idInName.Matches(path).LastOrDefault()?.Groups[1].Value.ToUpperInvariant() ?? "";
    static string Tail(string path) => path.Substring(path.LastIndexOf('/') + 1);
    bool AddEntry(Entry e)
    {
        if (e.Path != "" && report.Rows.Any(x => x.Path == e.Path)) return false;
        report.Rows.Add(e); return true;
    }
    public Scanner(IConsole api, CancellationToken token, Action<string> status)
    {
        this.api = api; cancel = token; progress = status;
    }
    static bool Recoverable(Exception e) => e is not OperationCanceledException;
    public async Task<Result> Run(string address, string extra = "", bool compareLarge = false, bool icons = true)
    {
        report.Address = address;
        progress("Reading registered titles…");
        (apps, reliable) = await api.Apps();
        if (!reliable) report.Warn("The home screen list is incomplete. Duplicate estimates are disabled.");
        List<string> volumes;
        try { volumes = await api.Volumes(); }
        catch (Exception e) when (Recoverable(e))
        {
            volumes = ["/data"]; report.Warn("Drive list unavailable. Scanning /data and known paths only.");
        }
        if (api is PS5Upload ps) report.Available = ps.Available;
        foreach (string v in volumes) await Volume(v);
        if (extra != "")
        {
            if (!SafePath(extra)) throw new ArgumentException("The additional folder must be under /data or on a PS5 USB or M.2 drive.");
            await Discover(extra, 0);
        }
        foreach (var app in apps.Where(a => SafePath(a.Source) && !a.Image && !visited.Contains(a.Source)))
        {
            if (!report.Rows.Any(r => r.Path == app.Source)) await Discover(app.Source, 0);
        }
        if (report.Rows.Count == 0 && report.Warnings.Count > 0 && apps.Count == 0)
            throw new InvalidDataException("No folders could be read. Check the console connection.");
        LinkApps();
        await CompareCopies(compareLarge);
        if (report.Rows.Any(r => r.Kind == Kind.Duplicate))
        {
            try
            {
                var (fresh, complete) = await api.Apps();
                if (!complete || !apps.ToHashSet().SetEquals(fresh)) InvalidateCopies();
            }
            catch (Exception e) when (Recoverable(e)) { InvalidateCopies(); }
        }
        if (icons) await Covers();
        cancel.ThrowIfCancellationRequested();
        report.Time = DateTime.Now;
        return report;
    }
    void InvalidateCopies()
    {
        report.Warn("Home screen links changed or could not be verified. Run the scan again.");
        foreach (var row in report.Rows.Where(r => r.Kind == Kind.Duplicate))
        {
            row.Kind = Kind.Compare;
            row.Reference = "";
            row.Reason = "Scan again to confirm which copy the home screen uses.";
        }
    }
    async Task Volume(string v)
    {
        cancel.ThrowIfCancellationRequested();
        progress("Reading folders on " + v + "…");
        List<Item> list;
        try { list = await api.List(v); }
        catch (Exception e) when (Recoverable(e))
        {
            report.Warn(v + " is unavailable. " + e.Message); return;
        }
        MarkBusy(v, list);
        foreach (var d in list)
        {
            string path = v + "/" + d.Name;
            if (d.Kind == "file") { Loose(path, d); continue; }
            if (d.Kind != "dir" || Transient(d.Name)) continue;
            if (roots.Contains(d.Name) || idInName.IsMatch(d.Name) || d.Name.EndsWith("-app0", StringComparison.OrdinalIgnoreCase))
                await Discover(path, 0);
            else if (d.Name.Equals("etaHEN", StringComparison.OrdinalIgnoreCase) || d.Name.Equals("ps5upload", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var inner = await api.List(path);
                    MarkBusy(path, inner);
                    foreach (var sub in inner)
                    {
                        string child = path + "/" + sub.Name;
                        if (sub.Kind == "file") { Loose(child, sub); continue; }
                        if (sub.Kind == "dir" && (roots.Contains(sub.Name) || idInName.IsMatch(sub.Name) ||
                            sub.Name.EndsWith("-app0", StringComparison.OrdinalIgnoreCase) || sub.Name.Equals("uploads", StringComparison.OrdinalIgnoreCase)))
                            await Discover(child, 0);
                    }
                }
                catch (Exception e) when (Recoverable(e)) { report.Warn("Partial scan of " + path); }
            }
        }
    }
    void MarkBusy(string path, List<Item> list)
    {
        foreach (var x in list.Where(x => x.Name.EndsWith(".ava-part", StringComparison.OrdinalIgnoreCase)))
        {
            string target = path + "/" + x.Name[..^9];
            if (target.EndsWith('/')) continue;
            busy.Add(target);
            AddEntry(new Entry
            {
                Kind = Kind.Transfer,
                Name = Tail(target),
                Path = target,
                Id = FallbackId(target),
                Complete = false,
                Reason = "A temporary .ava-part folder indicates an active or interrupted transfer. Excluded from the estimate."
            });
        }
    }
    void Loose(string path, Item x)
    {
        if (!extensions.Contains(System.IO.Path.GetExtension(x.Name)) || busy.Contains(path)) return;
        AddEntry(new Entry
        {
            Path = path,
            Size = x.Bytes < 0 ? null : x.Bytes,
            Name = x.Name,
            Id = FallbackId(x.Name),
            Kind = Kind.Image,
            Reason = "This disk image or package alone does not confirm a second installation."
        });
    }
    async Task Discover(string path, int depth, Entry? parent = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (busy.Contains(path) || Transient(Tail(path)) || !visited.Add(path)) return;
        if (depth > 12 || ++folders > 5000)
        {
            report.Warn("Scan limit reached. Some subfolders were skipped.");
            if (parent != null) parent.Complete = false;
            return;
        }
        if (depth < 2 || folders % 30 == 0) progress($"Folders scanned   ·   {folders}   ·   {Tail(path)}");
        List<Item> list;
        try { list = await api.List(path); }
        catch (Exception e) when (Recoverable(e))
        {
            if (parent != null) parent.Complete = false;
            report.Warn(path + " · " + e.Message); return;
        }
        bool hasExec = list.Any(x => x.Name.Equals("eboot.bin", StringComparison.OrdinalIgnoreCase) && x.Kind == "file");
        bool hasSys = list.Any(x => x.Name.Equals("sce_sys", StringComparison.OrdinalIgnoreCase) && x.Kind == "dir");
        bool expected = apps.Any(a => a.Source == path);
        Entry? current = parent;
        if (hasExec && (hasSys || parent == null) || expected || hasSys && parent == null)
        {
            if (parent != null) parent.Protected = true;
            Metadata meta = new("", "", "", false);
            try { if (hasSys) meta = await api.Meta(path); }
            catch (Exception e) when (Recoverable(e)) { report.Warn("Metadata unavailable for " + path); }
            string id = titleId.IsMatch(meta.Id) ? meta.Id : "";
            string name = meta.Name != "" ? meta.Name : apps.FirstOrDefault(a => a.Id == id)?.Title ?? Tail(path);
            current = new Entry
            {
                Id = id != "" ? id : FallbackId(Tail(path)),
                Name = name,
                Version = meta.Version,
                Path = path,
                Size = 0,
                IsFolder = true,
                Eligible = id != "" && hasExec && hasSys,
                Complete = hasExec && hasSys,
                Kind = Kind.Unlinked,
                Reason = "No home screen icon points to this folder."
            };
            if (!AddEntry(current)) return;
        }
        if (current == null) MarkBusy(path, list);
        foreach (var item in list)
        {
            string child = path + "/" + item.Name;
            if (current != null)
            {
                if (Transient(item.Name)) current.Complete = false;
                if (item.Kind == "file" && (child[(current.Path.Length + 1)..].Split('/').Any(skips.Contains)
                    || Regex.IsMatch(item.Name, @"\.(srm|sav|state)$", RegexOptions.IgnoreCase)))
                    current.Protected = true;
                if (item.Kind == "file" && item.Bytes >= 0)
                {
                    current.Files.Add(child[(current.Path.Length + 1)..], item);
                    current.Size += item.Bytes;
                }
                else if (item.Kind == "dir")
                {
                    await Discover(child, depth + 1, current);
                }
                else current.Complete = false;
            }
            else if (item.Kind == "dir")
            {
                if (skips.Contains(item.Name))
                {
                    AddEntry(new Entry
                    {
                        Name = "Saved data",
                        Path = child,
                        Id = FallbackId(path),
                        Kind = Kind.Saves,
                        Protected = true,
                        Reason = "Personal data folder. Its contents are excluded from comparisons."
                    });
                }
                else await Discover(child, depth + 1);
            }
            else if (item.Kind == "file") Loose(child, item);
        }
        if (current != null && current.Path == path && (!current.Complete || !current.Files.TryGetValue("eboot.bin", out var exe) || exe.Bytes == 0))
        {
            current.Complete = false; current.Kind = Kind.Partial; current.Reason = "Some files could not be verified. This folder is excluded from the estimate.";
        }
    }

    void LinkApps()
    {
        foreach (var a in apps)
        {
            Entry? match = report.Rows.FirstOrDefault(e => e.Path != "" && e.Path == a.Source);
            if (match != null)
            {
                if (match.Id != "" && match.Id != a.Id)
                {
                    match.Protected = true; match.Kind = Kind.Partial; match.Complete = false;
                    match.Reason = "The title ID differs from the home screen entry. Excluded from the estimate.";
                    report.Warn("Conflicting title IDs for " + a.Source); continue;
                }
                match.Linked = true; match.Id = a.Id;
                if (a.Title != "") match.Name = a.Title;
                if (match.Kind != Kind.Transfer && match.Complete)
                {
                    match.Kind = Kind.Linked;
                    match.Reason = "The PS5 home screen uses this location. Keep this folder.";
                }
                continue;
            }
            var e = new Entry
            {
                Id = a.Id,
                Name = a.Title == "" ? a.Id : a.Title,
                Path = a.Source,
                Kind = a.Origin == "pkg" ? Kind.Installed : Kind.Unknown,
                Linked = true,
                Reason = a.Source == "" ? "Installed title. PS5Upload did not provide a source path or size." :
                "The registered source is unavailable or mounted from an image. Size unknown."
            };
            AddEntry(e);
        }
        foreach (var row in report.Rows.Where(r => r.Kind == Kind.Unlinked))
        {
            if (!reliable || apps.Any(a => a.Id == row.Id && a.Source == ""))
            {
                row.Kind = Kind.Unknown; row.Reason = "Folder found. The home screen link could not be verified.";
            }
        }
    }
    async Task CompareCopies(bool large)
    {
        foreach (var group in report.Rows.Where(r => r.IsFolder && r.Eligible && r.Complete).GroupBy(r => r.Id).Where(g => g.Count() > 1))
        {
            var linked = group.Where(r => r.Linked).ToList();
            foreach (var other in group.Where(r => !r.Linked))
            {
                if (!reliable || linked.Count != 1 || apps.Count(a => a.Id == group.Key) != 1)
                {
                    other.Kind = Kind.Compare; other.Reason = "Multiple folders share this title ID. No single reference copy could be verified."; continue;
                }
                Entry basis = linked[0];
                other.Reference = basis.Path;
                if (!basis.Complete || other.Protected || other.Path.StartsWith(basis.Path + "/", StringComparison.Ordinal)
                    || basis.Path.StartsWith(other.Path + "/", StringComparison.Ordinal))
                {
                    other.Kind = Kind.Compare;
                    other.Reason = "This copy contains personal data or another title. Excluded from the estimate."; continue;
                }
                if (other.Files.Count == 0 || other.Files.Any(k => !basis.Files.TryGetValue(k.Key, out var m) || m.Bytes != k.Value.Bytes))
                {
                    other.Kind = Kind.Different;
                    other.Reason = "Some files are missing from the linked copy or differ in size."; continue;
                }
                if (!large && (other.Size > 512L * 1024 * 1024 || other.Files.Count > 400))
                {
                    other.Kind = Kind.Compare;
                    other.Reason = "The title ID and file sizes match. Enable large game comparisons in Options to verify the contents."; continue;
                }
                try
                {
                    bool same = true; int n = 0;
                    foreach (var pair in other.Files.OrderByDescending(k => k.Value.Bytes))
                    {
                        cancel.ThrowIfCancellationRequested();
                        n++;
                        if (n == 1 || n % 5 == 0 || n == other.Files.Count) progress($"Comparing {other.Name}   ·   {n} of {other.Files.Count} files");
                        long bytes = pair.Value.Bytes;
                        if (bytes == 0) continue;
                        string a = await api.Hash(basis.Path + "/" + pair.Key, bytes);
                        string b = await api.Hash(other.Path + "/" + pair.Key, bytes);
                        if (a != b) { same = false; break; }
                    }
                    if (!same)
                    {
                        other.Kind = Kind.Different; other.Reason = "The title ID matches, but some files differ."; continue;
                    }
                    // The result is conditional on the files still having the same sizes and timestamps.
                    if (!await Stable(other) || !await Stable(basis))
                    {
                        other.Kind = Kind.Compare; other.Reason = "This folder changed during verification. Scan again."; continue;
                    }
                    other.Kind = Kind.Duplicate;
                    other.Reason = $"Every file in this folder matches the home screen copy ({other.Files.Count} verified).";
                }
                catch (Exception e) when (Recoverable(e))
                {
                    other.Kind = Kind.Compare; other.Reason = "Comparison interrupted. No space counted.";
                    report.Warn("Comparing " + other.Name + " · " + e.Message);
                }
            }
        }
    }
    async Task<bool> Stable(Entry folder)
    {
        int count = 0;
        var queue = new Queue<string>(); queue.Enqueue(folder.Path);
        while (queue.Count > 0)
        {
            string path = queue.Dequeue();
            var items = await api.List(path);
            foreach (var item in items)
            {
                var child = path + "/" + item.Name;
                if (item.Kind == "dir")
                {
                    if (!visited.Contains(child)) return false;
                    queue.Enqueue(child);
                }
                else if (item.Kind == "file")
                {
                    if (!folder.Files.TryGetValue(child[(folder.Path.Length + 1)..], out var prev) || prev != item) return false;
                    count++;
                }
                else return false;
            }
        }
        return count == folder.Files.Count;
    }
    async Task Covers()
    {
        progress("Loading icons from the PS5…");
        var known = new Dictionary<string, byte[]>();
        foreach (var r in report.Rows.OrderByDescending(x => x.Linked))
        {
            cancel.ThrowIfCancellationRequested();
            if (r.Id == "" || r.Kind is Kind.Saves or Kind.Transfer or Kind.Image) continue;
            if (known.TryGetValue(r.Id, out var data)) { r.Art = data; continue; }
            try
            {
                var icon = await api.Icon(r.IsFolder ? r.Path : "", r.Id);
                if (icon.Length > 0 && icon.Length <= 2 * 1024 * 1024) { r.Art = icon; known[r.Id] = icon; }
            }
            catch (Exception) when (!cancel.IsCancellationRequested) { }
        }
    }
}
