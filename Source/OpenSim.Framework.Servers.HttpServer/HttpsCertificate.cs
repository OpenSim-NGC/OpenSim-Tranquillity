/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace OpenSim.Framework.Servers.HttpServer;

/// <summary>
/// The files an HTTPS listener takes its certificate from.
/// </summary>
/// <param name="Path">
/// A PKCS12 file (.p12, .pfx), a PEM file with the certificate and the ones that lead from it to the authority
/// (certbot's fullchain.pem), or the folder certbot keeps both in (/etc/letsencrypt/live/grid.example.org).
/// </param>
/// <param name="KeyPath">
/// The PEM file with the private key. Empty: the certificate's own file if the key is in it, else privkey.pem beside it.
/// Not used for PKCS12.
/// </param>
/// <param name="Password">The password of the PKCS12 file, or of a PEM key that is encrypted.</param>
public sealed record HttpsCertificateFiles(string Path, string KeyPath, string Password)
{
    private const string CertbotChain = "fullchain.pem";
    private const string CertbotKey = "privkey.pem";

    /// <summary>Reads the files as they are now.</summary>
    /// <exception cref="Exception">They are missing, unreadable or do not belong together. The message says which.</exception>
    public HttpsCertificate Read()
    {
        if (string.IsNullOrWhiteSpace(Path))
            throw new InvalidOperationException("no path to a certificate is given");

        string path = Directory.Exists(Path) ? System.IO.Path.Combine(Path, CertbotChain) : Path;
        byte[] certificate = File.ReadAllBytes(path);
        string text = Encoding.UTF8.GetString(certificate);
        if (!text.Contains("-----BEGIN ", StringComparison.Ordinal))
            return HttpsCertificate.FromBinary(certificate, Password);

        string keyText = text;
        string keyPath = KeyPath;
        if (string.IsNullOrWhiteSpace(keyPath) && !text.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
        {
            keyPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)), CertbotKey);
            if (!File.Exists(keyPath))
                throw new FileNotFoundException($"{path} holds no private key and there is no {CertbotKey} beside it: set the path of the key");
        }
        if (!string.IsNullOrWhiteSpace(keyPath))
            keyText = File.ReadAllText(keyPath);

        return HttpsCertificate.FromPem(text, keyText, Password);
    }
}

/// <summary>A certificate for an HTTPS listener, with the ones that lead from it to the authority.</summary>
public sealed class HttpsCertificate
{
    private readonly X509Certificate2Collection m_intermediates;
    private readonly List<string> m_names = new();
    private readonly List<IPAddress> m_addresses = new();
    private readonly string m_commonName;
    private readonly Lazy<SslStreamCertificateContext> m_context;
    private readonly Lazy<(bool HasNext, X509ChainStatusFlags Problems)> m_chain;

    public X509Certificate2 Certificate { get; }

    /// <summary>What the files held: the same for the same files.</summary>
    public string Fingerprint { get; }

    public DateTime ExpiresUtc => Certificate.NotAfter.ToUniversalTime();

    public bool IsSelfSigned => Certificate.Issuer == Certificate.Subject;

    /// <summary>
    /// Whether the certificate of the authority that signed this one came with it, and not another of the same name, as
    /// an authority has when it changes its key. Without it, only clients that
    /// know that authority already can tell that the certificate is good.
    /// </summary>
    public bool HasIssuer => m_chain.Value.HasNext && m_intermediates.Any(c => c.SubjectName.RawData.AsSpan().SequenceEqual(Certificate.IssuerName.RawData));

    /// <summary>
    /// What makes clients refuse the certificate: one on the way to the authority that has run out, did not sign the
    /// one below or may not, or a certificate that is not for servers.
    /// </summary>
    public X509ChainStatusFlags Faults => m_chain.Value.Problems & (X509ChainStatusFlags.NotTimeValid | X509ChainStatusFlags.NotSignatureValid
        | X509ChainStatusFlags.NotValidForUsage | X509ChainStatusFlags.InvalidBasicConstraints);

    /// <summary>
    /// Whether this machine sees the way end before an authority. That is a missing certificate, or an authority that
    /// this machine does not know and clients may: a private one, or one newer than the machine's list.
    /// </summary>
    public bool EndsBeforeAnAuthority => m_chain.Value.Problems.HasFlag(X509ChainStatusFlags.PartialChain);

    /// <summary>
    /// What a listener needs to prove itself to a client: the certificate and the intermediate ones, which a client
    /// does not have.
    /// </summary>
    public SslStreamCertificateContext Context => m_context.Value;

    private HttpsCertificate(X509Certificate2 certificate, X509Certificate2Collection intermediates)
    {
        Certificate = certificate;
        m_intermediates = intermediates;
        m_commonName = certificate.GetNameInfo(X509NameType.SimpleName, false) ?? string.Empty;
        foreach (X509SubjectAlternativeNameExtension names in certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>())
        {
            m_names.AddRange(names.EnumerateDnsNames());
            m_addresses.AddRange(names.EnumerateIPAddresses());
        }
        Fingerprint = string.Join(',', new[] { certificate }.Concat(intermediates).Select(c => c.GetCertHashString(HashAlgorithmName.SHA256)));
        m_chain = new Lazy<(bool, X509ChainStatusFlags)>(FollowChain);
        m_context = new Lazy<SslStreamCertificateContext>(() => Certificate.HasPrivateKey
            ? SslStreamCertificateContext.Create(Certificate, m_intermediates, offline: true)
            : throw new InvalidOperationException($"the certificate {Certificate.Subject} comes without its private key"));
    }

    internal static HttpsCertificate FromBinary(byte[] data, string password)
    {
        if (X509Certificate2.GetCertContentType(data) != X509ContentType.Pkcs12)
            return new HttpsCertificate(X509CertificateLoader.LoadCertificate(data), new X509Certificate2Collection());

        X509Certificate2Collection all;
        try
        {
            all = X509CertificateLoader.LoadPkcs12Collection(data, password);
        }
        catch (CryptographicException) when (!string.IsNullOrEmpty(password) && HasNoPassword(data))
        {
            // RegionServerDefaults.ini sets a password, which must not keep out a file without one
            all = X509CertificateLoader.LoadPkcs12Collection(data, null);
        }

        X509Certificate2 own = all.FirstOrDefault(c => c.HasPrivateKey) ?? all.FirstOrDefault()
            ?? throw new CryptographicException("the PKCS12 file holds no certificate");
        all.Remove(own);
        return new HttpsCertificate(own, all);
    }

    /// <summary>Follows the way from the certificate to an authority, without the network.</summary>
    private (bool HasNext, X509ChainStatusFlags Problems) FollowChain()
    {
        using X509Chain chain = new();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));   // server authentication
        chain.ChainPolicy.ExtraStore.AddRange(m_intermediates);
        chain.Build(Certificate);
        bool hasNext = chain.ChainElements.Count > 1;
        foreach (X509ChainElement element in chain.ChainElements)
            element.Certificate.Dispose();
        return (hasNext, chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, s) => all | s.Status));
    }

    private static bool HasNoPassword(byte[] data)
    {
        try
        {
            foreach (X509Certificate2 certificate in X509CertificateLoader.LoadPkcs12Collection(data, null))
                certificate.Dispose();
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    internal static HttpsCertificate FromPem(string certificates, string key, string password)
    {
        // Throws when the key is not the certificate's, as it is for a moment while both files are being replaced
        X509Certificate2 own = key.Contains("-----BEGIN ENCRYPTED PRIVATE KEY-----", StringComparison.Ordinal)
            ? X509Certificate2.CreateFromEncryptedPem(certificates, key, password)
            : X509Certificate2.CreateFromPem(certificates, key);

        // Windows does not serve a certificate whose key is in memory only
        if (OperatingSystem.IsWindows())
        {
            using X509Certificate2 inMemory = own;
            own = X509CertificateLoader.LoadPkcs12(inMemory.Export(X509ContentType.Pkcs12), null);
        }

        X509Certificate2Collection rest = new();
        rest.ImportFromPem(certificates);
        foreach (X509Certificate2 same in rest.Where(c => c.RawData.AsSpan().SequenceEqual(own.RawData)).ToArray())
            rest.Remove(same);
        return new HttpsCertificate(own, rest);
    }

    /// <summary>Whether a client that checks names accepts the certificate as this host's.</summary>
    public bool Proves(string host) => Uri.CheckHostName(host) != UriHostNameType.Unknown && Certificate.MatchesHostname(host);

    /// <summary>Whether the two are for the same host, or for some of the same hosts.</summary>
    public bool SharesNameWith(HttpsCertificate other) => AllNames().Any(other.IsFor) || other.AllNames().Any(IsFor);

    /// <summary>The names of this one that the other one is not for.</summary>
    public string[] NamesMissingIn(HttpsCertificate other) => AllNames().Where(n => !other.IsFor(n)).ToArray();

    /// <summary>Whether it proves a host, or has the same name with a wildcard.</summary>
    private bool IsFor(string name) => name.Contains('*') ? AllNames().Contains(name, StringComparer.OrdinalIgnoreCase) : Proves(name);

    private IEnumerable<string> AllNames()
        => m_names.Concat(m_addresses.Select(a => a.ToString())).DefaultIfEmpty(m_commonName);

    /// <summary>
    /// Whether the certificate names this host somewhere, also where a client that checks names does not look
    /// (<see cref="Proves"/>). Clients that check nothing work with such a certificate.
    /// </summary>
    public bool Covers(string host)
    {
        switch (Uri.CheckHostName(host))
        {
            case UriHostNameType.Dns:
                return m_names.Exists(n => MatchDNS(host, n)) || MatchDNS(host, m_commonName);
            case UriHostNameType.IPv4:
                return HasAddress(host) || m_names.Contains(host) || host == m_commonName;
            case UriHostNameType.IPv6:
                return HasAddress(host);
            default:
                return false;
        }
    }

    private bool HasAddress(string host) => IPAddress.TryParse(host, out IPAddress address) && m_addresses.Contains(address);

    public override string ToString()
        => $"{(m_names.Count > 0 ? string.Join(", ", m_names) : m_commonName)}, valid until {ExpiresUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC";

    static bool MatchDNS(string hostname, string dns)
    {
        int indx = dns.IndexOf('*');
        if (indx == -1)
            return (String.Compare(hostname, dns, true, CultureInfo.InvariantCulture) == 0);

        int dnslen = dns.Length;
        dnslen--;
        if (indx == dnslen)
            return true; // just * ?

        if (indx > dnslen - 2)
            return false; // 2 short ?

        if (dns[indx + 1] != '.')
            return false;

        int indx2 = dns.IndexOf('*', indx + 1);
        if (indx2 != -1)
            return false; // there can only be one;

        string end = dns[(indx + 1)..];
        int hostlen = hostname.Length;
        int endlen = end.Length;
        int length = hostlen - endlen;
        if (length <= 0)
            return false;

        if (String.Compare(hostname, length, end, 0, endlen, true, CultureInfo.InvariantCulture) != 0)
            return false;

        if (indx == 0)
        {
            indx2 = hostname.IndexOf('.');
            return ((indx2 == -1) || (indx2 >= length));
        }

        string start = dns[..indx];
        return (String.Compare(hostname, 0, start, 0, start.Length, true, CultureInfo.InvariantCulture) == 0);
    }
}
