/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Concurrent;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>
/// Every key-value call of an experience script gets one dataserver event with the key it returned, also when the
/// store cannot be reached, which the remote connector reports by throwing.
/// </summary>
public class LSL_ApiKeyValueTests : OpenSimTestCase
{
    private static readonly UUID Experience = UUID.Parse("66666666-0000-4000-8000-00000000e066");

    public static TheoryData<string, Func<LSL_Api, string>, string> Calls => new()
    {
        { nameof(LSL_Api.llCreateKeyValue), api => api.llCreateKeyValue("k", "v"), "1,v" },
        { nameof(LSL_Api.llReadKeyValue), api => api.llReadKeyValue("k"), "1,stored" },
        { nameof(LSL_Api.llUpdateKeyValue), api => api.llUpdateKeyValue("k", "v", 0, ""), "1,v" },
        { nameof(LSL_Api.llDeleteKeyValue), api => api.llDeleteKeyValue("k"), "1,delete" },
        { nameof(LSL_Api.llKeyCountKeyValue), api => api.llKeyCountKeyValue(), "1,2" },
        { nameof(LSL_Api.llKeysKeyValue), api => api.llKeysKeyValue(0, 10), "1,a,b" },
        { nameof(LSL_Api.llDataSizeKeyValue), api => api.llDataSizeKeyValue(), "1,7,134217728" },
    };

    [Theory]
    [MemberData(nameof(Calls), DisableDiscoveryEnumeration = true)]
    public void AStoreThatCannotBeReachedAnswersWithAStorageError(string name, Func<LSL_Api, string> call, string answer)
    {
        Assert.NotEmpty(name);
        Assert.NotEmpty(answer);

        AssertAnswer("0," + ScriptBaseClass.XP_ERROR_STORAGE_EXCEPTION, call, storeFails: true);
    }

    [Theory]
    [MemberData(nameof(Calls), DisableDiscoveryEnumeration = true)]
    public void AStoreThatWorksAnswersOnce(string name, Func<LSL_Api, string> call, string answer)
    {
        Assert.NotEmpty(name);

        AssertAnswer(answer, call, storeFails: false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACallIsAnsweredOnce(bool storeFails)
    {
        // The dataserver's worker runs on this thread, and is done when the call returns
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        try
        {
            AssertAnswer(storeFails ? "0," + ScriptBaseClass.XP_ERROR_STORAGE_EXCEPTION : "1,stored",
                api => api.llReadKeyValue("k"), storeFails);
        }
        finally
        {
            Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        }
    }

    [Fact]
    public void TheSizeOfAnExperienceThatIsNotFoundIsAStorageError()
    {
        AssertAnswer("0," + ScriptBaseClass.XP_ERROR_STORAGE_EXCEPTION, api => api.llDataSizeKeyValue(),
            storeFails: false, info: null);
    }

    private static void AssertAnswer(string expected, Func<LSL_Api, string> call, bool storeFails)
        => AssertAnswer(expected, call, storeFails, new ExperienceInfo { public_id = Experience, quota = 128 });

    private static void AssertAnswer(string expected, Func<LSL_Api, string> call, bool storeFails, ExperienceInfo info)
    {
        MockScriptEngine engine = new();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, new IniConfigSource(), engine);
        scene.RegionInfo.EstateSettings.AllowedExperiences = [Experience];
        int storeCalls = 0;
        scene.RegisterModuleInterface(StubProxy.Create<IExperienceModule>((method, args) =>
        {
            if (method.Name == nameof(IExperienceModule.GetExperienceInfo))
                return (true, info);
            storeCalls++;
            if (storeFails)
                throw new InvalidOperationException("Experience service request failed");
            return (true, method.Name switch
            {
                nameof(IExperienceModule.GetKeyValue) => "stored",
                nameof(IExperienceModule.GetKeyCount) => 2,
                nameof(IExperienceModule.GetKeys) => new[] { "a", "b" },
                nameof(IExperienceModule.GetSize) => 7,
                _ => (object)"success"
            });
        }));
        SceneObjectGroup so = SceneHelpers.AddSceneObject(scene);
        TaskInventoryItem script = TaskInventoryHelpers.AddScript(scene.AssetService, so.RootPart);
        script.ExperienceID = Experience;
        LSL_Api api = new();
        api.Initialize(engine, so.RootPart, script);
        using BlockingCollection<EventParams> events = new();
        engine.PostEventHook += (_, e) => events.Add(e);

        string query = call(api);

        // Posted by the dataserver's worker
        Assert.True(events.TryTake(out EventParams answer, 10_000), "no dataserver event");
        Assert.Equal(1, storeCalls);
        Assert.Empty(events);
        Assert.Equal("dataserver", answer.EventName);
        Assert.Equal(query, answer.Params[0].ToString());
        Assert.Equal(expected, answer.Params[1].ToString());
    }
}
