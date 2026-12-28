using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using ClippyRekorder;

namespace ClippyRekorder.Tests;

public sealed class RenewalTests : IDisposable
{
    private const string MainWorkflow = "https://github.com/KevOnFire/clip-manager/.github/workflows/build.yml@refs/heads/main";

    private readonly string _folder = Directory.CreateTempSubdirectory("clippy-erneuern").FullName;
    private readonly ECDsa _authority = ECDsa.Create(ECCurve.NamedCurves.nistP384);

    private string Source => Path.Combine(_folder, "clippy");
    private string Copy => Path.Combine(_folder, "kopie");
    private string Pointer => Path.Combine(_folder, "quelle.txt");
    private string Key => Convert.ToBase64String(_authority.ExportSubjectPublicKeyInfo());

    public void Dispose()
    {
        _authority.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private sealed class Signer(ECDsa key) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hash) => CreateForECDsa(key).GetSignatureAlgorithmIdentifier(hash);
        public override byte[] SignData(byte[] data, HashAlgorithmName hash) => key.SignData(data, hash, DSASignatureFormat.Rfc3279DerSequence);
        protected override PublicKey BuildPublicKey() => new(key);
    }

    private static byte[] Utf8(string text)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        writer.WriteCharacterString(UniversalTagNumber.UTF8String, text);
        return writer.Encode();
    }

    /// <summary>So sieht aus, was GitHub ausstellt, nur mit eigener Stelle.</summary>
    private string Proof(byte[] list, string workflow = MainWorkflow, string repository = "1469228470", string owner = "213200847",
        string runner = "github-hosted", string issuer = "https://token.actions.githubusercontent.com", ECDsa? authority = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName(""), key, HashAlgorithmName.SHA384);
        var names = new SubjectAlternativeNameBuilder();
        names.AddUri(new Uri(workflow));
        request.CertificateExtensions.Add(names.Build(critical: true));
        foreach (var (number, text) in new[] { (8, issuer), (11, runner), (15, repository), (17, owner) })
        {
            request.CertificateExtensions.Add(new X509Extension($"1.3.6.1.4.1.57264.1.{number}", Utf8(text), false));
        }

        var now = DateTimeOffset.UtcNow.AddDays(-30);
        using var certificate = request.Create(new X500DistinguishedName("CN=sigstore-intermediate"), new Signer(authority ?? _authority), now, now.AddMinutes(10), [1, 2, 3]);
        var statement = JsonSerializer.SerializeToUtf8Bytes(new { subject = new[] { new { name = FileList.Name, digest = new { sha256 = Convert.ToHexStringLower(SHA256.HashData(list)) } } } });
        const string kind = "application/vnd.in-toto+json";
        byte[] signed = [.. Encoding.UTF8.GetBytes($"DSSEv1 {kind.Length} {kind} {statement.Length} "), .. statement];
        return JsonSerializer.Serialize(new
        {
            verificationMaterial = new { certificate = new { rawBytes = Convert.ToBase64String(certificate.RawData) } },
            dsseEnvelope = new
            {
                payload = Convert.ToBase64String(statement), payloadType = kind,
                signatures = new[] { new { sig = Convert.ToBase64String(key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) } },
            },
        });
    }

    private void Make(string folder, int build, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files)
        {
            var file = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }

        var list = Encoding.UTF8.GetBytes($"build={build}\n" + string.Concat(files.Select(f => $"{FileList.HashOf(Path.Combine(folder, f.Path))} {f.Path}\n")));
        File.WriteAllBytes(Path.Combine(folder, FileList.Name), list);
        File.WriteAllText(Path.Combine(folder, FileList.ProofName), Proof(list));
        File.WriteAllText(Pointer, Source + "\n");
    }

    private void MakeBoth(int newBuild = 5)
    {
        Make(Copy, 4, ("ClippyRekorder.exe", "alt"), ("core/modul/weg.dll", "x"), ("obs.dll", "gleich"), ("stand.txt", "A"));
        Make(Source, newBuild, ("ClippyRekorder.exe", "neu"), ("core/anders/da.dll", "y"), ("obs.dll", "gleich"), ("stand.txt", "B"));
    }

    private string Read(string file) => File.ReadAllText(Path.Combine(Copy, file));

    [Fact]
    public void Takes_NewVersionAndRemovesOldFiles()
    {
        MakeBoth();
        Assert.True(Renewal.Run(Copy, Pointer, Key));
        Assert.Equal(("neu", "B", "y"), (Read("ClippyRekorder.exe"), Read("stand.txt"), Read("core/anders/da.dll")));
        Assert.False(File.Exists(Path.Combine(Copy, "core/modul/weg.dll")));
        Assert.False(Directory.Exists(Path.Combine(Copy, "neu")));

        // Danach ist alles gleich und die Reste sind weg
        Assert.False(Renewal.Run(Copy, Pointer, Key));
        Assert.False(Directory.Exists(Path.Combine(Copy, "alt")));
    }

    [Theory]
    [InlineData("ClippyRekorder.exe")]
    [InlineData("core/anders/da.dll")]
    [InlineData("dateien.txt")]
    public void Refuses_ChangedFile(string file)
    {
        MakeBoth();
        File.AppendAllText(Path.Combine(Source, file), " ");
        Assert.True(Renewal.Run(Copy, Pointer, Key));
        Assert.Equal(("alt", "A", "x"), (Read("ClippyRekorder.exe"), Read("stand.txt"), Read("core/modul/weg.dll")));
        Assert.False(Directory.Exists(Path.Combine(Copy, "neu")));
    }

    [Fact]
    public void Refuses_MissingFileOrProof()
    {
        MakeBoth();
        File.Delete(Path.Combine(Source, "obs.dll"));
        Assert.True(Renewal.Run(Copy, Pointer, Key));
        Assert.Equal("alt", Read("ClippyRekorder.exe"));
        File.Delete(Path.Combine(Source, FileList.ProofName));
        Assert.True(Renewal.Run(Copy, Pointer, Key));
        Assert.Equal("alt", Read("ClippyRekorder.exe"));
    }

    [Fact]
    public void Refuses_OlderVersion()
    {
        MakeBoth(newBuild: 3);
        Assert.True(Renewal.Run(Copy, Pointer, Key));
        Assert.Equal("alt", Read("ClippyRekorder.exe"));
    }

    [Theory]
    [InlineData("relativ/ordner")]
    [InlineData("//server/freigabe")]
    [InlineData("")]
    public void Ignores_StrangeSource(string source)
    {
        MakeBoth();
        File.WriteAllText(Pointer, source);
        Assert.False(Renewal.Run(Copy, Pointer, Key));
    }

    [Fact]
    public void Proof_CountsOnlyForClippysBuild()
    {
        var list = Encoding.UTF8.GetBytes("build=1\n");
        Assert.Null(Origin.Problem(list, Proof(list), Key));
        Assert.Null(Origin.Problem(list, Proof(list, MainWorkflow.Replace("heads/main", "pull/109/merge")), Key));

        Assert.NotNull(Origin.Problem(list, Proof(list, MainWorkflow.Replace("heads/main", "heads/fremd")), Key));
        Assert.NotNull(Origin.Problem(list, Proof(list, MainWorkflow.Replace("build.yml", "anders.yml")), Key));
        Assert.NotNull(Origin.Problem(list, Proof(list, repository: "1"), Key));
        Assert.NotNull(Origin.Problem(list, Proof(list, owner: "1"), Key));
        Assert.NotNull(Origin.Problem(list, Proof(list, runner: "self-hosted"), Key));
        Assert.NotNull(Origin.Problem(list, Proof(list, issuer: "https://example.com"), Key));
        Assert.NotNull(Origin.Problem([.. list, 1], Proof(list), Key));

        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.NotNull(Origin.Problem(list, Proof(list, authority: other), Key));
        Assert.NotNull(Origin.Problem(list, Proof(list))); // echter Schlüssel von Sigstore
        Assert.NotNull(Origin.Problem(list, "{}", Key));
        Assert.NotNull(Origin.Problem(list, "kaputt", Key));
    }

    [Theory]
    [InlineData("../boese.dll")]
    [InlineData("C:/Windows/boese.dll")]
    [InlineData("/etc/boese")]
    [InlineData("a/../../boese")]
    [InlineData("a\\boese")]
    [InlineData("stand.txt")]
    public void List_RefusesStrangePaths(string path)
    {
        var hash = new string('a', 64);
        Assert.NotNull(FileList.Parse($"build=7\n{hash} stand.txt\n{hash} core/a b/ü.dll\n"));
        Assert.Null(FileList.Parse($"build=7\n{hash} stand.txt\n{hash} {path}\n"));
    }
}
