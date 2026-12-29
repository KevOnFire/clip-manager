using ClippyRekorder;

namespace ClippyRekorder.Tests;

public class PauseNoteTests
{
    [Fact]
    public void Pause_SurvivesRestartUntilResumed()
    {
        var folder = Directory.CreateTempSubdirectory("pause-");
        try
        {
            var path = Path.Combine(folder.FullName, "neu", "aufnahme-pause.txt");
            Assert.False(new PauseNote(path).IsSet);
            Assert.True(new PauseNote(path).Set(false));

            Assert.True(new PauseNote(path).Set(true));
            Assert.True(new PauseNote(path).IsSet);
            Assert.True(new PauseNote(path).Set(true));

            Assert.True(new PauseNote(path).Set(false));
            Assert.False(new PauseNote(path).IsSet);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Pause_ThatCannotBeSavedDoesNotThrow()
    {
        var folder = Directory.CreateTempSubdirectory("pause-");
        try
        {
            // Am Platz der Datei liegt ein Ordner
            Assert.False(new PauseNote(folder.FullName).Set(true));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
