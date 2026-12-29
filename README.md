# PS5_Duplicate_Finder

[Download for Windows x64](https://github.com/sebedard-creator/PS5_Duplicate_Finder/releases/latest) · [User guide](USER-GUIDE.txt) · [MIT license](LICENSE)

PS5_Duplicate_Finder finds duplicate games and apps on your PS5 and shows which folder the home screen uses. It runs on Windows x64 and uses [PS5Upload](https://github.com/phantomptr/ps5upload) to access your console in **read-only mode**.

![Two copies of Orbit Lab. The red row marks the duplicate. The Keep line shows the folder linked to the home screen.](preview.png)

*The titles, paths and console address in this screenshot are fictional.*

## Run your first scan

1. Install the [.NET 9 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/download/dotnet/9.0). Download and extract the Windows ZIP from the [latest release](https://github.com/sebedard-creator/PS5_Duplicate_Finder/releases/latest), or [build from source](#build-on-windows-x64).
2. Open PS5Upload on the same PC and connect your console.
3. Launch `PS5_Duplicate_Finder.exe`. If PS5Upload has exactly one saved console with a private IPv4 address, the scan starts automatically. Otherwise, open **Options**, enter the address shown in PS5Upload and select **Apply and scan**.
4. Open **Duplicates** and select a red row. The first path identifies the duplicate. The **Keep** line shows the folder your PS5 home screen uses.

The interface is in English. Press **F5** to scan again, **Esc** to stop, **Ctrl+F** to search or **Ctrl+C** to copy the selected path while the list has focus.

## Read the results

| View | What it shows |
| --- | --- |
| **Duplicates** | Copies verified against a single reference folder linked to the home screen. |
| **Home screen** | Titles registered on the console. An unknown path means the app could not confirm the location. |
| **Review** | Incomplete folders, copies that differ, folders without a confirmed link and copies awaiting comparison. Check each one before taking action. |

To qualify as a duplicate, every file in the candidate folder must exist at the same relative path and have the same size in the reference folder. For each nonempty file, the app compares BLAKE3 hashes calculated on the console by PS5Upload. The reference folder can contain additional files.

**Est. recoverable** adds up the logical sizes of verified duplicates. The actual space you can recover may vary, especially when files are shared. The estimate excludes detected save data, incomplete transfers, packages and disk images.

## Scan coverage and settings

- The scanner checks common game folders under `/data`, `/mnt/usbN` and `/mnt/extN`, along with accessible paths reported by PS5Upload. In **Options**, you can add one more folder, such as `/data/MyGames`.
- To check copies larger than 512 MiB or containing more than 400 files, enable **Include large games in comparisons**. This can slow down transfers.
- The app warns you about a partial scan if it encounters more than 5,000 folders or goes beyond 12 levels of nesting.

## Privacy

The app connects to the local PS5Upload API at `127.0.0.1` on port `19113` by default. Settings stay in memory for the current session. The app compares game files without downloading them to your PC.

**CSV** exports the visible rows, including the console address, titles and paths. Keep your exports, personal screenshots and logs out of the repository. To share a sample screenshot, use the `--preview` command below.

## Build on Windows x64

Install the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) with WPF support. Run these PowerShell commands from the repository root.

```powershell
dotnet publish .\src\PS5_Duplicate_Finder.csproj -c Release -o .\win-x64
Copy-Item -LiteralPath .\USER-GUIDE.txt, .\LICENSE -Destination .\win-x64
```

The `win-x64` folder contains `PS5_Duplicate_Finder.exe`, the user guide and the license. The PC running the app needs the .NET 9 Desktop Runtime.

## Test without a console

```powershell
dotnet run --project .\src\PS5_Duplicate_Finder.csproj -c Debug -- --test .\checks
Get-Content .\checks\checks.txt
dotnet run --project .\src\PS5_Duplicate_Finder.csproj -c Debug -- --preview .\checks
Get-Content .\checks\checks.txt
```

Each successful run writes `PASS` to `checks/checks.txt`. The second run also tests the window filters and generates `checks/preview.png` using fictional data. Both commands require a Debug build.

## License

PS5_Duplicate_Finder is available under the [MIT license](LICENSE). PS5Upload is a separate application.
