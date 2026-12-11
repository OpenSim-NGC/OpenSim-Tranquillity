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
using Microsoft.Extensions.Logging;

namespace OpenSim.Framework;

public sealed class PluginDiscoveryCapabilities
{
    public bool SupportsAddinRegistryMetadata { get; }

    public PluginDiscoveryCapabilities(bool supportsAddinRegistryMetadata)
    {
        SupportsAddinRegistryMetadata = supportsAddinRegistryMetadata;
    }
}

/// <summary>
/// Abstraction for plugin discovery backends.
/// </summary>
public interface IPluginDiscovery : IDisposable
{
    PluginDiscoveryCapabilities Capabilities { get; }
    void Initialize(string pluginDirectory);
    IReadOnlyList<PluginExtensionNode> GetExtensionNodes(string extensionPoint, Type requiredTypeHint = null);
    int GetExtensionNodeCount(string extensionPoint, Type requiredTypeHint = null);
}

public static class PluginDiscoveryFactory
{
    public static IPluginDiscovery Create(ILogger log)
    {
        log.LogInformation("[PLUGINS]: Using DotNetCorePlugins discovery backend");
        return new DotNetCorePluginsDiscovery(log);
    }
}

public class DotNetCorePluginsDiscovery : IPluginDiscovery
{
    private readonly ILogger m_log;
    private string m_pluginDirectory = ".";
    private Type m_cachedRequiredType;
    private List<Assembly> m_assemblies = new List<Assembly>();
    private PluginRegistry m_registeredPlugins = new PluginRegistry();
    private int m_lastScannedAssemblyCount;
    private int m_lastSkippedAssemblyCount;
    private int m_lastLoadFailureCount;

    // What discovery has loaded in this process, by DLL and by the set of assemblies shared with the host. Every
    // DLL a scan probes gets a load context of its own and those contexts are never freed, so a scan that loads
    // a DLL again costs memory that is never returned. A later scan of the same file against the same shared
    // assemblies uses the copy already loaded; the loaders stay referenced here for the life of the process.
    private static readonly object s_loadedLock = new object();
    private static readonly Dictionary<LoadedKey, Assembly> s_loadedAssemblies = new Dictionary<LoadedKey, Assembly>();
    private static readonly List<McMaster.NETCore.Plugins.PluginLoader> s_loaders = new List<McMaster.NETCore.Plugins.PluginLoader>();

    private readonly record struct LoadedKey(string Path, long Length, long LastWriteTicks, string SharedAssemblies);
    private static readonly string[] s_skippedAssemblyPrefixes =
    {
        "System.",
        "Microsoft.",
        "Autofac",
        "BouncyCastle",
        "BulletXNA",
        "C5",
        "CoreJ2K",
        "DotNetOpenId",
        "ICSharpCode",
        "LukeSkywalker",
        "MailKit",
        "McMaster.NETCore.Plugins",
        "MimeKit",
        "MySqlConnector",
        "NDesk.Options",
        "netcd",
        "Nini",
        "Npgsql",
        "OpenMetaverse",
        "RestSharp",
        "SkiaSharp",
        "SmartThreadPool",
        "Warp3D",
        "xmlrpc"
    };

    public PluginDiscoveryCapabilities Capabilities { get; } =
        new PluginDiscoveryCapabilities(supportsAddinRegistryMetadata: false);

    public DotNetCorePluginsDiscovery(ILogger log)
    {
        m_log = log;
    }

    public void Initialize(string pluginDirectory)
    {
        m_pluginDirectory = string.IsNullOrWhiteSpace(pluginDirectory) ? "." : pluginDirectory;
        m_cachedRequiredType = null;
        m_assemblies = new List<Assembly>();
        m_registeredPlugins = new PluginRegistry();
    }

    public IReadOnlyList<PluginExtensionNode> GetExtensionNodes(string extensionPoint, Type requiredTypeHint = null)
    {
        List<PluginExtensionNode> nodes = new List<PluginExtensionNode>();
        HashSet<string> seenTypes = new HashSet<string>(StringComparer.Ordinal);

        if (requiredTypeHint == null)
        {
            m_log.LogWarning("[PLUGINS]: DotNetCorePlugins discovery for {0} requires a plugin type hint.", extensionPoint);
            return nodes;
        }

        IReadOnlyList<PluginDescriptor> explicitRegistrations =
            m_registeredPlugins.GetPlugins(extensionPoint);

        int explicitCount = 0;
        int reflectionCount = 0;

        if (explicitRegistrations.Count > 0)
        {
            foreach (PluginDescriptor descriptor in explicitRegistrations)
            {
                Type type = descriptor.PluginType;

                if (type == null || type.IsAbstract || type.IsInterface)
                    continue;

                if (!requiredTypeHint.IsAssignableFrom(type))
                    continue;

                Assembly assembly = type.Assembly;
                string provider = assembly.GetName().Name ?? string.Empty;
                string path = string.IsNullOrEmpty(assembly.Location)
                    ? provider
                    : string.Format("{0}:{1}", assembly.Location, type.FullName);

                nodes.Add(new PluginExtensionNode(
                    descriptor.Id ?? type.Name,
                    provider,
                    path,
                    type,
                    () => Activator.CreateInstance(type, true)));

                seenTypes.Add(type.AssemblyQualifiedName ?? type.FullName ?? type.Name);
                explicitCount++;
            }
        }

        foreach (Assembly assembly in GetAssemblies(requiredTypeHint))
        {
            foreach (Type type in GetLoadableTypes(assembly))
            {
                if (type.IsAbstract || type.IsInterface)
                    continue;

                if (!requiredTypeHint.IsAssignableFrom(type))
                    continue;

                string typeKey = type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
                if (seenTypes.Contains(typeKey))
                    continue;

                string provider = assembly.GetName().Name ?? string.Empty;
                string path = string.IsNullOrEmpty(assembly.Location)
                    ? provider
                    : string.Format("{0}:{1}", assembly.Location, type.FullName);

                nodes.Add(new PluginExtensionNode(
                    type.Name,
                    provider,
                    path,
                    type,
                    () => Activator.CreateInstance(type, true)));

                seenTypes.Add(typeKey);
                reflectionCount++;
            }
        }

        m_log.LogInformation(
            "[PLUGINS]: Discovery summary [{0}] scanned={1}, skipped={2}, loadFailures={3}, code={4}, reflected={5}, candidates={6} using {7}",
            extensionPoint,
            m_lastScannedAssemblyCount,
            m_lastSkippedAssemblyCount,
            m_lastLoadFailureCount,
            explicitCount,
            reflectionCount,
            nodes.Count,
            nameof(DotNetCorePluginsDiscovery));

        return nodes;
    }

    public int GetExtensionNodeCount(string extensionPoint, Type requiredTypeHint = null)
    {
        return GetExtensionNodes(extensionPoint, requiredTypeHint).Count;
    }

    public void Dispose()
    {
        m_cachedRequiredType = null;
        m_assemblies.Clear();
    }

    private IReadOnlyList<Assembly> GetAssemblies(Type requiredTypeHint)
    {
        if (m_cachedRequiredType == requiredTypeHint && m_assemblies.Count > 0)
            return m_assemblies;

        m_cachedRequiredType = requiredTypeHint;
        m_assemblies.Clear();
        m_registeredPlugins.Clear();
        m_lastScannedAssemblyCount = 0;
        m_lastSkippedAssemblyCount = 0;
        m_lastLoadFailureCount = 0;

        if (!Directory.Exists(m_pluginDirectory))
        {
            m_log.LogWarning("[PLUGINS]: Plugin discovery directory does not exist: {0}", m_pluginDirectory);
            return m_assemblies;
        }

        Type[] sharedTypes = BuildSharedTypes(requiredTypeHint);
        Dictionary<string, Assembly> sharedAssemblies = new(StringComparer.OrdinalIgnoreCase);
        foreach (Type type in sharedTypes)
            sharedAssemblies[type.Assembly.GetName().Name] = type.Assembly;
        string sharedKey = string.Join("|", sharedAssemblies.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

        foreach (string dllPath in Directory.GetFiles(m_pluginDirectory, "*.dll", SearchOption.TopDirectoryOnly))
        {
            m_lastScannedAssemblyCount++;

            if (!ShouldProbeAssembly(dllPath, requiredTypeHint))
            {
                m_lastSkippedAssemblyCount++;
                continue;
            }

            // Sharing a dependency does not share a plugin's main assembly. Reuse the
            // host copy of explicit contracts (including the script HTTP request type).
            // Other modules need their own load context for private companions such as Jolt diagnostics.
            if (sharedAssemblies.TryGetValue(Path.GetFileNameWithoutExtension(dllPath), out Assembly hostCopy))
            {
                m_assemblies.Add(hostCopy);
                continue;
            }

            try
            {
                string assemblyPath = Path.IsPathRooted(dllPath)? dllPath : Path.GetFullPath(dllPath);

                FileInfo file = new FileInfo(assemblyPath);
                LoadedKey key = new LoadedKey(
                    assemblyPath.ToLowerInvariant(), file.Length, file.LastWriteTimeUtc.Ticks, sharedKey);

                lock (s_loadedLock)
                {
                    if (!s_loadedAssemblies.TryGetValue(key, out Assembly loaded))
                    {
                        McMaster.NETCore.Plugins.PluginLoader loader =
                            McMaster.NETCore.Plugins.PluginLoader.CreateFromAssemblyFile(
                                assemblyPath,
                                sharedTypes: sharedTypes,
                                config => {
                                    config.IsLazyLoaded = true;
                                    config.PreferSharedTypes = true;
                                }
                                );

                        loaded = loader.LoadDefaultAssembly();
                        s_loaders.Add(loader);
                        s_loadedAssemblies[key] = loaded;
                    }

                    m_assemblies.Add(loaded);
                }
            }
            catch (BadImageFormatException)
            {
                // Ignore native or incompatible binaries.
            }
            catch (Exception e)
            {
                m_lastLoadFailureCount++;
                m_log.LogWarning("[PLUGINS]: Unable to load assembly {0}: {1}", dllPath, e.Message);
            }
        }

        m_registeredPlugins = PluginRegistry.FromProviders(m_assemblies, m_log);

        return m_assemblies;
    }

    private static Type[] BuildSharedTypes(Type requiredTypeHint)
    {
        HashSet<Type> sharedTypes = new HashSet<Type>();

        if (requiredTypeHint != null)
            sharedTypes.Add(requiredTypeHint);

        // Keep framework/plugin-registry contracts unified with the host context.
        sharedTypes.Add(typeof(IPlugin));
        sharedTypes.Add(typeof(IPluginRegistryProvider));

        // Ensure singleton server state is shared instead of duplicated per plugin load context.
        TryAddType(sharedTypes, "OpenSim.Framework.Servers.MainServer, OpenSim.Framework.Servers");
        TryAddType(sharedTypes, "OpenSim.Framework.Servers.IMainServer, OpenSim.Framework.Servers");
        TryAddType(sharedTypes, "OpenSim.Framework.Servers.HttpServer.IHttpServer, OpenSim.Framework.Servers.HttpServer");

        // The script engine and the HTTP module exchange these objects within the host process.
        TryAddType(sharedTypes, "OpenSim.Region.Framework.Interfaces.IServiceRequest, OpenSim.Region.Framework");
        TryAddType(sharedTypes, "OpenSim.Region.CoreModules.Scripting.HttpRequest.HttpRequestClass, OpenSim.Region.CoreModules");

        return sharedTypes.ToArray();
    }

    private static void TryAddType(HashSet<Type> sharedTypes, string assemblyQualifiedTypeName)
    {
        Type resolvedType = Type.GetType(assemblyQualifiedTypeName, false);
        if (resolvedType != null)
            sharedTypes.Add(resolvedType);
    }

    private static bool ShouldProbeAssembly(string dllPath, Type requiredTypeHint)
    {
        string assemblySimpleName = Path.GetFileNameWithoutExtension(dllPath) ?? string.Empty;

        if (requiredTypeHint != null)
        {
            if (requiredTypeHint.Name.Equals("IApplicationPlugin", StringComparison.Ordinal))
            {
                if (assemblySimpleName.StartsWith("OpenSim.ApplicationPlugins.", StringComparison.OrdinalIgnoreCase) ||
                    assemblySimpleName.Contains(".ApplicationPlugins.", StringComparison.OrdinalIgnoreCase) ||
                    assemblySimpleName.EndsWith("ApplicationPlugin", StringComparison.OrdinalIgnoreCase) ||
                    assemblySimpleName.EndsWith("ApplicationPlugins", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                return false;
            }
        }

        if (assemblySimpleName.StartsWith("OpenSim.", StringComparison.OrdinalIgnoreCase))
            return true;

        if (assemblySimpleName.StartsWith("WebRtcVoice", StringComparison.OrdinalIgnoreCase))
            return true;

        if (assemblySimpleName.EndsWith("Plugin", StringComparison.OrdinalIgnoreCase) ||
            assemblySimpleName.EndsWith("Plugins", StringComparison.OrdinalIgnoreCase) ||
            assemblySimpleName.EndsWith("Module", StringComparison.OrdinalIgnoreCase) ||
            assemblySimpleName.EndsWith("Modules", StringComparison.OrdinalIgnoreCase) ||
            assemblySimpleName.Contains(".Plugin.", StringComparison.OrdinalIgnoreCase) ||
            assemblySimpleName.Contains(".Module.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string prefix in s_skippedAssemblyPrefixes)
        {
            if (assemblySimpleName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        // Keep probing unknown assemblies so external plugin names still work by default.
        return true;
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException rtle)
        {
            return rtle.Types.Where(t => t != null);
        }
    }
}
