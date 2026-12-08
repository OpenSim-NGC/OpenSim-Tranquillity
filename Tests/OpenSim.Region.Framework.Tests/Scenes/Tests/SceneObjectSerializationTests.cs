/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Xml;
using System.Linq;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Serialization.External;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Serialization;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests
{
    /// <summary>
    /// Basic scene object serialization tests.
    /// </summary>
    public class SceneObjectSerializationTests : OpenSimTestCase
    {

        /// <summary>
        /// Serialize and deserialize.
        /// </summary>
        [Fact]
        public void TestSerialDeserial()
        {
            TestHelpers.InMethod();

            Scene scene = new SceneHelpers().SetupScene();
            int partsToTestCount = 3;

            SceneObjectGroup so
                = SceneHelpers.CreateSceneObject(partsToTestCount, TestHelpers.ParseTail(0x1), "obj1", 0x10);
            SceneObjectPart[] parts = so.Parts;
            so.Name = "obj1";
            so.Description = "xpto";

            string xml = SceneObjectSerializer.ToXml2Format(so);
            Assert.True(!string.IsNullOrEmpty(xml));

            XmlDocument doc = new XmlDocument();
            doc.LoadXml(xml);
            XmlNodeList nodes = doc.GetElementsByTagName("SceneObjectPart");
            Assert.Equal(3, nodes.Count);

            SceneObjectGroup so2 = SceneObjectSerializer.FromXml2Format(xml);
            Assert.NotNull(so2);
            Assert.True(so2.Name == so.Name);
            Assert.True(so2.Description == so.Description);
        }

        /// <summary>
        /// This checks for a bug reported in mantis #7514
        /// </summary>
        [Fact]
        public void TestNamespaceAttribute()
        {
            TestHelpers.InMethod();

            Scene scene = new SceneHelpers().SetupScene();
            UserAccount account = new UserAccount(UUID.Zero, UUID.Random(), "Test", "User", string.Empty);
            scene.UserAccountService.StoreUserAccount(account);
            int partsToTestCount = 1;

            SceneObjectGroup so
                = SceneHelpers.CreateSceneObject(partsToTestCount, TestHelpers.ParseTail(0x1), "obj1", 0x10);
            SceneObjectPart[] parts = so.Parts;
            so.Name = "obj1";
            so.Description = "xpto";
            so.OwnerID = account.PrincipalID;
            so.RootPart.CreatorID = so.OwnerID;

            string xml = SceneObjectSerializer.ToXml2Format(so);
            Assert.True(!string.IsNullOrEmpty(xml));

            xml = ExternalRepresentationUtils.RewriteSOP(xml, "Test Scene", "http://localhost", scene.UserAccountService, UUID.Zero);
            //Console.WriteLine(xml);

            XmlDocument doc = new XmlDocument();
            doc.LoadXml(xml);

            XmlNodeList nodes = doc.GetElementsByTagName("SceneObjectPart");
            Assert.True(nodes.Count > 0);
            foreach (XmlAttribute a in nodes[0].Attributes)
            {
                int count = a.Name.Count(c => c == ':');
                Assert.Equal(1, count);
            }
            nodes = doc.GetElementsByTagName("CreatorData");
            Assert.True(nodes.Count > 0);
            foreach (XmlAttribute a in nodes[0].Attributes)
            {
                int count = a.Name.Count(c => c == ':');
                Assert.Equal(1, count);
            }

            SceneObjectGroup so2 = SceneObjectSerializer.FromXml2Format(xml);
            Assert.NotNull(so2);
            Assert.NotEqual(so.RootPart.CreatorIdentification, so2.RootPart.CreatorIdentification);
            Assert.Contains("http://", so2.RootPart.CreatorIdentification);
        }

        [Fact]
        public void FromXml2Format_MasksWithHighBitSet_KeepsObjectAndMasks()
        {
            new SceneHelpers().SetupScene();
            SceneObjectGroup so = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x1), "obj1", 0x10);
            SceneObjectPart part = so.RootPart;
            part.BaseMask = 0x8007E000;
            part.OwnerMask = 0x80006000;
            part.GroupMask = 0x80004000;
            part.EveryoneMask = 0x80002000;
            part.NextOwnerMask = 0x80008000;
            string xml = SceneObjectSerializer.ToXml2Format(so);

            SceneObjectGroup so2 = SceneObjectSerializer.FromXml2Format(xml);

            Assert.NotNull(so2);
            Assert.Equal(0x8007E000u, so2.RootPart.BaseMask);
            Assert.Equal(0x80006000u, so2.RootPart.OwnerMask);
            Assert.Equal(0x80004000u, so2.RootPart.GroupMask);
            Assert.Equal(0x80002000u, so2.RootPart.EveryoneMask);
            Assert.Equal(0x80008000u, so2.RootPart.NextOwnerMask);
        }

        [Fact]
        public void FromXml2Format_NegativeLegacyMask_ReadsAsUnsigned()
        {
            new SceneHelpers().SetupScene();
            SceneObjectGroup so = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x1), "obj1", 0x10);
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(SceneObjectSerializer.ToXml2Format(so));
            doc.GetElementsByTagName("BaseMask")[0].InnerText = "-1";

            SceneObjectGroup so2 = SceneObjectSerializer.FromXml2Format(doc.OuterXml);

            Assert.NotNull(so2);
            Assert.Equal(0xFFFFFFFFu, so2.RootPart.BaseMask);
        }

        [Fact]
        public void FromXml2Format_MediaWithRawChildElements_ReadsFollowingElements()
        {
            new SceneHelpers().SetupScene();
            SceneObjectGroup so = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x1), "obj1", 0x10);
            SceneObjectPart part = so.RootPart;
            part.Shape.Media = new PrimitiveBaseShape.MediaList { new MediaEntry { HomeURL = "http://example.org/" } };
            part.Shape.RenderMaterials = new Primitive.RenderMaterials
            {
                overrides = [new Primitive.RenderMaterials.RenderMaterialOverrideEntry { te_index = 0, data = "{\"bc\":[1,0,0,1]}" }]
            };
            part.Scale = new Vector3(2, 3, 4);
            part.SitTargetOrientation = new Quaternion(0, 0, 0.7071068f, 0.7071068f);

            // The standard form holds the media XML as escaped text. Some archives hold it as raw child elements.
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(SceneObjectSerializer.ToXml2Format(so));
            XmlNode media = doc.GetElementsByTagName("Media")[0];
            media.InnerXml = media.InnerText;
            Assert.NotNull(media.FirstChild as XmlElement);

            SceneObjectGroup so2 = SceneObjectSerializer.FromXml2Format(doc.OuterXml);

            Assert.NotNull(so2);
            SceneObjectPart part2 = so2.RootPart;
            Assert.Equal(new Vector3(2, 3, 4), part2.Scale);
            Assert.Equal(part.SitTargetOrientation, part2.SitTargetOrientation);
            Assert.NotNull(part2.Shape.RenderMaterials?.overrides);
            Assert.Equal("{\"bc\":[1,0,0,1]}", part2.Shape.RenderMaterials.overrides[0].data);
            Assert.NotNull(part2.Shape.Media);
            Assert.Equal("http://example.org/", part2.Shape.Media[0].HomeURL);
        }

        [Fact]
        public void CoalescedTryFromXml_PartWithoutShape_GroupCanBeWrittenAgain()
        {
            new SceneHelpers().SetupScene();
            SceneObjectGroup so1 = SceneHelpers.CreateSceneObject(2, TestHelpers.ParseTail(0x1), "obj1", 0x10);
            SceneObjectGroup so2 = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x1), "obj2", 0x20);
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(CoalescedSceneObjectsSerializer.ToXml(new CoalescedSceneObjects(UUID.Zero, so1, so2)));
            XmlNode shape = doc.GetElementsByTagName("Shape")[1]; // the first object's child part
            shape.ParentNode.RemoveChild(shape);

            Assert.True(CoalescedSceneObjectsSerializer.TryFromXml(doc.OuterXml, out CoalescedSceneObjects coa));
            Exception thrown = Record.Exception(() => CoalescedSceneObjectsSerializer.ToXml(coa));

            Assert.True(thrown == null, $"writing the coalesced object threw {thrown?.GetType().Name}");
            Assert.Equal(2, coa.Count);
            Assert.All(coa.Objects[0].Parts, p => Assert.NotNull(p.Shape));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CoalescedTryFromXmlData_Utf8BytesOfReadableXml_ReadsSameObjects(bool finalNul)
        {
            new SceneHelpers().SetupScene();
            SceneObjectGroup so1 = SceneHelpers.CreateSceneObject(2, TestHelpers.ParseTail(0x1), "obj1", 0x10);
            SceneObjectGroup so2 = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x1), "obj2", 0x20);
            string xml = CoalescedSceneObjectsSerializer.ToXml(new CoalescedSceneObjects(UUID.Zero, so1, so2));
            byte[] data = System.Text.Encoding.UTF8.GetBytes(finalNul ? xml + "\0" : xml);
            Assert.True(CoalescedSceneObjectsSerializer.TryFromXml(xml, out CoalescedSceneObjects fromString));

            bool read = CoalescedSceneObjectsSerializer.TryFromXmlData(data, out CoalescedSceneObjects fromData);

            Assert.True(read, "the bytes of a bundle that reads from a string were refused");
            Assert.Equal(fromString.Objects.Select(o => o.Name), fromData.Objects.Select(o => o.Name));
            Assert.Equal(fromString.Objects.Select(o => o.PrimCount), fromData.Objects.Select(o => o.PrimCount));
        }

        [Fact]
        public void FromXml2Format_PartWithoutShape_ObjectCanBeWrittenAgain()
        {
            new SceneHelpers().SetupScene();
            SceneObjectGroup so = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x1), "obj1", 0x10);
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(SceneObjectSerializer.ToXml2Format(so));
            XmlNode shape = doc.GetElementsByTagName("Shape")[0];
            shape.ParentNode.RemoveChild(shape);

            SceneObjectGroup so2 = SceneObjectSerializer.FromXml2Format(doc.OuterXml);
            Assert.NotNull(so2);
            Exception thrown = Record.Exception(() => SceneObjectSerializer.ToXml2Format(so2));

            Assert.True(thrown == null, $"writing the object threw {thrown?.GetType().Name}");
            Assert.NotNull(so2.RootPart.Shape);
        }
    }
}
