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

using System.Globalization;
using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.CoreModules.World.Wind;

public class WindModule : IWindModule
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    // The wind plugin types are found once per process. A scan of the plugin folder loads every DLL it probes into
    // a load context of its own, and those contexts are never freed, so a scan per region costs memory per region.
    // Only the types are shared: each region creates plugin instances of its own from them (AddRegion).
    private static readonly object s_discoveryLock = new object();
    private static IPluginDiscovery s_pluginDiscovery;
    private static IReadOnlyList<PluginExtensionNode> s_windPluginNodes;

    private uint m_frame = 0;
    private int m_dataVersion = 0;
    private const int DefaultFrameUpdateRate = 150;
    private int m_frameUpdateRate = DefaultFrameUpdateRate;

    private Scene m_scene = null;
    private bool m_ready = false;
    private bool m_inUpdate = false;

    private bool m_enabled = false;
    private IConfig m_windConfig;
    private IWindModelPlugin m_activeWindPlugin = null;
    private string m_dWindPluginName = "SimpleRandomWind";
    private Dictionary<string, IWindModelPlugin> m_availableWindPlugins = new Dictionary<string, IWindModelPlugin>();

    // Script-made wind volumes, from the [Weather] section. Off unless [Weather] enabled = true.
    private IWindVolumeStore m_windVolumes = new WindVolumeStore(false);

    // The region's weather state, from the same section. Off unless [Weather] enabled = true.
    private IWeatherState m_weather = new WeatherState(false);

    // Simplified windSpeeds based on the fact that the client protocal tracks at a resolution of 16m
    private Vector2[] windSpeeds = new Vector2[16 * 16];

    #region INonSharedRegionModule Methods

    public void Initialise(IConfigSource config)
    {
        m_windConfig = config.Configs["Wind"];
        m_windVolumes = CreateWindVolumes(config.Configs["Weather"]);
        m_weather = CreateWeather(config.Configs["Weather"]);

//            string desiredWindPlugin = m_dWindPluginName;

        if (m_windConfig != null)
        {
            m_enabled = m_windConfig.GetBoolean("enabled", true);

            m_frameUpdateRate = m_windConfig.GetInt("wind_update_rate", DefaultFrameUpdateRate);

            // WindUpdate takes the frame count modulo this value, so it must be at least 1.
            if (m_frameUpdateRate < 1)
            {
                m_log.LogWarning(
                    "[WIND] wind_update_rate = {0} is below 1; using the default of {1} frames.",
                    m_frameUpdateRate, DefaultFrameUpdateRate);
                m_frameUpdateRate = DefaultFrameUpdateRate;
            }

            // Determine which wind model plugin is desired
            if (m_windConfig.Contains("wind_plugin"))
            {
                m_dWindPluginName = m_windConfig.GetString("wind_plugin", m_dWindPluginName);
            }
        }

        if (m_enabled)
        {
            m_log.LogInformation("[WIND] Enabled with an update rate of {0} frames.", m_frameUpdateRate);
        }

    }

    public void AddRegion(Scene scene)
    {
        if (!m_enabled)
            return;

        m_scene = scene;
        m_frame = 0;

        // A drifting volume stops once it is wholly outside the region, so the store needs the region's size.
        if (m_windVolumes is WindVolumeStore store)
        {
            store.RegionSize = new Vector2(scene.RegionInfo.RegionSizeX, scene.RegionInfo.RegionSizeY);
            store.RegionName = scene.Name;
            // A volume follows the prim whose script made it, so the store asks which object holds that prim now.
            store.ObjectOfPrim = prim => scene.GetSceneObjectPart(prim)?.ParentGroup?.UUID ?? UUID.Zero;
        }

        IReadOnlyList<PluginExtensionNode> discoveredNodes = DiscoverWindPlugins();

        // Register all the Wind Model Plug-ins
        foreach (PluginExtensionNode node in discoveredNodes)
        {
            IWindModelPlugin windPlugin = node.CreateInstance() as IWindModelPlugin;
            if (windPlugin == null)
                continue;

            m_log.LogInformation("[WIND] Found Plugin: {0}", windPlugin.Name);
            m_availableWindPlugins.Add(windPlugin.Name, windPlugin);
        }

        m_log.LogInformation(
            "[WIND] Discovery summary path=/OpenSim/WindModule backend={0} discovered={1} loaded={2}",
            s_pluginDiscovery.GetType().Name,
            discoveredNodes.Count,
            m_availableWindPlugins.Count);

        // Check for desired plugin
        if (m_availableWindPlugins.ContainsKey(m_dWindPluginName))
        {
            m_activeWindPlugin = m_availableWindPlugins[m_dWindPluginName];

            m_log.LogInformation("[WIND] {0} plugin found, initializing.", m_dWindPluginName);

            if (m_windConfig != null)
            {
                m_activeWindPlugin.Initialise();
                m_activeWindPlugin.WindConfig(m_scene, m_windConfig);
            }
        }

        // if the plug-in wasn't found, default to no wind.
        if (m_activeWindPlugin == null)
        {
            m_log.LogError("[WIND] Could not find specified wind plug-in: {0}", m_dWindPluginName);
            m_log.LogError("[WIND] Defaulting to no wind.");
        }

        // This one puts an entry in the main help screen
        //                m_scene.AddCommand("Regions", this, "wind", "wind", "Usage: wind <plugin> <param> [value] - Get or Update Wind paramaters", null);

        // This one enables the ability to type just the base command without any parameters
        //                m_scene.AddCommand("Regions", this, "wind", "", "", HandleConsoleCommand);

        // Get a list of the parameters for each plugin
        foreach (IWindModelPlugin windPlugin in m_availableWindPlugins.Values)
        {
            //                    m_scene.AddCommand("Regions", this, String.Format("wind base wind_plugin {0}", windPlugin.Name), String.Format("{0} - {1}", windPlugin.Name, windPlugin.Description), "", HandleConsoleBaseCommand);
            m_scene.AddCommand(
                "Regions",
                this,
                "wind base wind_update_rate",
                "wind base wind_update_rate [<value>]",
                "Get or set the wind update rate.",
                "",
                HandleConsoleBaseCommand);

            foreach (KeyValuePair<string, string> kvp in windPlugin.WindParams())
            {
                string windCommand = String.Format("wind {0} {1}", windPlugin.Name, kvp.Key);
                m_scene.AddCommand("Regions", this, windCommand, string.Format("{0} [<value>]", windCommand), kvp.Value, "", HandleConsoleParamCommand);
            }
        }

        m_scene.AddCommand(
            "Regions",
            this,
            "weather volumes",
            "weather volumes",
            "List the wind volumes in the region: handle, creating object, owner, shape, centre, size, wind and time left.",
            "",
            HandleConsoleWeatherVolumes);

        m_scene.AddCommand(
            "Regions",
            this,
            "weather clear",
            "weather clear [<handle> | object <uuid>]",
            "Remove wind volumes in the selected region: all of them, one by handle, or those made by one object.",
            "",
            HandleConsoleWeatherClear);

        m_scene.AddCommand(
            "Regions",
            this,
            "weather state",
            "weather state",
            "Show the region's weather state: name, intensity, when it was set, its serial and the object that set it.",
            "",
            HandleConsoleWeatherState);

        // Register event handlers for when Avatars enter the region, and frame ticks
        m_scene.EventManager.OnFrame += WindUpdate;

        // A volume goes with the object that made it. Nothing can be removed from a store that is off.
        if (m_windVolumes.Enabled)
            m_scene.EventManager.OnObjectBeingRemovedFromScene += OnObjectBeingRemovedFromScene;

        // Scripts hear of each weather change through changed(CHANGED_WEATHER). A state that is off never changes.
        if (m_weather.Enabled)
            m_weather.WeatherChanged += OnWeatherChanged;

        // Register the wind module
        m_scene.RegisterModuleInterface<IWindModule>(this);

        // Generate initial wind values
        GenWind();
        // hopefully this will not be the same for all regions on same instance
        m_dataVersion = 1;
        // Mark Module Ready for duty
        m_ready = true;
    }

    public void RemoveRegion(Scene scene)
    {
        if (!m_enabled)
            return;

        m_ready = false;

        // REVIEW: If a region module is closed, is there a possibility that it'll re-open/initialize ??
        m_activeWindPlugin = null;
        foreach (IWindModelPlugin windPlugin in m_availableWindPlugins.Values)
        {
            windPlugin.Dispose();
        }

        m_availableWindPlugins.Clear();

        //  Remove our hooks
        m_scene.EventManager.OnFrame -= WindUpdate;
        m_scene.EventManager.OnObjectBeingRemovedFromScene -= OnObjectBeingRemovedFromScene;
        m_weather.WeatherChanged -= OnWeatherChanged;
//            m_scene.EventManager.OnMakeRootAgent -= OnAgentEnteredRegion;

    }

    /// <summary>
    /// The wind plugin types, found by the first call and kept for the life of the process. The discovery is kept
    /// too and is never disposed: the types of the plugins it loaded belong to its load contexts, and other regions
    /// create their plugins from them.
    /// </summary>
    private static IReadOnlyList<PluginExtensionNode> DiscoverWindPlugins()
    {
        lock (s_discoveryLock)
        {
            if (s_windPluginNodes == null)
            {
                IPluginDiscovery discovery = PluginDiscoveryFactory.Create(m_log);
                discovery.Initialize(".");
                s_windPluginNodes = discovery.GetExtensionNodes("/OpenSim/WindModule", typeof(IWindModelPlugin));
                s_pluginDiscovery = discovery;
            }

            return s_windPluginNodes;
        }
    }

    public void Close()
    {
    }

    public string Name
    {
        get { return "WindModule"; }
    }

    public Type ReplaceableInterface
    {
        get { return null; }
    }

    public void RegionLoaded(Scene scene)
    {
    }

    #endregion

    #region Console Commands
    private void ValidateConsole()
    {
        if (m_scene.ConsoleScene() == null)
        {
            // FIXME: If console region is root then this will be printed by every module.  Currently, there is no
            // way to prevent this, short of making the entire module shared (which is complete overkill).
            // One possibility is to return a bool to signal whether the module has completely handled the command
            MainConsole.Instance.Output("Please change to a specific region in order to set Sun parameters.");
            return;
        }

        if (m_scene.ConsoleScene() != m_scene)
        {
            MainConsole.Instance.Output("Console Scene is not my scene.");
            return;
        }
    }

    /// <summary>
    /// Base console command handler, only used if a person specifies the base command with now options
    /// </summary>
    private void HandleConsoleCommand(string module, string[] cmdparams)
    {
        ValidateConsole();

        MainConsole.Instance.Output(
            "The wind command can be used to change the currently active wind model plugin and update the parameters for wind plugins.");
    }

    /// <summary>
    /// Called to change the active wind model plugin
    /// </summary>
    private void HandleConsoleBaseCommand(string module, string[] cmdparams)
    {
        ValidateConsole();

        if ((cmdparams.Length != 4)
            || !cmdparams[1].Equals("base"))
        {
            MainConsole.Instance.Output(
                "Invalid parameters to change parameters for Wind module base, usage: wind base <parameter> <value>");

            return;
        }

        switch (cmdparams[2])
        {
            case "wind_update_rate":
                MainConsole.Instance.Output("{0}", SetUpdateRate(cmdparams[3]));
                break;
            case "wind_plugin":
                string desiredPlugin = cmdparams[3];

                if (desiredPlugin.Equals(m_activeWindPlugin.Name))
                {
                    MainConsole.Instance.Output("Wind model plugin {0} is already active", cmdparams[3]);

                    return;
                }

                if (m_availableWindPlugins.ContainsKey(desiredPlugin))
                {
                    m_activeWindPlugin = m_availableWindPlugins[cmdparams[3]];

                    MainConsole.Instance.Output("{0} wind model plugin now active", m_activeWindPlugin.Name);
                }
                else
                {
                    MainConsole.Instance.Output("Could not find wind model plugin {0}", desiredPlugin);
                }
                break;
        }
    }

    /// <summary>
    /// Sets the wind update rate (frames between wind updates) from console text. A value below 1, or text that is not
    /// a whole number, is refused and the current rate is kept. Returns the message to show the operator.
    /// </summary>
    public string SetUpdateRate(string text)
    {
        if (!int.TryParse(text, out int newRate))
            return string.Format("Invalid value {0} specified for wind_update_rate", text);

        if (newRate < 1)
            return string.Format("wind_update_rate must be at least 1 frame; the rate stays {0}.", m_frameUpdateRate);

        m_frameUpdateRate = newRate;
        return string.Format("wind_update_rate set to {0}", newRate);
    }

    /// <summary>
    /// Called to change plugin parameters.
    /// </summary>
    private void HandleConsoleParamCommand(string module, string[] cmdparams)
    {
        ValidateConsole();

        // wind <plugin> <param> [value]
        if ((cmdparams.Length != 4)
            && (cmdparams.Length != 3))
        {
            MainConsole.Instance.Output("Usage: wind <plugin> <param> [value]");
            return;
        }

        string plugin = cmdparams[1];
        string param = cmdparams[2];
        float value = 0f;
        if (cmdparams.Length == 4)
        {
            if (!float.TryParse(cmdparams[3], out value) || !float.IsFinite(value))
            {
                MainConsole.Instance.Output("Invalid value {0}", cmdparams[3]);
                return;
            }

            try
            {
                WindParamSet(plugin, param, value);
                MainConsole.Instance.Output("{0} set to {1}", param, value);
            }
            catch (Exception e)
            {
                MainConsole.Instance.Output("{0}", e.Message);
            }
        }
        else
        {
            try
            {
                value = WindParamGet(plugin, param);
                MainConsole.Instance.Output("{0} : {1}", param, value);
            }
            catch (Exception e)
            {
                MainConsole.Instance.Output("{0}", e.Message);
            }
        }

    }
    #endregion


    /// <summary>
    /// Reads the [Weather] section. Every key falls back to its default when absent, or (with a warning) when enabled is
    /// not true or false or a cap is not a finite number; a negative cap counts as 0. The section
    /// absent, or enabled left false, gives a store that accepts nothing.
    /// </summary>
    public static IWindVolumeStore CreateWindVolumes(IConfig weather, Func<long> clockMs = null)
    {
        if (weather == null) return new WindVolumeStore(false, null, clockMs);

        var defaults = new WindVolumeLimits();
        var limits = new WindVolumeLimits
        {
            MaxVolumesRegion = Math.Max(0, ReadCount(weather, "max_volumes_region", defaults.MaxVolumesRegion)),
            MaxVolumesObject = Math.Max(0, ReadCount(weather, "max_volumes_object", defaults.MaxVolumesObject)),
            MaxRadius = Math.Max(0f, ReadNumber(weather, "max_radius", defaults.MaxRadius)),
            MaxHeight = Math.Max(0f, ReadNumber(weather, "max_height", defaults.MaxHeight)),
            MaxSpeed = Math.Max(0f, ReadNumber(weather, "max_speed", defaults.MaxSpeed)),
            MaxLifetimeSeconds = Math.Max(0f, ReadNumber(weather, "max_lifetime", defaults.MaxLifetimeSeconds)),
            MaxMoveSpeed = Math.Max(0f, ReadNumber(weather, "max_move_speed", defaults.MaxMoveSpeed)),
            CreateThrottlePerMinute = ReadThrottle(weather, "create_throttle", defaults.CreateThrottlePerMinute),
        };
        bool enabled = ReadSwitch(weather, "enabled", false);
        if (enabled)
            m_log.LogInformation(
                "[WEATHER] Enabled: at most {0} wind volumes per region and {1} per object, radius {2} m, height {3} m, speed {4} m/s, lifetime {5} s, drift {6} m/s, {7} create or remove calls per object per minute (0: no limit).",
                limits.MaxVolumesRegion, limits.MaxVolumesObject, limits.MaxRadius, limits.MaxHeight, limits.MaxSpeed, limits.MaxLifetimeSeconds,
                limits.MaxMoveSpeed, limits.CreateThrottlePerMinute);
        return new WindVolumeStore(enabled, limits, clockMs);
    }

    // Nini's GetInt and GetFloat throw on text that is not a number, which would leave the region without a wind module.
    // A value that is not a whole number takes the key's default instead, with a warning.
    private static int ReadCount(IConfig weather, string key, int fallback)
    {
        string text = weather.GetString(key, null);
        if (text == null)
            return fallback;

        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            return value;

        m_log.LogWarning("[WEATHER] [Weather] {0} = {1} is not a whole number; using {2}.", key, text, fallback);
        return fallback;
    }

    // Nini's GetBoolean throws on a word it has no alias for (such as a misspelt "true"). Nini still reads the value, so
    // every spelling it accepts keeps working; any other takes the default, with a warning.
    private static bool ReadSwitch(IConfig weather, string key, bool fallback)
    {
        try
        {
            return weather.GetBoolean(key, fallback);
        }
        catch (ArgumentException)
        {
            m_log.LogWarning("[WEATHER] [Weather] {0} = {1} is not true or false; using {2}.", key, weather.GetString(key, ""), fallback);
            return fallback;
        }
    }

    // As ReadCount, for a number of metres, metres per second or seconds. NaN and infinity are refused too: a cap that
    // is not a finite number would make every comparison with it false, so it would cap nothing.
    private static float ReadNumber(IConfig weather, string key, float fallback)
    {
        string text = weather.GetString(key, null);
        if (text == null)
            return fallback;

        if (float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value))
            return value;

        m_log.LogWarning("[WEATHER] [Weather] {0} = {1} is not a finite number; using {2}.", key, text, fallback);
        return fallback;
    }

    /// <summary>
    /// Reads the weather state's keys from the [Weather] section: min_change_interval and max_transition, in seconds.
    /// A key that is absent, not a number or below 0 takes its default. The section absent, or enabled left false or not
    /// true or false (one warning), gives a state that accepts nothing.
    /// </summary>
    public static IWeatherState CreateWeather(IConfig? weather, Func<long>? clockMs = null, Func<long>? unixNow = null)
    {
        if (weather == null) return new WeatherState(false, null, clockMs, unixNow);

        var defaults = new WeatherLimits();
        var limits = new WeatherLimits
        {
            MinChangeIntervalSeconds = ReadSeconds(weather, "min_change_interval", defaults.MinChangeIntervalSeconds),
            MaxTransitionSeconds = ReadSeconds(weather, "max_transition", defaults.MaxTransitionSeconds),
        };
        bool enabled = ReadSwitch(weather, "enabled", false);
        if (enabled)
            m_log.LogInformation(
                "[WEATHER] Weather state enabled: at most one change every {0} s, transitions up to {1} s.",
                limits.MinChangeIntervalSeconds, limits.MaxTransitionSeconds);
        return new WeatherState(enabled, limits, clockMs, unixNow);
    }

    // A number of seconds from the section: a finite number from 0 up, read with ReadNumber; a negative one takes the default.
    private static float ReadSeconds(IConfig weather, string key, float fallback)
    {
        float value = ReadNumber(weather, key, fallback);
        if (value >= 0f)
            return value;

        m_log.LogWarning("[WEATHER] [Weather] {0} = {1} is below 0; using {2}.", key, weather.GetString(key, ""), fallback);
        return fallback;
    }

    // The create and remove throttle: 0 sets no limit, so a value below 0 is not read as "no limit" but takes the default.
    private static int ReadThrottle(IConfig weather, string key, int fallback)
    {
        int value = ReadCount(weather, key, fallback);
        if (value >= 0)
            return value;

        m_log.LogWarning("[WEATHER] [Weather] {0} = {1} is below 0; using {2}.", key, value, fallback);
        return fallback;
    }

    #region Weather volumes

    /// <summary>
    /// Ends the wind volumes of an object that has left the scene. The scene raises the event from DeleteSceneObject,
    /// which every way an object goes passes through: delete, take (to inventory or a copy taken and the original
    /// deleted), return, die, crossing out of the region (the sending region lets go of its copy), and an attachment
    /// being detached or its wearer leaving.
    /// A volume records the prim whose script made it, and ends with whichever object holds that prim when it leaves: a
    /// link or an unlink raises no removal, and the prim's UUID survives both. A script that is reset or
    /// removed does not end its volumes, as with a particle system: the object keeps them, a fresh script lists them
    /// again, and their lifetime bounds them.
    /// </summary>
    private void OnObjectBeingRemovedFromScene(SceneObjectGroup group)
    {
        // Count reads the snapshot without a lock; most objects have no volume, and removing takes the write lock.
        if (group == null || m_windVolumes.Count == 0)
            return;

        int removed = m_windVolumes.RemoveByCreatorPrims(Array.ConvertAll(group.Parts, p => p.UUID));
        if (removed > 0)
            m_log.LogDebug("[WEATHER] Removed {0} wind volume(s) of object {1}, which left {2}.", removed, group.UUID, m_scene.Name);
    }

    // True when this region is the one the console command is for: the selected region, or any region when none is.
    private bool ConsoleRegionIsMine()
    {
        Scene selected = m_scene.ConsoleScene();
        return selected == null || selected == m_scene;
    }

    private void HandleConsoleWeatherVolumes(string module, string[] cmdparams)
    {
        if (!ConsoleRegionIsMine())
            return;

        WindVolumeConsole.List(m_windVolumes, m_scene.Name, Environment.TickCount64, ConsoleLine);
    }

    // weather clear [<handle> | object <uuid>]. Handles are numbered per region, and a clear changes state, so a clear
    // acts only in a region the operator has selected; "object <uuid>" is the exception, since a UUID names one object.
    private void HandleConsoleWeatherClear(string module, string[] cmdparams)
    {
        string[] words = cmdparams.Skip(2).ToArray();
        bool byObject = words.Length > 0 && words[0].Equals("object", StringComparison.OrdinalIgnoreCase);

        if (!ConsoleRegionIsMine())
            return;

        if (m_scene.ConsoleScene() == null && !byObject)
        {
            // With no region selected every region's module sees the command, so this line appears once per region.
            ConsoleLine("Please change to a specific region first (change region <name>); weather clear acts on one region.");
            return;
        }

        int removed = WindVolumeConsole.Clear(m_windVolumes, m_scene.Name, words, ConsoleLine);
        if (removed > 0)
            m_log.LogInformation("[WEATHER] Console clear in {0}: removed {1} wind volume(s).", m_scene.Name, removed);
    }

    private void HandleConsoleWeatherState(string module, string[] cmdparams)
    {
        if (!ConsoleRegionIsMine())
            return;

        WindVolumeConsole.State(m_weather, m_scene.Name, ConsoleLine);
    }

    // A change of the weather state: one log line, then every script in the region that handles changed() is told.
    private void OnWeatherChanged(WeatherSnapshot now)
    {
        Scene scene = m_scene;
        if (scene == null)
            return;

        try
        {
            int told = TellScriptsWeatherChanged(scene);
            m_log.LogInformation(
                "[WEATHER] {0}: state {1}, intensity {2} over {3} s, serial {4}, set by object {5} owned by {6}; {7} prim(s) told.",
                scene.Name, now.State, now.TargetIntensity, now.RampMs / 1000f, now.Serial, now.SetByObject, now.SetByOwner, told);
        }
        catch (Exception e)
        {
            // The state has changed whatever happens here; a failed delivery must not reach the setting script.
            m_log.LogError(e, "[WEATHER] {0}: telling scripts of weather change {1} failed.", scene.Name, now.Serial);
        }
    }

    /// <summary>
    /// Raises changed(CHANGED_WEATHER) once in every prim of the region whose scripts handle changed(), and returns how
    /// many prims that was. Each engine posts it to the prim's scripts, as it does the core's other changed() bits
    /// (EventManager.OnScriptChangedEvent); SceneObjectPart.TriggerScriptChangedEvent skips a prim whose scripts, in
    /// their current state, have no changed() handler. Worn objects are scene objects too, so their scripts hear it.
    /// </summary>
    public static int TellScriptsWeatherChanged(Scene? scene)
    {
        if (scene == null)
            return 0;

        int told = 0;
        foreach (SceneObjectGroup group in scene.GetSceneObjectGroups())
        {
            if (group.IsDeleted)
                continue;

            foreach (SceneObjectPart part in group.Parts)
            {
                if ((part.ScriptEvents & scriptEvents.changed) == 0)
                    continue;

                part.TriggerScriptChangedEvent(Changed.WEATHER);
                told++;
            }
        }
        return told;
    }

    private static void ConsoleLine(string line) => MainConsole.Instance.Output("{0}", line);

    #endregion

    #region IWindModule Methods

    /// <summary>
    /// Retrieve the wind speed at the given region coordinate.  This
    /// implimentation ignores Z.
    /// </summary>
    /// <param name="x">0...255</param>
    /// <param name="y">0...255</param>
    public Vector3 WindSpeed(int x, int y, int z)
    {
        IWindModelPlugin plugin = m_activeWindPlugin;
        Vector3 wind = plugin != null ? plugin.WindSpeed(x, y, z) : Vector3.Zero;
        return WithVolumes(wind, new Vector3(x, y, z));
    }

    /// <summary>
    /// The wind at a position that need not lie on the integer grid: the wind model's wind at the true position plus
    /// the weather volumes' wind there. Takes no lock and allocates nothing; a position that is not finite gives zero.
    /// </summary>
    public Vector3 WindSpeedAt(Vector3 position)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            return Vector3.Zero;

        IWindModelPlugin plugin = m_activeWindPlugin;
        Vector3 wind = plugin != null ? plugin.WindSpeed(position) : Vector3.Zero;
        return WithVolumes(wind, position);
    }

    // The model's wind plus the volumes' sum. With weather off, or no volume at the point, the model's wind comes back
    // untouched. The volumes' vertical part passes through; the model adds none.
    private Vector3 WithVolumes(Vector3 wind, Vector3 point)
    {
        IWindVolumeStore store = m_windVolumes;
        if (store.Enabled)
        {
            Vector3 fromVolumes = store.Sample(point);
            if (fromVolumes != Vector3.Zero)
                wind += fromVolumes;
        }

        return float.IsFinite(wind.X) && float.IsFinite(wind.Y) && float.IsFinite(wind.Z) ? wind : Vector3.Zero;
    }

    /// <summary>
    /// Set the wind at the given region coordinates, if the active wind plugin supports it.
    /// </summary>
    public void WindSet(int type, Vector3 loc, Vector3 speed)
    {
        m_activeWindPlugin?.WindSet(type, loc, speed);
    }

    public void WindParamSet(string plugin, string param, float value)
    {
        if (m_availableWindPlugins.ContainsKey(plugin))
        {
            // Scripts and the console both come through here; a value that is not a number would reach the wind arrays.
            if (!float.IsFinite(value))
            {
                m_log.LogWarning("[WIND] {0}: refused {1} = {2}, which is not a finite number; the value is unchanged.",
                    plugin, param, value);
                return;
            }

            IWindModelPlugin windPlugin = m_availableWindPlugins[plugin];
            windPlugin.WindParamSet(param, value);
        }
        else
        {
            throw new Exception(String.Format("Could not find plugin {0}", plugin));
        }
    }

    public float WindParamGet(string plugin, string param)
    {
        if (m_availableWindPlugins.ContainsKey(plugin))
        {
            IWindModelPlugin windPlugin = m_availableWindPlugins[plugin];
            return windPlugin.WindParamGet(param);
        }
        else
        {
            throw new Exception(String.Format("Could not find plugin {0}", plugin));
        }
    }

    public IWindVolumeStore WindVolumes => m_windVolumes;

    public IWeatherState Weather => m_weather;

    /// <summary>Frames between wind updates; always at least 1.</summary>
    public int WindUpdateRate => m_frameUpdateRate;

    public string WindActiveModelPluginName
    {
        get
        {
            if (m_activeWindPlugin != null)
            {
                return m_activeWindPlugin.Name;
            }
            else
            {
                return String.Empty;
            }
        }
    }

    #endregion

    /// <summary>
    /// Called on each frame update.  Updates the wind model and clients as necessary.
    /// </summary>
    public void WindUpdate()
    {
        if ((!m_ready || m_inUpdate || (m_frame++ % m_frameUpdateRate) != 0))
            return;

        m_windVolumes.PruneExpired();

        m_inUpdate = true;
        Util.FireAndForget(delegate
        {
            try
            {
                GenWind();
                m_scene.ForEachClient(delegate(IClientAPI client)
                {
                    client.SendWindData(m_dataVersion, windSpeeds);
                });

            }
            finally
            {
                m_inUpdate = false;
            }
        },
        null, "WindModuleUpdate");
    }

    /// <summary>
    /// Calculate new wind
    /// returns false if no change
    /// </summary>

    private bool GenWind()
    {
        if (m_activeWindPlugin != null && m_activeWindPlugin.WindUpdate(m_frame))
        {
            windSpeeds = m_activeWindPlugin.WindLLClientArray();
            m_dataVersion++;
            return true;
        }
        return false;
    }
}
