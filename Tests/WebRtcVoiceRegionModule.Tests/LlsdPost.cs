/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using OpenMetaverse.StructuredData;
using OpenSim.Framework.Servers.HttpServer;

namespace osWebRtcVoice.Tests
{
    /// <summary>A POST carrying an LLSD XML body, as the viewer sends to a capability.</summary>
    internal sealed class LlsdPost : IOSHttpRequest
    {
        public LlsdPost(OSDMap body)
        {
            InputStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(OSDParser.SerializeLLSDXmlString(body)));
        }
        public string HttpMethod => "POST";
        public Uri Url => new Uri("http://sim.example.org/cap");
        public string RawUrl => "/cap";
        public string UriPath => "/cap";
        public Stream InputStream { get; set; }
        public System.Collections.Specialized.NameValueCollection Headers { get; } = new();
        public bool HasEntityBody => true;
        public long ContentLength => InputStream.Length;
        public long ContentLength64 => InputStream.Length;
        public string ContentType => "application/llsd+xml";
        public string[] AcceptTypes => Array.Empty<string>();
        public System.Text.Encoding ContentEncoding => System.Text.Encoding.UTF8;
        public bool IsSecured => false;
        public bool KeepAlive => false;
        public System.Collections.Specialized.NameValueCollection QueryString => throw new NotImplementedException();
        public System.Collections.Hashtable Query => throw new NotImplementedException();
        public HashSet<string> QueryFlags => throw new NotImplementedException();
        public Dictionary<string, string> QueryAsDictionary => throw new NotImplementedException();
        public IPEndPoint RemoteIPEndPoint => new(IPAddress.Parse("192.0.2.1"), 1);
        public IPEndPoint LocalIPEndPoint => new(IPAddress.Parse("192.0.2.2"), 2);
        public string UserAgent => "test";
        public double ArrivalTS => 0;
    }
}
