/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Reflection;
using System.Text;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Interfaces;
using OpenSim.Region.ScriptEngine.Shared;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Tests.Common;

using LSL_Key = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLString;
using LSL_List = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>
/// llFindNotecardTextCount answers through the dataserver event, as
/// llGetNotecardLine does. A cached notecard is answered immediately.
/// </summary>
public class LSL_ApiFindNotecardTextCountTests
{
    private sealed class StubEngine : IScriptEngine
    {
        public StubEngine(Scene world) => World = world;
        public Scene World { get; }
        public List<EventParams> PostedEvents { get; } = new();
        public IScriptModule ScriptModule => null;
        public IConfig Config => new IniConfigSource().AddConfig("XEngine");
        public IConfigSource ConfigSource => new IniConfigSource();
        public string ScriptEngineName => "Stub";
        public string ScriptEnginePath => "";
        public string ScriptClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string ScriptBaseClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string[] ScriptReferencedAssemblies => null;
        public ParameterInfo[] ScriptBaseClassParameters => null;
        public IScriptWorkItem QueueEventHandler(object parms) => null;
        public void CancelScriptEvent(UUID itemID, string eventName) { }
        public bool PostScriptEvent(UUID itemID, EventParams parms)
        {
            PostedEvents.Add(parms);
            return true;
        }
        public bool PostObjectEvent(uint localID, EventParams parms)
        {
            PostedEvents.Add(parms);
            return true;
        }
        public bool PostObjectLinksetDataEvent(uint localID, int action, ReadOnlySpan<char> name, ReadOnlySpan<char> value) => false;
        public DetectParams GetDetectParams(UUID item, int number) => null;
        public void SetMinEventDelay(UUID itemID, double delay) { }
        public int GetStartParameter(UUID itemID) => 0;
        public void SetScriptState(UUID itemID, bool state, bool self) { }
        public bool GetScriptState(UUID itemID) => true;
        public void SetState(UUID itemID, string newState) { }
        public void ApiResetScript(UUID itemID) { }
        public void ResetScript(UUID itemID) { }
        public IScriptApi GetApi(UUID itemID, string name) => null;
        public void SleepScript(UUID itemID, int delay) { }
    }

    [Fact]
    public void llFindNotecardTextCount_CachedNotecard_AnswersWithMatchCount()
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneObjectPart part = SceneHelpers.AddSceneObject(scene).RootPart;
        var engine = new StubEngine(scene);
        var api = new LSL_Api();
        api.Initialize(engine, part, new TaskInventoryItem { ItemID = UUID.Random() });

        UUID assetID = UUID.Random();
        string text = "apple pie\nBANANA split\napple again\n";
        string header = "Linden text version 2" + "\n\n " + "LLEmbeddedItems version 1" + "\n\n " + "count 0\n"
            + $"Text length {Encoding.UTF8.GetByteCount(text)}\n";
        NotecardCache.Cache(assetID, Encoding.UTF8.GetBytes(header + text));

        LSL_Key result = api.llFindNotecardTextCount(assetID.ToString(), "apple", new LSL_List());

        Assert.NotEqual(ScriptBaseClass.NULL_KEY, result.ToString());
        Assert.Single(engine.PostedEvents);
        Assert.Equal("dataserver", engine.PostedEvents[0].EventName);
        Assert.Equal(result.ToString(), engine.PostedEvents[0].Params[0].ToString());
        Assert.Equal("2", engine.PostedEvents[0].Params[1].ToString());
    }
}
