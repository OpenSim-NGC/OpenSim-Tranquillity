/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Server.RegionServer;
using OpenSim.Services.Interfaces;
using OpenSim.Services.UserAccountService;
using Xunit;
using Stub = OpenSim.Server.Base.Tests.EstateOwnerHomeTests.Stub;

namespace OpenSim.Server.Base.Tests;

/// <summary>
/// A server started without a terminal (with --background, as a service, or with its input redirected) has nobody to
/// answer a question, and a console whose input has ended has no more commands to read. Every loop that asks again
/// until it gets a good answer, or reads the next command, then got the same answer at once, forever, and filled the
/// log. Each such loop now stops with one error naming what to configure, or stops reading.
/// </summary>
[Collection("MainConsole")]
public sealed class PromptLoopWithoutInputTests
{
    /// <summary>Thrown by the fakes when a loop comes round again more often than any real start would.</summary>
    private sealed class AskedAgainAndAgainException() : Exception("asked again and again: the loop does not stop");

    /// <summary>A console nobody can answer, as with --background or redirected input.</summary>
    private sealed class NoInputConsole : CommandConsole
    {
        private int m_said;

        public NoInputConsole() : base("test") { }

        public override bool CanPrompt => false;

        public override string ReadLine(string p, bool isCommand, bool e)
            => throw new InvalidOperationException("ReadLine was called on a console with no input");

        public override void Output(string format) => Said();

        public override void Output(string format, params object[] components) => Said();

        private void Said()
        {
            if (++m_said > 200)
                throw new AskedAgainAndAgainException();
        }
    }

    private static T WithConsole<T>(ICommandConsole console, Func<T> act)
    {
        ICommandConsole previous = MainConsole.Instance;
        MainConsole.Instance = console;
        try
        {
            return act();
        }
        finally
        {
            MainConsole.Instance = previous;
        }
    }

    [Fact]
    public void RegionInfo_NoRegionFileAndNoConsoleInput_StopsWithErrorNamingTheFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "regionprompt-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(dir, "Regions.ini");
        Directory.CreateDirectory(dir);
        try
        {
            Exception error = WithConsole<Exception>(new NoInputConsole(), () => Record.Exception(
                () => new RegionInfo("DEFAULT REGION CONFIG", file, false, new IniConfigSource())));

            InvalidOperationException stop = Assert.IsType<InvalidOperationException>(error);
            Assert.Contains(file, stop.Message);
            Assert.Contains("region name", stop.Message);
            Assert.False(File.Exists(file));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Prompt_DefaultNotAnOptionAndNoConsoleInput_IsAnErrorNamingTheQuestion()
    {
        NoInputConsole console = new();

        Exception error = Record.Exception(() => console.Prompt("Pick one", "maybe", new List<string> { "yes", "no" }));

        InvalidOperationException stop = Assert.IsType<InvalidOperationException>(error);
        Assert.Contains("\"Pick one\"", stop.Message);
    }

    [Fact]
    public void Prompt_DefaultIsAnOptionAndNoConsoleInput_TakesTheDefault()
    {
        Assert.Equal("yes", new NoInputConsole().Prompt("Join?", "yes", new List<string> { "yes", "no" }));
    }

    /// <summary>The estate owner settings are all given, but the UUID is not one: asking again cannot help.</summary>
    [Fact]
    public void SetUpEstateOwnerOrStop_BadOwnerUuidInConfig_StopsWithErrorNamingTheSettings()
    {
        IniConfigSource accountConfig = new();
        accountConfig.AddConfig("UserAccountService").Set("StorageProvider", "OpenSim.Data.Null.dll");
        UserAccountService accounts = new(accountConfig);

        RegionInfo region = new() { RegionID = UUID.Random(), RegionName = "First Start" };
        region.EstateSettings = new EstateSettings();
        Scene scene = (Scene)RuntimeHelpers.GetUninitializedObject(typeof(Scene));
        typeof(SceneBase).GetProperty(nameof(SceneBase.RegionInfo))!.SetValue(scene, region);
        typeof(Scene).GetField("m_UserAccountService", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(scene, accounts);

        IniConfigSource config = new();
        IConfig estates = config.AddConfig("Estates");
        estates.Set("DefaultEstateOwnerName", "Estate Owner");
        estates.Set("DefaultEstateOwnerUUID", "not-a-uuid");
        estates.Set("DefaultEstateOwnerEMail", "owner@example.invalid");
        estates.Set("DefaultEstateOwnerPassword", "secret");

        OpenSimBase application = (OpenSimBase)RuntimeHelpers.GetUninitializedObject(typeof(OpenSimBase));
        application.Config = config;

        MethodInfo? setUp = typeof(OpenSimBase).GetMethod("SetUpEstateOwnerOrStop", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(setUp != null, "OpenSimBase has no SetUpEstateOwnerOrStop: the start-up loop retries SetUpEstateOwner forever");

        // A terminal is there, but every value comes from [Estates], so nothing would be asked again.
        Exception error = WithConsole<Exception>(new MockConsole(), () => Record.Exception(() => setUp.Invoke(application, [scene])));

        InvalidOperationException stop = Assert.IsType<InvalidOperationException>(Assert.IsType<TargetInvocationException>(error).InnerException);
        Assert.Contains("DefaultEstateOwnerUUID", stop.Message);
        Assert.True(region.EstateSettings.EstateOwner.IsZero());
    }

    private sealed class Accounts : UserAccountService
    {
        public Accounts(IConfigSource config) : base(config)
        {
            m_GridService = Stub.Create<IGridService>();
            m_GridUserService = Stub.Create<IGridUserService>();
        }
    }

    /// <summary>
    /// A first start with no terminal and no DefaultEstateOwnerEMail: the README says the email can be left blank,
    /// but the question had no default, so the start stopped there.
    /// </summary>
    [Fact]
    public void SetUpEstateOwner_NoEmailInConfigAndNoConsoleInput_MakesTheOwnerWithNoEmail()
    {
        IniConfigSource accountConfig = new();
        accountConfig.AddConfig("UserAccountService").Set("StorageProvider", "OpenSim.Data.Null.dll");

        RegionInfo region = new() { RegionID = UUID.Random(), RegionName = "First Start" };
        region.EstateSettings = new EstateSettings();
        Scene scene = (Scene)RuntimeHelpers.GetUninitializedObject(typeof(Scene));
        typeof(SceneBase).GetProperty(nameof(SceneBase.RegionInfo))!.SetValue(scene, region);
        typeof(Scene).GetField("m_UserAccountService", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(scene, new Accounts(accountConfig));

        UUID owner = UUID.Random();
        IniConfigSource config = new();
        IConfig estates = config.AddConfig("Estates");
        estates.Set("DefaultEstateOwnerName", "Estate Owner" + owner.ToString()[..8]);
        estates.Set("DefaultEstateOwnerUUID", owner.ToString());
        estates.Set("DefaultEstateOwnerPassword", "secret");

        OpenSimBase application = (OpenSimBase)RuntimeHelpers.GetUninitializedObject(typeof(OpenSimBase));
        application.Config = config;
        typeof(RegionApplicationBase).GetField("m_estateDataService", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(application, Stub.Create<IEstateDataService>());

        Exception error = WithConsole<Exception>(new NoInputConsole(), () => Record.Exception(
            () => typeof(OpenSimBase).GetMethod("SetUpEstateOwner", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(application, [scene])));

        Assert.True(error == null, error?.InnerException?.Message ?? error?.Message);
        Assert.Equal(owner, region.EstateSettings.EstateOwner);
    }

    /// <summary>
    /// The region is in no estate, and joining the one there is fails. With nobody to answer, every try took the same
    /// default estate and failed the same way.
    /// </summary>
    [Fact]
    public void PopulateRegionEstateInfo_JoinFailsAndNoConsoleInput_StopsWithErrorNamingTheSetting()
    {
        int links = 0;
        EstateSettings existing = new() { EstateID = 101, EstateName = "Existing" };
        IEstateDataService estates = Stub.Create<IEstateDataService>((m, a) => m.Name switch
        {
            nameof(IEstateDataService.LoadEstateSettings) when a?.Length == 2 => (true, new EstateSettings()),
            nameof(IEstateDataService.LoadEstateSettingsAll) => (true, new List<EstateSettings> { existing }),
            nameof(IEstateDataService.GetEstates) => (true, new List<int> { 101 }),
            nameof(IEstateDataService.LinkRegion) => ++links > 50 ? throw new AskedAgainAndAgainException() : (true, false),
            _ => (false, null),
        });

        OpenSimBase application = (OpenSimBase)RuntimeHelpers.GetUninitializedObject(typeof(OpenSimBase));
        application.Config = new IniConfigSource();
        typeof(RegionApplicationBase).GetField("m_estateDataService", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(application, estates);
        RegionInfo region = new() { RegionID = UUID.Random(), RegionName = "No Estate" };

        Exception error = WithConsole<Exception>(new NoInputConsole(), () => Record.Exception(() => application.PopulateRegionEstateInfo(region)));

        InvalidOperationException stop = Assert.IsType<InvalidOperationException>(error);
        Assert.Contains("DefaultEstateName", stop.Message);
        Assert.Equal(1, links);
    }

    /// <summary>A command console that reads lines, counting each read.</summary>
    private sealed class CountingConsole : CommandConsole
    {
        public int Reads;

        public CountingConsole() : base("test") { }

        public override string ReadLine(string p, bool isCommand, bool e)
        {
            Interlocked.Increment(ref Reads);
            return base.ReadLine(p, isCommand, e);
        }
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource m_started = new();
        private readonly CancellationTokenSource m_stopping = new();

        public StartedLifetime() => m_started.Cancel();

        public CancellationToken ApplicationStarted => m_started.Token;
        public CancellationToken ApplicationStopping => m_stopping.Token;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => m_stopping.Cancel();
    }

    /// <summary>
    /// Standard input at its end (/dev/null, a closed pipe, a service): reading gives null at once, every time. The
    /// console loop read again straight away, forever, writing the prompt each time.
    /// </summary>
    [Fact]
    public async Task RegionConsoleRunner_InputAtEnd_StopsReading()
    {
        CountingConsole console = new();
        TextReader stdin = Console.In;
        ICommandConsole previous = MainConsole.Instance;
        Console.SetIn(new StringReader(string.Empty));
        MainConsole.Instance = console;
        try
        {
            RegionConsoleRunnerService runner = new(new NullLogger<RegionConsoleRunnerService>(), new StartedLifetime());
            using CancellationTokenSource stop = new();

            await runner.StartAsync(stop.Token);
            await Task.Delay(300, TestContext.Current.CancellationToken);
            stop.Cancel();
            await runner.StopAsync(CancellationToken.None);

            Assert.Equal(1, console.Reads);
        }
        finally
        {
            MainConsole.Instance = previous;
            Console.SetIn(stdin);
        }
    }
}
