/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using OpenMetaverse;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

public class PhloxExperienceAdapterTests
{
    [Fact]
    public void IsAgentGrantedFallsBackToServiceOnModuleCacheMiss()
    {
        var scene = new SceneHelpers().SetupScene();
        var host = SceneHelpers.AddSceneObject(scene, "host", UUID.Random()).RootPart;
        UUID experience = UUID.Random(), agent = UUID.Random();

        IExperienceModule module = StubProxy.Create<IExperienceModule>((method, args) =>
        {
            if (method.Name == nameof(IExperienceModule.GetExperiencePermission))
                return (true, ExperiencePermission.None);
            return (false, null);
        });
        IExperienceService service = StubProxy.Create<IExperienceService>((method, args) =>
        {
            if (method.Name == nameof(IExperienceService.FetchExperiencePermissions))
                return (true, new Dictionary<UUID, bool> { [experience] = true });
            return (false, null);
        });
        scene.RegisterModuleInterface(module);
        scene.RegisterModuleInterface(service);
        var adapter = new PhloxExperienceAdapter(scene, host);

        Assert.True(adapter.IsAgentGranted(experience, agent));
    }
}
