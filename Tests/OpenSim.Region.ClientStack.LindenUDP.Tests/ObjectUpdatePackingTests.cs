/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// ObjectUpdate and ObjectUpdateCompressed datagrams as a viewer reads them: the body after the six byte header is
/// zero coded, then come the region data, a block count and that many blocks. Each variable length field carries its
/// own length in one or two bytes (message_template.msg), and the viewer reads exactly that many bytes.
/// </summary>
public class ObjectUpdatePackingTests : OpenSimTestCase
{
    private const byte ObjectUpdateId = 12; // high frequency
    private const byte ObjectUpdateCompressedId = 13; // high frequency
    private const byte ImprovedTerseObjectUpdateId = 15; // high frequency
    private const int CountIndex = 17; // after the header (7), region handle (8) and time dilation (2)

    public ObjectUpdatePackingTests()
    {
        // everything on this thread: the circuit is made when the packet is handled
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    private sealed class Viewer
    {
        public Scene Scene;
        public TestLLUDPServer Server;
        public ScenePresence Presence;
        public LLClientView Client;
    }

    private static Viewer AddViewer()
    {
        Scene scene = new SceneHelpers().SetupScene();
        TestLLUDPServer udpServer = ClientStackHelpers.AddUdpServer(scene);
        ScenePresence viewer = ClientStackHelpers.AddChildClient(
            scene, udpServer, TestHelpers.ParseTail(0x1), TestHelpers.ParseTail(0x2), 123456);
        LLClientView client = (LLClientView)viewer.ControllingClient;
        client.IsActive = true;
        return new Viewer { Scene = scene, Server = udpServer, Presence = viewer, Client = client };
    }

    /// <summary>
    /// A stored object that has not changed for a while, so the region sends it compressed for the viewer to cache
    /// (SceneObjectGroup.IsViewerCachable), or one that is not stored and goes in a full ObjectUpdate.
    /// </summary>
    private static SceneObjectPart AddPart(Viewer viewer, int tail, bool cachable)
    {
        SceneObjectGroup group = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x900), "part", tail);
        viewer.Scene.AddNewSceneObject(group, cachable);
        if (cachable)
        {
            // last changed long ago
            typeof(SceneObjectGroup)
                .GetField("timeLastChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(group, 0L);
        }
        Assert.Equal(cachable, group.IsViewerCachable);
        return group.RootPart;
    }

    /// <summary>Sends the queued updates, after dropping what the arrivals queued.</summary>
    private static void Flush(Viewer viewer, params SceneObjectPart[] parts)
    {
        viewer.Client.FlushPrimUpdates();
        viewer.Server.BuffersSent.Clear();

        foreach (SceneObjectPart part in parts)
            viewer.Client.SendEntityUpdate(part, PrimUpdateFlags.FullUpdate);
    }

    private static List<byte[]> Sent(Viewer viewer, byte messageId)
    {
        return viewer.Server.BuffersSent
            .Where(b => b.Category == ThrottleOutPacketType.Task && b.Data.Length > 6 && b.Data[6] == messageId)
            .Select(b => b.Data)
            .ToList();
    }

    private static byte[] Repeat(byte value, int count) => Enumerable.Repeat(value, count).ToArray();

    /// <summary>
    /// Expands the zero coded body as the viewer does (LLMessageSystem::zeroCodeExpand): a zero byte is followed by
    /// the length of its run of zeros.
    /// </summary>
    private static byte[] ZeroDecode(byte[] packet)
    {
        if ((packet[0] & Helpers.MSG_ZEROCODED) == 0)
            return packet;

        List<byte> body = new(packet[..6]);
        for (int i = 6; i < packet.Length; ++i)
        {
            if (packet[i] != 0)
            {
                body.Add(packet[i]);
                continue;
            }
            Assert.True(i + 1 < packet.Length, "the zero coded body ends in a zero without a run length");
            body.AddRange(new byte[packet[++i]]);
        }
        return body.ToArray();
    }

    private sealed class Reader(byte[] data, int pos)
    {
        public int Pos = pos;

        public int Remaining => data.Length - Pos;

        public void Skip(int count, string field)
        {
            Assert.True(Pos + count <= data.Length,
                $"{field} ({count} bytes at {Pos}) runs past the end of the {data.Length} byte packet");
            Pos += count;
        }

        public byte U8(string field) { Skip(1, field); return data[Pos - 1]; }
        public int U16(string field) { Skip(2, field); return Utils.BytesToUInt16(data, Pos - 2); }
        public uint U32(string field) { Skip(4, field); return Utils.BytesToUInt(data, Pos - 4); }
        public UUID Uuid(string field) { Skip(16, field); return new UUID(data, Pos - 16); }
        public void Variable1(string field) => Skip(U8(field), field);
        public void Variable2(string field) => Skip(U16(field), field);
    }

    /// <summary>
    /// The FullID of each block of an ObjectUpdate, read field by field as the template lays it out. Asserts that the
    /// datagram carries at least one block and that its blocks end where the datagram does.
    /// </summary>
    private static List<UUID> ReadObjectUpdate(byte[] packet)
    {
        byte[] data = ZeroDecode(packet);
        Reader r = new(data, CountIndex);
        int count = r.U8("block count");
        Assert.True(count > 0, "an ObjectUpdate with no blocks");

        List<UUID> ids = new();
        for (int i = 0; i < count; ++i)
        {
            r.U32("ID");
            r.U8("State");
            ids.Add(r.Uuid("FullID"));
            r.Skip(4 + 1 + 1 + 1 + 12, "CRC to Scale");
            r.Variable1("ObjectData");
            r.Skip(4 + 4 + 23, "ParentID to ProfileHollow");
            r.Variable2("TextureEntry");
            r.Variable1("TextureAnim");
            r.Variable2("NameValue");
            r.Variable2("Data");
            r.Variable1("Text");
            r.Skip(4, "TextColor");
            r.Variable1("MediaURL");
            r.Variable1("PSBlock");
            r.Variable1("ExtraParams");
            r.Skip(16 + 16 + 4 + 1 + 4 + 1 + 12 + 12, "Sound to JointAxisOrAnchor");
        }
        Assert.True(r.Remaining == 0,
            $"the ObjectUpdate has {r.Remaining} bytes after its {count} blocks: the blocks were not read as written");
        return ids;
    }

    /// <summary>
    /// The FullID of each block of an ObjectUpdateCompressed: per block the update flags and the compressed data with
    /// its two byte length; the data starts with the FullID.
    /// </summary>
    private static List<UUID> ReadObjectUpdateCompressed(byte[] packet)
    {
        byte[] data = ZeroDecode(packet);
        Reader r = new(data, CountIndex);
        int count = r.U8("block count");
        Assert.True(count > 0, "an ObjectUpdateCompressed with no blocks");

        List<UUID> ids = new();
        for (int i = 0; i < count; ++i)
        {
            r.U32("UpdateFlags");
            int len = r.U16("Data length");
            int start = r.Pos;
            ids.Add(r.Uuid("FullID"));
            r.Pos = start;
            r.Skip(len, "Data");
        }
        Assert.True(r.Remaining == 0,
            $"the ObjectUpdateCompressed has {r.Remaining} bytes after its {count} blocks: the blocks were not read as written");
        return ids;
    }

    private static List<UUID> FullUpdates(Viewer viewer) =>
        Sent(viewer, ObjectUpdateId).SelectMany(ReadObjectUpdate).ToList();

    private static List<UUID> CompressedUpdates(Viewer viewer) =>
        Sent(viewer, ObjectUpdateCompressedId).SelectMany(ReadObjectUpdateCompressed).ToList();

    public static TheoryData<string> FieldsPastTheirFullUpdateLength => new()
    {
        "TextureAnim",
        "PSBlock",
        "ExtraParams",
        "TextureEntry",
    };

    /// <summary>
    /// Sets a field longer than its length prefix in a full ObjectUpdate block: one byte for the texture animation,
    /// particles and extra parameters, two for the texture entry.
    /// </summary>
    private static void SetOversizedField(SceneObjectPart part, string field)
    {
        switch (field)
        {
            case "TextureAnim":
                part.TextureAnimation = Repeat(0x11, 300);
                break;
            case "PSBlock":
                part.ParticleSystem = Repeat(0x11, 300);
                break;
            case "ExtraParams":
                // a PBR material on each of 16 faces: 1 + 6 + 1 + 16 * 17 bytes
                Primitive.RenderMaterials.RenderMaterialEntry[] entries = new Primitive.RenderMaterials.RenderMaterialEntry[16];
                for (int i = 0; i < entries.Length; ++i)
                {
                    entries[i].te_index = (byte)i;
                    entries[i].id = TestHelpers.ParseTail(0x700 + i);
                }
                part.Shape.RenderMaterials = new Primitive.RenderMaterials { entries = entries };
                Assert.True(part.Shape.ExtraParams.Length > 255);
                break;
            case "TextureEntry":
                // zero codes to a few hundred bytes, so the datagram has room for it
                part.Shape.TextureEntry = new byte[70000];
                break;
        }
    }

    [Theory]
    [MemberData(nameof(FieldsPastTheirFullUpdateLength))]
    public void ProcessEntityUpdates_FieldPastItsFullUpdateLength_BlockIsRefusedAndTheRestRead(string field)
    {
        TestHelpers.InMethod();
        Viewer viewer = AddViewer();
        SceneObjectPart before = AddPart(viewer, 0x10, false);
        SceneObjectPart oversized = AddPart(viewer, 0x20, false);
        SceneObjectPart after = AddPart(viewer, 0x30, false);
        SetOversizedField(oversized, field);

        Flush(viewer, before, oversized, after);
        viewer.Client.FlushPrimUpdates();

        List<UUID> sent = FullUpdates(viewer);
        Assert.Equal(new[] { before.UUID, after.UUID }.Order(), sent.Order());

        viewer.Scene.CloseAgent(viewer.Presence.UUID, true);
    }

    [Theory]
    [InlineData("TextureEntry")]
    [InlineData("TextureAnim")]
    public void ProcessEntityUpdates_CompressedFieldPastItsLength_BlockIsRefusedAndTheRestRead(string field)
    {
        TestHelpers.InMethod();
        Viewer viewer = AddViewer();
        SceneObjectPart before = AddPart(viewer, 0x10, true);
        SceneObjectPart oversized = AddPart(viewer, 0x20, true);
        SceneObjectPart after = AddPart(viewer, 0x30, true);
        // two bytes of length, then two zero bytes (LLViewerObject reads a four byte length)
        if (field == "TextureEntry")
            oversized.Shape.TextureEntry = new byte[70000];
        else
            oversized.TextureAnimation = new byte[70000];

        Flush(viewer, before, oversized, after);
        viewer.Client.FlushPrimUpdates();

        List<UUID> sent = CompressedUpdates(viewer);
        Assert.Equal(new[] { before.UUID, after.UUID }.Order(), sent.Order());

        viewer.Scene.CloseAgent(viewer.Presence.UUID, true);
    }

    [Fact]
    public void ProcessEntityUpdates_CompressedExtraParamsPastTheFullUpdateLength_IsSent()
    {
        TestHelpers.InMethod();
        Viewer viewer = AddViewer();
        SceneObjectPart part = AddPart(viewer, 0x10, true);
        SetOversizedField(part, "ExtraParams");

        Flush(viewer, part);
        viewer.Client.FlushPrimUpdates();

        Assert.Equal(new[] { part.UUID }, CompressedUpdates(viewer));

        viewer.Scene.CloseAgent(viewer.Presence.UUID, true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProcessEntityUpdates_FirstBlockEndsPastTheSplitPoint_IsSentOnceWithoutAnEmptyDatagram(bool compressed)
    {
        TestHelpers.InMethod();
        Viewer viewer = AddViewer();
        SceneObjectPart part = AddPart(viewer, 0x10, compressed);
        // ends past MAXPAYLOAD - 300 (full) and MAXPAYLOAD - 200 (compressed), well inside one datagram
        part.Shape.TextureEntry = Repeat(0x22, 1100);

        Flush(viewer, part);
        viewer.Client.FlushPrimUpdates();

        byte messageId = compressed ? ObjectUpdateCompressedId : ObjectUpdateId;
        List<byte[]> packets = Sent(viewer, messageId);
        Assert.All(packets, p => Assert.True(p[CountIndex] > 0, "a datagram with no blocks"));
        List<UUID> sent = compressed ? CompressedUpdates(viewer) : FullUpdates(viewer);
        Assert.Equal(new[] { part.UUID }, sent);

        viewer.Scene.CloseAgent(viewer.Presence.UUID, true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProcessEntityUpdates_LargeBlockThatFitsTheDatagram_IsSentWithTheRestOfTheCallback(bool compressed)
    {
        TestHelpers.InMethod();
        Viewer viewer = AddViewer();
        SceneObjectPart large = AddPart(viewer, 0x10, compressed);
        SceneObjectPart other = AddPart(viewer, 0x20, compressed);
        ScenePresence avatar = SceneHelpers.AddScenePresence(viewer.Scene, TestHelpers.ParseTail(0x300));
        // codes to about 2800 bytes; half as much again for the worst case would pass the 4096 byte buffer
        large.Shape.TextureEntry = Repeat(0x22, 2800);

        Flush(viewer, large, other);
        viewer.Client.SendEntityUpdate(avatar, PrimUpdateFlags.TerseUpdate);
        Exception thrown = Record.Exception(() => viewer.Client.FlushPrimUpdates());

        Assert.Null(thrown);
        List<UUID> sent = compressed ? CompressedUpdates(viewer) : FullUpdates(viewer);
        Assert.Equal(new[] { large.UUID, other.UUID }.Order(), sent.Order());
        Assert.NotEmpty(Sent(viewer, ImprovedTerseObjectUpdateId));

        viewer.Scene.CloseAgent(viewer.Presence.UUID, true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProcessEntityUpdates_BlockLargerThanADatagram_IsDroppedAndTheRestSent(bool compressed)
    {
        TestHelpers.InMethod();
        Viewer viewer = AddViewer();
        SceneObjectPart before = AddPart(viewer, 0x10, compressed);
        SceneObjectPart large = AddPart(viewer, 0x20, compressed);
        SceneObjectPart after = AddPart(viewer, 0x30, compressed);
        ScenePresence avatar = SceneHelpers.AddScenePresence(viewer.Scene, TestHelpers.ParseTail(0x300));
        large.Shape.TextureEntry = Repeat(0x22, 5000);

        Flush(viewer, before, large, after);
        viewer.Client.SendEntityUpdate(avatar, PrimUpdateFlags.TerseUpdate);
        Exception thrown = Record.Exception(() => viewer.Client.FlushPrimUpdates());

        Assert.Null(thrown);
        List<UUID> sent = compressed ? CompressedUpdates(viewer) : FullUpdates(viewer);
        Assert.Equal(new[] { before.UUID, after.UUID }.Order(), sent.Order());
        Assert.NotEmpty(Sent(viewer, ImprovedTerseObjectUpdateId));

        viewer.Scene.CloseAgent(viewer.Presence.UUID, true);
    }
}
