using System.Security;

namespace ClipManager.Core.Obs;

/// <summary>
/// Windows-Aufgabe „Clippy\OBS Studio“: startet OBS mit Admin-Rechten, ohne dass Windows jedes Mal fragt.
/// Anlegen braucht einmal Admin-Rechte (eine Nachfrage), danach startet sie beim Anmelden (wenn Autostart an)
/// oder per „schtasks /Run“ aus Clippy.
/// </summary>
public static class ObsTask
{
    public const string Name = @"Clippy\OBS Studio";

    /// <summary>XML für schtasks /Create /XML. userId z.B. „PC\Kev“ oder die Kennung (SID).</summary>
    public static string Xml(string exe, string arguments, string workingDirectory, string userId, bool atLogon,
        string? description = null, int priority = 7)
    {
        description ??= Tr("Startet OBS Studio mit Admin-Rechten (eingerichtet von Clippy).", "Starts OBS Studio with admin rights (set up by Clippy).");
        static string E(string s) => SecurityElement.Escape(s) ?? "";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>{E(description)}</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>{(atLogon ? "true" : "false")}</Enabled>
                  <UserId>{E(userId)}</UserId>
                  <Delay>PT10S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{E(userId)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>{priority}</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{E(exe)}</Command>
                  <Arguments>{E(arguments)}</Arguments>
                  <WorkingDirectory>{E(workingDirectory)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }
}
