using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ClipManager.Views;

/// <summary>
/// Kleine Animationen (Einblenden mit leichtem Hochgleiten), damit sich das Programm flüssiger anfühlt.
/// Hat jemand in Windows die Animationen ausgeschaltet, passiert nichts.
/// </summary>
public static class Motion
{
    /// <summary>Zwischenbilder, die <see cref="FadeIn"/> selbst gesetzt hat (nur die werden wieder entfernt).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, CacheMode> OwnCaches = new();

    private static readonly IEasingFunction EaseOut = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });

    /// <summary>Animationen nur, wenn Windows sie erlaubt („Animationseffekte“ in den Einstellungen).</summary>
    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    /// <summary>Element einblenden und dabei um <paramref name="fromY"/> Pixel nach oben gleiten lassen.</summary>
    /// <param name="cache">
    /// Für große Bereiche (ganze Seite): währenddessen als fertiges Bild zeichnen, dann kostet das Einblenden
    /// fast nichts, auch mit vielen Kacheln und Leucht-Effekten.
    /// </param>
    public static void FadeIn(UIElement element, double fromY = 10, int durationMs = 240, int delayMs = 0, double fromX = 0, bool cache = false)
    {
        if (!Enabled)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            return;
        }

        var begin = TimeSpan.FromMilliseconds(delayMs);
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var fade = new DoubleAnimation(0, 1, duration) { BeginTime = begin, EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop };
        var cached = false;
        if (cache)
        {
            if (element.CacheMode == null)
            {
                var dpi = VisualTreeHelper.GetDpi(element);
                var bitmapCache = new BitmapCache(Math.Max(dpi.DpiScaleX, dpi.DpiScaleY)) { SnapsToDevicePixels = true };
                element.CacheMode = bitmapCache;
                OwnCaches.AddOrUpdate(element, bitmapCache);
                cached = true;
            }
            else
            {
                // Noch vom letzten Einblenden: dieses Mal räumt es weg
                cached = OwnCaches.TryGetValue(element, out var own) && ReferenceEquals(own, element.CacheMode);
            }
        }

        fade.Completed += (_, _) =>
        {
            element.Opacity = 1;
            if (cached && OwnCaches.TryGetValue(element, out var own) && ReferenceEquals(own, element.CacheMode))
            {
                element.CacheMode = null;
                OwnCaches.Remove(element);
            }
        };
        element.Opacity = 0;
        element.BeginAnimation(UIElement.OpacityProperty, fade);

        if (fromY == 0 && fromX == 0)
        {
            return;
        }

        // Eigene Verschiebung, damit andere Transformationen (z.B. Hover-Vergrößerung) unberührt bleiben.
        var move = new TranslateTransform(fromX, fromY);
        element.RenderTransform = move;
        var slideY = new DoubleAnimation(fromY, 0, duration) { BeginTime = begin, EasingFunction = EaseOut };
        var slideX = new DoubleAnimation(fromX, 0, duration) { BeginTime = begin, EasingFunction = EaseOut };
        move.BeginAnimation(TranslateTransform.YProperty, slideY);
        move.BeginAnimation(TranslateTransform.XProperty, slideX);
    }

    /// <summary>Weich ausblenden, danach einklappen.</summary>
    public static void FadeOut(UIElement element, int durationMs = 160, Action? done = null)
    {
        if (!Enabled || element.Visibility != Visibility.Visible)
        {
            element.Visibility = Visibility.Collapsed;
            done?.Invoke();
            return;
        }

        var fade = new DoubleAnimation(element.Opacity, 0, TimeSpan.FromMilliseconds(durationMs)) { FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            element.Opacity = 1;
            element.Visibility = Visibility.Collapsed;
            done?.Invoke();
        };
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
