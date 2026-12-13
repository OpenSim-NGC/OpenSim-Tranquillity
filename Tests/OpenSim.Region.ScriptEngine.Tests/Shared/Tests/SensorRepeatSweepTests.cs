/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using Nini.Config;
using OpenMetaverse;

using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.Api.Plugins;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    /// <summary>
    /// A sweep of the shared sensor plugin YEngine uses answers every one-shot llSensor waiting in that pass, once.
    /// </summary>
    public class SensorRepeatSweepTests
    {
        private readonly MockScriptEngine m_engine = new MockScriptEngine();
        private readonly SensorRepeat m_plugin;
        private readonly SceneObjectPart m_sensor;

        public SensorRepeatSweepTests()
        {
            Scene scene = new SceneHelpers().SetupScene();
            m_engine.Initialise(new IniConfigSource());
            m_engine.AddRegion(scene);

            SceneObjectGroup sensor = SceneHelpers.AddSceneObject(scene, "sensor", UUID.Random());
            sensor.AbsolutePosition = new Vector3(128, 128, 30);
            m_sensor = sensor.RootPart;

            // A plugin of its own, not the one the command manager's thread sweeps, so the test runs each pass.
            m_plugin = new SensorRepeat(new AsyncCommandManager(m_engine));
        }

        private UUID SenseOnce()
        {
            UUID script = UUID.Random();
            // PASSIVE (4) for a name nothing has: the sweep answers no_sensor.
            m_plugin.SenseOnce(m_sensor.LocalId, script, "Nothing", UUID.Zero, 4, 20.0, Math.PI, m_sensor);
            return script;
        }

        private int EventsFor(UUID script)
        {
            lock (m_engine.PostedEvents)
                return m_engine.PostedEvents.TryGetValue(script, out List<EventParams>? posted) ? posted.Count : 0;
        }

        [Fact]
        public void CheckSenseRepeaterEvents_TwoOneShotSensors_AnswersBothInOnePass()
        {
            UUID first = SenseOnce();
            UUID second = SenseOnce();

            m_plugin.CheckSenseRepeaterEvents();

            Assert.Equal(1, EventsFor(first));
            Assert.Equal(1, EventsFor(second));
            Assert.Equal(0, m_plugin.SensorsCount);
        }

        [Fact]
        public void CheckSenseRepeaterEvents_NextPass_DoesNotAnswerAOneShotSensorAgain()
        {
            UUID first = SenseOnce();
            UUID second = SenseOnce();
            m_plugin.CheckSenseRepeaterEvents();

            m_plugin.CheckSenseRepeaterEvents();

            Assert.Equal(1, EventsFor(first));
            Assert.Equal(1, EventsFor(second));
        }
    }
}
