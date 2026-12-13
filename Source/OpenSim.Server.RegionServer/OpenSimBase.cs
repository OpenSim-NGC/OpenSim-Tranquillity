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
using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Framework.Monitoring;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Server.Base;
using OpenSim.Services.Interfaces;
using OpenSim.Services.UserAccountService;

using Microsoft.Extensions.Logging;
using OpenSimNGC.J2k;

namespace OpenSim.Server.RegionServer;


/// <summary>
/// Common OpenSimulator simulator code
/// </summary>
public class OpenSimBase : RegionApplicationBase, IOpenSimBase
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    // These are the names of the plugin-points extended by this
    // class during system startup.
    //

    private const string PLUGIN_ASSET_CACHE = "/OpenSim/AssetCache";
    private const string PLUGIN_ASSET_SERVER_CLIENT = "/OpenSim/AssetClient";

    // OpenSim.ini Section name for ESTATES Settings
    public const string ESTATE_SECTION_NAME = "Estates";

    /// <summary>
    /// Allow all plugin loading to be disabled for tests/debug.
    /// </summary>
    /// <remarks>
    /// true by default
    /// </remarks>
    public bool EnableInitialPluginLoad { get; set; }

    /// <summary>
    /// Control whether we attempt to load an estate data service.
    /// </summary>
    /// <remarks>For tests/debugging</remarks>
    public bool LoadEstateDataService { get; set; }

    protected string proxyUrl;
    protected int proxyOffset = 0;

    public string userStatsURI = String.Empty;
    public string managedStatsURI = String.Empty;
    public string managedStatsPassword = String.Empty;

    protected bool m_autoCreateClientStack = true;

    /// <value>
    /// The file used to load and save prim backup xml if no filename has been specified
    /// </value>
    protected const string DEFAULT_PRIM_BACKUP_FILENAME = "prim-backup.xml";

    public ConfigSettings ConfigurationSettings
    {
        get { return m_configSettings; }
        set { m_configSettings = value; }
    }

    protected ConfigSettings m_configSettings;

    protected ConfigurationLoader m_configLoader;

    public ConsoleCommand CreateAccount = null;

    public List<IApplicationPlugin> m_plugins = new List<IApplicationPlugin>();

    /// <summary>
    /// Owns the application-plugin lifecycle (load/post-initialise/dispose). Extracted
    /// so plugin handling can be composed and tested independently of the startup
    /// inheritance chain.
    /// </summary>
    protected IRegionPluginService PluginService { get; set; } = new RegionPluginService();

    /// <summary>
    /// Provisions TLS certificates before the HTTP listeners are created. Extracted so
    /// certificate provisioning can be composed and tested independently of the startup
    /// inheritance chain.
    /// </summary>
    protected IRegionCertificateProvisioner CertificateProvisioner { get; set; } = new RegionCertificateProvisioner();

    /// <summary>
    /// Gates the monitoring watchdogs on all-regions-ready status. Extracted so the
    /// gating policy can be composed and tested independently of the startup
    /// inheritance chain.
    /// </summary>
    protected IRegionReadyStatusMonitor ReadyStatusMonitor { get; set; } = new RegionReadyStatusMonitor();

    private List<string> m_permsModules;

    private bool m_securePermissionsLoading = true;

    private TimerResolution m_timerResolution;

    /// <value>
    /// The config information passed into the OpenSimulator region server.
    /// </value>
    public IConfigSource ConfigSource { get; private set; }

    public uint HttpServerPort
    {
        get { return m_httpServerPort; }
    }

    protected IRegistryCore m_applicationRegistry = new RegistryCore();

    public IRegistryCore ApplicationRegistry
    {
        get { return m_applicationRegistry; }
    }

    /// <summary>
    /// Constructor.
    /// </summary>
    /// <param name="configSource"></param>
    public OpenSimBase(IConfigSource configSource) : base()
    {
        EnableInitialPluginLoad = true;
        LoadEstateDataService = true;
        LoadConfigSettings(configSource);
    }

    protected virtual void LoadConfigSettings(IConfigSource configSource)
    {
        m_configLoader = new ConfigurationLoader();
        ConfigSource = m_configLoader.LoadConfigSettings(configSource, out m_configSettings, out m_networkServersInfo);
        Config = ConfigSource;
        ReadExtraConfigSettings();
    }

    protected virtual void ReadExtraConfigSettings()
    {
        IConfig networkConfig = Config.Configs["Network"];
        if (networkConfig != null)
        {
            proxyUrl = networkConfig.GetString("proxy_url", "");
            proxyOffset = Int32.Parse(networkConfig.GetString("proxy_offset", "0"));
        }

        IConfig startupConfig = Config.Configs["Startup"];
        if (startupConfig != null)
        {
            Util.LogOverloads = startupConfig.GetBoolean("LogOverloads", true);
        }
    }

    protected virtual void LoadPlugins()
    {
        IConfig startupConfig = Config.Configs["Startup"];
        m_plugins = PluginService.Load(this, startupConfig);
    }

    protected override List<string> GetHelpTopics()
    {
        List<string> topics = base.GetHelpTopics();
        Scene s = SceneManager.CurrentOrFirstScene;
        if (s != null && s.GetCommanders() != null)
            topics.AddRange(s.GetCommanders().Keys);

        return topics;
    }

    /// <summary>
    /// Performs startup specific to the region server, including initialization of the scene
    /// such as loading configuration from disk.
    /// </summary>
    protected override void StartupSpecific()
    {
        try
        {
            StartupSpecificCore();
        }
        catch
        {
            // A start that fails after [Startup] TimerResolutionMs was applied gives the timer back.
            m_timerResolution?.Dispose();
            m_timerResolution = null;
            throw;
        }
    }

    private void StartupSpecificCore()
    {
        IConfig startupConfig = Config.Configs["Startup"];
        Jpeg2000.Log = message => m_log.LogDebug("[JPEG2000]: {0}", message);
        if (startupConfig != null)
        {
            // refuse to run MegaRegions
            if (startupConfig.GetBoolean("CombineContiguousRegions", false))
            {
                m_log.LogCritical("CombineContiguousRegions (MegaRegions) option is no longer suported. Use a older version to save region contents as OAR, then import into a fresh install of this new version");
                throw new Exception("CombineContiguousRegions not suported");
            }

            string pidFile = startupConfig.GetString("PIDFile", string.Empty);
            if (pidFile.Length > 0)
                CreatePIDFile(pidFile);

            userStatsURI = startupConfig.GetString("Stats_URI", string.Empty);

            m_securePermissionsLoading = startupConfig.GetBoolean("SecurePermissionsLoading", true);

            // JPEG 2000: the native pnj2k codec where it loads, CoreJ2K otherwise (OPENSIM_J2K_CODEC and
            // OPENSIM_PNJ2K_LIBRARY when these are not set).
            string j2kCodec = startupConfig.GetString("J2kCodec", string.Empty);
            string pnj2kLibrary = startupConfig.GetString("Pnj2kLibrary", string.Empty);
            Jpeg2000.Configure(j2kCodec.Length > 0 ? j2kCodec : null, pnj2kLibrary.Length > 0 ? pnj2kLibrary : null);
            m_log.LogInformation("[JPEG2000]: {0}", Jpeg2000.Status);

            // Empty or 0 (the default) leaves the Windows timer alone; see TimerResolution.
            m_timerResolution = TimerResolution.Apply(startupConfig.GetString("TimerResolutionMs", "0"));

            string permissionModules = Util.GetConfigVarFromSections<string>(Config, "permissionmodules",
                new string[] { "Startup", "Permissions" }, "DefaultPermissionsModule");

            m_permsModules = new List<string>(permissionModules.Split(',').Select(m => m.Trim()));

            managedStatsURI = startupConfig.GetString("ManagedStatsRemoteFetchURI", String.Empty);
            managedStatsPassword = startupConfig.GetString("ManagedStatsRemoteFetchPassword", String.Empty);
        }

        // Load the simulation data service
        IConfig simDataConfig = Config.Configs["SimulationDataStore"];
        if (simDataConfig == null)
            throw new Exception("Configuration file is missing the [SimulationDataStore] section.  Have you copied OpenSim.ini.example to OpenSim.ini to reference config-include/ files?");

        string module = simDataConfig.GetString("LocalServiceModule", String.Empty);
        if (String.IsNullOrEmpty(module))
            throw new Exception("Configuration file is missing the LocalServiceModule parameter in the [SimulationDataStore] section.");

        m_simulationDataService = ServerUtils.LoadPlugin<ISimulationDataService>(module, new object[] { Config });
        if (m_simulationDataService == null)
            throw new Exception(
                string.Format(
                    "Could not load an ISimulationDataService implementation from {0}, as configured in the LocalServiceModule parameter of the [SimulationDataStore] config section.",
                    module));

        // Load the estate data service
        module = Util.GetConfigVarFromSections<string>(Config, "LocalServiceModule", new string[] { "EstateDataStore", "EstateService" }, String.Empty);
        if (String.IsNullOrEmpty(module))
            throw new Exception("Configuration file is missing the LocalServiceModule parameter in the [EstateDataStore] or [EstateService] section");

        if (LoadEstateDataService)
        {
            m_estateDataService = ServerUtils.LoadPlugin<IEstateDataService>(module, new object[] { Config });
            if (m_estateDataService == null)
                throw new Exception(
                    string.Format(
                        "Could not load an IEstateDataService implementation from {0}, as configured in the LocalServiceModule parameter of the [EstateDataStore] config section.",
                        module));
        }

        base.StartupSpecific();

        if (EnableInitialPluginLoad)
            LoadPlugins();

        // We still want to post initalize any plugins even if loading has been disabled since a test may have
        // inserted them manually.
        PluginService.PostInitialise(m_plugins);

        if (m_console != null)
            AddPluginCommands(m_console);
    }

    protected virtual void AddPluginCommands(ICommandConsole console)
    {
        List<string> topics = GetHelpTopics();

        foreach (string topic in topics)
        {
            string capitalizedTopic = char.ToUpper(topic[0]) + topic.Substring(1);

            // This is a hack to allow the user to enter the help command in upper or lowercase.  This will go
            // away at some point.
            console.Commands.AddCommand(capitalizedTopic, false, "help " + topic,
                                          "help " + capitalizedTopic,
                                          "Get help on plugin command '" + topic + "'",
                                          HandleCommanderHelp);
            console.Commands.AddCommand(capitalizedTopic, false, "help " + capitalizedTopic,
                                          "help " + capitalizedTopic,
                                          "Get help on plugin command '" + topic + "'",
                                          HandleCommanderHelp);

            ICommander commander = null;

            Scene s = SceneManager.CurrentOrFirstScene;

            if (s != null && s.GetCommanders() != null)
            {
                if (s.GetCommanders().ContainsKey(topic))
                    commander = s.GetCommanders()[topic];
            }

            if (commander == null)
                continue;

            foreach (string command in commander.Commands.Keys)
            {
                console.Commands.AddCommand(capitalizedTopic, false,
                                              topic + " " + command,
                                              topic + " " + commander.Commands[command].ShortHelp(),
                                              String.Empty, HandleCommanderCommand);
            }
        }
    }

    private void HandleCommanderCommand(string module, string[] cmd)
    {
        SceneManager.SendCommandToPluginModules(cmd);
    }

    private void HandleCommanderHelp(string module, string[] cmd)
    {
        // Only safe for the interactive console, since it won't
        // let us come here unless both scene and commander exist
        //
        ICommander moduleCommander = SceneManager.CurrentOrFirstScene.GetCommander(cmd[1].ToLower());
        if (moduleCommander != null)
            m_console.Output(moduleCommander.Help);
    }

    protected override void Initialize()
    {
        // Called from base.StartUp()

        IConfig startupConfig = Config.Configs["Startup"];
        if (startupConfig == null || startupConfig.GetBoolean("JobEngineEnabled", true))
            WorkManager.JobEngine.Start();

        // Sure is not the right place for this but do the job...
        // Must always be called before (all) / the HTTP servers starting for the Certs creation or renewals.
        CertificateProvisioner.Provision(startupConfig);

        if (m_networkServersInfo.HttpUsesSSL)
        {
            m_httpServerSSL = true;
            m_httpServerPort = m_networkServersInfo.httpSSLPort;
        }
        else
        {
            m_httpServerSSL = false;
            m_httpServerPort = m_networkServersInfo.HttpListenerPort;
        }

        SceneManager.OnRestartSim += HandleRestartRegion;

        ReadyStatusMonitor.Attach(SceneManager);
    }

    /// <summary>
    /// Execute the region creation process.  This includes setting up scene infrastructure.
    /// </summary>
    /// <param name="regionInfo"></param>
    /// <param name="portadd_flag"></param>
    /// <returns></returns>
    public void CreateRegion(RegionInfo regionInfo, bool portadd_flag, out IScene scene)
    {
        CreateRegion(regionInfo, portadd_flag, false, out scene);
    }

    /// <summary>
    /// Execute the region creation process.  This includes setting up scene infrastructure.
    /// </summary>
    /// <param name="regionInfo"></param>
    /// <returns></returns>
    public void CreateRegion(RegionInfo regionInfo, out IScene scene)
    {
        CreateRegion(regionInfo, false, true, out scene);
    }

    /// <summary>
    /// Execute the region creation process.  This includes setting up scene infrastructure.
    /// </summary>
    /// <param name="regionInfo"></param>
    /// <param name="portadd_flag"></param>
    /// <param name="do_post_init"></param>
    /// <returns></returns>
    public void CreateRegion(RegionInfo regionInfo, bool portadd_flag, bool do_post_init, out IScene mscene)
    {
        IRegionModulesController controller;
        if (!ApplicationRegistry.TryGet(out controller))
        {
            m_log.LogCritical("REGIONMODULES]: The new RegionModulesController is missing...");
            Environment.Exit(0);
        }

        int port = regionInfo.InternalEndPoint.Port;

        // set initial RegionID to originRegionID in RegionInfo. (it needs for loding prims)
        // Commented this out because otherwise regions can't register with
        // the grid as there is already another region with the same UUID
        // at those coordinates. This is required for the load balancer to work.
        // --Mike, 2009.02.25
        //regionInfo.originRegionID = regionInfo.RegionID;

        // set initial ServerURI
        regionInfo.HttpPort = m_httpServerPort;
        if (m_httpServerSSL)
        {
            if (!m_httpServer.CheckSSLCertHost(regionInfo.ExternalHostName))
                throw new Exception("main http cert CN doesn't match region External IP");

            regionInfo.ServerURI = "https://" + regionInfo.ExternalHostName +
                     ":" + regionInfo.HttpPort.ToString() + "/";
        }
        else
            regionInfo.ServerURI = "http://" + regionInfo.ExternalHostName +
                     ":" + regionInfo.HttpPort.ToString() + "/";

        regionInfo.osSecret = m_osSecret;

        if ((proxyUrl.Length > 0) && (portadd_flag))
        {
            // set proxy url to RegionInfo
            regionInfo.proxyUrl = proxyUrl;
            regionInfo.ProxyOffset = proxyOffset;
            Util.XmlRpcCommand(proxyUrl, "AddPort", port, port + proxyOffset, regionInfo.ExternalHostName);
        }

        Scene scene = SetupScene(regionInfo, proxyOffset, Config);

        m_log.LogInformation("[REGIONMODULES]: Loading Region's modules");

        if (controller != null)
            controller.AddRegionToModules(scene);

        if (m_securePermissionsLoading)
        {
            foreach (string s in m_permsModules)
            {
                if (!scene.RegionModules.ContainsKey(s))
                {
                    m_log.LogCritical("[MODULES]: Required module " + s + " not found.");
                    Environment.Exit(0);
                }
            }

            m_log.LogInformation("[SCENE]: Secure permissions loading enabled, modules loaded: {0}", String.Join(" ", m_permsModules.ToArray()));
        }

        scene.SetModuleInterfaces();
        // First Step of bootreport sequence
        if (scene.SnmpService != null)
        {
            scene.SnmpService.ColdStart(1, scene);
            scene.SnmpService.LinkDown(scene);
        }

        if (scene.SnmpService != null)
        {
            scene.SnmpService.BootInfo("Loading prims", scene);
        }

        SetUpEstateOwnerOrStop(scene);

        scene.loadAllLandObjectsFromStorage(regionInfo.originRegionID);

        // Prims have to be loaded after module configuration since some modules may be invoked during the load
        scene.LoadPrimsFromStorage(regionInfo.originRegionID);

        // TODO : Try setting resource for region xstats here on scene
        MainServer.Instance.DefaultServer.AddSimpleStreamHandler(new RegionStatsSimpleHandler(regionInfo));

        if (scene.SnmpService != null)
        {
            scene.SnmpService.BootInfo("Grid Registration in progress", scene);
        }

        // The address viewers on a local network use to reach this region is registered with the grid, so
        // that regions on other machines can hand it out. Nothing is registered unless LocalAddress is set.
        IConfig viewerAddressSection = Config.Configs[ViewerAddressConfig.SectionName];
        ViewerAddressConfig.ApplyRegionLocalAddress(viewerAddressSection, regionInfo, m_log);
        ReportViewerAddressSection(viewerAddressSection, regionInfo);

        try
        {
            scene.RegisterRegionWithGrid();
        }
        catch (Exception e)
        {
            m_log.LogError(
                "[STARTUP]: Registration of region with grid failed, aborting startup due to {0} {1}",
                e.Message, e.StackTrace);

            if (scene.SnmpService != null)
            {
                scene.SnmpService.Critical("Grid registration failed. Startup aborted.", scene);
            }
            // Carrying on now causes a lot of confusion down the
            // line - we need to get the user's attention
            Environment.Exit(1);
        }

        if (scene.SnmpService != null)
        {
            scene.SnmpService.BootInfo("Grid Registration done", scene);
        }

        // We need to do this after we've initialized the scripting engines.
        scene.CreateScriptInstances();

        if (scene.SnmpService != null)
        {
            scene.SnmpService.BootInfo("ScriptEngine started", scene);
        }

        SceneManager.Add(scene);

        //if (m_autoCreateClientStack)
        //{
        //    foreach (IClientNetworkServer clientserver in clientServers)
        //    {
        //        m_clientServers.Add(clientserver);
        //        clientserver.Start();
        //    }
        //}

        if (scene.SnmpService != null)
        {
            scene.SnmpService.BootInfo("Initializing region modules", scene);
        }
        scene.EventManager.OnShutdown += delegate () { ShutdownRegion(scene); };

        mscene = scene;

        if (scene.SnmpService != null)
        {
            scene.SnmpService.BootInfo("The region is operational", scene);
            scene.SnmpService.LinkUp(scene);
        }

        //return clientServers;
    }

    /// <summary>
    /// Set up the owner of the scene's estate if it has none, asking at the console for what is not configured.
    /// </summary>
    /// <exception cref="InvalidOperationException">No owner could be set up and asking again could not change
    /// that.</exception>
    private void SetUpEstateOwnerOrStop(Scene scene)
    {
        RegionInfo regionInfo = scene.RegionInfo;

        while (regionInfo.EstateSettings.EstateOwner.IsZero() && MainConsole.Instance != null)
        {
            // When nothing was asked, another try reads the same settings and fails the same way, forever.
            if (!SetUpEstateOwner(scene) && regionInfo.EstateSettings.EstateOwner.IsZero())
                throw new InvalidOperationException(
                    $"Estate {regionInfo.EstateSettings.EstateName} has no owner and none could be set up (see the " +
                    "error above), and there is nobody to ask for other answers. Check DefaultEstateOwnerName, " +
                    "DefaultEstateOwnerUUID, DefaultEstateOwnerEMail and DefaultEstateOwnerPassword in [Estates]; " +
                    "on a grid the owner's account must exist on the grid first.");
        }
    }

    /// <summary>
    /// Try to set up the estate owner for the given scene.
    /// </summary>
    /// <remarks>
    /// The involves asking the user for information about the user on the console.  If the user does not already
    /// exist then it is created.
    /// </remarks>
    /// <param name="scene"></param>
    /// <returns>Whether trying again could give another result: someone at the console was asked something.
    /// </returns>
    private bool SetUpEstateOwner(Scene scene)
    {
        RegionInfo regionInfo = scene.RegionInfo;
        bool asked = false;

        string estateOwnerFirstName = null;
        string estateOwnerLastName = null;
        string estateOwnerEMail = null;
        string estateOwnerPassword = null;
        string rawEstateOwnerUuid = null;

        if (Config.Configs[ESTATE_SECTION_NAME] != null)
        {
            string defaultEstateOwnerName
                = Config.Configs[ESTATE_SECTION_NAME].GetString("DefaultEstateOwnerName", "").Trim();
            string[] ownerNames = defaultEstateOwnerName.Split(' ');

            if (ownerNames.Length >= 2)
            {
                estateOwnerFirstName = ownerNames[0];
                estateOwnerLastName = ownerNames[1];
            }

            // Info to be used only on Standalone Mode
            rawEstateOwnerUuid = Config.Configs[ESTATE_SECTION_NAME].GetString("DefaultEstateOwnerUUID", null);
            estateOwnerEMail = Config.Configs[ESTATE_SECTION_NAME].GetString("DefaultEstateOwnerEMail", null);
            estateOwnerPassword = Config.Configs[ESTATE_SECTION_NAME].GetString("DefaultEstateOwnerPassword", null);
        }

        MainConsole.Instance.Output("Estate {0} has no owner set.", regionInfo.EstateSettings.EstateName);
        List<char> excluded = new List<char>(new char[1] { ' ' });


        if (estateOwnerFirstName == null || estateOwnerLastName == null)
        {
            asked = true;
            estateOwnerFirstName = MainConsole.Instance.Prompt("Estate owner first name", "Test", excluded);
            estateOwnerLastName = MainConsole.Instance.Prompt("Estate owner last name", "User", excluded);
        }

        UserAccount account
            = scene.UserAccountService.GetUserAccount(regionInfo.ScopeID, estateOwnerFirstName, estateOwnerLastName);

        if (account == null)
        {

            // XXX: The LocalUserAccountServicesConnector is currently registering its inner service rather than
            // itself!
            //                    if (scene.UserAccountService is LocalUserAccountServicesConnector)
            //                    {
            //                        IUserAccountService innerUas
            //                            = ((LocalUserAccountServicesConnector)scene.UserAccountService).UserAccountService;
            //
            //                        m_log.LogDebug("B {0}", innerUas.GetType());
            //
            //                        if (innerUas is UserAccountService)
            //                        {

            if (scene.UserAccountService is IUserAccountService)
            {
                if (estateOwnerPassword == null || estateOwnerEMail == null || rawEstateOwnerUuid == null)
                    asked = true;

                if (estateOwnerPassword == null)
                    estateOwnerPassword = MainConsole.Instance.Prompt("Password", null, null, false);

                if (estateOwnerEMail == null)
                    estateOwnerEMail = MainConsole.Instance.Prompt("Email", string.Empty);

                if (rawEstateOwnerUuid == null)
                    rawEstateOwnerUuid = MainConsole.Instance.Prompt("User ID", UUID.Random().ToString());

                UUID estateOwnerUuid = UUID.Zero;
                if (!UUID.TryParse(rawEstateOwnerUuid, out estateOwnerUuid))
                {
                    m_log.LogError("[OPENSIM]: ID {0} is not a valid UUID", rawEstateOwnerUuid);
                    return asked && MainConsole.Instance.CanPrompt;
                }

                // If we've been given a zero uuid then this signals that we should use a random user id
                if (estateOwnerUuid.IsZero())
                    estateOwnerUuid = UUID.Random();

                // The owner is created before this region registers with the grid, so the region cannot be found
                // as a default region yet. Unless another default region is online, it is the owner's home.
                account
                    = ((UserAccountService)scene.UserAccountService).CreateUser(
                        regionInfo.ScopeID,
                        estateOwnerUuid,
                        estateOwnerFirstName,
                        estateOwnerLastName,
                        estateOwnerPassword,
                        estateOwnerEMail,
                        homeRegionIfNoDefault: regionInfo.RegionID);
            }
        }

        if (account == null)
        {
            m_log.LogError(
                "[OPENSIM]: Unable to store account. If this simulator is connected to a grid, you must create the estate owner account first at the grid level.");
        }
        else
        {
            regionInfo.EstateSettings.EstateOwner = account.PrincipalID;
            m_estateDataService.StoreEstateSettings(regionInfo.EstateSettings);
        }

        return asked && MainConsole.Instance.CanPrompt;
    }

    private void ShutdownRegion(Scene scene)
    {
        m_log.LogDebug("[SHUTDOWN]: Shutting down region {0}", scene.RegionInfo.RegionName);
        if (scene.SnmpService != null)
        {
            scene.SnmpService.BootInfo("The region is shutting down", scene);
            scene.SnmpService.LinkDown(scene);
        }
        IRegionModulesController controller;
        if (ApplicationRegistry.TryGet<IRegionModulesController>(out controller))
        {
            controller.RemoveRegionFromModules(scene);
        }
    }

    public void RemoveRegion(Scene scene, bool cleanup)
    {
        // only need to check this if we are not at the
        // root level
        if ((SceneManager.CurrentScene != null) &&
            (SceneManager.CurrentScene.RegionInfo.RegionID == scene.RegionInfo.RegionID))
        {
            SceneManager.TrySetCurrentScene("..");
        }

        scene.DeleteAllSceneObjects();
        SceneManager.CloseScene(scene);
        //ShutdownClientServer(scene.RegionInfo);

        if (!cleanup)
            return;

        // Without this the region is loaded again at the next start.
        RegionInfo regionInfo = scene.RegionInfo;
        try
        {
            if (regionInfo.RemoveFromRegionFile())
                m_log.LogInformation("[OPENSIM]: Removed region {0} from region file \"{1}\"", regionInfo.RegionName, regionInfo.RegionFile);
            else if (regionInfo.Persistent)
                m_log.LogWarning("[OPENSIM]: Region {0} was not found in a region file (\"{1}\"); if it is in one, remove it there or it is loaded again at the next start",
                    regionInfo.RegionName, regionInfo.RegionFile);
        }
        catch (Exception e)
        {
            m_log.LogError(e, "[OPENSIM]: Could not remove region {0} from region file \"{1}\"; it is loaded again at the next start unless it is removed there: {2}",
                regionInfo.RegionName, regionInfo.RegionFile, e.Message);
        }
    }

    public void RemoveRegion(string name, bool cleanUp)
    {
        Scene target;
        if (SceneManager.TryGetScene(name, out target))
            RemoveRegion(target, cleanUp);
    }

    /// <summary>
    /// Remove a region from the simulator without deleting it permanently.
    /// </summary>
    /// <param name="scene"></param>
    /// <returns></returns>
    public void CloseRegion(Scene scene)
    {
        // only need to check this if we are not at the
        // root level
        if ((SceneManager.CurrentScene != null) &&
            (SceneManager.CurrentScene.RegionInfo.RegionID == scene.RegionInfo.RegionID))
        {
            SceneManager.TrySetCurrentScene("..");
        }

        SceneManager.CloseScene(scene);
        //ShutdownClientServer(scene.RegionInfo);
    }

    /// <summary>
    /// Remove a region from the simulator without deleting it permanently.
    /// </summary>
    /// <param name="name"></param>
    /// <returns></returns>
    public void CloseRegion(string name)
    {
        Scene target;
        if (SceneManager.TryGetScene(name, out target))
            CloseRegion(target);
    }

    /// <summary>
    /// Logs once per server start that [ViewerAddress] is in use, when any of its keys is set.
    /// </summary>
    private void ReportViewerAddressSection(IConfig section, RegionInfo regionInfo)
    {
        ViewerAddressConfig config = ViewerAddressConfig.FromConfig(section, null);
        if (config.SetKeys.Count == 0)
            return;

        ViewerAddressSelector selector = ViewerAddressSelector.Create(config, m_log);
        ViewerAddressStartupLog.Shared.ReportOnce(m_log, config, selector)
            .ContinueWith(_ => selector.Dispose());
    }

    /// <summary>
    /// Create a scene and its initial base structures.
    /// </summary>
    /// <param name="regionInfo"></param>
    /// <param name="clientServer"> </param>
    /// <returns></returns>
    protected Scene SetupScene(RegionInfo regionInfo)
    {
        return SetupScene(regionInfo, 0, null);
    }

    /// <summary>
    /// Create a scene and its initial base structures.
    /// </summary>
    /// <param name="regionInfo"></param>
    /// <param name="proxyOffset"></param>
    /// <param name="configSource"></param>
    /// <param name="clientServer"> </param>
    /// <returns></returns>
    protected Scene SetupScene(RegionInfo regionInfo, int proxyOffset, IConfigSource configSource)
    {
        //List<IClientNetworkServer> clientNetworkServers = null;

        AgentCircuitManager circuitManager = new AgentCircuitManager();
        Scene scene = CreateScene(regionInfo, m_simulationDataService, m_estateDataService, circuitManager);

        scene.LoadWorldMap();

        return scene;
    }

    protected override Scene CreateScene(RegionInfo regionInfo, ISimulationDataService simDataService,
        IEstateDataService estateDataService, AgentCircuitManager circuitManager)
    {
        return new Scene(
            regionInfo, circuitManager,
            simDataService, estateDataService,
            Config, m_version);
    }

    protected virtual void HandleRestartRegion(RegionInfo whichRegion)
    {
        m_log.LogInformation(
            "[OPENSIM]: Got restart signal from SceneManager for region {0} ({1},{2})",
            whichRegion.RegionName, whichRegion.RegionLocX, whichRegion.RegionLocY);

        //ShutdownClientServer(whichRegion);
        IScene scene;
        CreateRegion(whichRegion, true, out scene);
        scene.Start();
    }

    # region Setup methods

    /// <summary>
    /// Handler to supply the current status of this sim
    /// </summary>
    /// <remarks>
    /// Currently this is always OK if the simulator is still listening for connections on its HTTP service
    /// </remarks>
    public class SimStatusHandler : SimpleStreamHandler
    {
        public SimStatusHandler() : base("/simstatus", "SimStatus") { }

        protected override void ProcessRequest(IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
        {
            httpResponse.KeepAlive = false;
            httpResponse.RawBuffer = Util.UTF8.GetBytes("OK");
            httpResponse.StatusCode = (int)HttpStatusCode.OK;
        }
    }

    /// <summary>
    /// Handler to supply the current extended status of this sim
    /// Sends the statistical data in a json serialization
    /// </summary>
    public class XSimStatusHandler : SimpleStreamHandler
    {
        OpenSimBase m_opensim;

        public XSimStatusHandler(OpenSimBase sim)
            : base("/" + Util.SHA1Hash(sim.osSecret), "XSimStatus")
        {
            m_opensim = sim;
        }

        protected override void ProcessRequest(IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
        {
            httpResponse.KeepAlive = false;
            try
            {
                httpResponse.RawBuffer = Util.UTF8.GetBytes(m_opensim.StatReport(httpRequest));
                httpResponse.StatusCode = (int)HttpStatusCode.OK;
            }
            catch
            {
                httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
            }
        }
    }


    /// <summary>
    /// Handler to supply the current extended status of this sim to a user configured URI
    /// Sends the statistical data in a json serialization
    /// If the request contains a key, "callback" the response will be wrappend in the
    /// associated value for jsonp used with ajax/javascript
    /// </summary>
    public class UXSimStatusHandler : SimpleStreamHandler
    {
        OpenSimBase m_opensim;

        public UXSimStatusHandler(OpenSimBase sim)
            : base("/" + sim.userStatsURI, "UXSimStatus")
        {
            m_opensim = sim;
        }

        protected override void ProcessRequest(IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
        {
            httpResponse.KeepAlive = false;
            try
            {
                httpResponse.RawBuffer = Util.UTF8.GetBytes(m_opensim.StatReport(httpRequest));
                httpResponse.StatusCode = (int)HttpStatusCode.OK;
            }
            catch
            {
                httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
            }
        }
    }

    /// <summary>
    /// handler to supply serving http://domainname:port/robots.txt
    /// </summary>
    public class SimRobotsHandler : SimpleStreamHandler
    {
        private readonly byte[] binmsg;
        public SimRobotsHandler() : base("/robots.txt", "SimRobots")
        {
            binmsg = Util.UTF8.GetBytes("# go away\nUser-agent: *\nDisallow: /\n");
        }

        protected override void ProcessRequest(IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
        {
            httpResponse.KeepAlive = false;
            httpResponse.RawBuffer = binmsg;
            httpResponse.StatusCode = (int)HttpStatusCode.OK;
        }
    }

    #endregion

    /// <summary>
    /// Optional hook that routes an interactive shutdown request to the generic host
    /// instead of tearing the runtime down inline.
    /// </summary>
    /// <remarks>
    /// When set (by <see cref="RegionRuntime"/>), the console "quit"/"shutdown" commands and
    /// the Ctrl-C handler request a cooperative host stop rather than running the legacy
    /// teardown and <c>Environment.Exit(0)</c> directly. The host then performs the single
    /// teardown through <see cref="ShutdownHosted"/> via <c>RegionRuntime.Stop()</c>.
    /// </remarks>
    public Action HostShutdownRequested { get; set; }

    /// <summary>
    /// Entry point used by the console "quit"/"shutdown" commands and the Ctrl-C handler.
    /// In hosted mode this only requests a cooperative host shutdown; the actual teardown is
    /// performed once by <see cref="ShutdownHosted"/>. In standalone mode (no host hook) it
    /// falls back to the legacy inline teardown.
    /// </summary>
    public override void Shutdown()
    {
        Action hook = HostShutdownRequested;
        if (hook is not null)
        {
            hook();
            return;
        }

        base.Shutdown();
    }

    /// <summary>
    /// Performs the actual runtime teardown under host control, suppressing the legacy
    /// <c>Environment.Exit(0)</c> so the host owns process exit. Invoked once by
    /// <c>RegionRuntime.Stop()</c>.
    /// </summary>
    public void ShutdownHosted()
    {
        SuppressExit = true;
        base.Shutdown();
    }

    /// <summary>
    /// Performs any last-minute sanity checking and shuts down the region server
    /// </summary>
    protected override void ShutdownSpecific()
    {
        if (proxyUrl.Length > 0)
        {
            Util.XmlRpcCommand(proxyUrl, "Stop");
        }

        m_log.LogInformation("[SHUTDOWN]: Closing all threads");
        m_log.LogInformation("[SHUTDOWN]: Killing listener thread");
        m_log.LogInformation("[SHUTDOWN]: Killing clients");
        m_log.LogInformation("[SHUTDOWN]: Closing console and terminating");

        try
        {
            SceneManager.Close();

            PluginService.Dispose(m_plugins);
        }
        catch (Exception e)
        {
            m_log.LogError(e, "[SHUTDOWN]: Ignoring failure during shutdown - ");
        }

        m_timerResolution?.Dispose();
        m_timerResolution = null;

        base.ShutdownSpecific();
    }

    /// <summary>
    /// Get the start time and up time of Region server
    /// </summary>
    /// <param name="starttime">The first out parameter describing when the Region server started</param>
    /// <param name="uptime">The second out parameter describing how long the Region server has run</param>
    public void GetRunTime(out string starttime, out string uptime)
    {
        starttime = m_startuptime.ToString();
        uptime = (DateTime.Now - m_startuptime).ToString();
    }

    /// <summary>
    /// Get the number of the avatars in the Region server
    /// </summary>
    /// <param name="usernum">The first out parameter describing the number of all the avatars in the Region server</param>
    public void GetAvatarNumber(out int usernum)
    {
        usernum = SceneManager.GetCurrentSceneAvatars().Count;
    }

    /// <summary>
    /// Get the number of regions
    /// </summary>
    /// <param name="regionnum">The first out parameter describing the number of regions</param>
    public void GetRegionNumber(out int regionnum)
    {
        regionnum = SceneManager.Scenes.Count;
    }

    /// <summary>
    /// Create an estate with an initial region.
    /// </summary>
    /// <remarks>
    /// This method doesn't allow an estate to be created with the same name as existing estates.
    /// </remarks>
    /// <param name="regInfo"></param>
    /// <param name="estatesByName">A list of estate names that already exist.</param>
    /// <param name="estateName">Estate name to create if already known</param>
    /// <returns>true if the estate was created, false otherwise</returns>
    public bool CreateEstate(RegionInfo regInfo, Dictionary<string, EstateSettings> estatesByName, string estateName)
    {
        // Create a new estate
        regInfo.EstateSettings = EstateDataService.LoadEstateSettings(regInfo.RegionID, true);

        string newName;
        if (!string.IsNullOrEmpty(estateName))
            newName = estateName;
        else
            newName = MainConsole.Instance.Prompt("New estate name", regInfo.EstateSettings.EstateName);

        if (estatesByName.ContainsKey(newName))
        {
            MainConsole.Instance.Output("An estate named {0} already exists.  Please try again.", newName);
            return false;
        }

        regInfo.EstateSettings.EstateName = newName;

        // FIXME: Later on, the scene constructor will reload the estate settings no matter what.
        // Therefore, we need to do an initial save here otherwise the new estate name will be reset
        // back to the default.  The reloading of estate settings by scene could be eliminated if it
        // knows that the passed in settings in RegionInfo are already valid.  Also, it might be
        // possible to eliminate some additional later saves made by callers of this method.
        EstateDataService.StoreEstateSettings(regInfo.EstateSettings);

        return true;
    }

    /// <summary>
    /// Load the estate information for the provided RegionInfo object.
    /// </summary>
    /// <param name="regInfo"></param>
    public bool PopulateRegionEstateInfo(RegionInfo regInfo)
    {
        if (EstateDataService != null)
            regInfo.EstateSettings = EstateDataService.LoadEstateSettings(regInfo.RegionID, false);

        if (regInfo.EstateSettings.EstateID != 0)
            return false;    // estate info in the database did not change

        m_log.LogWarning("[ESTATE] Region {0} is not part of an estate.", regInfo.RegionName);

        List<EstateSettings> estates = EstateDataService.LoadEstateSettingsAll();
        Dictionary<string, EstateSettings> estatesByName = [];

        foreach (EstateSettings estate in estates)
            estatesByName[estate.EstateName] = estate;

        //##
        // Target Estate Specified in Region.ini
        string targetEstateIDstr = regInfo.GetSetting("TargetEstate");

        if (!string.IsNullOrWhiteSpace(targetEstateIDstr))
        {
            bool targetEstateJoined = false;

            if (Int32.TryParse(targetEstateIDstr, out int targetEstateID) && targetEstateID > 99)
            {
                // Attempt to join the target estate given in Config by ID
                foreach (EstateSettings estate in estates)
                {
                    if (estate.EstateID == targetEstateID)
                    {
                        if (EstateDataService.LinkRegion(regInfo.RegionID, targetEstateID))
                            targetEstateJoined = true;

                        break;
                    }
                }
            }
            else
            {
                // Attempt to join the target estate given in Config by name
                if (estatesByName.TryGetValue(targetEstateIDstr, out EstateSettings targetEstate))
                {
                    if (EstateDataService.LinkRegion(regInfo.RegionID, (int)targetEstate.EstateID))
                        targetEstateJoined = true;
                }
            }

            if (targetEstateJoined)
                return true; // need to update the database
            else
                m_log.LogError(
                    "[OPENSIM BASE]: Joining target estate specified in region config {0} failed", targetEstateIDstr);
        }
        //##

        // Default Estate
        if (Config.Configs[ESTATE_SECTION_NAME] != null)
        {
            string defaultEstateName = Config.Configs[ESTATE_SECTION_NAME].GetString("DefaultEstateName", null);

            if (defaultEstateName != null)
            {
                bool defaultEstateJoined = false;
                if (estatesByName.TryGetValue(defaultEstateName, out EstateSettings defaultEstate))
                {
                    if (EstateDataService.LinkRegion(regInfo.RegionID, (int)defaultEstate.EstateID))
                        defaultEstateJoined = true;
                }
                else
                {
                    if (CreateEstate(regInfo, estatesByName, defaultEstateName))
                        defaultEstateJoined = true;
                }

                if (defaultEstateJoined)
                    return true; // need to update the database
                else
                    m_log.LogError(
                        "[OPENSIM BASE]: Joining default estate {0} failed", defaultEstateName);
            }
        }

        // If we have no default estate or creation of the default estate failed then ask the user.
        // With nobody to answer, every try takes the same defaults, so a failed one is not tried again.
        void StopIfNobodyToAsk()
        {
            if (!MainConsole.Instance.CanPrompt)
                throw new InvalidOperationException(
                    $"Region {regInfo.RegionName} could not join or create an estate (see above), and there is nobody " +
                    "to ask for another one. Set DefaultEstateName in [Estates] to the estate to join or create.");
        }

        while (true)
        {
            if (estates.Count == 0)
            {
                m_log.LogInformation("[ESTATE]: No existing estates found.  You must create a new one.");

                if (CreateEstate(regInfo, estatesByName, null))
                    break;
                StopIfNobodyToAsk();
                continue;
            }
            else
            {
                string response = MainConsole.Instance.Prompt(
                        string.Format(
                            "Do you wish to join region {0} to an existing estate (yes/no)?", regInfo.RegionName),
                            "yes",
                            new List<string>() { "yes", "no" });

                if (response == "no")
                {
                    if (CreateEstate(regInfo, estatesByName, null))
                        break;
                    StopIfNobodyToAsk();
                    continue;
                }
                else
                {
                    string[] estateNames = estatesByName.Keys.ToArray();
                    response
                        = MainConsole.Instance.Prompt(
                            string.Format(
                                "Name of estate to join.  Existing estate names are ({0})",
                                string.Join(", ", estateNames)),
                            estateNames[0]);

                    List<int> estateIDs = EstateDataService.GetEstates(response);
                    if (estateIDs.Count < 1)
                    {
                        MainConsole.Instance.Output("The name you have entered matches no known estate.  Please try again.");
                        StopIfNobodyToAsk();
                        continue;
                    }

                    int estateID = estateIDs[0];

                    regInfo.EstateSettings = EstateDataService.LoadEstateSettings(estateID);

                    if (EstateDataService.LinkRegion(regInfo.RegionID, estateID))
                        break;

                    MainConsole.Instance.Output("Joining the estate failed. Please try again.");
                    StopIfNobodyToAsk();
                }
            }
        }

        return true;    // need to update the database
    }
}
