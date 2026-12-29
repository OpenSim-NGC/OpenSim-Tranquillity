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

using System.Net;
using Nini.Config;

namespace OpenSim.Framework;

public class NetworkServersInfo
{
    public uint HttpListenerPort = ConfigSettings.DefaultRegionHttpPort;
    public bool secureInventoryServer = false;
    public bool isSandbox;
    public bool HttpUsesSSL = false;
    public string HttpSSLCN = "";
    public string HttpSSLCertPath = "";
    public string HttpSSLCNCertPass = "";
    public string HttpSSLCertKeyPath = "";
    public uint httpSSLPort = 9001;

    /// <summary>
    /// The address every HTTP and HTTPS listener of the process binds to: <c>[Network] bind_ip_address</c>.
    /// Default: every interface (<see cref="IPAddress.Any"/>).
    /// </summary>
    public IPAddress HttpListenerAddress = IPAddress.Any;

    // "Out of band" managemnt https
    public bool ssl_listener = false;
    public bool ssl_external = false;
    public uint https_port = 0;
    public string cert_path = String.Empty;
    public string cert_pass = String.Empty;
    public string cert_key_path = String.Empty;

    public NetworkServersInfo()
    {
    }

    public NetworkServersInfo(uint defaultHomeLocX, uint defaultHomeLocY)
    {
    }

    public void loadFromConfiguration(IConfigSource config)
    {
        HttpListenerPort =
            (uint) config.Configs["Network"].GetInt("http_listener_port", (int) ConfigSettings.DefaultRegionHttpPort);
        HttpListenerAddress = ParseBindAddress(config.Configs["Network"].GetString("bind_ip_address", string.Empty));
        httpSSLPort =
            (uint)config.Configs["Network"].GetInt("http_listener_sslport", ((int)ConfigSettings.DefaultRegionHttpPort+1));
        HttpUsesSSL = config.Configs["Network"].GetBoolean("http_listener_ssl", false);
        HttpSSLCN = config.Configs["Network"].GetString("http_listener_cn", "localhost");
        HttpSSLCertPath = config.Configs["Network"].GetString("http_listener_cert_path", HttpSSLCertPath);
        HttpSSLCNCertPass = config.Configs["Network"].GetString("http_listener_cert_pass", HttpSSLCNCertPass);
        HttpSSLCertKeyPath = config.Configs["Network"].GetString("http_listener_cert_key_path", HttpSSLCertKeyPath);

        // "Out of band management https"
        ssl_listener = config.Configs["Network"].GetBoolean("https_listener",false);
        ssl_external = config.Configs["Network"].GetBoolean("https_external",false);
        // The certificate also lets the HTTP ports take HTTPS
        cert_path = config.Configs["Network"].GetString("cert_path",String.Empty);
        cert_pass = config.Configs["Network"].GetString("cert_pass",String.Empty);
        cert_key_path = config.Configs["Network"].GetString("cert_key_path", String.Empty);
        if( ssl_listener)
        {
            https_port = (uint)config.Configs["Network"].GetInt("https_port", 0);
        }
    }

    /// <summary>
    /// Reads <c>[Network] bind_ip_address</c>: an IPv4 or IPv6 address, such as <c>127.0.0.1</c> to accept
    /// connections from this machine only. Empty means every interface. Anything else is refused, so that a
    /// mistyped address never leaves the server listening more widely than intended.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not empty and not an IP address.</exception>
    public static IPAddress ParseBindAddress(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return IPAddress.Any;
        if (IPAddress.TryParse(value.Trim(), out IPAddress address))
            return address;
        throw new ArgumentException(
            $"[Network] bind_ip_address \"{value}\" is not an IP address. Give an IPv4 or IPv6 address, or leave it empty for every interface.");
    }
}
