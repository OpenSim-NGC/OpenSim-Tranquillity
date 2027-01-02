/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Collections.Specialized;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using OpenMetaverse;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Framework.ServiceAuth;
using OpenSim.Server.Handlers.Experience;
using OpenSim.Services.Interfaces;
using Xunit;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// The /experience handler is registered with the region's IServiceAuth, and BaseStreamHandler refuses
/// unauthenticated requests before ProcessRequest runs. These tests pin that: a missing or wrong
/// Authorization header never reaches the experience service, a valid one does, and a handler built
/// without an authenticator (an unauthenticated deployment) still serves.
/// </summary>
public class ExperienceHandlerAuthTests
{
    private sealed class FakeAuth : IServiceAuth
    {
        public const string Token = "secret";
        public string Name => "fake";
        public bool Authenticate(string data) => data == Token;
        public bool Authenticate(NameValueCollection headers, AddHeaderDelegate d, out HttpStatusCode statusCode)
        {
            statusCode = HttpStatusCode.Unauthorized;
            return headers.Get("Authorization") == Token;
        }
        public void AddAuthorization(NameValueCollection headers) => headers.Set("Authorization", Token);
        public void AddAuthorization(HttpRequestHeaders headers) => headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
    }

    private sealed class FakeService : IExperienceService
    {
        public int GetAgentExperiencesCalls;
        public UUID[] Experiences = Array.Empty<UUID>();
        public Dictionary<UUID, bool> FetchExperiencePermissions(UUID agent_id) => new();
        public bool UpdateExperiencePermissions(UUID agent_id, UUID experience, ExperiencePermission perm) => true;
        public ExperienceInfo[] GetExperienceInfos(UUID[] experiences) => Array.Empty<ExperienceInfo>();
        public UUID[] GetAgentExperiences(UUID agent_id) { GetAgentExperiencesCalls++; return Experiences; }
        public ExperienceInfo UpdateExperienceInfo(ExperienceInfo info) => null;
        public ExperienceInfo[] FindExperiencesByName(string search) => Array.Empty<ExperienceInfo>();
        public UUID[] GetGroupExperiences(UUID group_id) => Array.Empty<UUID>();
        public UUID[] GetExperiencesForGroups(UUID[] groups) => Array.Empty<UUID>();
        public string GetKeyValue(UUID experience, string key) => null;
        public string CreateKeyValue(UUID experience, string key, string value) => "success";
        public string UpdateKeyValue(UUID experience, string key, string val, bool check, string original) => "success";
        public string DeleteKey(UUID experience, string key) => "success";
        public int GetKeyCount(UUID experience) => 0;
        public string[] GetKeys(UUID experience, int start, int count) => Array.Empty<string>();
        public int GetSize(UUID experience) => 0;
    }

    private sealed class FakeRequest : IOSHttpRequest
    {
        public FakeRequest(string authorization)
        {
            if (authorization != null)
                Headers.Set("Authorization", authorization);
        }
        public string[] AcceptTypes => Array.Empty<string>();
        public Encoding ContentEncoding => Encoding.UTF8;
        public long ContentLength => 0;
        public long ContentLength64 => 0;
        public string ContentType => string.Empty;
        public bool HasEntityBody => false;
        public NameValueCollection Headers { get; } = new();
        public string HttpMethod => "POST";
        public Stream InputStream => Stream.Null;
        public bool IsSecured => false;
        public bool KeepAlive => false;
        public NameValueCollection QueryString { get; } = new();
        public Hashtable Query { get; } = new();
        public HashSet<string> QueryFlags { get; } = new();
        public Dictionary<string, string> QueryAsDictionary { get; } = new();
        public string RawUrl => string.Empty;
        public IPEndPoint RemoteIPEndPoint => new(IPAddress.Loopback, 9000);
        public IPEndPoint LocalIPEndPoint => new(IPAddress.Any, 0);
        public Uri Url => new("http://localhost/experience");
        public string UriPath => "/experience";
        public string UserAgent => string.Empty;
        public double ArrivalTS => 0;
    }

    private sealed class FakeResponse : IOSHttpResponse
    {
        public string ContentType { get; set; }
        public long ContentLength { get; set; }
        public long ContentLength64 { get; set; }
        public Encoding ContentEncoding { get; set; }
        public bool KeepAlive { get; set; }
        public int KeepAliveTimeout { get; set; }
        public Stream OutputStream => Stream.Null;
        public string ProtocolVersion { get; set; }
        public int Priority { get; set; }
        public byte[] RawBuffer { get; set; }
        public int RawBufferStart { get; set; }
        public int RawBufferLen { get; set; }
        public Stream Body => Stream.Null;
        public bool SendChunked { get; set; }
        public int StatusCode { get; set; }
        public string StatusDescription { get; set; }
        public double RequestTS => 0;
        public void Redirect(string url, HttpStatusCode redirStatusCode = HttpStatusCode.Redirect) { }
        public void AddHeader(string key, string value) { }
    }

    [Fact]
    public void MissingAuthorization_IsRefusedBeforeTheService()
    {
        var service = new FakeService();
        var handler = new ExperienceServerPostHandler(service, new FakeAuth());
        var response = new FakeResponse();
        using MemoryStream request = new(Encoding.UTF8.GetBytes("METHOD=getagentexperiences&AGENT=" + UUID.Random()));

        byte[] result = handler.Handle("/experience", request, new FakeRequest(null), response);

        Assert.Empty(result);
        Assert.Equal((int)HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, service.GetAgentExperiencesCalls);
    }

    [Fact]
    public void WrongAuthorization_IsRefusedBeforeTheService()
    {
        var service = new FakeService();
        var handler = new ExperienceServerPostHandler(service, new FakeAuth());
        var response = new FakeResponse();
        using MemoryStream request = new(Encoding.UTF8.GetBytes("METHOD=getagentexperiences&AGENT=" + UUID.Random()));

        byte[] result = handler.Handle("/experience", request, new FakeRequest("wrong"), response);

        Assert.Empty(result);
        Assert.Equal((int)HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, service.GetAgentExperiencesCalls);
    }

    [Fact]
    public void ValidAuthorization_ReachesTheService()
    {
        var service = new FakeService { Experiences = new[] { UUID.Random() } };
        var handler = new ExperienceServerPostHandler(service, new FakeAuth());
        var response = new FakeResponse();
        using MemoryStream request = new(Encoding.UTF8.GetBytes("METHOD=getagentexperiences&AGENT=" + UUID.Random()));

        byte[] result = handler.Handle("/experience", request, new FakeRequest(FakeAuth.Token), response);

        Assert.Equal(1, service.GetAgentExperiencesCalls);
        Assert.Contains(service.Experiences[0].ToString(), Encoding.UTF8.GetString(result));
    }

    [Fact]
    public void NoAuthenticator_StillServes()
    {
        var service = new FakeService { Experiences = new[] { UUID.Random() } };
        var handler = new ExperienceServerPostHandler(service, null);
        var response = new FakeResponse();
        using MemoryStream request = new(Encoding.UTF8.GetBytes("METHOD=getagentexperiences&AGENT=" + UUID.Random()));

        byte[] result = handler.Handle("/experience", request, new FakeRequest(null), response);

        Assert.Equal(1, service.GetAgentExperiencesCalls);
        Assert.Contains(service.Experiences[0].ToString(), Encoding.UTF8.GetString(result));
    }
}
