using System.Runtime.InteropServices;
using ClipManager.Core.Toast;
using static ClippyMini.Win32;

namespace ClippyMini;

/// <summary>
/// Der Ton nach einem gespeicherten Clip. Bei der Aufnahme mit OBS spielt ihn weiter das OBS-Skript.
/// Abgespielt wird er von einem zweiten, kurzen Aufruf dieses Programms (<c>--ton</c>): Wer einmal einen Ton gemacht hat, steht im
/// Lautstärkemixer von Windows, bis er zugeht, und das Tray-Programm läuft immer.
/// </summary>
internal static unsafe class ClipSound
{
    private const uint NoDefault = 2, Memory = 4, FileName = 0x20000;

    private static IntPtr _player;

    public static void Start(ToastConfig config)
    {
        Stop();
        if (!HasSound(config) || Environment.ProcessPath is not { } exe)
        {
            return;
        }

        // 0x80: ohne den Warte-Mauszeiger, den Windows sonst beim Start eines Programms zeigt
        var info = new StartupInfo { Size = (uint)sizeof(StartupInfo), Flags = 0x80 };
        ProcessInfo process;
        fixed (char* line = $"\"{exe}\" --ton\0".ToCharArray())
        {
            if (CreateProcessW(exe, line, IntPtr.Zero, IntPtr.Zero, 0, 0, IntPtr.Zero, null, &info, &process) == 0)
            {
                Log.Write($"Clip-Ton startet nicht: {Marshal.GetLastPInvokeError()}");
                return;
            }
        }

        CloseHandle(process.Thread);
        _player = process.Process;
    }

    /// <summary>Einen noch laufenden Ton abbrechen (nächster Clip, Beenden).</summary>
    public static void Stop()
    {
        if (_player != IntPtr.Zero)
        {
            TerminateProcess(_player, 0);
            CloseHandle(_player);
            _player = IntPtr.Zero;
        }
    }

    /// <summary>Der kurze Aufruf: spielt den Ton zu Ende, danach ist das Programm fertig.</summary>
    public static int Play(ToastConfig config)
    {
        if (!HasSound(config))
        {
            return 0;
        }

        try
        {
            if (config.ClipSoundVolume < 100 && new FileInfo(config.ClipSound).Length < 32 * 1024 * 1024
                && ToastSound.Scale(File.ReadAllBytes(config.ClipSound), config.ClipSoundVolume / 100) is { } quiet)
            {
                fixed (byte* data = quiet)
                {
                    PlaySoundW((char*)data, IntPtr.Zero, Memory | NoDefault);
                }

                return 0;
            }

            fixed (char* file = config.ClipSound)
            {
                PlaySoundW(file, IntPtr.Zero, FileName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("Clip-Ton: " + ex.Message);
        }

        return 0;
    }

    private static bool HasSound(ToastConfig config) => config.ClipSound.Length > 0 && config.ClipSoundVolume > 0 && File.Exists(config.ClipSound);

    /// <summary>Kurzer Windows-Fehlerton: Im Spiel sieht man sonst nicht, dass es keinen Clip gibt.</summary>
    public static void Failed() => MessageBeep(0x10);
}
