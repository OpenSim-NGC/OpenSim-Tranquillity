/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpenSim.Framework.Servers.HttpServer;

namespace OpenSim.Framework.Servers.Tests;

/// <summary>
/// An HTTPS server with a certificate as certbot leaves it: a site's certificate, signed by an intermediate one the
/// client does not have, in PEM files that are replaced at each renewal. The client here trusts the root only.
/// </summary>
public sealed class HttpsCertificateTests : IDisposable
{
    private const string Host = "localhost";
    private static readonly X509Certificate2 s_root = Authority("CN=Test Root", null);
    private static readonly X509Certificate2 s_intermediate = Authority("CN=Test Intermediate", s_root);

    private readonly string m_folder = Directory.CreateTempSubdirectory("https-test").FullName;
    private BaseHttpServer? m_server;

    private string Chain => Path.Combine(m_folder, "fullchain.pem");
    private string Key => Path.Combine(m_folder, "privkey.pem");

    public void Dispose()
    {
        m_server?.Stop();
        Directory.Delete(m_folder, true);
    }

    private static X509Certificate2 Authority(string name, X509Certificate2? issuer)
    {
        RSA key = RSA.Create(2048);
        CertificateRequest request = new(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        X509SubjectKeyIdentifierExtension identifier = new(request.PublicKey, false);
        request.CertificateExtensions.Add(identifier);
        request.CertificateExtensions.Add(issuer is null ? X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(identifier) : KeyOf(issuer));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return issuer is null
            ? request.CreateSelfSigned(now.AddDays(-3), now.AddDays(300))
            : request.Create(issuer, now.AddDays(-2), now.AddDays(200), RandomNumberGenerator.GetBytes(8)).CopyWithPrivateKey(key);
    }

    /// <summary>What an authority puts into the certificates it signs: which of its keys it used.</summary>
    private static X509AuthorityKeyIdentifierExtension KeyOf(X509Certificate2 issuer) => X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false);

    /// <summary>A certificate for localhost, or for another name, with its key.</summary>
    private static X509Certificate2 Site(string subject = "CN=" + Host, string name = Host, int from = -1, int to = 89, bool address = true, string? usage = null)
    {
        RSA key = RSA.Create(2048);
        CertificateRequest request = new(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        names.AddDnsName(name);
        if (address)
            names.AddIpAddress(IPAddress.Parse("192.0.2.7"));
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(KeyOf(s_intermediate));
        if (usage is not null)
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(usage) }, false));
        return request.Create(s_intermediate, DateTimeOffset.UtcNow.AddDays(from), DateTimeOffset.UtcNow.AddDays(to),
            RandomNumberGenerator.GetBytes(8)).CopyWithPrivateKey(key);
    }

    private static string ChainPem(X509Certificate2 site)
        => site.ExportCertificatePem() + "\n" + s_intermediate.ExportCertificatePem() + "\n";

    private static string KeyPem(X509Certificate2 site) => site.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem() + "\n";

    private void Write(X509Certificate2 site)
    {
        File.WriteAllText(Chain, ChainPem(site));
        File.WriteAllText(Key, KeyPem(site));
    }

    private uint Serve(string path, string password = "", string keyPath = "", string? host = null, TimeSpan? interval = null)
    {
        TcpListener free = new(IPAddress.Loopback, 0);
        free.Start();
        uint port = (uint)((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();

        m_server = host is null
            ? new BaseHttpServer(port, true, new HttpsCertificateFiles(path, keyPath, password))
            : new BaseHttpServer(port, true, host, new HttpsCertificateFiles(path, keyPath, password));
        if (interval is not null)
            m_server.CertificateInterval = interval.Value;
        m_server.ListenIPAddress = IPAddress.Loopback;
        m_server.AddSimpleStreamHandler(new SimpleStreamHandler("/hello", (_, response) =>
        {
            response.StatusCode = 200;
            response.RawBuffer = "hello"u8.ToArray();
        }));
        m_server.Start(true, false);
        return port;
    }

    /// <summary>Asks for a page as a client that trusts the root only, and gives the certificate it was shown.</summary>
    private static async Task<string> Ask(uint port)
    {
        string? shown = null;
        using SocketsHttpHandler handler = new();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
        {
            using X509Chain check = new();
            check.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            check.ChainPolicy.CustomTrustStore.Add(s_root);
            check.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            check.ChainPolicy.DisableCertificateDownloads = true;
            check.ChainPolicy.ExtraStore.AddRange(chain!.ChainPolicy.ExtraStore);
            shown = ((X509Certificate2)certificate!).Thumbprint;
            return !errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) && check.Build((X509Certificate2)certificate);
        };
        using HttpClient client = new(handler) { Timeout = TimeSpan.FromSeconds(8) };
        Assert.Equal("hello", await client.GetStringAsync($"https://{Host}:{port}/hello", TestContext.Current.CancellationToken));
        return shown!;
    }

    [Fact]
    public async Task ServesCertbotsFolder()
    {
        X509Certificate2 site = Site();
        Write(site);

        Assert.Equal(site.Thumbprint, await Ask(Serve(m_folder)));
    }

    [Fact]
    public async Task FindsTheKeyBesideTheChain()
    {
        X509Certificate2 site = Site();
        Write(site);

        Assert.Equal(site.Thumbprint, await Ask(Serve(Chain)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TakesAKeyFromAnotherFile(bool encrypted)
    {
        X509Certificate2 site = Site();
        string key = Path.Combine(m_folder, "site.key");
        File.WriteAllText(Chain, ChainPem(site));
        File.WriteAllText(key, encrypted
            ? site.GetRSAPrivateKey()!.ExportEncryptedPkcs8PrivateKeyPem("secret", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000))
            : KeyPem(site));

        Assert.Equal(site.Thumbprint, await Ask(Serve(Chain, encrypted ? "secret" : "", key)));
    }

    [Fact]
    public async Task ServesAPkcs12FileWithItsIntermediates()
    {
        X509Certificate2 site = Site();
        string file = Path.Combine(m_folder, "site.p12");
        X509Certificate2 intermediate = X509CertificateLoader.LoadCertificate(s_intermediate.RawData);   // without its key
        File.WriteAllBytes(file, new X509Certificate2Collection { intermediate, site }.Export(X509ContentType.Pkcs12, "secret")!);

        Assert.Equal(site.Thumbprint, await Ask(Serve(file, "secret")));
    }

    /// <summary>The region server's EnableCertConverter: the converted file must hold the intermediate too.</summary>
    [Fact]
    public async Task ServesCertbotsFilesConvertedToPkcs12()
    {
        X509Certificate2 site = Site();
        Write(site);
        string name = "https-test-" + Guid.NewGuid().ToString("N");
        string converted = Path.Combine("SSL", "ssl", name);
        try
        {
            Util.ConvertPemToPKCS12(name, Chain, Key, "secret");

            Assert.Equal(site.Thumbprint, await Ask(Serve(converted + ".p12", "secret")));
        }
        finally
        {
            File.Delete(converted + ".p12");
            File.Delete(converted + ".pfx");
        }
    }

    [Fact]
    public async Task ServesASelfSignedCertificate()
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=" + Host, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 own = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        string file = Path.Combine(m_folder, "own.p12");
        File.WriteAllBytes(file, own.Export(X509ContentType.Pkcs12, "secret"));
        uint port = Serve(file, "secret");

        using HttpClient client = new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate!.Thumbprint == own.Thumbprint
        });

        Assert.Equal("hello", await client.GetStringAsync($"https://{Host}:{port}/hello", TestContext.Current.CancellationToken));
    }

    /// <summary>An authority may leave the common name out: the names a client looks at are in the extension.</summary>
    [Fact]
    public async Task ACertificateNeedsNoCommonName()
    {
        X509Certificate2 site = Site(subject: "");
        Write(site);

        Assert.Equal(site.Thumbprint, await Ask(Serve(Chain, host: Host)));
        Assert.True(m_server!.CheckSSLCertHost("192.0.2.7"));
        Assert.False(m_server.CheckSSLCertHost("192.0.2.8"));
        Assert.False(m_server.CheckSSLCertHost("other.example.org"));
    }

    [Fact]
    public async Task ARenewedCertificateIsUsedWithoutARestart()
    {
        X509Certificate2 first = Site(), second = Site();
        Write(first);
        uint port = Serve(m_folder, host: Host);
        Assert.Equal(first.Thumbprint, await Ask(port));
        Assert.False(m_server!.ReloadCertificate());

        Write(second);

        Assert.True(m_server.ReloadCertificate());
        Assert.Equal(second.Thumbprint, await Ask(port));
    }

    /// <summary>Nobody asks for it: the server looks at the files by itself.</summary>
    [Fact]
    public async Task ARunningServerFindsARenewedCertificateByItself()
    {
        X509Certificate2 first = Site(), second = Site();
        Write(first);
        uint port = Serve(m_folder, interval: TimeSpan.FromMilliseconds(50));
        Assert.Equal(first.Thumbprint, await Ask(port));

        Write(second);

        string shown = "";
        for (int i = 0; i < 300 && shown != second.Thumbprint; i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            shown = await Ask(port);
        }
        Assert.Equal(second.Thumbprint, shown);
    }

    public static TheoryData<string, bool> Unusable
    {
        get
        {
            TheoryData<string, bool> all = new();
            foreach (string files in new[] { "half replaced", "cut off", "without the intermediate", "with another's intermediate", "self signed", "for clients", "gone", "run out", "not valid yet", "for another host" })
            {
                all.Add(files, true);
                all.Add(files, false);
            }
            return all;
        }
    }

    /// <summary>With and without a host name given for the server: a grid server has none.</summary>
    [Theory]
    [MemberData(nameof(Unusable))]
    public async Task FilesThatCannotBeUsedLeaveTheCertificateAsItIs(string files, bool hostGiven)
    {
        X509Certificate2 first = Site(), second = Site();
        Write(first);
        uint port = Serve(m_folder, host: hostGiven ? Host : null);

        switch (files)
        {
            case "half replaced": File.WriteAllText(Chain, ChainPem(second)); break;
            case "cut off": File.WriteAllText(Chain, ChainPem(second)[..300]); break;
            case "without the intermediate": Write(second); File.WriteAllText(Chain, second.ExportCertificatePem()); break;
            case "with another's intermediate": Write(second); File.WriteAllText(Chain, second.ExportCertificatePem() + "\n" + SameName().ExportCertificatePem()); break;
            case "for clients": Write(Site(usage: "1.3.6.1.5.5.7.3.2")); break;
            case "self signed": Write(SelfSigned()); break;
            case "gone": File.Delete(Chain); break;
            case "run out": Write(Site(from: -2, to: -1)); break;
            case "not valid yet": Write(Site(from: 1)); break;
            case "for another host": Write(OtherHost()); break;
        }

        Assert.False(m_server!.ReloadCertificate());
        Assert.Equal(first.Thumbprint, await Ask(port));

        Write(second);
        Assert.True(m_server.ReloadCertificate());
        Assert.Equal(second.Thumbprint, await Ask(port));
    }

    /// <summary>An intermediate with the right name that did not sign the site's certificate.</summary>
    private static X509Certificate2 SameName() => Authority(s_intermediate.Subject, s_root);

    private static X509Certificate2 SelfSigned()
    {
        RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=" + Host, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    /// <summary>
    /// Authorities change their roots, and a machine may not know the new one yet. Its clients may: the renewal is used.
    /// The root in the file makes the first way complete, as on a machine that knows the authority.
    /// </summary>
    [Fact]
    public async Task ARenewalFromAnAuthorityThisMachineDoesNotKnowIsUsed()
    {
        X509Certificate2 first = Site(), second = Site();
        Write(first);
        File.AppendAllText(Chain, s_root.ExportCertificatePem());
        uint port = Serve(m_folder);
        Assert.False(m_server!.Certificate.EndsBeforeAnAuthority);
        Write(second);

        Assert.True(m_server.ReloadCertificate());

        Assert.True(m_server.Certificate.EndsBeforeAnAuthority);
        Assert.Equal(second.Thumbprint, await Ask(port));
    }

    /// <summary>A server without a host name compares names, and a wildcard is for the names it stands for.</summary>
    [Theory]
    [InlineData("grid.example.org", "*.example.org", true)]
    [InlineData("*.example.org", "grid.example.org", true)]
    [InlineData("*.example.org", "*.example.org", true)]
    [InlineData("grid.example.org", "*.example.net", false)]
    public void ARenewalMayBringOrDropAWildcard(string before, string after, bool used)
    {
        Write(Site("", before, address: false));
        Serve(m_folder);
        Write(Site("", after, address: false));

        Assert.Equal(used, m_server!.ReloadCertificate());
    }

    /// <summary>Clients do not look at a common name beside other names, so a host left there only is dropped.</summary>
    [Fact]
    public void AHostThatIsLeftInTheCommonNameOnlyIsMissing()
    {
        Write(Site("CN=old.example.org", "old.example.org"));
        HttpsCertificate first = new HttpsCertificateFiles(m_folder, "", "").Read();
        Write(Site("CN=old.example.org", "new.example.org"));

        Assert.Equal(new[] { "old.example.org" }, first.NamesMissingIn(new HttpsCertificateFiles(m_folder, "", "").Read()));
    }

    [Fact]
    public void ASelfSignedCertificateCanBeRenewed()
    {
        Write(SelfSigned());
        File.WriteAllText(Chain, X509Certificate2.CreateFromPem(File.ReadAllText(Chain)).ExportCertificatePem());
        Serve(m_folder);
        X509Certificate2 second = SelfSigned();
        File.WriteAllText(Key, KeyPem(second));
        File.WriteAllText(Chain, second.ExportCertificatePem());

        Assert.True(m_server!.ReloadCertificate());
        Assert.Equal(second.Thumbprint, m_server.Certificate.Certificate.Thumbprint);
    }

    /// <summary>When a host is given up, the others still need the new certificate; the dropped one is named.</summary>
    [Fact]
    public void ARenewalForFewerHostsIsUsed()
    {
        Write(Site());                         // for localhost and an address
        Serve(m_folder, host: Host);
        HttpsCertificate first = m_server!.Certificate;
        X509Certificate2 second = Site(address: false);
        Write(second);

        Assert.True(m_server.ReloadCertificate());
        Assert.Equal(new[] { "192.0.2.7" }, first.NamesMissingIn(m_server.Certificate));
        Assert.Empty(m_server.Certificate.NamesMissingIn(first));
    }

    /// <summary>A certificate for another host that shares no name with the first, not even an address.</summary>
    private static X509Certificate2 OtherHost() => Site("CN=other.example.org", "other.example.org", address: false);

    /// <summary>A client looks at the common name only when the certificate has no other names.</summary>
    [Theory]
    [InlineData("CN=" + Host, "other.example.org", Host, false)]
    [InlineData("CN=other.example.org", Host, Host, true)]
    [InlineData("CN=x", "*", Host, false)]
    [InlineData("CN=x", "*.example.org", "grid.example.org", true)]
    [InlineData("CN=x", "*.example.org", "a.grid.example.org", false)]
    [InlineData("CN=x", Host, "192.0.2.7", true)]
    [InlineData("CN=192.0.2.8", Host, "192.0.2.8", false)]
    public void ProvesTheHostsAClientAccepts(string subject, string name, string host, bool accepted)
    {
        Write(Site(subject, name));

        Assert.Equal(accepted, new HttpsCertificateFiles(m_folder, "", "").Read().Proves(host));
    }

    /// <summary>RegionServerDefaults.ini sets a password, so a file without one comes with one that is not its own.</summary>
    [Fact]
    public async Task APasswordDoesNotKeepOutAPkcs12FileWithoutOne()
    {
        X509Certificate2 site = Site();
        string file = Path.Combine(m_folder, "site.p12");
        X509Certificate2 intermediate = X509CertificateLoader.LoadCertificate(s_intermediate.RawData);
        File.WriteAllBytes(file, new X509Certificate2Collection { intermediate, site }.Export(X509ContentType.Pkcs12)!);

        Assert.Equal(site.Thumbprint, await Ask(Serve(file, "mycertpass")));
    }

    [Fact]
    public async Task AClientThatDoesNotSpeakHoldsUpNoOther()
    {
        X509Certificate2 site = Site();
        Write(site);
        uint port = Serve(m_folder);
        using TcpClient silent = new();
        await silent.ConnectAsync(IPAddress.Loopback, (int)port, TestContext.Current.CancellationToken);

        Assert.Equal(site.Thumbprint, await Ask(port));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClientThatDoesNotSpeakIsLetGo(bool serverStops)
    {
        Write(Site());
        uint port = Serve(m_folder);
        using TcpClient silent = new();
        await silent.ConnectAsync(IPAddress.Loopback, (int)port, TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        if (serverStops)
            m_server!.Stop();

        // The server's side ends the connection: no more data, or a reset. It gives a client ten seconds, a stop none
        using CancellationTokenSource patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        patience.CancelAfter(TimeSpan.FromSeconds(serverStops ? 5 : 30));
        try
        {
            Assert.Equal(0, await silent.GetStream().ReadAsync(new byte[1], patience.Token));
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ManyClientsAtOnceAreAllAnswered()
    {
        X509Certificate2 site = Site();
        Write(site);
        uint port = Serve(m_folder);

        string[] shown = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Ask(port)));

        Assert.All(shown, s => Assert.Equal(site.Thumbprint, s));
    }

    [Fact]
    public void ACertificateWithoutItsKeySaysSo()
    {
        File.WriteAllText(Chain, ChainPem(Site()));

        Exception e = Assert.Throws<Exception>(() => Serve(Chain));

        Assert.Contains("privkey.pem", e.InnerException!.Message);
    }
}
