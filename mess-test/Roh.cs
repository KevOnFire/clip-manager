using System.Diagnostics; using System.IO; using System.IO.Pipes;
public static class RohTest
{
    public static async Task Run(string ff, string file)
    {
        foreach (var fmt in new[] { "bgr0", "nv12" })
        foreach (var weg in new[] { "null", "stdout", "pipe" })
        {
            var (w, h) = (1920, 1080); var size = fmt == "bgr0" ? w * h * 4 : w * h * 3 / 2;
            var name = "mess-" + Guid.NewGuid().ToString("N");
            using var np = weg == "pipe" ? new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 16 << 20, 0) : null;
            var i = new ProcessStartInfo(ff) { UseShellExecute = false, RedirectStandardOutput = weg == "stdout" };
            foreach (var a in new[] { "-v", "error", "-y", "-ss", "10", "-i", file, "-an", "-frames:v", "400", "-vf", $"settb=AVTB,setpts=PTS+0.001/TB,fps=60,scale={w}:{h}:flags=bilinear,setsar=1,format={fmt}" }) i.ArgumentList.Add(a);
            foreach (var a in weg == "null" ? new[] { "-f", "null", "-" } : new[] { "-f", "rawvideo", weg == "stdout" ? "pipe:1" : @"\\.\pipe\" + name }) i.ArgumentList.Add(a);
            var sw = Stopwatch.StartNew(); using var p = Process.Start(i)!; double first = 0; var n = 0;
            if (weg != "null")
            {
                if (np != null) await np.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(10));
                var s = np ?? p.StandardOutput.BaseStream; var b = new byte[size];
                try { while (true) { await s.ReadExactlyAsync(b); if (n++ == 0) first = sw.Elapsed.TotalSeconds; } } catch (EndOfStreamException) { }
            }
            else { p.WaitForExit(); n = 400; }
            Console.WriteLine($"ERG roh {fmt} {weg}: {n} Bilder, erstes {first:F2}, {n / (sw.Elapsed.TotalSeconds - first):F0}/s");
        }
    }
}
