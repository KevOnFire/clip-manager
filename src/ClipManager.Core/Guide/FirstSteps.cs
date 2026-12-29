using ClipManager.Core.Settings;

namespace ClipManager.Core.Guide;

/// <summary>Was man in Clippy schon einmal gemacht hat (Liste „Erste Schritte“ in der Anleitung).</summary>
public sealed record FirstSteps(bool SetUp, bool HasClip, bool TourSeen, bool HasCut, bool HasExported)
{
    public const int Count = 5;

    public static FirstSteps Of(AppSettings settings, bool hasClip, bool hasCut) =>
        new(settings.WelcomePending != true && settings.ClipFolders.Count > 0, hasClip, settings.TourSeen, hasCut, settings.LastExportTarget is not null);

    public int Done => new[] { SetUp, HasClip, TourSeen, HasCut, HasExported }.Count(x => x);
}
