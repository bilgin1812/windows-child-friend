using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Installer;

internal static class Program
{
    private const string ServiceName = "windows-child-friend TimeKeeper";
    private const string ServiceDescription = "windows-child-friend TimeKeeper - controle local du temps d ecran";
    private const string InstallDir = @"C:\Program Files\windows-child-friend";
    private const string StartMenuShortcutName = "windows-child-friend - Parent.lnk";
    private const string HklmRunValueName = "windows-child-friend UserAgent";

    private static int Main(string[] args)
    {
        Console.Title = "windows-child-friend - Installation";
        Banner();

        try
        {
            if (!IsAdmin())
            {
                Error("Cet installer doit etre lance en tant qu'administrateur.");
                Error("Le manifest UAC aurait du demander l'elevation automatiquement.");
                Pause();
                return 1;
            }

            var repoRoot = FindRepoRoot();
            Info($"Repo     : {repoRoot}");
            Info($"Install  : {InstallDir}");
            Console.WriteLine();

            if (!HasDotnetSdk())
            {
                Error("Le SDK .NET 10 n'est pas installe (commande 'dotnet' introuvable).");
                Error("Telecharge-le ici : https://dotnet.microsoft.com/download/dotnet/10.0");
                Pause();
                return 2;
            }

            Step(1, "Publish TimeKeeper.Service");
            RunDotnet($"publish \"{Path.Combine(repoRoot, "src", "TimeKeeper.Service", "TimeKeeper.Service.csproj")}\" -c Release -r win-x64 --self-contained false -o \"{Path.Combine(InstallDir, "Service")}\"");

            Step(2, "Publish UserAgent.App");
            RunDotnet($"publish \"{Path.Combine(repoRoot, "src", "UserAgent.App", "UserAgent.App.csproj")}\" -c Release -r win-x64 --self-contained false -o \"{Path.Combine(InstallDir, "UserAgent")}\"");

            Step(3, "Publish ParentConfig.App");
            RunDotnet($"publish \"{Path.Combine(repoRoot, "src", "ParentConfig.App", "ParentConfig.App.csproj")}\" -c Release -r win-x64 --self-contained false -o \"{Path.Combine(InstallDir, "ParentConfig")}\"");

            var servicePath = Path.Combine(InstallDir, "Service", "TimeKeeper.Service.exe");
            if (!File.Exists(servicePath))
            {
                Error($"Le service n'a pas ete publie : {servicePath} introuvable.");
                Pause();
                return 3;
            }

            Step(4, $"Enregistrement du Service Windows '{ServiceName}'");
            RegisterService(servicePath);

            Step(5, "Demarrage du service");
            StartService();

            Step(6, "Enregistrement HKLM Run pour UserAgent");
            RegisterUserAgentAutoStart();

            Step(7, "Raccourci dans le menu Demarrer");
            CreateStartMenuShortcut();

            Console.WriteLine();
            Success("Installation OK.");
            Console.WriteLine();
            Info("Prochaines etapes :");
            Info("  - Un raccourci 'windows-child-friend - Parent' est dans le menu Demarrer.");
            Info("  - A la premiere ouverture tu choisiras le PIN.");
            Info("  - Chaque enfant doit se deconnecter/reconnecter pour que le UserAgent demarre dans sa session.");
            Console.WriteLine();

            Info("Lancement de ParentConfig dans 3 s...");
            System.Threading.Thread.Sleep(3000);
            LaunchParentConfig();

            Pause();
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Error($"ECHEC : {ex.Message}");
            Error(ex.ToString());
            Pause();
            return 10;
        }
    }

    // --- helpers ---

    private static bool IsAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string FindRepoRoot()
    {
        // L'installer.exe est sous bin\{Config}\{TF}\ ou directement a cote du dossier src\
        var current = AppContext.BaseDirectory;
        for (var dir = new DirectoryInfo(current); dir is not null; dir = dir.Parent)
        {
            var slnx = Path.Combine(dir.FullName, "windows-child-friend.slnx");
            if (File.Exists(slnx)) return dir.FullName;
        }
        // fallback : le dossier actif
        return Directory.GetCurrentDirectory();
    }

    private static bool HasDotnetSdk()
    {
        try
        {
            var psi = new ProcessStartInfo("dotnet", "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit(5000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void RunDotnet(string args)
    {
        Exec("dotnet", args, echoCommand: false, echoOutput: true);
    }

    private static void RegisterService(string servicePath)
    {
        // Si le service existe deja, le supprimer d'abord.
        var existing = Exec("sc.exe", $"query \"{ServiceName}\"", echoOutput: false, allowFailure: true);
        if (existing.ExitCode == 0)
        {
            Info("   Service existant detecte, on l'arrete et le reenregistre.");
            Exec("sc.exe", $"stop \"{ServiceName}\"", echoOutput: false, allowFailure: true);
            System.Threading.Thread.Sleep(1500);
            Exec("sc.exe", $"delete \"{ServiceName}\"", echoOutput: false, allowFailure: true);
            System.Threading.Thread.Sleep(1000);
        }
        Exec("sc.exe", $"create \"{ServiceName}\" binPath= \"\\\"{servicePath}\\\"\" start= auto");
        Exec("sc.exe", $"description \"{ServiceName}\" \"{ServiceDescription}\"", echoOutput: false);
    }

    private static void StartService()
    {
        var r = Exec("sc.exe", $"start \"{ServiceName}\"", allowFailure: true);
        if (r.ExitCode != 0)
        {
            Warn("Le service n'a pas demarre immediatement, verifie Event Viewer ou Services.msc.");
        }
    }

    private static void RegisterUserAgentAutoStart()
    {
        var userAgentExe = Path.Combine(InstallDir, "UserAgent", "UserAgent.App.exe");
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
        if (key is null)
        {
            throw new InvalidOperationException("Impossible d ouvrir HKLM Run.");
        }
        key.SetValue(HklmRunValueName, $"\"{userAgentExe}\"");
        Info($"   HKLM Run defini : {userAgentExe}");
    }

    private static void CreateStartMenuShortcut()
    {
        var startMenu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            "Programs");
        var shortcutPath = Path.Combine(startMenu, StartMenuShortcutName);
        var parentExe = Path.Combine(InstallDir, "ParentConfig", "ParentConfig.App.exe");

        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) throw new InvalidOperationException("WScript.Shell COM non disponible.");
        dynamic? shell = Activator.CreateInstance(shellType);
        if (shell is null) throw new InvalidOperationException("Impossible d instancier WScript.Shell.");
        dynamic lnk = shell.CreateShortcut(shortcutPath);
        lnk.TargetPath = parentExe;
        lnk.WorkingDirectory = Path.GetDirectoryName(parentExe);
        lnk.IconLocation = parentExe;
        lnk.Save();
        Info($"   Raccourci : {shortcutPath}");
    }

    private static void LaunchParentConfig()
    {
        var parentExe = Path.Combine(InstallDir, "ParentConfig", "ParentConfig.App.exe");
        if (!File.Exists(parentExe))
        {
            Warn("ParentConfig.exe introuvable, saute le lancement.");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(parentExe) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn($"Echec lancement ParentConfig : {ex.Message}");
        }
    }

    private sealed record ExecResult(int ExitCode, string Output);

    private static ExecResult Exec(string file, string args, bool echoCommand = true, bool echoOutput = true, bool allowFailure = false)
    {
        if (echoCommand) Console.WriteLine($"   > {file} {args}");
        var psi = new ProcessStartInfo(file, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var output = new System.Text.StringBuilder();
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = false };
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) { if (echoOutput) Console.WriteLine($"     {e.Data}"); output.AppendLine(e.Data); } };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) { if (echoOutput) Console.WriteLine($"     {e.Data}"); output.AppendLine(e.Data); } };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();
        if (!allowFailure && p.ExitCode != 0)
        {
            throw new InvalidOperationException($"{file} exited with code {p.ExitCode}");
        }
        return new ExecResult(p.ExitCode, output.ToString());
    }

    private static void Banner()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("================================================");
        Console.WriteLine(" windows-child-friend - Installation automatique ");
        Console.WriteLine("================================================");
        Console.ResetColor();
        Console.WriteLine();
    }

    private static void Step(int n, string title)
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine();
        Console.WriteLine($"{n}. {title} ...");
        Console.ResetColor();
    }

    private static void Info(string s)   { Console.WriteLine(s); }
    private static void Warn(string s)   { Console.ForegroundColor = ConsoleColor.Yellow; Console.WriteLine(s); Console.ResetColor(); }
    private static void Error(string s)  { Console.ForegroundColor = ConsoleColor.Red;    Console.WriteLine(s); Console.ResetColor(); }
    private static void Success(string s){ Console.ForegroundColor = ConsoleColor.Green;  Console.WriteLine(s); Console.ResetColor(); }

    private static void Pause()
    {
        Console.WriteLine();
        Console.WriteLine("Appuie sur une touche pour fermer...");
        try { Console.ReadKey(true); } catch { /* console redirigee */ }
    }
}
