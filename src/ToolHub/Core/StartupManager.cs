using System.Diagnostics;
using System.Security;

namespace ToolHub.Core;

/// <summary>
/// Démarrage avec Windows via une tâche planifiée « au plus haut niveau de privilèges » :
/// ToolHub démarre en administrateur sans fenêtre UAC à chaque ouverture de session.
/// </summary>
public static class StartupManager
{
    private const string TaskName = "ToolHub";

    public static bool IsEnabled()
    {
        var (code, _) = Run("schtasks", $"/Query /TN \"{TaskName}\"");
        return code == 0;
    }

    public static bool Enable()
    {
        var user = SecurityElement.Escape($"{Environment.UserDomainName}\\{Environment.UserName}");
        var exe = SecurityElement.Escape(AppPaths.ExePath);
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Démarre ToolHub à l'ouverture de session.</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId><Delay>PT5S</Delay></LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>{exe}</Command><Arguments>--minimized</Arguments></Exec>
              </Actions>
            </Task>
            """;
        var file = Path.Combine(AppPaths.TempDir, "toolhub-task.xml");
        File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
        var (code, output) = Run("schtasks", $"/Create /F /TN \"{TaskName}\" /XML \"{file}\"");
        try { File.Delete(file); } catch { }
        if (code != 0) Log.Error("Création de la tâche de démarrage : " + output);
        return code == 0;
    }

    public static bool Disable()
    {
        var (code, _) = Run("schtasks", $"/Delete /F /TN \"{TaskName}\"");
        return code == 0;
    }

    public static (int code, string output) Run(string file, string args, int timeoutMs = 30000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, "délai dépassé"); }
            return (p.ExitCode, outTask.Result + errTask.Result);
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
