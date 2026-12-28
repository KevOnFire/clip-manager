namespace ClippyRekorder;

/// <summary>Das echte Protokoll schreibt in den Benutzerordner, das braucht hier niemand.</summary>
internal static class Log
{
    public static void Write(string text) => Console.WriteLine(text);
}
