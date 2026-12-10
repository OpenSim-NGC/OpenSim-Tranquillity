/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Terrain.FileLoaders;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.World.Terrain.Tests;

public class RAW32LoaderTests : OpenSimTestCase
{
    // The smallest square that does not trim down to MaximumRegionSize.
    private const int OversizedSide = (int)(Constants.MaximumRegionSize + Constants.RegionSize);

    [Fact]
    public void LoadStream_TerrainLargerThanLargestRegion_IsRefusedWithoutReading()
    {
        using ZeroStream stream = new ZeroStream((long)OversizedSide * OversizedSide * 4);

        Assert.Throws<ArgumentException>(() => new RAW32().LoadStream(stream));
        Assert.Equal(0, stream.BytesRead);
    }

    [Fact]
    public void LoadStream_TerrainOfLargerRegion_LoadsAtItsOwnSize()
    {
        using ZeroStream stream = new ZeroStream(512L * 512 * 4);

        ITerrainChannel channel = new RAW32().LoadStream(stream);

        Assert.Equal(512, channel.Width);
        Assert.Equal(512, channel.Height);
    }

    [Fact]
    public void LoadFromStream_TerrainLargerThanLargestRegion_LeavesHeightmapUnchanged()
    {
        TerrainModule tm = new TerrainModule();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, tm);
        tm.InterfaceFillTerrain(new object[] { 30f });
        using ZeroStream stream = new ZeroStream((long)OversizedSide * OversizedSide * 4);

        Assert.Throws<ArgumentException>(() => tm.LoadFromStream("terrains/heightmap.r32", stream));

        Assert.Equal(30f, (float)scene.Heightmap[128, 128]);
        Assert.Equal(0, stream.BytesRead);
    }

    /// <summary>A readable stream of the given length that holds only zero bytes, without storing them.</summary>
    private sealed class ZeroStream(long length) : Stream
    {
        private long m_position;

        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;

        public override long Position
        {
            get => m_position;
            set => m_position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, length - m_position);
            if (n <= 0)
                return 0;
            Array.Clear(buffer, offset, n);
            m_position += n;
            BytesRead += n;
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
