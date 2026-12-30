/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.Scripting.LSLHttp;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ScriptEngine.Yengine.Tests;

/// <summary>
/// A script asking for a URL and another script being removed at the same moment must both finish. YEngine holds its
/// script list's lock while it tells the URL module that a script is gone, and the module then takes its own lock. So
/// the module must not hold its lock when it posts http_request, which takes YEngine's. It did, and a region where the
/// two met ran no scripts and saved none until it was restarted.
///
/// The test forces that meeting with a real Yengine (not started) and the real URL module: the http_request is on its
/// way to YEngine when the removal has YEngine's lock and is about to call the module.
/// </summary>
public sealed class YEngineUrlLockOrderTests : IDisposable
{
    // YEngine makes folders for the scripts' saved states under this one.
    private readonly DirectoryInfo m_states = Directory.CreateTempSubdirectory("YEngineUrlLockOrderTests");

    public void Dispose() => m_states.Delete(true);

    private static readonly TimeSpan Step = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Cap = TimeSpan.FromSeconds(10);

    /// <summary>The URL module as it is once its region is up, serving from an HTTP server that is not started.</summary>
    private sealed class ReadyUrlModule : UrlModule
    {
        public ReadyUrlModule(int totalUrls)
        {
            m_enabled = true;
            m_HttpServer = m_HttpsServer = new BaseHttpServer(9999);
            ExternalHostNameForLSL = "127.0.0.1";
            TotalUrls = totalUrls;
        }
    }

    private static FieldInfo Field(string name)
    {
        FieldInfo f = typeof(Yengine).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(f);
        return f;
    }

    [Theory]
    [InlineData(false, 10, "URL_REQUEST_GRANTED")]
    [InlineData(true, 10, "URL_REQUEST_GRANTED")]
    [InlineData(false, 0, "URL_REQUEST_DENIED")]
    [InlineData(true, 0, "URL_REQUEST_DENIED")]
    public async Task RequestURL_WhileAnotherScriptIsRemoved_BothFinish(bool secure, int totalUrls, string answer)
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneObjectPart host = SceneHelpers.AddSceneObject(scene).RootPart;
        UrlModule urls = new ReadyUrlModule(totalUrls);

        // A Yengine that has been initialised disabled: it has its config and its scene, and starts nothing.
        IConfigSource config = new IniConfigSource();
        config.AddConfig("YEngine").Set("Enabled", "false");
        Yengine yengine = new();
        yengine.Initialise(config);
        Field("m_Scene").SetValue(yengine, scene);
        Field("m_ScriptBasePath").SetValue(yengine, m_states.FullName);

        // The script to remove, as far as YEngine's list of scripts goes.
        UUID removedItem = UUID.Random();
        XMRInstance removed = new();
        removed.m_PartUUID = host.UUID;
        ((Dictionary<UUID, XMRInstance>)Field("m_InstancesDict").GetValue(yengine))[removedItem] = removed;

        using ManualResetEventSlim eventOnItsWay = new(false);
        using ManualResetEventSlim removalHasTheScriptList = new(false);
        yengine.OnScriptRemoved += _ => removalHasTheScriptList.Set();
        yengine.OnScriptRemoved += urls.ScriptRemoved;

        // Passes the module's events on to YEngine, once the removal has YEngine's lock.
        MockScriptEngine toYEngine = new();
        toYEngine.Initialise(new IniConfigSource());
        UUID askingItem = UUID.Random();
        toYEngine.PostEventHook += (itemID, parms) =>
        {
            eventOnItsWay.Set();
            removalHasTheScriptList.Wait(Step);
            yengine.PostScriptEvent(itemID, parms);
        };

        // Threads of their own, which do not keep the test run from ending if they never finish.
        Task asking = Task.Factory.StartNew(() => secure
                ? urls.RequestSecureURL(toYEngine, host, askingItem, null)
                : urls.RequestURL(toYEngine, host, askingItem, null),
            TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task removing = Task.Factory.StartNew(() =>
            {
                eventOnItsWay.Wait(Step);
                yengine.OnRemoveScript(host.LocalId, removedItem);
            }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Task both = Task.WhenAll(asking, removing);
        Task first = await Task.WhenAny(both, Task.Delay(Cap, TestContext.Current.CancellationToken));
        Assert.True(first == both, "the URL request and the script removal deadlocked");
        await both;   // passes on what either of them threw
        Assert.True(removalHasTheScriptList.IsSet);
        Assert.Equal(answer, Assert.Single(toYEngine.PostedEvents[askingItem]).Params[1].ToString());
        Assert.Equal(totalUrls == 0 ? 0 : totalUrls - 1, urls.GetFreeUrls());
    }
}
