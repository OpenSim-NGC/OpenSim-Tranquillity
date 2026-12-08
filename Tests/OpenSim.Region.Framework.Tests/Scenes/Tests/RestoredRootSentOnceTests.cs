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
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// A linkset loaded from the region store has not had its effective permissions worked out yet. The first time a
/// viewer is sent it, building the object flags (LLClientView.CreatePrimUpdateBlock through
/// Scene.Permissions.GenerateClientFlags) works them out. That first result must not count as a change: a change
/// schedules a full update of the root, so the root reached every viewer a second time.
/// </summary>
public class RestoredRootSentOnceTests : OpenSimTestCase
{
    private TestScene m_scene;
    private ScenePresence m_sp;
    private TestClient m_client;
    private SceneObjectGroup m_group;
    private readonly List<uint> m_seen = new();

    /// <summary>
    /// Stores a three-part linkset, loads the region's objects from the store as at startup, and adds the owner's
    /// avatar. Every part of the group the viewer is sent has its object flags built, as LLClientView does.
    /// </summary>
    private void Setup()
    {
        m_scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(m_scene, new IniConfigSource(), new DefaultPermissionsModule());

        UUID owner = TestHelpers.ParseTail(0x1);
        SceneObjectGroup stored = SceneHelpers.CreateSceneObject(3, owner, "restored", 0x100);
        m_scene.SimulationDataService.StoreObject(stored, m_scene.RegionInfo.RegionID);

        m_scene.LoadPrimsFromStorage(m_scene.RegionInfo.RegionID);
        m_group = m_scene.GetSceneObjectGroup(stored.UUID);
        Assert.NotNull(m_group);

        m_sp = SceneHelpers.AddScenePresence(m_scene, owner);
        m_client = (TestClient)m_sp.ControllingClient;
        m_client.OnReceivedEntityUpdate += (entity, flags) =>
        {
            if (entity is SceneObjectPart part && part.ParentGroup == m_group)
            {
                m_scene.Permissions.GenerateClientFlags(part, m_sp);
                m_seen.Add(part.LocalId);
            }
        };
    }

    [Fact]
    public void GenerateClientFlags_FirstSendOfRestoredGroup_SendsRootOnce()
    {
        TestHelpers.InMethod();
        Setup();

        // The viewer's first full send, then the scene's next send of scheduled updates.
        m_group.SendFullAnimUpdateToClient(m_client);
        m_group.Update();

        Assert.Equal(1, m_seen.Count(id => id == m_group.RootPart.LocalId));
        Assert.Equal(m_group.PrimCount, m_seen.Count);
    }

    [Fact]
    public void AggregatePerms_ChangeAfterFirstSend_SchedulesRootUpdate()
    {
        TestHelpers.InMethod();
        Setup();
        m_group.SendFullAnimUpdateToClient(m_client);
        m_group.Update();
        m_seen.Clear();

        // A change the viewer has not been sent: the owner may no longer copy the object.
        uint before = m_group.EffectiveOwnerPerms;
        foreach (SceneObjectPart part in m_group.Parts)
            part.OwnerMask &= ~(uint)OpenSim.Framework.PermissionMask.Copy;
        m_group.InvalidateDeepEffectivePerms();
        m_group.AggregatePerms();
        m_group.Update();

        Assert.NotEqual(before, m_group.EffectiveOwnerPerms);
        Assert.Contains(m_group.RootPart.LocalId, m_seen);
    }
}
