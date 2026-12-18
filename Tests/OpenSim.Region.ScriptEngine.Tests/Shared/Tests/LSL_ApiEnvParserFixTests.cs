/*
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

/* The environment rule parser behind llSetAgentEnvironment (ParamsToEnvUpdate, private,
 * reached by reflection): moon brightness range, the small-wave vector and merged legacy_haze rules.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    public class LSL_ApiEnvParserFixTests
    {
        private readonly LSL_Api m_api;

        public LSL_ApiEnvParserFixTests()
        {
            IConfigSource config = new IniConfigSource();
            config.AddConfig("XEngine").Set("Enabled", "true");
            Scene scene = new SceneHelpers().SetupScene();
            SceneObjectGroup group = SceneHelpers.AddSceneObject(scene, 1, UUID.Random(), "env-", 0x10);
            MockScriptEngine engine = new MockScriptEngine();
            engine.Initialise(config);
            engine.AddRegion(scene);
            m_api = new LSL_Api();
            m_api.Initialize(engine, group.RootPart, new TaskInventoryItem { ItemID = UUID.Random(), Name = "s" });
        }

        private PartialEnvironmentUpdate Parse(LSL_Types.list rules)
        {
            MethodInfo m = typeof(LSL_Api).GetMethod("ParamsToEnvUpdate", BindingFlags.NonPublic | BindingFlags.Instance);
            object[] args = m.GetParameters().Length == 2
                ? new object[] { new LSL_Types.LSLFloat(0), rules }
                : new object[] { new LSL_Types.LSLFloat(0), rules, "llSetAgentEnvironment" };
            return (PartialEnvironmentUpdate)m.Invoke(m_api, args);
        }

        [Fact]
        public void MoonBrightnessKeepsItsValue()
        {
            PartialEnvironmentUpdate u = Parse(new LSL_Types.list(ScriptBaseClass.SKY_MOON,
                new LSL_Types.Quaternion(0, 0, 0, 1), 1.0, 0.6));
            Assert.Equal(0.6, u.sky["moon_brightness"].AsReal(), 4);
            u = Parse(new LSL_Types.list(ScriptBaseClass.SKY_MOON, new LSL_Types.Quaternion(0, 0, 0, 1), 1.0, 3.0));
            Assert.Equal(1.0, u.sky["moon_brightness"].AsReal(), 4);
        }

        [Fact]
        public void TheSmallWaveGoesToWave2()
        {
            PartialEnvironmentUpdate u = Parse(new LSL_Types.list(ScriptBaseClass.WATER_WAVE_DIRECTION,
                new LSL_Types.Vector3(1, 2, 0), new LSL_Types.Vector3(3, 4, 0)));
            Assert.Equal(new Vector2(1, 2), u.water["wave1_direction"].AsVector2());
            Assert.Equal(new Vector2(3, 4), u.water["wave2_direction"].AsVector2());
        }

        [Fact]
        public void AmbientBlueAndHazeAreAllKept()
        {
            PartialEnvironmentUpdate u = Parse(new LSL_Types.list(
                ScriptBaseClass.SKY_AMBIENT, new LSL_Types.Vector3(0.5, 0.5, 0.5),
                ScriptBaseClass.SKY_BLUE, new LSL_Types.Vector3(0.1, 0.2, 0.3), new LSL_Types.Vector3(0.3, 0.2, 0.1),
                ScriptBaseClass.SKY_HAZE, 0.5, 0.2, 0.3, 0.4));
            OSDMap haze = (OSDMap)u.sky["legacy_haze"];
            Assert.True(haze.ContainsKey("ambient"));
            Assert.True(haze.ContainsKey("blue_density"));
            Assert.True(haze.ContainsKey("blue_horizon"));
            Assert.True(haze.ContainsKey("haze_density"));
            Assert.True(haze.ContainsKey("distance_multiplier"));
        }
    }
}
