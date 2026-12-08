/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using Xunit;

using OpenSim.Framework;
using OpenSim.Region.CoreModules.Scripting.ScriptModuleComms;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.OptionalModules.Scripting.JsonStore;
using OpenSim.Tests.Common;

namespace OpenSim.Region.CoreModules.Scripting.JsonStore.Tests;

/// <summary>
/// An object rezzed by JsonRezAtRoot gets STATUS_DIE_AT_EDGE only from the [EntityTransfer]
/// ScriptRezzedObjectsDieAtEdge setting, as an object rezzed by llRezObject does (Scene.RezObject), and never the
/// stored flag, which would also delete it when it crosses into a neighbouring region.
/// </summary>
public class JsonStoreRezDieAtEdgeTests : OpenSimTestCase
{
    private Scene m_scene = null!;
    private JsonStoreScriptModule m_jssm = null!;
    private SceneObjectGroup m_rezzer = null!;
    private UUID m_scriptId;

    public JsonStoreRezDieAtEdgeTests()
    {
        // JsonRezAtRoot finishes on the work pool; run that inline. The assembly runs one test at a time.
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    private void Build(bool scriptRezzedObjectsDieAtEdge)
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("JsonStore").Set("Enabled", "true");

        m_jssm = new JsonStoreScriptModule();
        m_scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(m_scene, config,
            new MockScriptEngine(), new ScriptModuleCommsModule(), new JsonStoreModule(), m_jssm);
        m_scene.ScriptRezzedObjectsDieAtEdge = scriptRezzedObjectsDieAtEdge;

        UUID owner = TestHelpers.ParseTail(0x1);
        m_rezzer = SceneHelpers.AddSceneObject(m_scene, 1, owner, "rezzer-", 0x100);
        m_rezzer.AbsolutePosition = new Vector3(128, 128, 20);
        TaskInventoryHelpers.AddSceneObject(m_scene.AssetService, m_rezzer.RootPart, "child", TestHelpers.ParseTail(0x200), owner);
        m_scriptId = TaskInventoryHelpers.AddScript(m_scene.AssetService, m_rezzer.RootPart).ItemID;
    }

    private SceneObjectGroup RezWithJsonRezAtRoot()
    {
        m_jssm.JsonRezAtRoot(m_rezzer.UUID, m_scriptId, "child",
            new Vector3(128, 128, 21), Vector3.Zero, Quaternion.Identity, "{}");
        return Assert.Single(m_scene.GetSceneObjectGroups(), g => g.RezzerID == m_rezzer.RootPart.UUID);
    }

    [Fact]
    public void JsonRezAtRoot_SettingOff_RezzesWithoutDieAtEdge()
    {
        TestHelpers.InMethod();
        Build(false);

        SceneObjectGroup so = RezWithJsonRezAtRoot();

        Assert.False(so.RootPart.DIE_AT_EDGE);
        Assert.False(so.DieAtVoidEdge);
        Assert.False(so.RootPart.GetDieAtEdge());
    }

    [Fact]
    public void JsonRezAtRoot_SettingOn_RezzesDyingAtAVoidEdgeOnly()
    {
        TestHelpers.InMethod();
        Build(true);

        SceneObjectGroup so = RezWithJsonRezAtRoot();

        Assert.True(so.DieAtVoidEdge);
        Assert.False(so.RootPart.DIE_AT_EDGE);   // the stored flag also acts at a crossing into a neighbour
        Assert.True(so.RootPart.GetDieAtEdge());   // what llGetStatus(STATUS_DIE_AT_EDGE) answers
    }
}
