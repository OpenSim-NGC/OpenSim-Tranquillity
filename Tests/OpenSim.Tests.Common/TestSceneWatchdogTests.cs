namespace OpenSim.Tests.Common;

public class TestSceneWatchdogTests
{
    [Fact]
    public void ManualFramesDoNotArmTheRegionWatchdog()
    {
        var scene = new SceneHelpers().SetupScene();
        try
        {
            scene.Update(1);
            Assert.False(scene.WatchdogEnabled);
        }
        finally
        {
            scene.Close();
        }
    }
}
