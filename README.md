# LoginLineup

LoginLineup is a Windows startup manager that lets you group startup apps into lists, choose when they run, and control their launch order. You can keep an everyday list that runs at sign-in and choose other lists for work, gaming, or whatever you’re doing that day.

## Build and run

You’ll need Windows and the .NET 11 SDK. LoginLineup is a Windows Forms project targeting `net11.0-windows`.

From the repository root, run these commands in PowerShell.

```powershell
dotnet build .\LoginLineup.slnx
dotnet run --project .\LoginLineup.csproj
```

You can also open `LoginLineup.slnx` in Visual Studio and run the `LoginLineup` project.

## Build the installer

With the [Inno Setup compiler](https://jrsoftware.org/inno-setup/downloads) available, run this from the repository root.

```powershell
dotnet msbuild .\Setup\LoginLineup.Setup.proj
```

The setup project looks for `ISCC.exe` in the standard per-user and machine-wide install folders, then on `PATH`. For a custom location, pass its full path with `-p:InnoSetupCompiler="C:\path\to\ISCC.exe"`.

The build creates `Setup\bin\Release\LoginLineup-Setup-<version>.exe`. Run it to install LoginLineup for the current Windows user. It adds a Start menu shortcut and offers an optional desktop shortcut. Select **Run LoginLineup now** on the final page to open the app when you click **Finish**. The Windows x64 package includes the .NET runtime.

Set the base version in `version.json`. Nerdbank.GitVersioning versions the build from that file and the Git history. The main window title and installer filename show the three-part version.

The **Build Windows installer** workflow runs on pushes to `main`. You can also run it manually from the repository’s **Actions** tab. Every successful build uploads the versioned `.exe` to the run’s **Artifacts** section. Builds from `main` also attach the same `.exe` to a GitHub Release. For example, `LoginLineup-Setup-1.2.3.exe` appears under release `1.2.3`, tagged `v1.2.3`.

Before uninstalling, remove apps from your LoginLineup lists if you want Windows to restore their previous startup settings.

## Organise your startup apps

1. Click **New List**, give it a name, and drag apps from the **Enabled** or **Disabled** Windows startup list on the left into the card on the right.
2. Drag apps within a card to reorder them. Use **List up** and **List down** to change the priority of the cards.
3. Turn on **Run at sign-in** for lists you always want to run. Other lists appear as choices in the sign-in window. To set a fallback, enable **Auto-start in** and choose a delay. Choosing any list cancels the countdowns. If you leave the window untouched, the first countdown to expire runs its list.

When you put an app in a list, LoginLineup remembers its Windows startup setting and disables Windows’ own launch if it was enabled. Removing the app from its last list restores the remembered setting. Use **Run All** on a card to launch its apps from the main window.

LoginLineup manages Startup folders, registry Run entries, and packaged app startup tasks. If a packaged app’s startup name looks unfamiliar, hover over **User App** to see its package identity. Windows can also reopen apps through **Settings > Accounts > Sign-in options > Automatically save my restartable apps and restart them when I sign back in**. Use [Microsoft Sysinternals Autoruns](https://learn.microsoft.com/sysinternals/downloads/autoruns) to inspect other launch sources such as scheduled tasks and services.

## Wait for Calm

Enable **Wait for Calm** on a list to pace launches both at sign-in and when you click **Run All**. The default live test samples CPU activity every 250 ms and checks a rolling one-second average. It also checks that enough RAM is available.

| Setting in **Options** | Default | What it controls |
| --- | --- | --- |
| CPU usage threshold | 20% | How low CPU usage must be for the live test to pass |
| Calm duration | 1,000 ms | How long the CPU and RAM conditions must hold |
| Minimum available RAM | 512 MB | How much physical RAM must be available |
| Maximum wait per app | 30 seconds | How long LoginLineup waits for calm before launching the next app anyway |

After collecting benchmark results, choose **Use benchmark results** under **Wait for Calm method** to pace launches using each app’s measured time to calm. The sign-in window shows the planned wait. Apps without a usable result use the live test.

## Benchmark

1. Click **Benchmark** in the main window. LoginLineup schedules a benchmark for your next Windows sign-in. Choose **Yes** to restart now or **No** to leave it scheduled.
2. At sign-in, LoginLineup benchmarks eligible apps from your lists one at a time, in saved priority order. It skips apps that are already running or still set to launch through Windows Startup.
3. When the benchmark finishes, LoginLineup restores normal sign-in behaviour and opens the main window. Check the **Benchmark** column for results and hover over a result for details.

The benchmark measures how long the machine takes to return to calm after each launch, then watches for another two seconds to catch a rebound. Results include private RAM at calm, peak sampled RAM, CPU time, and thread count when the app’s process can be identified. If calm isn’t reached before the timeout, the result is marked **Timed out**.

## Licence

LoginLineup is source-available under your choice of two licences.

- [PolyForm Noncommercial 1.0.0](LICENSE-PolyForm-Noncommercial-1.0.0.txt) allows noncommercial use, modification, and sharing. You can share free forks for noncommercial purposes. Include the applicable licence terms with the copies you share.
- [PolyForm Internal Use 1.0.0](LICENSE-PolyForm-Internal-Use-1.0.0.txt) allows businesses to run and modify LoginLineup for their own internal operations.

Selling LoginLineup or a modified version, or bundling its code in a paid product, requires prior permission from the LoginLineup copyright holder.
