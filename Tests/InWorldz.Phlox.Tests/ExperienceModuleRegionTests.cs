/* Copyright (c) 2026 Tranquillity contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Framework.Capabilities;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.ClientStack.LindenCaps;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Phlox.ScriptEngine;
using Xunit;
using Caps = OpenSim.Framework.Capabilities.Caps;
using OSDMap = OpenMetaverse.StructuredData.OSDMap;
using OSDArray = OpenMetaverse.StructuredData.OSDArray;
using Parallel = System.Threading.Tasks.Parallel;

namespace InWorldz.Phlox.Tests;

public class ExperienceModuleRegionTests
{
    private static ExperienceModule EnabledModule()
    {
        var module = new ExperienceModule();
        var config = new IniConfigSource();
        config.AddConfig("Experience").Set("Enabled", "true");
        module.Initialise(config);
        return module;
    }

    private static TestScene Scene(
        SceneHelpers helpers, string name, UUID regionId,
        UUID allowed, UUID trusted, UUID blocked, uint x = 1000, uint y = 1000)
    {
        var scene = helpers.SetupScene(name, regionId, x, y);
        scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { allowed };
        scene.RegionInfo.EstateSettings.KeyExperiences = new[] { trusted };
        scene.RegionInfo.EstateSettings.BlockedExperiences = new[] { blocked };
        return scene;
    }

    private static PhloxExperienceAdapter Adapter(Scene scene)
    {
        var host = SceneHelpers.AddSceneObject(scene, "host", UUID.Random()).RootPart;
        return new PhloxExperienceAdapter(scene, host);
    }

    private class ServiceStub : DispatchProxy
    {
        public Dictionary<UUID, bool> Permissions;
        public UUID[] AgentExperiences;
        public bool Fails;

        public static IExperienceService Create() => DispatchProxy.Create<IExperienceService, ServiceStub>();

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (Fails)
                throw new InvalidOperationException("no database");
            if (method.Name == nameof(IExperienceService.FetchExperiencePermissions))
                return Permissions ?? new Dictionary<UUID, bool>();
            if (method.Name == nameof(IExperienceService.GetAgentExperiences))
                return AgentExperiences ?? Array.Empty<UUID>();

            Type type = method.ReturnType;
            if (type.IsArray)
                return Array.CreateInstance(type.GetElementType()!, 0);
            return type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
        }
    }

    private sealed class RegionPair
    {
        public readonly UUID RegionA = UUID.Random(), RegionB = UUID.Random();
        public readonly UUID AllowedA = UUID.Random(), TrustedA = UUID.Random(), BlockedA = UUID.Random();
        public readonly UUID AllowedB = UUID.Random(), TrustedB = UUID.Random(), BlockedB = UUID.Random();
        public readonly UUID AdminA = UUID.Random(), AdminB = UUID.Random();
        public readonly TestScene A, B;
        public readonly ExperienceModule Module = EnabledModule();

        public RegionPair(bool load = false)
        {
            var helpers = new SceneHelpers();
            A = Scene(helpers, "Region A", RegionA, AllowedA, TrustedA, BlockedA);
            B = Scene(helpers, "Region B", RegionB, AllowedB, TrustedB, BlockedB, x: 1001);

            Module.AddRegion(A);
            Module.AddRegion(B);

            if (load)
            {
                // RegionLoaded registers the module interface itself; do not pre-register it here,
                // so the test proves that path instead of masking it.
                IExperienceService serviceA = ServiceStub.Create();
                ((ServiceStub)(object)serviceA).AgentExperiences = new[] { AdminA };
                IExperienceService serviceB = ServiceStub.Create();
                ((ServiceStub)(object)serviceB).AgentExperiences = new[] { AdminB };
                A.RegisterModuleInterface<IExperienceService>(serviceA);
                B.RegisterModuleInterface<IExperienceService>(serviceB);

                Module.RegionLoaded(A);
                Module.RegionLoaded(B);

                Assert.Same(Module, A.RequestModuleInterface<IExperienceModule>());
                Assert.Same(Module, B.RequestModuleInterface<IExperienceModule>());
            }
            else
            {
                A.RegisterModuleInterface<IExperienceModule>(Module);
                B.RegisterModuleInterface<IExperienceModule>(Module);
            }
        }
    }

    [Fact]
    public void AdapterUsesRequestedRegionPolicy()
    {
        var r = new RegionPair();
        PhloxExperienceAdapter adapter = Adapter(r.A);

        Assert.Equal(new[] { r.AllowedA }, adapter.GetAllowedExperiences(r.RegionA));
        Assert.Equal(new[] { r.TrustedA }, adapter.GetTrustedExperiences(r.RegionA));
        Assert.Equal(new[] { r.BlockedA }, adapter.GetBlockedExperiences(r.RegionA));
        Assert.Equal(new[] { r.AllowedB }, adapter.GetAllowedExperiences(r.RegionB));
        Assert.Equal(new[] { r.TrustedB }, adapter.GetTrustedExperiences(r.RegionB));
        Assert.Equal(new[] { r.BlockedB }, adapter.GetBlockedExperiences(r.RegionB));
        Assert.Empty(adapter.GetAllowedExperiences(UUID.Random()));
    }

    [Fact]
    public void RemovedRegionDoesNotSupplyPolicyOrLegacyLists()
    {
        var r = new RegionPair();

        r.Module.RemoveRegion(r.B);
        Assert.Equal(new[] { r.AllowedA }, r.Module.GetEstateAllowedExperiences(r.RegionA));
        Assert.Empty(r.Module.GetEstateAllowedExperiences(r.RegionB));
        Assert.Empty(r.Module.GetEstateKeyExperiences(r.RegionB));
        Assert.Empty(r.Module.GetEstateBlockedExperiences(r.RegionB));

        r.Module.RemoveRegion(r.A);
        Assert.Empty(r.Module.GetEstateAllowedExperiences());
        Assert.Empty(r.Module.GetEstateKeyExperiences());
        Assert.Empty(r.Module.GetEstateBlockedExperiences());
    }

    [Fact]
    public void RemovingReplacedSceneDoesNotEvictReplacement()
    {
        UUID region = UUID.Random();
        UUID oldAllowed = UUID.Random(), newAllowed = UUID.Random();
        var oldScene = Scene(new SceneHelpers(), "Old region", region,
            oldAllowed, UUID.Random(), UUID.Random());
        var newScene = Scene(new SceneHelpers(), "Replacement region", region,
            newAllowed, UUID.Random(), UUID.Random());
        ExperienceModule module = EnabledModule();
        module.AddRegion(oldScene);
        module.AddRegion(newScene);

        module.RemoveRegion(oldScene);
        Assert.Equal(new[] { newAllowed }, module.GetEstateAllowedExperiences(region));

        module.RemoveRegion(newScene);
        Assert.Empty(module.GetEstateAllowedExperiences(region));
        Assert.Empty(module.GetEstateAllowedExperiences());
    }

    [Fact]
    public void ConcurrentAddRemoveLeavesConsistentRegistry()
    {
        var helpers = new SceneHelpers();
        var scenes = Enumerable.Range(0, 6).Select(i => Scene(helpers, "Concurrent " + i,
            UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random(), x: 1000 + (uint)i)).ToArray();
        ExperienceModule module = EnabledModule();

        Parallel.For(0, scenes.Length - 1, i =>
        {
            module.AddRegion(scenes[i]);
            _ = module.GetEstateAllowedExperiences(scenes[i].RegionInfo.RegionID);
            module.RemoveRegion(scenes[i]);
        });

        foreach (TestScene removed in scenes.Take(scenes.Length - 1))
            Assert.Empty(module.GetEstateAllowedExperiences(removed.RegionInfo.RegionID));

        module.AddRegion(scenes[^1]);
        Assert.Equal(
            new[] { scenes[^1].RegionInfo.EstateSettings.AllowedExperiences.Single() },
            module.GetEstateAllowedExperiences(scenes[^1].RegionInfo.RegionID));
    }

    [Fact]
    public void BaseOnlyModuleDoubleRemainsSupported()
    {
        var scene = new SceneHelpers().SetupScene();
        UUID experience = UUID.Random(), trusted = UUID.Random(), blocked = UUID.Random();
        var estate = ExperienceWithdrawnTests.ChangingEstate.Create(experience, UUID.Random(), out IExperienceModule module);
        estate.Trusted.Add(trusted);
        estate.Blocked.Add(blocked);
        scene.RegisterModuleInterface(module);
        PhloxExperienceAdapter adapter = Adapter(scene);

        Assert.Equal(new[] { experience }, adapter.GetAllowedExperiences(UUID.Random()));
        Assert.Equal(new[] { trusted }, adapter.GetTrustedExperiences(UUID.Random()));
        Assert.Equal(new[] { blocked }, adapter.GetBlockedExperiences(UUID.Random()));
    }

    [Fact]
    public void RegionCapUsesOriginatingSceneAndFailsClosedAfterRemoval()
    {
        var r = new RegionPair(load: true);
        UUID agent = UUID.Random();
        using Caps capsA = NewCaps(r.A, agent);
        using Caps capsB = NewCaps(r.B, agent);
        r.A.EventManager.TriggerOnRegisterCaps(agent, capsA);
        r.B.EventManager.TriggerOnRegisterCaps(agent, capsB);

        OSDMap mapA = ReadRegionCap(capsA), mapB = ReadRegionCap(capsB);
        Assert.Equal(new[] { r.AllowedA }, Ids(mapA, "allowed"));
        Assert.Equal(new[] { r.TrustedA }, Ids(mapA, "trusted"));
        Assert.Equal(new[] { r.BlockedA }, Ids(mapA, "blocked"));
        Assert.Equal(new[] { r.AllowedB }, Ids(mapB, "allowed"));
        Assert.Equal(new[] { r.TrustedB }, Ids(mapB, "trusted"));
        Assert.Equal(new[] { r.BlockedB }, Ids(mapB, "blocked"));

        r.Module.RemoveRegion(r.B);
        OSDMap removed = ReadRegionCap(capsB);
        Assert.Empty(Ids(removed, "allowed"));
        Assert.Empty(Ids(removed, "trusted"));
        Assert.Empty(Ids(removed, "blocked"));
    }

    [Fact]
    public void OnNewClientUsesTheServiceCapturedForItsScene()
    {
        var helpers = new SceneHelpers();
        TestScene a = Scene(helpers, "Client A", UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random());
        TestScene b = Scene(helpers, "Client B", UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random(), x: 1001);

        UUID expA = UUID.Random(), expB = UUID.Random();
        IExperienceService serviceA = ServiceStub.Create();
        ((ServiceStub)(object)serviceA).Permissions = new Dictionary<UUID, bool> { [expA] = true };
        IExperienceService serviceB = ServiceStub.Create();
        ((ServiceStub)(object)serviceB).Permissions = new Dictionary<UUID, bool> { [expB] = false };
        a.RegisterModuleInterface<IExperienceService>(serviceA);
        b.RegisterModuleInterface<IExperienceService>(serviceB);

        ExperienceModule module = EnabledModule();
        module.AddRegion(a);
        module.AddRegion(b);
        module.RegionLoaded(a);
        module.RegionLoaded(b);

        UUID agentA = UUID.Random(), agentB = UUID.Random();
        a.EventManager.TriggerOnNewClient(Client(agentA));
        b.EventManager.TriggerOnNewClient(Client(agentB));

        var stored = (Dictionary<UUID, Dictionary<UUID, bool>>)typeof(ExperienceModule)
            .GetField("m_ExperiencePermissions", BindingFlags.NonPublic | BindingFlags.Instance)
            .GetValue(module);
        Assert.Equal(new Dictionary<UUID, bool> { [expA] = true }, stored[agentA]);
        Assert.Equal(new Dictionary<UUID, bool> { [expB] = false }, stored[agentB]);
    }

    private static IClientAPI Client(UUID agentId) => StubProxy.Create<IClientAPI>((method, args) =>
        method.Name == "get_AgentId" ? (true, (object)agentId) : (false, null));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void PermissionsThatCannotBeReadAreTakenForABlock(bool fails, bool withModule)
    {
        TestScene scene = Scene(new SceneHelpers(), "Region", UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random());
        IExperienceService service = ServiceStub.Create();
        ((ServiceStub)(object)service).Fails = fails;
        scene.RegisterModuleInterface(service);
        if (withModule)
        {
            ExperienceModule module = EnabledModule();
            module.AddRegion(scene);
            module.RegionLoaded(scene);
        }
        PhloxExperienceAdapter adapter = Adapter(scene);

        Assert.Equal(fails, adapter.IsAgentBlocked(UUID.Random(), UUID.Random()));
        Assert.False(adapter.IsAgentGranted(UUID.Random(), UUID.Random()));
    }

    [Fact]
    public void AlreadyIssuedAdminCapFailsClosedAfterRemoval()
    {
        var r = new RegionPair(load: true);
        UUID agent = UUID.Random();
        using Caps capsA = NewCaps(r.A, agent);
        using Caps capsB = NewCaps(r.B, agent);
        r.A.EventManager.TriggerOnRegisterCaps(agent, capsA);
        r.B.EventManager.TriggerOnRegisterCaps(agent, capsB);

        Assert.Equal(new[] { r.AdminA }, AdminIds(capsA));
        Assert.Equal(new[] { r.AdminB }, AdminIds(capsB));

        r.Module.RemoveRegion(r.B);

        Assert.Empty(AdminIds(capsB));
        Assert.Equal(new[] { r.AdminA }, AdminIds(capsA));
    }

    private static UUID[] AdminIds(Caps caps)
    {
        var handler = (IStreamedRequestHandler)caps.CapsHandlers["GetAdminExperiences"];
        OSDMap map = Assert.IsType<OSDMap>(OSDParser.DeserializeLLSDXml(
            handler.Handle(handler.Path, null, null, null)));
        return Ids(map, "experience_ids");
    }

    private static Caps NewCaps(Scene scene, UUID agent) => new(
        new BaseHttpServer(0), "127.0.0.1", 0, "/CAPS/" + UUID.Random(), agent,
        scene.RegionInfo.RegionName);

    private static OSDMap ReadRegionCap(Caps caps)
    {
        var handler = (IStreamedRequestHandler)caps.CapsHandlers["RegionExperiences"];
        return Assert.IsType<OSDMap>(OSDParser.DeserializeLLSDXml(
            handler.Handle(handler.Path, null, null, null)));
    }

    private static UUID[] Ids(OSDMap map, string key)
    {
        if (map[key] is not OSDArray values)
            return Array.Empty<UUID>();
        return values.Select(value => value.AsUUID()).ToArray();
    }
}
