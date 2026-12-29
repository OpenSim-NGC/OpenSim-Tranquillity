/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.ClientStack.LindenCaps;
using OpenSim.Region.CoreModules.World.LightShare;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Scripting;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// llSetAgentEnvironment and llReplaceAgentEnvironment (https://wiki.secondlife.com/wiki/LlSetAgentEnvironment), by what
/// is sent to the viewer. The names of the settings are the ones the viewer reads.
/// </summary>
public abstract class AgentEnvironmentRig : IDisposable
{
    protected readonly SchedulerHarness h;
    protected readonly UUID _experience = UUID.Random(), _texture = UUID.Random();
    protected readonly UUID _agent;
    protected readonly Queue _queue;

    public class Queue : DispatchProxy
    {
        public Action Sending = () => { };

        public readonly List<(UUID Experience, UUID Agent, EnvironmentUpdate Update)> Sent = new();

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == nameof(IEventQueue.SendEnvironmentUpdate))
            {
                Sending();
                lock (Sent)
                    Sent.Add(((UUID)args[0], (UUID)args[1], (EnvironmentUpdate)args[2]));
            }
            Type type = method.ReturnType;
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    protected AgentEnvironmentRig(bool withYEngine)
    {
        h = new SchedulerHarness(withYEngine: withYEngine);
        _agent = h.AddClient().AgentId;
        IEventQueue queue = DispatchProxy.Create<IEventQueue, Queue>();
        _queue = (Queue)(object)queue;
        h.Scene.RegisterModuleInterface(queue);
        h.Scene.RegisterModuleInterface(DispatchProxy.Create<IEstateModule, ScriptEnvironmentRightsTests.Unused>());
        h.Scene.RegisterModuleInterface(ExperienceBlockedByAvatarTests.StubExperienceService.Create());
        h.Scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { _experience };
        h.Scene.RegionInfo.EstateSettings.KeyExperiences = new[] { _experience };

        IniConfigSource config = new();
        config.AddConfig("Experience").Set("Enabled", "true");
        config.AddConfig("ClientStack.LindenCaps").Set("Cap_EnvironmentSettings", "localhost");
        ExperienceModule experiences = new();
        EnvironmentModule environment = new();
        SceneHelpers.SetupSceneModules(h.Scene, config, experiences, environment);
        Assert.True(experiences.SetExperiencePermissions(_agent, _experience, true));

        h.Prim.Name = "weather machine";
        h.Prim.Inventory.AddInventoryItem(new TaskInventoryItem
        {
            Name = "cheese", AssetID = _texture, ItemID = UUID.Random(), Type = (int)AssetType.Texture, InvType = (int)InventoryType.Texture
        }, true);
    }

    public void Dispose() => h.Dispose();

    protected (OSDMap Message, OSDMap Data) Sent()
    {
        var sent = Assert.Single(_queue.Sent);
        Assert.Equal((_experience, _agent), (sent.Experience, sent.Agent));
        // As the viewer gets it
        OSDMap message = (OSDMap)OSDParser.DeserializeLLSDNotation(OSDParser.SerializeLLSDNotation(sent.Update.ToMap()));
        return (message, (OSDMap)message["action_data"]);
    }

    protected static void Same(OSD actual, params float[] expected)
    {
        OSDArray list = actual as OSDArray ?? new OSDArray { actual };
        Assert.All(list, value => Assert.Equal(OSDType.Real, value.Type));
        Assert.Equal(expected, list.Select(value => MathF.Round((float)value.AsReal(), 5)));
    }
}

public class AgentEnvironmentTests() : AgentEnvironmentRig(withYEngine: false)
{
    private readonly List<string> _errors = new();

    private int Set(params object[] rules) => Set(2f, rules);

    private int Set(float transition, object[] rules) => ScriptAgentEnvironment.Set(h.Prim, () => _experience, _agent.ToString(),
        transition, rules, _errors.Add);

    private OSDMap Settings(string kind)
    {
        OSDMap settings = (OSDMap)Sent().Data["settings"];
        Assert.Equal(new[] { kind }, settings.Keys);
        return (OSDMap)settings[kind];
    }

    public static TheoryData<string, object[], string, float[][]> Rules => new()
    {
        { "sky", [2, new Vector3(0.1f, 0.2f, 0.3f), 0.4f, 0.5f, 0.6f, new Vector3(7, 8, 9), new Vector3(0.1f, 0.2f, 2f), new Vector3(0.3f, 0.4f, 0.5f)],
            "cloud_color cloud_shadow cloud_scale cloud_variance cloud_scroll_rate cloud_pos_density1 cloud_pos_density2",
            [[0.1f, 0.2f, 0.3f], [0.4f], [0.5f], [0.6f], [7, 8], [0.1f, 0.2f, 2f], [0.3f, 0.4f, 0.5f]] },
        { "sky", [4, 0.5f, 1500f, 3000f], "dome_offset dome_radius max_y", [[0.5f], [1500], [3000]] },
        { "sky", [5, 3], "gamma", [[3]] },
        { "sky", [6, 5f, -0.5f], "glow", [[5, 0, -0.5f]] },
        { "sky", [9, new Quaternion(0, 0, 2, 0), 2f, 0.25f], "moon_rotation moon_scale moon_brightness", [[0, 0, 1, 0], [2], [0.25f]] },
        { "sky", [10, 6000f, 6100f, 6200f], "planet_radius sky_bottom_radius sky_top_radius", [[6000], [6100], [6200]] },
        { "sky", [11, 0.5f, 100f, 0.25f], "moisture_level droplet_radius ice_level", [[0.5f], [100], [0.25f]] },
        { "sky", [13, 250f], "star_brightness", [[250]] },
        { "sky", [14, Quaternion.Identity, 3f, new Vector3(0.5f, 0.25f, 0.75f)], "sun_rotation sun_scale sunlight_color", [[0, 0, 0, 1], [3], [0.5f, 0.25f, 0.75f]] },
        { "sky", [24, 1f], "reflection_probe_ambiance", [[1]] },
        { "water", [100, 0.25f], "blur_multiplier", [[0.25f]] },
        { "water", [101, new Vector3(0.1f, 0.2f, 0.3f), 2f, 4f], "water_fog_color water_fog_density underwater_fog_mod", [[0.1f, 0.2f, 0.3f], [2], [4]] },
        { "water", [102, 0.5f, 0.25f], "fresnel_offset fresnel_scale", [[0.5f], [0.25f]] },
        { "water", [104, new Vector3(5, 6, 7)], "normal_scale", [[5, 6, 7]] },
        { "water", [105, 0.5f, 0.25f], "scale_above scale_below", [[0.5f], [0.25f]] },
        { "water", [106, new Vector3(1, 2, 3), new Vector3(4, 5, 6)], "wave1_direction wave2_direction", [[1, 2], [4, 5]] },
        // Outside the ranges
        { "sky", [6, 100f, -100f, 5, -1f, 9, Quaternion.Identity, 0f, 2f], "glow gamma moon_rotation moon_scale moon_brightness", [[40, 0, -10], [0], [0, 0, 0, 1], [0.25f], [1]] },
        { "water", [106, new Vector3(-50, 50, 0), Vector3.Zero, 101, new Vector3(-1, 2, 0.5f), 50f, 50f],
            "wave1_direction wave2_direction water_fog_color water_fog_density underwater_fog_mod", [[-20, 20], [0, 0], [0, 1, 0.5f], [10], [20]] },
    };

    [Theory, MemberData(nameof(Rules), DisableDiscoveryEnumeration = true)]
    public void EachRule_SetsItsSettings_AndNoOthers(string kind, object[] rules, string names, float[][] values)
    {
        Assert.Equal(1, Set(rules));

        OSDMap settings = Settings(kind);
        Assert.Equal(names.Split(' ').Order(), settings.Keys.Order());
        foreach ((string name, float[] value) in names.Split(' ').Zip(values))
            Same(settings[name], value);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Textures_AreNamesOrKeys()
    {
        UUID key = UUID.Random();
        Assert.Equal(1, Set(19, "cheese", 20, key.ToString(), 21, "cheese", 107, "cheese"));

        OSDMap settings = (OSDMap)Sent().Data["settings"], sky = (OSDMap)settings["sky"], water = (OSDMap)settings["water"];
        Assert.Equal((_texture, key, _texture), (sky["cloud_id"].AsUUID(), sky["moon_id"].AsUUID(), sky["sun_id"].AsUUID()));
        Assert.Equal((OSDType.UUID, _texture), (water["normal_map"].Type, water["normal_map"].AsUUID()));
    }

    [Fact]
    public void TheHazeRules_AddUp_AndTheRestOfTheHazeStaysAsTheAvatarSeesIt()
    {
        ViewerEnvironment region = new();
        region.FromLightShare(new RegionLightShareData { hazeDensity = 1.5f });
        h.Scene.RequestModuleInterface<IEnvironmentModule>().StoreOnRegion(region);

        Assert.Equal(1, Set(0, new Vector3(0.1f, 0.2f, 0.3f), 22, new Vector3(1, 2, 3), new Vector3(0.4f, 0.5f, 0.6f)));

        OSDMap haze = (OSDMap)Settings("sky")["legacy_haze"];
        Same(haze["ambient"], 0.1f, 0.2f, 0.3f);
        Same(haze["blue_density"], 1, 2, 3);
        Same(haze["blue_horizon"], 0.4f, 0.5f, 0.6f);
        SkyData now = region.GetSky(0, 0);
        Assert.Equal(1.5f, now.haze_density);
        Same(haze["haze_density"], 1.5f);
        Same(haze["haze_horizon"], now.haze_horizon);
        Same(haze["density_multiplier"], now.density_multiplier);
        Same(haze["distance_multiplier"], now.distance_multiplier);
    }

    private OSDMap LastHaze() => (OSDMap)((PartialEnvironmentUpdate)_queue.Sent[^1].Update).sky["legacy_haze"];

    [Fact]
    public void TheHaze_OfACallBefore_StaysUntilItIsTakenBack()
    {
        float own = new SkyData().ambient.X;
        Set(0, new Vector3(0.1f, 0.2f, 0.3f));
        Set(23, 0.5f, 0.25f, 0.001f, 10f);
        Same(LastHaze()["ambient"], 0.1f, 0.2f, 0.3f);

        Set();
        Set(23, 0.5f, 0.25f, 0.001f, 10f);
        Same(((OSDArray)LastHaze()["ambient"])[0], MathF.Round(own, 5));

        // Another experience has its own, and so has another stay in the region
        Set(0, new Vector3(0.1f, 0.2f, 0.3f));
        UUID other = UUID.Random();
        h.Scene.RegionInfo.EstateSettings.KeyExperiences = new[] { _experience, other };
        Assert.True(h.Scene.ExperienceModule.SetExperiencePermissions(_agent, other, true));
        Assert.Equal(1, ScriptAgentEnvironment.Set(h.Prim, () => other, _agent.ToString(), 0, [23, 0.5f, 0.25f, 0.001f, 10f], _errors.Add));
        Same(((OSDArray)LastHaze()["ambient"])[0], MathF.Round(own, 5));

        ScenePresence agent = h.Scene.GetScenePresence(_agent);
        agent.MakeChildAgent(0);
        Assert.Equal(-4, Set(23, 0.5f, 0.25f, 0.001f, 10f));
        agent.IsChildAgent = false;
        Assert.Equal(1, Set(23, 0.5f, 0.25f, 0.001f, 10f));
        Same(((OSDArray)LastHaze()["ambient"])[0], MathF.Round(own, 5));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void TheHaze_IsForgotten_WithThePermission(bool block)
    {
        float own = new SkyData().ambient.X;
        IExperienceModule experiences = h.Scene.ExperienceModule;
        Set(0, new Vector3(0.1f, 0.2f, 0.3f));
        Assert.True(block ? experiences.SetExperiencePermissions(_agent, _experience, false)
            : experiences.ForgetExperiencePermissions(_agent, _experience));
        Assert.Equal(-2, Set(23, 0.5f, 0.25f, 0.001f, 10f));
        Assert.True(experiences.SetExperiencePermissions(_agent, _experience, true));
        Assert.Equal(1, Set(23, 0.5f, 0.25f, 0.001f, 10f));
        Same(((OSDArray)LastHaze()["ambient"])[0], MathF.Round(own, 5));
    }

    [Fact]
    public void TheHaze_SentLast_HasWhatTwoScriptsSetAtOnce()
    {
        // The first is held up while it sends, until the second waits for it or is done
        int second = 0;
        Thread other = new(() => second = Set(23, 0.5f, 0.25f, 0.001f, 10f));
        _queue.Sending = () =>
        {
            _queue.Sending = () => { };
            other.Start();
            Assert.True(SpinWait.SpinUntil(() => (other.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, TimeSpan.FromSeconds(20)));
        };
        Assert.Equal(1, Set(0, new Vector3(0.1f, 0.2f, 0.3f)));
        Assert.True(other.Join(TimeSpan.FromSeconds(20)));
        Assert.Equal(1, second);
        Same(LastHaze()["ambient"], 0.1f, 0.2f, 0.3f);
        Same(LastHaze()["haze_density"], 0.5f);
    }

    [Theory, InlineData("cheddar"), InlineData(null)]
    public void AWholeEnvironment_ByNameOrKey(string name)
    {
        UUID asset = AddSettings("cheddar");
        Assert.Equal(1, ScriptAgentEnvironment.Replace(h.Prim, () => _experience, _agent.ToString(), 4, name ?? asset.ToString()));
        (OSDMap message, OSDMap data) = Sent();
        Assert.Equal("PushFullEnvironment", message["action"].AsString());
        Assert.Equal(asset, data["asset_id"].AsUUID());
        Same(data["transition_time"], 4);
        Assert.Equal(-3, ScriptAgentEnvironment.Replace(h.Prim, () => _experience, _agent.ToString(), 4, "gouda"));
    }

    private UUID AddSettings(string name)
    {
        AssetBase asset = AssetHelpers.CreateAsset(UUID.Random(), AssetType.Settings, "<llsd/>", UUID.Random());
        h.Scene.AssetService.Store(asset);
        h.Prim.Inventory.AddInventoryItem(new TaskInventoryItem
        {
            Name = name, AssetID = asset.FullID, ItemID = UUID.Random(), Type = (int)AssetType.Settings, InvType = (int)InventoryType.Settings
        }, true);
        return asset.FullID;
    }

    [Theory]
    [InlineData(true, "blocked", -2), InlineData(true, "suspended", -7), InlineData(true, "gone", -4), InlineData(true, "back", -4)]
    [InlineData(false, "blocked", -2), InlineData(false, "suspended", -7), InlineData(false, "gone", -4), InlineData(false, "back", -4)]
    public void NothingIsSent_WhenItIsNoLongerAllowed(bool whole, string what, int expected)
    {
        string environment = AddSettings("cheddar").ToString();
        bool done = false;
        void Meanwhile()
        {
            if (done)
                return;
            done = true;
            if (what == "blocked")
                h.Scene.ExperienceModule.SetExperiencePermissions(_agent, _experience, false);
            else if (what == "suspended")
                h.Scene.ExperienceModule.GetExperienceInfo(_experience).properties = (int)ExperienceFlags.Suspended;
            else
                h.Scene.CloseAgent(_agent, true);
            if (what == "back")
            {
                SceneHelpers.AddScenePresence(h.Scene, _agent);
                h.Scene.ExperienceModule.SetExperiencePermissions(_agent, _experience, true);
            }
        }
        if (whole)
        {
            IAssetService slow = DispatchProxy.Create<IAssetService, SlowAssets>();
            ((SlowAssets)(object)slow).Real = h.Scene.AssetService;
            ((SlowAssets)(object)slow).Meanwhile = Meanwhile;
            typeof(Scene).GetField("m_AssetService", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(h.Scene, slow);
        }
        Assert.Equal(expected, whole ? ScriptAgentEnvironment.Replace(h.Prim, () => _experience, _agent.ToString(), 0, environment)
            : ScriptAgentEnvironment.Set(h.Prim, () => _experience, _agent.ToString(), 0, new SlowList(Meanwhile), _errors.Add));
        Assert.Empty(_queue.Sent);
    }

    public class SlowAssets : DispatchProxy
    {
        public IAssetService Real;
        public Action Meanwhile;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            Meanwhile();
            return method.Invoke(Real, args);
        }
    }

    // SKY_GAMMA 1.0
    private sealed class SlowList(Action meanwhile) : IReadOnlyList<object>
    {
        public int Count => 2;

        public object this[int index]
        {
            get
            {
                meanwhile();
                return index == 0 ? 5 : (object)1f;
            }
        }

        public IEnumerator<object> GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("llSetAgentEnvironment", "[SKY_GAMMA, 1.0]", 1), InlineData("llReplaceAgentEnvironment", "\"cheese\"", -3)]
    public void InPhlox_TheExperienceService_IsNotAskedOnTheSchedulersThread(string function, string argument, int answer)
    {
        int askedOn = -1;
        FieldInfo field = typeof(ExperienceModule).GetField("m_ExperienceService", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(h.Scene.ExperienceModule, DelayProxy<IExperienceService>.Wrap((IExperienceService)field.GetValue(h.Scene.ExperienceModule),
            (method, _) =>
            {
                if (method.Name == nameof(IExperienceService.GetExperienceInfos))
                    askedOn = Environment.CurrentManagedThreadId;
                return 0;
            }));
        TaskInventoryItem item = TaskInventoryHelpers.AddScript(h.Scene.AssetService, h.Prim, UUID.Random(), UUID.Random(), "script",
            "default { state_entry() { llSay(0, \"answer \" + (string)" + function + "(\"" + _agent + "\", 0.0, " + argument + ")); } }");
        item.ExperienceID = _experience;
        Assert.True(h.Prim.Inventory.CreateScriptInstance(item.ItemID, 0, false, "InWorldz.Phlox", 1));
        h.Prim.ParentGroup.ResumeScripts();

        // This thread runs the scheduler
        Assert.True(h.PumpUntil(() => h.Said.Any(s => s.StartsWith("answer")), TimeSpan.FromSeconds(20)), "said: " + string.Join(" | ", h.Said));
        Assert.Contains("answer " + answer, h.Said);
        Assert.NotEqual(-1, askedOn);
        Assert.NotEqual(Environment.CurrentManagedThreadId, askedOn);
    }

    [Theory, InlineData("answered"), InlineData("removed"), InlineData("saved again"), InlineData("being saved")]
    public void InPhlox_ACallTheScriptNoLongerWaitsFor_ChangesNothing(string what)
    {
        string environment = AddSettings("cheddar").ToString();
        using ServiceGate gate = new();
        typeof(Scene).GetField("m_AssetService", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(h.Scene,
            DelayProxy<IAssetService>.Wrap(h.Scene.AssetService, (method, args) =>
            {
                if (method.Name == nameof(IAssetService.Get) && environment.Equals(args[0]))
                    gate.Pass();
                return 0;
            }));
        object scheduler = typeof(global::Phlox.ScriptEngine.PhloxEngine).GetField("m_ExeScheduler", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(h.Engine)!;
        FieldInfo timeout = scheduler.GetType().GetField("ServiceCallTimeoutMs", BindingFlags.NonPublic | BindingFlags.Instance)!;
        object usual = timeout.GetValue(scheduler);
        if (what == "answered")
            timeout.SetValue(scheduler, 300);

        TaskInventoryItem item = TaskInventoryHelpers.AddScript(h.Scene.AssetService, h.Prim, UUID.Random(), UUID.Random(), "script",
            "default { state_entry() { key a = \"" + _agent + "\"; if (llGetObjectDesc() != \"new\") llSay(0, \"first \" + (string)llReplaceAgentEnvironment(a, 0.0, \"cheddar\"));\n"
            + "llSay(0, \"second \" + (string)llReplaceAgentEnvironment(a, 0.0, \"\")); } }");
        item.ExperienceID = _experience;
        Assert.True(h.Prim.Inventory.CreateScriptInstance(item.ItemID, 0, false, "InWorldz.Phlox", 1));
        h.Prim.ParentGroup.ResumeScripts();
        Assert.True(h.PumpUntil(() => gate.Inside == 1, TimeSpan.FromSeconds(20)), "the asset was not asked for");
        timeout.SetValue(scheduler, usual);

        if (what == "removed")
            h.Prim.Inventory.RemoveInventoryItem(item.ItemID);
        else if (what == "saved again")
        {
            // Under the same id. This one only takes the environment back.
            h.Prim.Description = "new";
            h.Prim.Inventory.RemoveScriptInstance(item.ItemID, false);
            Assert.True(h.Prim.Inventory.CreateScriptInstance(item.ItemID, 0, false, "InWorldz.Phlox", 1));
            h.Prim.ParentGroup.ResumeScripts();
        }
        else if (what == "being saved")
            h.Prim.Inventory.RemoveScriptInstance(item.ItemID, false);
        bool more = what is "answered" or "saved again";
        if (more)
            Assert.True(h.PumpUntil(() => h.Said.Contains("second 1"), TimeSpan.FromSeconds(20)), "said: " + string.Join(" | ", h.Said));

        // Now the asset arrives. The threads are idle when it was dealt with.
        gate.Open();
        // Without a pump, so that the loader has not unloaded the script which is being saved.
        Assert.True(SpinWait.SpinUntil(() => ServiceCallDeferralTests.IdleServiceThreads(h) >= (more ? 2 : 1), TimeSpan.FromSeconds(20)), "the call did not end");
        Assert.DoesNotContain(_queue.Sent, sent => sent.Update is FullEnvironmentUpdate);
        Assert.Equal(more ? 1 : 0, _queue.Sent.Count);
        if (what == "answered")
            Assert.Contains("first -3", h.Said);
    }

    [Theory, InlineData(ExperienceFlags.Disabled), InlineData(ExperienceFlags.Suspended)]
    public void AnExperience_ThatIsSwitchedOff_ChangesNothing(ExperienceFlags off)
    {
        h.Scene.ExperienceModule.GetExperienceInfo(_experience).properties = (int)off;
        Assert.Equal(-7, Set(5, 1f));
        Assert.Equal(-7, ScriptAgentEnvironment.Replace(h.Prim, () => _experience, _agent.ToString(), 0, ""));
        Assert.Empty(_queue.Sent);
    }

    [Fact]
    public void AScript_ThatGetsAnotherExperienceMeanwhile_ChangesNothing()
    {
        UUID other = UUID.Random(), now = _experience;
        h.Scene.RegionInfo.EstateSettings.KeyExperiences = new[] { _experience, other };
        Assert.True(h.Scene.ExperienceModule.SetExperiencePermissions(_agent, other, true));
        Assert.Equal(-1, ScriptAgentEnvironment.Set(h.Prim, () => now, _agent.ToString(), 0, new SlowList(() => now = other), _errors.Add));
        Assert.Empty(_queue.Sent);
    }

    [Fact]
    public void TheHaze_ThatIsNotGiven_IsTheWeathers()
    {
        ViewerEnvironment weather = new();
        weather.FromLightShare(new RegionLightShareData { hazeDensity = 2.5f });
        Assert.True(h.Scene.RequestModuleInterface<IEnvironmentModule>().SetWeatherOverlay(h.Scene.RegionInfo.EstateSettings.EstateOwner, weather, 0));
        Set(0, new Vector3(0.1f, 0.2f, 0.3f));
        Same(LastHaze()["haze_density"], 2.5f);
    }

    [Fact]
    public void TheExperience_NeedsTheEstateOrTheParcel()
    {
        EstateSettings estate = h.Scene.RegionInfo.EstateSettings;
        object[] rules = [5, 1f];
        estate.AllowedExperiences = estate.KeyExperiences = Array.Empty<UUID>();
        Assert.Equal(-7, Set(rules));

        // 8 is an experience that the parcel allows
        StripLand land = new(h.Scene, (256, UUID.Random()));
        land.Parcels[0].LandData.ParcelAccessList.Add(new LandAccessEntry { AgentID = _experience, Flags = (AccessList)8 });
        h.Scene.LandChannel = land;
        Assert.Equal(1, Set(rules));

        LandAccessEntry entry = land.Parcels[0].LandData.ParcelAccessList[0];
        entry.Expires = OpenSim.Framework.Util.UnixTimeSinceEpoch() - 5;
        Assert.Equal(-7, Set(rules));
        entry.Expires += 600;
        Assert.Equal(1, Set(rules));

        estate.KeyExperiences = estate.BlockedExperiences = new[] { _experience };
        Assert.Equal(-7, Set(rules));
    }

    [Fact]
    public void TheHazeRule_SetsTheFourNumbers()
    {
        Assert.Equal(1, Set(23, 0.5f, 0.25f, 0.001f, 10f));

        OSDMap haze = (OSDMap)Settings("sky")["legacy_haze"];
        Same(haze["haze_density"], 0.5f);
        Same(haze["haze_horizon"], 0.25f);
        Same(haze["density_multiplier"], 0.001f);
        Same(haze["distance_multiplier"], 10);
        Assert.Equal(7, haze.Count);
    }

    public static TheoryData<int, object[]> Faults => new()
    {
        { -5, [5] },                                // no value
        { -5, [5, 1f, 9, Quaternion.Identity, 1f] },    // the second rule is a value short
        { -5, [5, "bright"] },
        { -5, [104, 5f] },
        { -5, [14, Vector3.Zero, 1f, Vector3.One] },
        { -5, [19, "nothing"] },
        { -5, [5, 1f, 15] },                        // SKY_TRACKS is for llGetEnvironment only
        { -5, [5f, 1f] },
        { -6, [5, float.NaN] },
        { -6, [104, new Vector3(1, float.PositiveInfinity, 1)] },
    };

    [Theory, MemberData(nameof(Faults), DisableDiscoveryEnumeration = true)]
    public void AListWithAFault_ChangesNothing(int answer, object[] rules)
    {
        Assert.Equal(answer, Set(rules));
        Assert.Empty(_queue.Sent);
        Assert.Single(_errors);
    }

    [Theory, InlineData(3f, 3f), InlineData(-1f, 0f), InlineData(float.NaN, 0f)]
    public void AnEmptyList_TakesTheChangesBack(float transition, float expected)
    {
        Assert.Equal(1, Set(transition, []));

        (OSDMap message, OSDMap data) = Sent();
        Assert.Equal("ClearEnvironment", message["action"].AsString());
        Same(data["transition_time"], expected);
    }
}

[Collection("phlox-yengine")]
public class AgentEnvironmentScriptTests() : AgentEnvironmentRig(withYEngine: true)
{
    [Theory, InlineData(false), InlineData(true)]
    public void FromAScript(bool yengine)
    {
        UUID stranger = h.AddClient().AgentId;
        string source = "default { state_entry() { key a = \"" + _agent + "\";\n"
            + "llSay(0, \"set \" + (string)llSetAgentEnvironment(a, 3.0, [SKY_CLOUD_TEXTURE, \"cheese\", SKY_GAMMA, 10, SKY_MOON, <0.0, 0.0, 1.0, 0.0>, 1.0, 0.5,\n"
            + "    WATER_NORMAL_SCALE, <5.0, 6.0, 7.0>]));\n"
            + "llSay(0, \"clear \" + (string)llReplaceAgentEnvironment(a, 1.0, \"\"));\n"
            + "llSay(0, \"wrong \" + (string)llSetAgentEnvironment(a, 1.0, [SKY_GAMMA, \"x\"]));\n"
            + "llSay(0, \"stranger \" + (string)llSetAgentEnvironment(\"" + stranger + "\", 1.0, []));\n"
            + "llSay(0, \"nobody \" + (string)llSetAgentEnvironment(NULL_KEY, 1.0, []));\n"
            + "llSay(0, \"none \" + (string)llReplaceAgentEnvironment(a, 1.0, \"cheese\")); } }";
        TaskInventoryItem item = TaskInventoryHelpers.AddScript(h.Scene.AssetService, h.Prim, UUID.Random(), UUID.Random(), "script", source);
        item.ExperienceID = _experience;
        Assert.True(h.Prim.Inventory.CreateScriptInstance(item.ItemID, 0, false, yengine ? h.YEngine.ScriptEngineName : "InWorldz.Phlox", 1));
        h.Prim.ParentGroup.ResumeScripts();

        Assert.True(h.PumpUntil(() => h.Said.Any(s => s.StartsWith("none")), TimeSpan.FromSeconds(20)), "said: " + string.Join(" | ", h.Said));
        foreach (string line in new[] { "set 1", "clear 1", "wrong -5", "stranger -2", "nobody -4", "none -3" })
            Assert.Contains(line, h.Said);

        Assert.Equal(2, _queue.Sent.Count);
        Assert.IsType<ClearEnvironmentUpdate>(_queue.Sent[1].Update);
        _queue.Sent.RemoveAt(1);
        (OSDMap message, OSDMap data) = Sent();
        Assert.Equal(("PushPartialEnvironment", "weather machine", h.Prim.OwnerID, 17),
            (message["action"].AsString(), message["ObjectName"].AsString(), message["OwnerID"].AsUUID(), message["Permission"].AsInteger()));
        Same(data["transition_time"], 3);
        OSDMap settings = (OSDMap)data["settings"], sky = (OSDMap)settings["sky"];
        Assert.Equal(_texture, sky["cloud_id"].AsUUID());
        Same(sky["gamma"], 10);
        Same(sky["moon_rotation"], 0, 0, 1, 0);
        Same(sky["moon_brightness"], 0.5f);
        Same(((OSDMap)settings["water"])["normal_scale"], 5, 6, 7);
    }
}
