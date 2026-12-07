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

using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Services.Base;
using OpenSim.Services.Interfaces;
using Nini.Config;
using Microsoft.Extensions.Logging;

namespace OpenSim.Server.Handlers.BakedTextures;

public class XBakes : ServiceBase, IBakedTextureService
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger( MethodBase.GetCurrentMethod().DeclaringType);

    protected string m_FSBase;

    public XBakes(IConfigSource config) : base(config)
    {
        MainConsole.Instance.Commands.AddCommand("fs", false,
                "delete bakes", "delete bakes <ID>",
                "Delete agent's baked textures from server",
                HandleDeleteBakes);

        IConfig assetConfig = config.Configs["BakedTextureService"];
        if (assetConfig == null)
        {
            throw new Exception("No BakedTextureService configuration");
        }

        m_FSBase = assetConfig.GetString("BaseDirectory", string.Empty);
        if (m_FSBase.Length == 0)
        {
            m_log.LogError("[BAKES]: BaseDirectory not specified");
            throw new Exception("Configuration error");
        }

        m_log.LogInformation("[BAKES]: XBakes service enabled");
    }

    public byte[] Get(string id)
    {
        string diskFile = DiskFile(id);
        if (diskFile is null)
            return Array.Empty<byte>();

        try
        {
            byte[] content = File.ReadAllBytes(diskFile);
            return content;
        }
        catch
        {
        }
        return Array.Empty<byte>();
    }

    public void Store(string id, byte[] data, int dataLength)
    {
        string diskFile = DiskFile(id);
        if (diskFile is null)
        {
            m_log.LogWarning("[BAKES]: bakes not stored: the id is not a UUID");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(diskFile));

        File.Delete(diskFile);
        using (FileStream fs = File.Create(diskFile))
            fs.Write(data, 0, dataLength);
    }

    private void HandleDeleteBakes(string module, string[] args)
    {
        if (args.Length < 3)
        {
            MainConsole.Instance.Output("Syntax: delete bakes <ID>");
            return;
        }

        string diskFile = DiskFile(args[2]);
        if (diskFile is null)
        {
            MainConsole.Instance.Output("Syntax: delete bakes <ID>, where ID is a UUID");
            return;
        }

        if (File.Exists(diskFile))
        {
            File.Delete(diskFile);
            MainConsole.Instance.Output("Bakes deleted");
            return;
        }
        MainConsole.Instance.Output("Bakes not found");
    }

    /// <summary>
    /// The cache file for a bake id, or null when the id is not a UUID. Ids are agent UUIDs (XBakesModule sends
    /// <c>UUID.ToString()</c>). The file is named from the UUID's canonical form, so it is always below BaseDirectory;
    /// the final check keeps that true whatever HashToFile builds.
    /// </summary>
    private string DiskFile(string id)
    {
        if (!UUID.TryParse(id, out UUID uuid))
            return null;

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(m_FSBase)) + Path.DirectorySeparatorChar;
        string diskFile = Path.GetFullPath(Path.Combine(root, HashToFile(uuid.ToString())));
        return diskFile.StartsWith(root, StringComparison.Ordinal) ? diskFile : null;
    }

    public string HashToPath(string hash)
    {
        return Path.Combine(hash.Substring(0, 2),
               Path.Combine(hash.Substring(2, 2),
               Path.Combine(hash.Substring(4, 2),
               hash.Substring(6, 4))));
    }

    public string HashToFile(string hash)
    {
        return Path.Combine(HashToPath(hash), hash);
    }
}
