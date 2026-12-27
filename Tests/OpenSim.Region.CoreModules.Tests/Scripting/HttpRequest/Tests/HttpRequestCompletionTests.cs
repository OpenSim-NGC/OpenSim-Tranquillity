/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Monitoring;
using OpenSim.Region.CoreModules.Scripting.HttpRequest;
using OpenSim.Region.CoreModules.Scripting.OutboundHardening.Tests;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Scripting.HttpRequest.Tests;

/// <summary>
/// Every request that llHTTPRequest gave a key for ends in one http_response, and the options Second Life documents are
/// honoured (https://wiki.secondlife.com/wiki/LlHTTPRequest, https://wiki.secondlife.com/wiki/Http_response).
/// </summary>
/// <remarks>
/// The destination is a listener this test runs on a loopback address, which its configuration excepts from the outbound
/// filter.
/// </remarks>
[Collection("OutboundProcessWideState")]
public class HttpRequestCompletionTests : OpenSimTestCase
{
    private const int TimeoutMs = 1000;

    private static readonly FieldInfo s_filter =
        typeof(HttpRequestModule).GetField("m_outboundUrlFilter", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingFieldException(typeof(HttpRequestModule).FullName, "m_outboundUrlFilter");

    private readonly RecordingHttpServer m_server = new();
    private readonly HttpRequestModule m_module = new();
    private readonly Scene m_scene;
    private readonly object? m_savedFilter;

    public HttpRequestCompletionTests()
    {
        // The clients are process-wide and keep the timeout of whichever test built them.
        OutboundWiringTests.ResetHttpModuleStatics();
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Startup");
        config.AddConfig("Network").Set("OutboundDisallowForUserScriptsExcept", "127.0.0.1/32");
        config.AddConfig("ScriptsHttpRequestModule").Set("RequestsTimeOut", TimeoutMs);
        m_scene = new SceneHelpers().SetupScene();
        m_savedFilter = s_filter.GetValue(null);
        m_module.Initialise(config);
        s_filter.SetValue(null, new OutboundUrlFilter("Script HTTP request module", config));
        m_module.AddRegion(m_scene);
    }

    public override void Dispose()
    {
        s_filter.SetValue(null, m_savedFilter);
        m_module.RemoveRegion(m_scene);
        m_module.Close();
        OutboundWiringTests.ResetHttpModuleStatics();
        m_server.Dispose();
        base.Dispose();
    }

    private UUID Start(params string[] parameters) => Start(new Dictionary<string, string>(), parameters);

    private UUID Start(Dictionary<string, string> headers, params string[] parameters) =>
        m_module.StartHttpRequest(1, UUID.Random(), m_server.BaseUri + "x", new List<string>(parameters), headers, "");

    private IHttpServiceRequest Completed(UUID id, int withinMs = 6000)
    {
        DateTime end = DateTime.UtcNow.AddMilliseconds(withinMs);
        while (DateTime.UtcNow < end)
        {
            if (m_module.GetNextCompletedRequest() is { } done)
            {
                Assert.Equal(id, done.ReqID);
                return done;
            }
            Thread.Sleep(20);
        }
        Assert.Fail("the request never completed");
        return null!;
    }

    private static string Option(HttpRequestConstants option) => ((int)option).ToString();

    private string? HeaderSent(string name)
    {
        Assert.True(m_server.WaitForRequests(1), "the request never reached the test listener");
        Assert.True(m_server.Requests.TryPeek(out RecordingHttpServer.Received? received));
        return received!.HeaderLines.SingleOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void StartHttpRequest_WhenTheQueueIsFull_CompletesWith499()
    {
        JobEngine working = HttpRequestModule.m_jobEngine;
        var full = new JobEngine("full", "full", 1, 1);   // never started, so it takes no job
        try
        {
            HttpRequestModule.m_jobEngine = full;

            UUID id = Start();

            Assert.NotEqual(UUID.Zero, id);
            Assert.Equal(499, Completed(id, 500).Status);
        }
        finally
        {
            HttpRequestModule.m_jobEngine = working;
        }
    }

    [Fact]
    public void StartHttpRequest_WhenTheBodyStops_CompletesWith499AtTheTimeout()
    {
        m_server.Responder = _ => new RecordingHttpServer.Reply { Body = "late"u8.ToArray(), BodyDelayMilliseconds = 5000 };
        DateTime start = DateTime.UtcNow;

        IHttpServiceRequest done = Completed(Start());

        Assert.Equal(499, done.Status);
        Assert.InRange((DateTime.UtcNow - start).TotalMilliseconds, 0, 4000);
    }

    [Fact]
    public void StartHttpRequest_WhenTheBodyIsCutOff_CompletesWith499()
    {
        m_server.Responder = _ => new RecordingHttpServer.Reply { Body = "part"u8.ToArray(), ContentLength = 100 };

        Assert.Equal(499, Completed(Start()).Status);
    }

    [Fact]
    public void StartHttpRequest_WhenTheMethodIsInvalid_CompletesWith499()
    {
        Assert.Equal(499, Completed(Start(Option(HttpRequestConstants.HTTP_METHOD), "NOT A METHOD")).Status);
    }

    [Theory]
    [InlineData(100, false, -1)]
    [InlineData(100, true, -1)]
    [InlineData(101, false, 100)]
    [InlineData(101, true, 100)]
    public void BodyTruncatedAt_IsWhereTheBodyWasCut(int length, bool lengthUnknown, int expected)
    {
        m_server.Responder = _ => new RecordingHttpServer.Reply
        {
            Body = Enumerable.Repeat((byte)'x', length).ToArray(),
            OmitContentLength = lengthUnknown
        };

        IHttpServiceRequest done = Completed(Start(Option(HttpRequestConstants.HTTP_BODY_MAXLENGTH), "100"));

        Assert.Equal(200, done.Status);
        Assert.Equal(100, done.ResponseBody.Length);
        Assert.Equal(expected, done.BodyTruncatedAt);
    }

    [Fact]
    public void HttpUserAgent_IsAddedToTheSimulators()
    {
        Start(new Dictionary<string, string> { ["User-Agent"] = "Simulator/1.0" },
            Option(HttpRequestConstants.HTTP_USER_AGENT), "MyScript/2.0");

        Assert.Equal("User-Agent: Simulator/1.0 MyScript/2.0", HeaderSent("User-Agent"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("My Script/1.0")]
    [InlineData("a\r\nX-Other:1")]
    [InlineData("a\tb")]
    [InlineData("caf\u00e9")]
    public void HttpUserAgent_WithASpaceOrControlCharacter_RefusesTheRequest(string value)
    {
        Assert.Equal(UUID.Zero, Start(Option(HttpRequestConstants.HTTP_USER_AGENT), value));
    }

    [Fact]
    public void HttpAccept_IsSentAsTheAcceptHeader()
    {
        Start(Option(HttpRequestConstants.HTTP_ACCEPT), "application/json", Option(HttpRequestConstants.HTTP_ACCEPT), "text/xml");

        Assert.Equal("Accept: application/json, text/xml", HeaderSent("Accept"));
    }

    [Theory]
    [InlineData("application/json", "application/json; charset=utf-8", 200)]
    [InlineData("text/*", "text/html", 200)]
    [InlineData("application/json", "text/html", 415)]
    public void HttpAccept_IsComparedWithTheResponsesType(string accept, string type, int expected)
    {
        m_server.Responder = _ => new RecordingHttpServer.Reply { Body = "body"u8.ToArray(), ContentType = type };

        IHttpServiceRequest done = Completed(Start(Option(HttpRequestConstants.HTTP_ACCEPT), accept));

        Assert.Equal(expected, done.Status);
        Assert.Equal(expected == 200 ? "body" : "Unsupported or unknown Content-Type.", done.ResponseBody);
    }

    [Fact]
    public void HttpAccept_WithALineBreak_RefusesTheRequest()
    {
        Assert.Equal(UUID.Zero, Start(Option(HttpRequestConstants.HTTP_ACCEPT), "text/plain\r\nX-Other: 1"));
    }

    // [LL-Functions] HttpFailedBodyIsError = false: the status the headers gave, and no time limit on the body.
    [Fact]
    public void WithoutHttpFailedBodyIsError_ABodyThatIsCutOff_KeepsItsStatus()
    {
        m_module.FailedBodyIsError = false;
        m_server.Responder = _ => new RecordingHttpServer.Reply { Body = "part"u8.ToArray(), ContentLength = 100 };

        Assert.Equal(200, Completed(Start()).Status);
    }

    [Fact]
    public void WithoutHttpFailedBodyIsError_ALateBody_IsWaitedFor()
    {
        m_module.FailedBodyIsError = false;
        m_server.Responder = _ => new RecordingHttpServer.Reply { Body = "late"u8.ToArray(), BodyDelayMilliseconds = 2 * TimeoutMs };

        IHttpServiceRequest done = Completed(Start());

        Assert.Equal((200, "late"), (done.Status, done.ResponseBody));
    }

    [Fact]
    public void WithoutHttpFailedBodyIsError_ARequestThatNeverGotAnAnswer_IsStill499()
    {
        m_module.FailedBodyIsError = false;

        Assert.Equal(499, Completed(Start(Option(HttpRequestConstants.HTTP_METHOD), "NOT A METHOD")).Status);
    }

    // [LL-Functions] HttpAcceptAndUserAgent = false: the options do nothing, even with values that would be refused.
    [Fact]
    public void WithoutHttpAcceptAndUserAgent_BothOptionsAreIgnored()
    {
        m_module.AcceptAndUserAgent = false;
        m_server.Responder = _ => new RecordingHttpServer.Reply { Body = "body"u8.ToArray(), ContentType = "text/html" };

        IHttpServiceRequest done = Completed(Start(new Dictionary<string, string> { ["User-Agent"] = "Simulator/1.0" },
            Option(HttpRequestConstants.HTTP_USER_AGENT), "My Script/2.0", Option(HttpRequestConstants.HTTP_ACCEPT), "application/json"));

        Assert.Equal((200, "body"), (done.Status, done.ResponseBody));
        Assert.Equal("User-Agent: Simulator/1.0", HeaderSent("User-Agent"));
        Assert.Null(HeaderSent("Accept"));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void TheFixesSettings_AreReadFromLlFunctions(string? setting, bool expected)
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Startup");
        config.AddConfig("Network");
        if (setting is not null)
        {
            IConfig llFunctions = config.AddConfig("LL-Functions");
            llFunctions.Set("HttpAcceptAndUserAgent", setting);
            llFunctions.Set("HttpFailedBodyIsError", setting);
        }
        HttpRequestModule module = new();

        module.Initialise(config);

        Assert.Equal((expected, expected), (module.AcceptAndUserAgent, module.FailedBodyIsError));
    }
}
