#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PS5_Duplicate_Finder;

static class Tests
{
    const string Root = "/data/homebrew";
    const string Primary = Root + "/A";
    const string Copy = Root + "/PPSA00007/B";
    static Item Dir(string name) => new(name, "dir", 0, 1);
    static Item File(string name, long size = 15) => new(name, "file", size, 1);
    sealed class Mock : IConsole
    {
        public bool Reliable = true, ChangeHash, ThrowHash, Mutate, MissingSource;
        public int Requests;
        int reads;
        public Dictionary<string, List<Item>> Tree = new()
        {
            ["/data"] = [Dir("homebrew")],
            [Root] = [Dir("A"), Dir("PPSA00007"), Dir("upload"), Dir("upload.ava-part")],
            [Primary] = [Dir("sce_sys"), File("eboot.bin"), File("local.log"), Dir("saves")],
            [Primary + "/sce_sys"] = [File("param.json")],
            [Primary + "/saves"] = [File("save.srm")],
            [Root + "/PPSA00007"] = [Dir("B"), Dir("saves")],
            [Copy] = [Dir("sce_sys"), File("eboot.bin")],
            [Copy + "/sce_sys"] = [File("param.json")]
        };
        public Task<(List<Installed>, bool)> Apps() => Task.FromResult((new List<Installed> { new("FAKE00001", "Sample title", MissingSource ? "" : Primary, "registered", false) }, Reliable));
        public Task<List<string>> Volumes() => Task.FromResult(new List<string> { "/data" });
        public Task<List<Item>> List(string path)
        {
            if (Mutate && path == Copy && reads++ > 0) Tree[path].Add(File("new-file"));
            if (!Tree.ContainsKey(path)) throw new IOException("Folder missing");
            return Task.FromResult(Tree[path]);
        }
        public Task<Metadata> Meta(string path) => Task.FromResult(new Metadata("FAKE00001", "Sample title", "1.0", false));
        public Task<string> Hash(string path, long size)
        {
            Requests++;
            if (ThrowHash) throw new IOException("Read error");
            return Task.FromResult(ChangeHash && path.StartsWith(Copy) ? "different" : "same");
        }
        public Task<byte[]> Icon(string path, string id) => Task.FromResult(Array.Empty<byte>());
        public void Dispose() { }
    }
    static void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); }
    const string DemoAddress = "192.0.2.10";
    static async Task<Result> Scan(Mock mock, bool all = false) => await new Scanner(mock, CancellationToken.None, _ => { }).Run(DemoAddress, "", all, false);
    public static async Task Run()
    {
        static string Detect(string input) => PS5Upload.SingleHost(JsonSerializer.Deserialize<JsonElement>(input));
        // Fictional private addresses for the parser only. These tests never open a connection.
        Check(Detect("""{"consoles":[{"host":"192.168.1.5"}]}""") == "192.168.1.5", "Find one console");
        Check(Detect("""{"consoles":[{"host":"192.168.1.5"},{"host":"192.168.1.6"}]}""") == "", "Prompt for multiple consoles");
        Check(Detect("""{"consoles":[]}""") == "" && Detect("""{"consoles":[{"host":"example.invalid"}]}""") == "", "Prompt for missing or invalid IP");
        Check(Entry.Bytes(1572864) == "1.5 MiB", "English units");
        var data = await Scan(new Mock());
        Check(data.Rows.Count == 4 && data.Potential == 30 && data.Rows.Count(r => r.Linked) == 1, "subset");
        Check(data.Rows.Single(r => r.Kind == Kind.Duplicate).Path == Copy, "duplicate path");
        Check(data.Rows.Any(r => r.Kind == Kind.Transfer) && data.Rows.Any(r => r.Kind == Kind.Saves), "excluded");
        Check((await Scan(new Mock { ChangeHash = true })).Potential == 0, "same size and different contents");
        Check((await Scan(new Mock { Reliable = false })).Potential == 0, "partial app list");
        Check((await Scan(new Mock { ThrowHash = true })).Potential == 0, "comparison failed");
        Check((await Scan(new Mock { Mutate = true })).Potential == 0, "changed mid-scan");
        Check((await Scan(new Mock { MissingSource = true })).Potential == 0, "missing reference");
        var m = new Mock();
        m.Tree[Copy].Add(Dir("saves")); m.Tree[Copy + "/saves"] = [File("save.srm")];
        Check((await Scan(m)).Potential == 0 && m.Requests == 0, "protect saves");
        m = new Mock(); m.Tree[Copy].Add(new Item("alias", "link", 0, 1));
        Check((await Scan(m)).Potential == 0, "skip symlinks");
        m = new Mock(); m.Tree[Copy].Add(File("big", 600000000)); m.Tree[Primary].Add(File("big", 600000000));
        Check((await Scan(m)).Potential == 0 && m.Requests == 0, "skip large files by default");
        Check((await Scan(m, true)).Potential == 600000030, "large files on request");
        Check(MainWindow.CsvField("=test") == "\"'=test\"" && MainWindow.CsvField("ab\"c") == "\"ab\"\"c\"", "CSV");
        Check(!Scanner.SafePath("/data/../user") && !Scanner.SafePath("/data") && Scanner.SafePath("/data/jeux"), "folder");
        Check(PS5Upload.ValidIp("192.168.1.5") && !PS5Upload.ValidIp("") && !PS5Upload.ValidIp(DemoAddress) && !PS5Upload.ValidIp("localhost"), "address");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try { await new Scanner(new Mock(), cts.Token, _ => { }).Run(DemoAddress); throw new Exception("cancel"); }
        catch (OperationCanceledException) { }
    }
}
#endif
