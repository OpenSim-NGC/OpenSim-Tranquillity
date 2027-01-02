/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using Nini.Config;
using System.Net;
using System.Net.Http;

using OpenMetaverse;

using OpenSim.Framework;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.Scripting.LSLHttp;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Tests.Common;

// These tests exercise scenes that share process-wide static state (MainServer,
// Util.FireAndForgetMethod, static caps registries), so they cannot run in parallel. The same
// declaration, for the same reason, is in OpenSim.Region.CoreModules.Tests/AssemblyInfo.cs.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    /// <summary>
    /// Tests for HTTP related functions in LSL
    /// </summary>
    public class LSL_ApiHttpTests : OpenSimTestCase
    {
        private static string Parameter(EventParams eventParams, int index)
            => eventParams.Params[index].ToString()
                ?? throw new InvalidOperationException($"Event parameter {index} was null.");

        private Scene m_scene;
        private MockScriptEngine m_engine;
        private UrlModule m_urlModule;
        private BaseHttpServer m_server;

        private TaskInventoryItem m_scriptItem;
        private LSL_Api m_lslApi;

        public LSL_ApiHttpTests()
        {
            // xunit builds a new instance for every test, so the NUnit one-time setup runs here.
            TestFixtureSetUp();
        }

        public void TestFixtureSetUp()
        {
            // Don't allow tests to be bamboozled by asynchronous events.  Execute everything on the same thread.
            Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        }

        public override void Dispose()
        {
            // Stop the server this test started: removing it from MainServer alone leaves it listening.
            if (m_server != null)
            {
                MainServer.Instance.RemoveHttpServer(m_server.Port);
                m_server.Stop();
                m_server = null;
            }
            TearDown();
            TestFixureTearDown();
            base.Dispose();
        }

        public void TestFixureTearDown()
        {
            // We must set this back afterwards, otherwise later tests will fail since they're expecting multiple
            // threads.  Possibly, later tests should be rewritten so none of them require async stuff (which regression
            // tests really shouldn't).
            Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        }

        public override void SetUp()
        {
            base.SetUp();

            // This is an unfortunate bit of clean up we have to do because MainServer manages things through static
            // variables and the VM is not restarted between tests.
            uint port = 9999;
            MainServer.Instance.RemoveHttpServer(port);

            m_engine = new MockScriptEngine();
            m_urlModule = new UrlModule();

            IConfigSource config = new IniConfigSource();
            config.AddConfig("Network");
            config.Configs["Network"].Set("ExternalHostNameForLSL", "127.0.0.1");
            // The URL module serves from this port; without it the module asks for its default port 9000.
            config.Configs["Network"].Set("http_listener_port", port);
            m_scene = new SceneHelpers().SetupScene();

            m_server = new BaseHttpServer(port);
            MainServer.Instance.AddHttpServer(m_server);

            m_server.Start();

            SceneHelpers.SetupSceneModules(m_scene, config, m_engine, m_urlModule);

            SceneObjectGroup so = SceneHelpers.AddSceneObject(m_scene);
            m_scriptItem = TaskInventoryHelpers.AddScript(m_scene.AssetService, so.RootPart);

            // This is disconnected from the actual script - the mock engine does not set up any LSL_Api atm.
            // Possibly this could be done and we could obtain it directly from the MockScriptEngine.
            m_lslApi = new LSL_Api();
            m_lslApi.Initialize(m_engine, so.RootPart, m_scriptItem);
        }

        public void TearDown()
        {
            MainServer.Instance.Stop();
        }

        [Fact]
        public void TestLlReleaseUrl()
        {
            TestHelpers.InMethod();

            m_lslApi.llRequestURL();
            string returnedUri = Parameter(m_engine.PostedEvents[m_scriptItem.ItemID][0], 2);

            {
                // Check that the initial number of URLs is correct
                Assert.Equal(m_urlModule.TotalUrls - 1, m_lslApi.llGetFreeURLs().value);
            }

            {
                // Check releasing a non-url
                m_lslApi.llReleaseURL("GARBAGE");
                Assert.Equal(m_urlModule.TotalUrls - 1, m_lslApi.llGetFreeURLs().value);
            }

            {
                // Check releasing a non-existing url
                m_lslApi.llReleaseURL("http://example.com");
                Assert.Equal(m_urlModule.TotalUrls - 1, m_lslApi.llGetFreeURLs().value);
            }

            {
                // Check URL release
                m_lslApi.llReleaseURL(returnedUri);
                Assert.Equal(m_urlModule.TotalUrls, m_lslApi.llGetFreeURLs().value);

                HttpWebRequest webRequest = (HttpWebRequest)WebRequest.Create(returnedUri);

                bool gotExpectedException = false;

                try
                {
                    using (HttpWebResponse webResponse = (HttpWebResponse)webRequest.GetResponse())
                    {}
                }
                catch (WebException)
                {
//                    using (HttpWebResponse response = (HttpWebResponse)e.Response)
//                        gotExpectedException = response.StatusCode == HttpStatusCode.NotFound;
                    gotExpectedException = true;
                }

                Assert.True(gotExpectedException);
            }

            {
                // Check releasing the same URL again
                m_lslApi.llReleaseURL(returnedUri);
                Assert.Equal(m_urlModule.TotalUrls, m_lslApi.llGetFreeURLs().value);
            }
        }

        /// <summary>The HTTP module as llHTTPRequest sees it; no request leaves it.</summary>
        private sealed class StubHttp : IHttpRequestModule
        {
            public bool Throttled;
            public bool AcceptAndUserAgent { get; init; } = true;
            public List<string> Parameters;
            public UUID MakeHttpRequest(string url, string parameters, string body) => UUID.Zero;
            public UUID StartHttpRequest(uint localID, UUID itemID, string url, List<string> parameters, Dictionary<string, string> headers, string body)
            {
                Parameters = parameters;
                return UUID.Random();
            }
            public void StopHttpRequest(uint localID, UUID itemID) { }
            public IHttpServiceRequest GetNextCompletedRequest() => null;
            public void RemoveCompletedRequest(UUID id) { }
            public bool CheckThrottle(uint localID, UUID ownerID) => !Throttled;
            public bool CheckAllowed(Uri url) => true;
        }

        private StubHttp AddStubHttp(List<string> errors, bool acceptAndUserAgent = true)
        {
            StubHttp http = new() { AcceptAndUserAgent = acceptAndUserAgent };
            m_scene.RegisterModuleInterface<IHttpRequestModule>(http);
            m_scene.EventManager.OnChatFromWorld += (_, chat) =>
            {
                if (chat.Channel == ScriptBaseClass.DEBUG_CHANNEL)
                    errors.Add(chat.Message);
            };
            return http;
        }

        [Fact]
        public void LlHTTPRequest_WithTheLaterOptions_PassesThemOn()
        {
            List<string> errors = new();
            StubHttp http = AddStubHttp(errors);

            string id = m_lslApi.llHTTPRequest("http://example.org/", new LSL_Types.list(
                new LSL_Types.LSLInteger(ScriptBaseClass.HTTP_USER_AGENT), new LSL_Types.LSLString("MyScript/2.0"),
                new LSL_Types.LSLInteger(ScriptBaseClass.HTTP_ACCEPT), new LSL_Types.LSLString("application/json"),
                new LSL_Types.LSLInteger(ScriptBaseClass.HTTP_EXTENDED_ERROR), new LSL_Types.LSLInteger(1)), "");

            Assert.True(UUID.TryParse(id, out UUID key) && !key.IsZero());
            Assert.Equal(new[] { "7", "MyScript/2.0", "8", "application/json", "9", "1" }, http.Parameters);
            Assert.Empty(errors);
        }

        [Fact]
        public void LlHTTPRequest_WithASpaceInTheUserAgent_IsAScriptError()
        {
            List<string> errors = new();
            StubHttp http = AddStubHttp(errors);

            string id = m_lslApi.llHTTPRequest("http://example.org/", new LSL_Types.list(
                new LSL_Types.LSLInteger(ScriptBaseClass.HTTP_USER_AGENT), new LSL_Types.LSLString("My Script/2.0")), "");

            Assert.Equal("", id);
            Assert.Null(http.Parameters);
            Assert.Single(errors);
        }

        // [LL-Functions] HttpAcceptAndUserAgent = false: the values are not looked at, as the options do nothing.
        [Fact]
        public void LlHTTPRequest_WithoutHttpAcceptAndUserAgent_DoesNotCheckTheirValues()
        {
            List<string> errors = new();
            AddStubHttp(errors, acceptAndUserAgent: false);

            string id = m_lslApi.llHTTPRequest("http://example.org/", new LSL_Types.list(
                new LSL_Types.LSLInteger(ScriptBaseClass.HTTP_USER_AGENT), new LSL_Types.LSLString("My Script/2.0"),
                new LSL_Types.LSLInteger(ScriptBaseClass.HTTP_ACCEPT), new LSL_Types.LSLString("text")), "");

            Assert.True(UUID.TryParse(id, out UUID key) && !key.IsZero());
            Assert.Empty(errors);
        }

        [Theory]
        [InlineData(null, 1)]
        [InlineData(1, 1)]
        [InlineData(0, 0)]
        public void LlHTTPRequest_WhenThrottled_SaysSoUnlessTheScriptAskedNot(int? verbose, int expectedErrors)
        {
            List<string> errors = new();
            AddStubHttp(errors).Throttled = true;
            LSL_Types.list options = verbose is null
                ? new LSL_Types.list()
                : new LSL_Types.list(
                    new LSL_Types.LSLInteger(ScriptBaseClass.HTTP_CUSTOM_HEADER), new LSL_Types.LSLString("X-A"), new LSL_Types.LSLString("b"),
                    new LSL_Types.LSLInteger(ScriptBaseClass.HTTP_VERBOSE_THROTTLE), new LSL_Types.LSLInteger(verbose.Value));

            string id = m_lslApi.llHTTPRequest("http://example.org/", options, "");

            Assert.Equal(ScriptBaseClass.NULL_KEY, id);
            Assert.Equal(expectedErrors, errors.Count);
        }

        [Fact]
        public void TestLlRequestUrl()
        {
            TestHelpers.InMethod();

            string requestId = m_lslApi.llRequestURL();
            Assert.NotEqual(UUID.Zero.ToString(), requestId);
            string returnedUri;

            {
                // Check that URL is correctly set up
                Assert.Equal(m_urlModule.TotalUrls - 1, m_lslApi.llGetFreeURLs().value);

                Assert.True(m_engine.PostedEvents.ContainsKey(m_scriptItem.ItemID));

                List<EventParams> events = m_engine.PostedEvents[m_scriptItem.ItemID];
                Assert.Equal(1, events.Count);
                EventParams eventParams = events[0];
                Assert.Equal("http_request", eventParams.EventName);

                UUID returnKey;
                string rawReturnKey = Parameter(eventParams, 0);
                string method = Parameter(eventParams, 1);
                returnedUri = Parameter(eventParams, 2);

                Assert.True(UUID.TryParse(rawReturnKey, out returnKey));
                Assert.Equal(ScriptBaseClass.URL_REQUEST_GRANTED, method);
                Assert.True(Uri.IsWellFormedUriString(returnedUri, UriKind.Absolute));
            }

            {
                // Check that request to URL works.
                string testResponse = "Hello World";

                m_engine.ClearPostedEvents();
                m_engine.PostEventHook
                    += (itemId, evp) => m_lslApi.llHTTPResponse(evp.Params[0].ToString(), 200, testResponse);

//                Console.WriteLine("Trying {0}", returnedUri);

                AssertHttpResponse(returnedUri, testResponse);

                Assert.True(m_engine.PostedEvents.ContainsKey(m_scriptItem.ItemID));

                List<EventParams> events = m_engine.PostedEvents[m_scriptItem.ItemID];
                Assert.Equal(1, events.Count);
                EventParams eventParams = events[0];
                Assert.Equal("http_request", eventParams.EventName);

                UUID returnKey;
                string rawReturnKey = Parameter(eventParams, 0);
                string method = Parameter(eventParams, 1);
                string body = Parameter(eventParams, 2);

                Assert.True(UUID.TryParse(rawReturnKey, out returnKey));
                Assert.Equal("GET", method);
                Assert.Equal("", body);
            }
        }

        private string RequestUrl()
        {
            m_lslApi.llRequestURL();
            string url = Parameter(m_engine.PostedEvents[m_scriptItem.ItemID][0], 2);
            m_engine.ClearPostedEvents();
            return url;
        }

        private static async Task<(int Status, string Body)> SendAsync(HttpMethod method, string url, string contentType = null)
        {
            using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(10) };
            using HttpRequestMessage request = new(method, url);
            if (contentType is not null)
                request.Content = new StringContent("{}", System.Text.Encoding.UTF8, contentType);
            using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData("application/json")]
        [InlineData("text/plain")]
        [InlineData("application/x-www-form-urlencoded")]
        [InlineData(null)]
        public async Task LlReleaseURL_ThenAnyRequest_IsAnswered404(string contentType)
        {
            string url = RequestUrl();
            m_lslApi.llReleaseURL(url);

            (int status, string body) = await SendAsync(contentType is null ? HttpMethod.Get : HttpMethod.Post, url, contentType);

            Assert.Equal(404, status);
            Assert.NotEmpty(body);
        }

        // [LL-Functions] GoneScriptUrlNotFound = false: the empty 200 from before the fix.
        [Fact]
        public async Task LlReleaseURL_WithoutGoneScriptUrlNotFound_IsAnsweredWithAnEmpty200()
        {
            m_urlModule.GoneScriptUrlNotFound = false;
            string url = RequestUrl();
            m_lslApi.llReleaseURL(url);

            Assert.Equal((200, ""), await SendAsync(HttpMethod.Post, url, "application/json"));
        }

        [Fact]
        public async Task LlReleaseURL_WhileARequestWaits_WithoutGoneScriptUrlNotFound_IsAnsweredWithAnEmpty200()
        {
            m_urlModule.GoneScriptUrlNotFound = false;
            m_urlModule.ResponseTimeoutMs = 2000;
            string url = RequestUrl();
            m_engine.PostEventHook += (_, _) => m_lslApi.llReleaseURL(url);

            Assert.Equal((200, ""), await SendAsync(HttpMethod.Get, url));
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData("true", true)]
        [InlineData("false", false)]
        public void GoneScriptUrlNotFound_IsReadFromLlFunctions(string setting, bool expected)
        {
            IConfigSource config = new IniConfigSource();
            config.AddConfig("Network").Set("ExternalHostNameForLSL", "127.0.0.1");
            config.Configs["Network"].Set("http_listener_port", m_server.Port);
            if (setting != null)
                config.AddConfig("LL-Functions").Set("GoneScriptUrlNotFound", setting);
            UrlModule module = new();

            module.Initialise(config);
            module.AddRegion(m_scene);

            Assert.Equal(expected, module.GoneScriptUrlNotFound);
            Assert.Equal(expected, m_server.GoneScriptUrlNotFound);
        }

        // Second Life answers a request nobody answers, and one whose URL is released while it waits, with the same 504 when
        // the time is up (measured on the main grid). OpenSimulator's status for it is 500.
        [Theory]
        [InlineData(false, false, 500, "Script timeout")]
        [InlineData(true, false, 500, "Script timeout")]
        [InlineData(false, true, 504, "Timed out waiting for response from internal server.")]
        [InlineData(true, true, 504, "Timed out waiting for response from internal server.")]
        public async Task ARequestTheScriptDoesNotAnswer_IsAnsweredWhenTheTimeIsUp(
            bool releaseTheUrl, bool secondLifeHttpIn, int expectedStatus, string expectedBody)
        {
            m_urlModule.ResponseTimeoutMs = 2000;
            m_urlModule.SecondLifeHttpIn = secondLifeHttpIn;
            string url = RequestUrl();
            if (releaseTheUrl)
                m_engine.PostEventHook += (_, _) => m_lslApi.llReleaseURL(url);
            System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();

            (int status, string body) = await SendAsync(HttpMethod.Get, url);

            Assert.Equal((expectedStatus, expectedBody), (status, body));
            Assert.True(waited.ElapsedMilliseconds >= 1500, $"answered after {waited.ElapsedMilliseconds} ms");
        }

        [Fact]
        public async Task LlHTTPResponse_ThenTheScriptGoes_StillSendsTheAnswer()
        {
            string url = RequestUrl();
            m_engine.PostEventHook += (_, evp) =>
            {
                m_lslApi.llHTTPResponse(evp.Params[0].ToString(), 200, "goodbye");
                m_urlModule.ScriptRemoved(m_scriptItem.ItemID);
            };

            Assert.Equal((200, "goodbye"), await SendAsync(HttpMethod.Get, url));
        }

        // Without [LL-Functions] SecondLifeHttpIn: decoded, as OpenSimulator has always given it.
        [Theory]
        [InlineData("a=1&b=2", "a=1&b=2")]
        [InlineData("name=Fish%20%26%20Chips%3D1", "name=Fish & Chips=1")]
        [InlineData("", "")]
        public async Task LlGetHTTPHeader_QueryStringWithoutTheSetting_IsDecoded(string sent, string expected)
        {
            Assert.Equal(expected, await QueryStringTheScriptSees(sent));
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("false", false)]
        [InlineData("true", true)]
        public void SecondLifeHttpIn_IsReadFromLlFunctions(string setting, bool expected)
        {
            IConfigSource config = new IniConfigSource();
            config.AddConfig("Network").Set("ExternalHostNameForLSL", "127.0.0.1");
            if (setting != null)
                config.AddConfig("LL-Functions").Set("SecondLifeHttpIn", setting);
            UrlModule module = new();

            module.Initialise(config);

            Assert.Equal(expected, module.SecondLifeHttpIn);
        }

        // With it, SL: "The text past the first "?" in the url" (https://wiki.secondlife.com/wiki/LlGetHTTPHeader).
        [Theory]
        [InlineData("a=1&b=2", "a=1&b=2")]
        [InlineData("name=Fish%20%26%20Chips%3D1", "name=Fish%20%26%20Chips%3D1")]
        [InlineData("a=1+2&a=3", "a=1+2&a=3")]
        [InlineData("flag&x=", "flag&x=")]
        [InlineData("who?=me", "who?=me")]
        [InlineData("", "")]
        public async Task LlGetHTTPHeader_QueryStringWithTheSetting_IsTheTextAsSent(string sent, string expected)
        {
            m_urlModule.SecondLifeHttpIn = true;

            Assert.Equal(expected, await QueryStringTheScriptSees(sent));
        }

        private async Task<string> QueryStringTheScriptSees(string sent)
        {
            string url = RequestUrl();
            string got = null;
            m_engine.PostEventHook += (_, evp) =>
            {
                string id = evp.Params[0].ToString();
                got = m_lslApi.llGetHTTPHeader(id, "x-query-string");
                m_lslApi.llHTTPResponse(id, 200, "ok");
            };

            await SendAsync(HttpMethod.Get, url + "/path" + (sent.Length > 0 ? "?" + sent : ""));

            return got;
        }

        private void AssertHttpResponse(string uri, string expectedResponse)
        {
            HttpWebRequest webRequest = (HttpWebRequest)WebRequest.Create(uri);

            using (HttpWebResponse webResponse = (HttpWebResponse)webRequest.GetResponse())
            {
                using (Stream stream = webResponse.GetResponseStream())
                {
                    using (StreamReader reader = new StreamReader(stream))
                    {
                        Assert.Equal(expectedResponse, reader.ReadToEnd());
                    }
                }
            }
        }
    }
}
