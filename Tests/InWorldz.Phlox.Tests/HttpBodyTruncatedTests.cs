/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using OpenMetaverse;
using OpenSim.Region.Framework.Interfaces;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// http_response's metadata holds HTTP_BODY_TRUNCATED (0) and where the body was cut, in bytes, and is empty for a whole
/// body (https://wiki.secondlife.com/wiki/Http_response).
/// </summary>
// The HTTP module is an in-memory fake that answers every request at once; no process-wide state.
public class HttpBodyTruncatedTests
{
    private sealed class Answer : IHttpServiceRequest
    {
        public int Status => 200;
        public string ResponseBody => "body";
        public int BodyTruncatedAt { get; init; }
        public bool Finished => true;
        public UUID ItemID { get; set; }
        public uint LocalID { get; set; }
        public UUID ReqID { get; set; }
        public void Process() { }
        public void SendRequest() { }
        public void Stop() { }
    }

    private sealed class AnsweringHttp(int cutAt) : IHttpRequestModule
    {
        private readonly ConcurrentQueue<IHttpServiceRequest> m_completed = new();
        public UUID MakeHttpRequest(string url, string parameters, string body) => UUID.Zero;
        public UUID StartHttpRequest(uint localID, UUID itemID, string url, List<string> parameters, Dictionary<string, string> headers, string body)
        {
            var answer = new Answer { ItemID = itemID, LocalID = localID, ReqID = UUID.Random(), BodyTruncatedAt = cutAt };
            m_completed.Enqueue(answer);
            return answer.ReqID;
        }
        public void StopHttpRequest(uint localID, UUID itemID) { }
        public IHttpServiceRequest GetNextCompletedRequest() => m_completed.TryDequeue(out var r) ? r : null;
        public void RemoveCompletedRequest(UUID id) { }
        public bool CheckThrottle(uint localID, UUID ownerID) => true;
        public bool CheckAllowed(Uri url) => true;
    }

    [Theory]
    [InlineData(2048, "metadata=0,2048")]
    [InlineData(-1, "metadata=")]
    public void HttpResponse_Metadata_SaysWhereTheBodyWasCut(int cutAt, string expected)
    {
        using var h = new SchedulerHarness();
        h.Scene.RegisterModuleInterface<IHttpRequestModule>(new AnsweringHttp(cutAt));

        h.RezScript("default { state_entry() { llHTTPRequest(\"http://example.org/\", [], \"\"); } " +
                    "http_response(key id, integer st, list m, string b) { llSay(0, \"metadata=\" + llList2CSV(m)); } }");
        h.PumpUntil(() => h.Said.Any(s => s.StartsWith("metadata=")));

        Assert.Contains(expected.Replace(",", ", "), h.Said);
    }
}
