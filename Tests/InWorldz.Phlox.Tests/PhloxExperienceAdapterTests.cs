/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using OpenMetaverse;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>The adapter answers from the module's cache, and asks the service what the cache doesn't have.</summary>
public class PhloxExperienceAdapterTests
{
    private readonly UUID m_experience = UUID.Random(), m_agent = UUID.Random();
    private int m_asked;

    private PhloxExperienceAdapter Adapter(ExperiencePermission cached, Func<Dictionary<UUID, bool>> stored)
    {
        var scene = new SceneHelpers().SetupScene();
        var host = SceneHelpers.AddSceneObject(scene, "host", UUID.Random()).RootPart;
        scene.RegisterModuleInterface(StubProxy.Create<IExperienceModule>((method, args) =>
            method.Name == nameof(IExperienceModule.GetExperiencePermission) ? (true, cached) : (false, null)));
        scene.RegisterModuleInterface(StubProxy.Create<IExperienceService>((method, args) =>
        {
            if (method.Name != nameof(IExperienceService.FetchExperiencePermissions)) return (false, null);
            m_asked++;
            return (true, stored());
        }));
        return new PhloxExperienceAdapter(scene, host);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatTheCacheDoesNotHaveIsReadFromTheService(bool allow)
    {
        var adapter = Adapter(ExperiencePermission.None, () => new() { [m_experience] = allow });
        Assert.Equal(allow, adapter.IsAgentGranted(m_experience, m_agent));
        Assert.Equal(!allow, adapter.IsAgentBlocked(m_experience, m_agent));
    }

    [Fact]
    public void AnAvatarNobodyKnowsIsNeitherGrantedNorBlocked()
    {
        var adapter = Adapter(ExperiencePermission.None, () => new());
        Assert.False(adapter.IsAgentGranted(m_experience, m_agent));
        Assert.False(adapter.IsAgentBlocked(m_experience, m_agent));
    }

    [Theory]
    [InlineData(ExperiencePermission.Allowed)]
    [InlineData(ExperiencePermission.Blocked)]
    public void WhatTheCacheHasWinsAndTheServiceIsNotAsked(ExperiencePermission cached)
    {
        var adapter = Adapter(cached, () => new() { [m_experience] = cached != ExperiencePermission.Allowed });
        Assert.Equal(cached == ExperiencePermission.Allowed, adapter.IsAgentGranted(m_experience, m_agent));
        Assert.Equal(cached == ExperiencePermission.Blocked, adapter.IsAgentBlocked(m_experience, m_agent));
        Assert.Equal(0, m_asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AServiceThatFailsGrantsNothing(bool throws)
    {
        var adapter = Adapter(ExperiencePermission.None, () => throws ? throw new InvalidOperationException("service down") : null);
        Assert.False(adapter.IsAgentGranted(m_experience, m_agent));
        Assert.True(adapter.IsAgentBlocked(m_experience, m_agent));
    }
}
