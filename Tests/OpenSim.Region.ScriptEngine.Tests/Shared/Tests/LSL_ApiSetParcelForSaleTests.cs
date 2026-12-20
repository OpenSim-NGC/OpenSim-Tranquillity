/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Reflection;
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

using LSL_Integer = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLInteger;
using LSL_List = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>
/// llSetParcelForSale refuses without PERMISSION_PRIVILEGED_LAND_ACCESS
/// granted by the object owner, and with malformed option lists.
/// </summary>
public class LSL_ApiSetParcelForSaleTests
{
    private sealed class StubEngine : IScriptEngine
    {
        public StubEngine(Scene world) => World = world;
        public Scene World { get; }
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
        public bool PostScriptEvent(UUID itemID, EventParams parms) => false;
        public bool PostObjectEvent(uint localID, EventParams parms) => false;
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

    private static (LSL_Api api, TaskInventoryItem item, SceneObjectPart part) MakeApi()
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneObjectPart part = SceneHelpers.AddSceneObject(scene).RootPart;
        // The script's owner must own the parcel under it for the permission
        // check to pass, so align the object owner with the land owner.
        UUID landOwner = scene.LandChannel.GetLandObject(part.AbsolutePosition).LandData.OwnerID;
        part.OwnerID = landOwner;
        var item = new TaskInventoryItem { ItemID = UUID.Random(), PermsGranter = landOwner, PermsMask = 0 };
        var api = new LSL_Api();
        api.Initialize(new StubEngine(scene), part, item);
        return (api, item, part);
    }

    [Fact]
    public void llSetParcelForSale_NoPrivilegedLandAccess_ReturnsNoPermissions()
    {
        (LSL_Api api, _, _) = MakeApi();

        int result = api.llSetParcelForSale(new LSL_Integer(1),
            new LSL_List(new LSL_Integer(ScriptBaseClass.PARCEL_SALE_PRICE), new LSL_Integer(100)));

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS, result);
    }

    [Fact]
    public void llSetParcelForSale_OddLengthOptions_ReturnsBadParams()
    {
        (LSL_Api api, TaskInventoryItem item, _) = MakeApi();
        item.PermsMask = ScriptBaseClass.PERMISSION_PRIVILEGED_LAND_ACCESS;

        int result = api.llSetParcelForSale(new LSL_Integer(1),
            new LSL_List(new LSL_Integer(ScriptBaseClass.PARCEL_SALE_PRICE)));

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_BAD_PARAMS, result);
    }

    [Fact]
    public void llSetParcelForSale_UnknownOptionKey_ReturnsBadParams()
    {
        (LSL_Api api, TaskInventoryItem item, _) = MakeApi();
        item.PermsMask = ScriptBaseClass.PERMISSION_PRIVILEGED_LAND_ACCESS;

        int result = api.llSetParcelForSale(new LSL_Integer(1),
            new LSL_List(new LSL_Integer(99), new LSL_Integer(100)));

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_BAD_PARAMS, result);
    }
}
