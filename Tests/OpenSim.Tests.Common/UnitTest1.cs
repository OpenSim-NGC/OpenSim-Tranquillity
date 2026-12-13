using System.Collections;
using OpenSim.Region.Framework.Scenes.Animation;
using OpenSim.Region.UserStatistics;

namespace OpenSim.Tests.Common;

public class RegionServerWwwRootAssetTests
{
    [Fact]
    public void DefaultAvatarAnimations_KnownAnimation_LoadsAnimationFromWwwRoot()
    {
        var animation = DefaultAvatarAnimations.GetDefaultAnimation("STAND");

        animation.Should().NotBe(OpenMetaverse.UUID.Zero);
    }

    [Theory]
    [InlineData("prototype.js")]
    [InlineData("sim.css")]
    [InlineData("sim.html")]
    public void PrototypeDistributor_WwwRootAsset_RendersAsset(string assetName)
    {
        var distributor = new Prototype_distributor(assetName);
        var model = distributor.ProcessModel(new Hashtable());

        var rendered = distributor.RenderView(model);

        rendered.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void UpdaterDistributor_WwwRootAsset_RendersAsset()
    {
        var distributor = new Updater_distributor();

        var rendered = distributor.RenderView(distributor.ProcessModel(new Hashtable()));

        rendered.Should().NotBeNullOrWhiteSpace();
    }
}