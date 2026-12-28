using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClippyRekorder;

/// <summary>
/// Prüft, ob eine Dateiliste wirklich aus Clippys Build bei GitHub stammt. GitHub bescheinigt dort jede Liste („attestation“): Eine
/// öffentliche Stelle (Sigstore) stellt dem Build für ein paar Minuten ein Zertifikat aus, in dem steht, welcher Ablauf in welchem
/// Repository es war. Einen geheimen Schlüssel, der gestohlen werden könnte, gibt es dadurch nicht. Zum Prüfen reicht der öffentliche
/// Schlüssel dieser Stelle hier im Programm, ins Internet geht dafür nichts.
/// Wechselt Sigstore ihn irgendwann, passt es nicht mehr. Dann muss man wieder einmal bei Windows bestätigen, mehr passiert nicht.
/// </summary>
internal static partial class Origin
{
    /// <summary>sigstore-intermediate (O=sigstore.dev), gültig bis 5.10.2031, aus sigstore/root-signing, targets/trusted_root.json.</summary>
    public const string Authority = "MHYwEAYHKoZIzj0CAQYFK4EEACIDYgAE8RVS/ysH+NOvuDZyPIZtilgUF9NlarYpAd9HP1vBBH1U5CV77LSS7s0ZiH4nE7Hv7ptS6LvvR/STk798LVgMzLlJ4HeIfF3tHSaexLcYpSASr1kS0N/RgBJz/9jWCiXn";

    /// <summary>Nummern statt Namen: Ein Name bei GitHub kann nach dem Umbenennen jemand anderem gehören.</summary>
    private const string Repository = "1469228470", Owner = "213200847";

    private const string Issuer = "https://token.actions.githubusercontent.com";

    // Felder im Zertifikat, siehe github.com/sigstore/fulcio, docs/oid-info.md
    private const string Fields = "1.3.6.1.4.1.57264.1.";
    private const string IssuerField = Fields + "8", RunnerField = Fields + "11", RepositoryField = Fields + "15", OwnerField = Fields + "17";

    /// <summary>Nur der Ablauf, der auch die Versionen baut, und nur für main oder einen PR. PRs aus Forks bekommen von GitHub kein Zertifikat.</summary>
    [GeneratedRegex(@"\Ahttps://github\.com/[^/]+/[^/]+/\.github/workflows/build\.yml@refs/(heads/main|pull/[0-9]+/merge)\z")]
    private static partial Regex Workflow();

    /// <returns>Was nicht stimmt, null = die Liste ist echt.</returns>
    public static string? Problem(byte[] list, string bundle, string authority = Authority)
    {
        try
        {
            return Find(list, bundle, authority);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or AsnContentException
            or InvalidOperationException or ArgumentException or NullReferenceException or KeyNotFoundException)
        {
            return $"Bescheinigung nicht lesbar ({ex.GetType().Name})";
        }
    }

    private static string? Find(byte[] list, string bundle, string authority)
    {
        var root = JsonNode.Parse(bundle)!;
        var material = root["verificationMaterial"]!;
        var raw = material["certificate"]?["rawBytes"] ?? material["x509CertificateChain"]!["certificates"]![0]!["rawBytes"];
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((string)raw!));

        // 1) Das Zertifikat kommt von Sigstore
        using var issuer = ECDsa.Create();
        issuer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(authority), out _);
        if (!IsSignedBy(certificate, issuer))
        {
            return "Zertifikat ist nicht von Sigstore";
        }

        // 2) Ausgestellt für genau unseren Build
        if (Text(certificate, IssuerField) != Issuer || Text(certificate, RepositoryField) != Repository || Text(certificate, OwnerField) != Owner
            || Text(certificate, RunnerField) != "github-hosted")
        {
            return "Zertifikat gehört nicht zu Clippys Repository";
        }

        if (Address(certificate) is not { } address || !Workflow().IsMatch(address))
        {
            return "Zertifikat gehört zu einem anderen Ablauf";
        }

        // 3) Mit diesem Zertifikat ist die Aussage unterschrieben. Unterschrieben wird immer auch die Art und die Länge (DSSE)
        var envelope = root["dsseEnvelope"]!;
        var kind = (string)envelope["payloadType"]!;
        var statement = Convert.FromBase64String((string)envelope["payload"]!);
        byte[] signed = [.. Encoding.UTF8.GetBytes($"DSSEv1 {Encoding.UTF8.GetByteCount(kind)} {kind} {statement.Length} "), .. statement];
        using var key = certificate.GetECDsaPublicKey();
        if (kind != "application/vnd.in-toto+json" || key is null
            || !key.VerifyData(signed, Convert.FromBase64String((string)envelope["signatures"]![0]!["sig"]!), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
        {
            return "Unterschrift stimmt nicht";
        }

        // 4) Und die Aussage meint genau diese Liste
        var hash = Convert.ToHexStringLower(SHA256.HashData(list));
        return JsonNode.Parse(statement)!["subject"]!.AsArray().Any(s => (string?)s?["digest"]?["sha256"] == hash) ? null : "Bescheinigung ist für eine andere Liste";
    }

    /// <summary>
    /// Von Hand statt mit der Zertifikatsprüfung von Windows: Die sähe auch in den Speicher des Benutzers, in den jedes normale Programm
    /// etwas hineinschreiben kann. Und das Zertifikat ist nach zehn Minuten abgelaufen, das gehört hier so.
    /// </summary>
    private static bool IsSignedBy(X509Certificate2 certificate, ECDsa issuer)
    {
        var parts = new AsnReader(certificate.RawData, AsnEncodingRules.DER).ReadSequence();
        var content = parts.ReadEncodedValue();
        var algorithm = parts.ReadSequence().ReadObjectIdentifier();
        var signature = parts.ReadBitString(out _);
        return algorithm == "1.2.840.10045.4.3.3" // ecdsa-with-SHA384
            && issuer.VerifyData(content.Span, signature, HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence);
    }

    private static string? Text(X509Certificate2 certificate, string field) =>
        certificate.Extensions.FirstOrDefault(e => e.Oid?.Value == field) is { } found
            ? new AsnReader(found.RawData, AsnEncodingRules.DER).ReadCharacterString(UniversalTagNumber.UTF8String) : null;

    /// <summary>Alternativer Name im Zertifikat: die Adresse des Ablaufs. Es gibt genau einen.</summary>
    private static string? Address(X509Certificate2 certificate)
    {
        if (certificate.Extensions.FirstOrDefault(e => e.Oid?.Value == "2.5.29.17") is not { } found)
        {
            return null;
        }

        var names = new AsnReader(found.RawData, AsnEncodingRules.DER).ReadSequence();
        var address = names.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 6));
        return names.HasData ? null : address;
    }
}
