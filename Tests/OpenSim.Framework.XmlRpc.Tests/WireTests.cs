/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Nwc.XmlRpc;

namespace OpenSim.Framework.XmlRpc.Tests;

public class WireTests
{
    public static TheoryData<string> RequestNames => new(Cases.Requests);

    public static TheoryData<string> ResponseNames => new(Cases.Responses);

    private static string Write(XmlRpcSerializer serializer, object message)
    {
        using MemoryStream buffer = new();
        using (XmlTextWriter writer = new(buffer, new UTF8Encoding(false)))
            serializer.Serialize(writer, message);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static XmlRpcResponse Response(string name)
    {
        XmlRpcResponse response = new();
        if (name == "fault")
            response.SetFault(-32603, "boom");
        else
            response.Value = Cases.Response(name);
        return response;
    }

    private static XmlRpcRequest Request(string name)
    {
        var (method, parameter) = Cases.Request(name);
        return new XmlRpcRequest(method, new ArrayList { parameter });
    }

    private static XmlRpcResponse ReadResponse(string xml) => (XmlRpcResponse)new XmlRpcResponseDeserializer().Deserialize(xml);

    private static string Describe(XmlRpcResponse response)
        => (response.IsFault ? $"FAULT {response.FaultCode} {response.FaultString} " : "") + Cases.Describe(response.Value);

    private static string Describe(XmlRpcRequest request) => request.MethodName + " " + Cases.Describe((ArrayList)request.Params);

    // Element for element. Ignored: the declaration, <x /> against <x></x>, and the order of struct members, which
    // is not significant and follows Hashtable order, different in every process.
    private static void AssertSameXml(string expected, string actual)
    {
        static XElement Parse(string xml)
        {
            XElement root = XDocument.Parse(xml, LoadOptions.PreserveWhitespace).Root!;
            foreach (XElement element in root.DescendantsAndSelf().Where(e => !e.HasElements && e.Value.Length == 0))
                element.RemoveNodes();
            // Innermost first, so an outer struct is sorted after what it holds.
            foreach (XElement table in root.DescendantsAndSelf("struct").Reverse().ToList())
                table.ReplaceNodes(table.Elements("member").OrderBy(m => (string?)m.Element("name"), StringComparer.Ordinal).ToList());
            return root;
        }

        Assert.Equal(Parse(expected).ToString(SaveOptions.DisableFormatting), Parse(actual).ToString(SaveOptions.DisableFormatting));
    }

    [Theory]
    [MemberData(nameof(RequestNames))]
    public void ARequestIsWrittenAsTheReplacedLibraryWroteIt(string name)
    {
        AssertSameXml(Golden.Requests[name], Write(new XmlRpcRequestSerializer(), Request(name)));
    }

    [Theory]
    [MemberData(nameof(ResponseNames))]
    public void AResponseIsWrittenAsTheReplacedLibraryWroteIt(string name)
    {
        AssertSameXml(Golden.Responses[name], Write(new XmlRpcResponseSerializer(), Response(name)));
    }

    [Theory]
    [MemberData(nameof(RequestNames))]
    public void ARequestFromAPeerOnTheReplacedLibraryReadsTheSame(string name)
    {
        var read = (XmlRpcRequest)new XmlRpcRequestDeserializer().Deserialize(Golden.Requests[name]);

        Assert.Equal(Golden.RequestsRead[name], Describe(read));
        var written = (XmlRpcRequest)new XmlRpcRequestDeserializer().Deserialize(Write(new XmlRpcRequestSerializer(), Request(name)));
        Assert.Equal(Golden.RequestsRead[name], Describe(written));
    }

    [Theory]
    [MemberData(nameof(ResponseNames))]
    public void AResponseFromAPeerOnTheReplacedLibraryReadsTheSame(string name)
    {
        // empty_struct is the intended difference: see AnEmptyStructLosesNothing.
        if (name == "empty_struct")
            return;

        Assert.Equal(Golden.ResponsesRead[name], Describe(ReadResponse(Golden.Responses[name])));
        Assert.Equal(Golden.ResponsesRead[name], Describe(ReadResponse(Write(new XmlRpcResponseSerializer(), Response(name)))));
    }

    [Theory]
    [MemberData(nameof(ResponseNames))]
    public void IndentationDoesNotChangeWhatIsRead(string name)
    {
        string compact = Golden.Responses[name];
        string indented = XDocument.Parse(compact, LoadOptions.PreserveWhitespace).Root!.ToString();
        // XDocument rewrites line endings inside strings, so both sides are read from its output.
        string unindented = XDocument.Parse(compact, LoadOptions.PreserveWhitespace).Root!.ToString(SaveOptions.DisableFormatting);

        Assert.Equal(Describe(ReadResponse(unindented)), Describe(ReadResponse(indented)));
    }

    [Fact]
    public void AnEmptyStructLosesNothing()
    {
        const string expected = "{after=\"A\",before=\"B\",rows=[\"one\",{},\"two\"],x={}}";

        // What the replaced library wrote, <struct />, and what its own reader lost from it.
        Assert.Contains("<struct />", Golden.Responses["empty_struct"]);
        Assert.NotEqual(expected, Golden.ResponsesRead["empty_struct"]);
        Assert.Equal(expected, Describe(ReadResponse(Golden.Responses["empty_struct"])));

        // Peers still on that library read <struct></struct> correctly.
        string written = Write(new XmlRpcResponseSerializer(), Response("empty_struct"));
        Assert.DoesNotContain("<struct />", written);
        Assert.Equal(expected, Describe(ReadResponse(written)));
    }

    [Fact]
    public void AFaultKeepsItsCodeAndText()
    {
        XmlRpcResponse read = ReadResponse(Write(new XmlRpcResponseSerializer(), new XmlRpcResponse(-32601, "not found")));

        Assert.True(read.IsFault);
        Assert.Equal(-32601, read.FaultCode);
        Assert.Equal("not found", read.FaultString);
    }

    [Fact]
    public void GenericContainersAreWrittenAsContainersNotTypeNames()
    {
        XmlRpcResponse response = new()
        {
            Value = new Dictionary<string, object> { ["list"] = new List<object> { 1, new List<string> { "s" } } }
        };

        string written = Write(new XmlRpcResponseSerializer(), response);

        Assert.DoesNotContain("System.", written);
        Assert.Equal("{list=[Int32 1,[\"s\"]]}", Describe(ReadResponse(written)));
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("nb-NO")]
    public void NumbersAndDatesDoNotFollowTheThreadCulture(string culture)
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);

            AssertSameXml(Golden.Responses["types"], Write(new XmlRpcResponseSerializer(), Response("types")));
            Assert.Equal(Golden.ResponsesRead["types"], Describe(ReadResponse(Golden.Responses["types"])));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    private static string Member(string value) => "<methodResponse><params><param><value><struct><member><name>a</name>" + value
        + "</member><member><name>z</name><value><string>n</string></value></member></struct></value></param></params></methodResponse>";

    [Theory]
    [InlineData("<value>text</value>", "{a=\"text\",z=\"n\"}")]
    [InlineData("<value/>", "{a=null,z=\"n\"}")]
    [InlineData("<value><string/></value>", "{a=null,z=\"n\"}")]
    [InlineData("<value><string>  </string></value>", "{a=null,z=\"n\"}")]
    [InlineData("<value><![CDATA[a]]></value>", "{a=null,z=\"n\"}")]
    [InlineData("<value><array><data/></array></value>", "{a=[],z=\"n\"}")]
    [InlineData("<value><array/></value>", "{a=[],z=\"n\"}")]
    [InlineData("<value><base64></base64></value>", "{a=bytes,z=\"n\"}")]
    [InlineData("<value><base64/></value>", "{a=null,z=\"n\"}")]
    [InlineData("<value><nil/></value>", "{a=null,z=\"n\"}")]
    [InlineData("<value><i8>5</i8></value>", "{a=\"5\",z=\"n\"}")]
    [InlineData("<value><int>5</int></value>", "{a=Int32 5,z=\"n\"}")]
    public void InputFromOtherPeersIsRead(string value, string expected)
    {
        Assert.Equal(expected, Describe(ReadResponse(Member(value))));
    }

    // Badly typed values that the old library read. Each expectation is what the old library returned for the same document.
    [Theory]
    [InlineData("<value><boolean>1</boolean></value>", "{a=Boolean True,z=\"n\"}")]
    [InlineData("<value><boolean> 1 </boolean></value>", "{a=Boolean True,z=\"n\"}")]
    [InlineData("<value><boolean>2</boolean></value>", "{a=\"2\",z=\"n\"}")]
    [InlineData("<value><int> 5 </int></value>", "{a=Int32 5,z=\"n\"}")]
    [InlineData("<value><i4>+5</i4></value>", "{a=Int32 5,z=\"n\"}")]
    [InlineData("<value><int>-0</int></value>", "{a=Int32 0,z=\"n\"}")]
    [InlineData("<value><double>1,5</double></value>", "{a=Double 15,z=\"n\"}")]
    [InlineData("<value><double>1e3</double></value>", "{a=Double 1000,z=\"n\"}")]
    [InlineData("<value><double>NaN</double></value>", "{a=Double NaN,z=\"n\"}")]
    [InlineData("<value><foo>x</foo></value>", "{a=\"x\",z=\"n\"}")]
    public void BadlyTypedValuesAreReadAsTheOldLibraryReadThem(string value, string expected)
    {
        Assert.Equal(expected, Describe(ReadResponse(Member(value))));
        Assert.Equal(expected.Replace("{a=", "").Replace(",z=\"n\"}", ""),
            Describe(ReadResponse("<methodResponse><params><param>" + value + "</param></params></methodResponse>")));
    }

    [Theory]
    [InlineData("<value><boolean>true</boolean></value>")]
    [InlineData("<value><boolean>TRUE</boolean></value>")]
    [InlineData("<value><boolean></boolean></value>")]
    [InlineData("<value><int>5.0</int></value>")]
    [InlineData("<value><int>2147483648</int></value>")]
    [InlineData("<value><double>abc</double></value>")]
    [InlineData("<value><double></double></value>")]
    [InlineData("<value><dateTime.iso8601>2026-12-11T10:00:00</dateTime.iso8601></value>")]
    [InlineData("<value><dateTime.iso8601>2026-12-11T10:00:00Z</dateTime.iso8601></value>")]
    [InlineData("<value><dateTime.iso8601></dateTime.iso8601></value>")]
    [InlineData("<value><base64>!!!</base64></value>")]
    public void ValuesTheOldLibraryRefusedAreStillRefused(string value)
    {
        Assert.ThrowsAny<Exception>(() => ReadResponse(Member(value)));
    }

    [Theory]
    [InlineData("<value><boolean>true</boolean></value>")]
    [InlineData("<value><int></int></value>")]
    [InlineData("<value><i4>x</i4></value>")]
    [InlineData("<value><dateTime.iso8601>bad</dateTime.iso8601></value>")]
    public void AValueThatIsNotItsDeclaredTypeIsRefused(string value)
    {
        Assert.ThrowsAny<Exception>(() => ReadResponse(Member(value)));
    }

    [Theory]
    [InlineData("junk")]
    [InlineData("")]
    [InlineData("<methodResponse>")]
    [InlineData("<!DOCTYPE x [<!ENTITY e \"boo\">]><methodResponse><params><param><value>&e;</value></param></params></methodResponse>")]
    public void ADocumentThatCannotBeReadIsRefused(string xml)
    {
        Assert.ThrowsAny<XmlException>(() => ReadResponse(xml));
    }

    [Fact]
    public void AReplyWithNeitherParameterNorFaultIsNull()
    {
        Assert.Null(new XmlRpcResponseDeserializer().Deserialize("<methodResponse><params/></methodResponse>"));
    }

    [Fact]
    public void DeepNestingIsReadWithoutRecursion()
    {
        const int depth = 20000;
        string xml = "<methodResponse><params><param><value>"
            + string.Concat(Enumerable.Repeat("<array><data><value>", depth))
            + string.Concat(Enumerable.Repeat("</value></data></array>", depth))
            + "</value></param></params></methodResponse>";

        Assert.IsType<ArrayList>(ReadResponse(xml).Value);
    }

    private sealed class Peer(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string Body = "";
        public string Headers = "";

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using MemoryStream body = new();
            request.Content!.CopyTo(body, null, cancellationToken);
            Body = Encoding.UTF8.GetString(body.ToArray());
            Headers = request.Headers.ToString() + request.Content.Headers.ToString();
            return new HttpResponseMessage(status) { Content = new StringContent(Golden.Responses["verify_agent"]) };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(Send(request, cancellationToken));
        }
    }

    [Fact]
    public async Task SendAndSendAsyncPostTheSameCallAndReadTheReply()
    {
        Peer sync = new();
        Peer async = new();
        XmlRpcRequest request = Request("verify_agent");
        using HttpClient syncClient = new(sync);
        using HttpClient asyncClient = new(async);

        XmlRpcResponse first = request.Send("http://example.org/", syncClient);
        XmlRpcResponse second = await request.SendAsync("http://example.org/", asyncClient, TestContext.Current.CancellationToken);

        Assert.Equal("{result=\"True\"}", Describe(first));
        Assert.Equal(Describe(first), Describe(second));
        AssertSameXml(Golden.Requests["verify_agent"], sync.Body);
        Assert.Equal(sync.Body, async.Body);
        // HttpHeaders.ToString ends each line with the platform's newline.
        Assert.Contains("Content-Type: text/xml" + Environment.NewLine, sync.Headers);
        Assert.Contains("Connection: Keep-Alive", sync.Headers);
    }

    // The overload that takes no client goes over a real socket.
    [Fact]
    public async Task SendWithoutAClientPostsTheCallAndReadsTheReply()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        CancellationToken cancel = TestContext.Current.CancellationToken;
        Task<string> server = ServeOnce();
        string url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

        XmlRpcResponse response = await Task.Run(() => Request("verify_agent").Send(url, 15000), cancel);

        Assert.Equal("{result=\"True\"}", Describe(response));
        Assert.StartsWith("POST / HTTP/1.1", await server);

        async Task<string> ServeOnce()
        {
            using TcpClient client = await listener.AcceptTcpClientAsync(cancel);
            using NetworkStream stream = client.GetStream();
            StringBuilder received = new();
            byte[] chunk = new byte[4096];
            while (!received.ToString().Contains("</methodCall>"))
            {
                int count = await stream.ReadAsync(chunk, cancel);
                Assert.NotEqual(0, count);
                received.Append(Encoding.ASCII.GetString(chunk, 0, count));
            }
            byte[] body = Encoding.UTF8.GetBytes(Golden.Responses["verify_agent"]);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/xml\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), cancel);
            await stream.WriteAsync(body, cancel);
            return received.ToString();
        }
    }

    [Fact]
    public async Task AnHttpErrorStatusThrows()
    {
        using HttpClient client = new(new Peer(HttpStatusCode.InternalServerError));
        XmlRpcRequest request = Request("verify_agent");

        Assert.Throws<HttpRequestException>(() => request.Send("http://example.org/", client));
        await Assert.ThrowsAsync<HttpRequestException>(
            () => request.SendAsync("http://example.org/", client, TestContext.Current.CancellationToken));
    }
}
