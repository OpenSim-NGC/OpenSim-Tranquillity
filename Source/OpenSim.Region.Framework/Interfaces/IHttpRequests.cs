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

using OpenMetaverse;

namespace OpenSim.Region.Framework.Interfaces;

public enum HttpRequestConstants
{
    HTTP_METHOD = 0,
    HTTP_MIMETYPE = 1,
    HTTP_BODY_MAXLENGTH = 2,
    HTTP_VERIFY_CERT = 3,
    HTTP_VERBOSE_THROTTLE = 4,
    HTTP_CUSTOM_HEADER = 5,
    HTTP_PRAGMA_NO_CACHE = 6,
    HTTP_USER_AGENT = 7,
    HTTP_ACCEPT = 8,
    HTTP_EXTENDED_ERROR = 9
}

/// <summary>
/// What HTTP_USER_AGENT may be. The value is added to the request's User-Agent line, so it is checked here as
/// HTTP_MIMETYPE is.
/// </summary>
public static class HttpRequestUserAgent
{
    public const string InvalidMessage = "HTTP_USER_AGENT may not contain spaces or control characters";

    /// <summary>
    /// Printable ASCII without spaces: SL refuses "My Script Name/1.0" with a script error
    /// (https://wiki.secondlife.com/wiki/LlHTTPRequest).
    /// </summary>
    public static bool IsValid(string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        foreach (char c in value)
        {
            if (c <= ' ' || c > '~')
                return false;
        }
        return true;
    }
}

/// <summary>
/// What HTTP_MIMETYPE may be. The value becomes the request's Content-Type line as given, so it is checked here
/// rather than trusted: a line break in it would add header lines of the script's choosing.
/// </summary>
public static class HttpRequestMimeType
{
    public const string InvalidMessage = "HTTP_MIMETYPE is not a valid media type";

    /// <summary>
    /// A media type with optional parameters: type "/" subtype (RFC 9110 tokens), optional whitespace, then either
    /// nothing or ";" and the parameters. No control character anywhere (CR and LF included; a tab is allowed).
    /// </summary>
    public static bool IsValid(string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        foreach (char c in value)
        {
            if (char.IsControl(c) && c != '\t')
                return false;
        }

        int i = 0;
        if (!SkipToken(value, ref i) || i >= value.Length || value[i] != '/')
            return false;
        i++;
        if (!SkipToken(value, ref i))
            return false;

        while (i < value.Length && (value[i] == ' ' || value[i] == '\t'))
            i++;

        return i == value.Length || value[i] == ';';
    }

    private static bool SkipToken(string value, ref int i)
    {
        int start = i;
        while (i < value.Length && IsTokenChar(value[i]))
            i++;
        return i > start;
    }

    private static bool IsTokenChar(char c)
    {
        return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
            "!#$%&'*+-.^_`|~".IndexOf(c) >= 0;
    }
}

/// <summary>
/// The initial status of the request before it is placed on the wire.
/// </summary>
/// <remarks>
/// The request may still fail later on, in which case the normal HTTP status is set.
/// </remarks>
[Flags]
public enum HttpInitialRequestStatus
{
    OK = 1,
    DISALLOWED_BY_FILTER = 2
}

public interface IHttpServiceRequest : IServiceRequest
{
    int Status { get; }
    string ResponseBody { get; }

    /// <summary>
    /// Where the response body was cut, in bytes, or -1 when all of it is in <see cref="ResponseBody"/>: the value of
    /// HTTP_BODY_TRUNCATED in http_response's metadata (https://wiki.secondlife.com/wiki/Http_response).
    /// </summary>
    int BodyTruncatedAt => -1;
}

public interface IHttpRequestModule
{
    UUID MakeHttpRequest(string url, string parameters, string body);
    /// <summary>
    /// Starts the http request.
    /// </summary>
    /// <remarks>
    /// This is carried out asynchronously unless it fails initial checks.  Results are fetched by the script engine
    /// HTTP requests module to be distributed back to scripts via a script event.
    /// </remarks>
    /// <returns>The ID of the request.  If the requested could not be performed then this is UUID.Zero</returns>
    /// <param name="localID">Local ID of the object containing the script making the request.</param>
    /// <param name="itemID">Item ID of the script making the request.</param>
    /// <param name="url">Url to request.</param>
    /// <param name="parameters">LSL parameters for the request.</param>
    /// <param name="headers">Extra headers for the request.</param>
    /// <param name="body">Body of the request.</param>
    /// </param>

    UUID StartHttpRequest(uint localID, UUID itemID, string url, List<string> parameters, Dictionary<string, string> headers, string body);

    /// <summary>
    /// Stop and remove all http requests for the given script.
    /// </summary>
    /// <param name='id'></param>
    void StopHttpRequest(uint m_localID, UUID m_itemID);
    IHttpServiceRequest GetNextCompletedRequest();
    void RemoveCompletedRequest(UUID id);
    bool CheckThrottle(uint localID, UUID onerID);
    bool CheckAllowed(Uri url);

    /// <summary>
    /// [LL-Functions] HttpAcceptAndUserAgent: whether HTTP_ACCEPT and HTTP_USER_AGENT do anything. When not, a script engine
    /// leaves their values unchecked and the request goes out as if they were not given.
    /// </summary>
    bool AcceptAndUserAgent => true;
}
