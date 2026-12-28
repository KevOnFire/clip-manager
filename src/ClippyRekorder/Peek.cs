using ClippyRekorder.Native;

namespace ClippyRekorder;

/// <summary>
/// Schaut nach, ob eine Quelle gerade nur Schwarz liefert: zeichnet sie winzig klein und sieht sich die Punkte an. Gelesen wird immer erst
/// beim nächsten Mal, bis dahin ist die Grafikkarte längst fertig und die Aufnahme muss nicht auf sie warten.
/// </summary>
internal sealed unsafe class Peek : IDisposable
{
    private const int Width = 160, Height = 90;

    /// <summary>Etwas Luft: Schwarz ist nach dem Umrechnen nicht immer genau 0.</summary>
    private const int Dark = 3;

    /// <summary>So viele helle Punkte zählen noch als schwarz: Den Mauszeiger zeichnet OBS auch über ein schwarzes Bild.</summary>
    private const int Cursor = 40;

    private nint _render, _copy, _source;

    /// <summary>null = noch kein Bild zum Vergleichen da.</summary>
    public bool? IsBlack(nint source)
    {
        bool? black = null;
        Obs.obs_enter_graphics();
        try
        {
            if (_copy != 0 && _source == source)
            {
                black = Read();
            }

            _source = 0;
            var (width, height) = (Obs.obs_source_get_width(source), Obs.obs_source_get_height(source));
            if (width == 0 || height == 0)
            {
                return true; // Gar kein Bild
            }

            if (_render == 0)
            {
                _render = Obs.gs_texrender_create(Obs.FormatBgra, 0);
                _copy = Obs.gs_stagesurface_create(Width, Height, Obs.FormatBgra);
            }

            Obs.gs_texrender_reset(_render);
            if (_render == 0 || _copy == 0 || !Obs.gs_texrender_begin(_render, Width, Height))
            {
                return black;
            }

            var empty = stackalloc float[4];
            Obs.gs_clear(1, empty, 0, 0);
            Obs.gs_ortho(0, width, 0, height, -100, 100);
            Obs.gs_blend_state_push();
            Obs.gs_blend_function(1, 0);
            Obs.obs_source_video_render(source);
            Obs.gs_blend_state_pop();
            Obs.gs_texrender_end(_render);
            Obs.gs_stage_texture(_copy, Obs.gs_texrender_get_texture(_render));
            _source = source;
            return black;
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
    }

    private bool? Read()
    {
        if (!Obs.gs_stagesurface_map(_copy, out var data, out var line))
        {
            return null;
        }

        var bright = 0;
        for (var y = 0; y < Height && bright <= Cursor; y++)
        {
            var row = new ReadOnlySpan<byte>(data + y * line, Width * 4);
            for (var x = 0; x < row.Length; x += 4)
            {
                if (row[x] > Dark || row[x + 1] > Dark || row[x + 2] > Dark)
                {
                    bright++;
                }
            }
        }

        Obs.gs_stagesurface_unmap(_copy);
        return bright <= Cursor;
    }

    /// <summary>Beim nächsten Mal nicht mit einem alten Bild vergleichen.</summary>
    public void Forget() => _source = 0;

    public void Dispose()
    {
        if (_render == 0 && _copy == 0)
        {
            return;
        }

        Obs.obs_enter_graphics();
        Obs.gs_texrender_destroy(_render);
        Obs.gs_stagesurface_destroy(_copy);
        Obs.obs_leave_graphics();
        (_render, _copy, _source) = (0, 0, 0);
    }
}
