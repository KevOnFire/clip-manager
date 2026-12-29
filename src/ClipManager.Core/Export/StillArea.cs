using ClipManager.Core.Editing;

namespace ClipManager.Core.Export;

/// <summary>Bereich fürs Standbild (Kev, 29.12.2026): vom Ziehen mit der Maus über dem Video zu Pixeln im Originalbild.</summary>
public static class StillArea
{
    /// <summary>Kürzer gezogen zählt es als Klick und nicht als Bereich (Punkte auf dem Bildschirm).</summary>
    public const double MinDrag = 4;

    /// <summary>
    /// Bereich zwischen zwei Punkten auf dem angezeigten Bild (Größe <paramref name="shownWidth"/> × <paramref name="shownHeight"/>),
    /// umgerechnet auf ein Video mit <paramref name="width"/> × <paramref name="height"/> Pixeln. Punkte neben dem Bild zählen
    /// als Bildrand. null = zu klein oder ganz daneben.
    /// </summary>
    public static PixelRect? FromDrag(double x1, double y1, double x2, double y2, double shownWidth, double shownHeight, int width, int height)
    {
        if (!(shownWidth > 0) || !(shownHeight > 0) || width <= 0 || height <= 0)
        {
            return null;
        }

        x1 = Math.Clamp(x1, 0, shownWidth);
        x2 = Math.Clamp(x2, 0, shownWidth);
        y1 = Math.Clamp(y1, 0, shownHeight);
        y2 = Math.Clamp(y2, 0, shownHeight);
        if (Math.Abs(x2 - x1) < MinDrag || Math.Abs(y2 - y1) < MinDrag)
        {
            return null;
        }

        var left = (int)Math.Round(Math.Min(x1, x2) / shownWidth * width);
        var right = (int)Math.Round(Math.Max(x1, x2) / shownWidth * width);
        var top = (int)Math.Round(Math.Min(y1, y2) / shownHeight * height);
        var bottom = (int)Math.Round(Math.Max(y1, y2) / shownHeight * height);
        return right > left && bottom > top ? new PixelRect(left, top, right - left, bottom - top) : null;
    }
}
