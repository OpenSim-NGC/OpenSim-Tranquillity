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


using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Region.CoreModules.Framework.EntityTransfer;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Serialization;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Avatar.Attachments.Tests;

/// <summary>
/// An attachment that an Experience put on is known as that also in the next region, which takes it off where the
/// Experience can't run.
/// </summary>
public class AttachmentExperienceTests : OpenSimTestCase
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnArrivingAttachmentKeepsTheExperienceThatPutItOn(bool byExperience)
    {
        UUID experience = byExperience ? UUID.Random() : UUID.Zero, item = UUID.Random();
        Scene scene = new SceneHelpers().SetupScene();
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        SceneHelpers.SetupSceneModules(scene, config, new AttachmentsModule(), new BasicInventoryAccessModule());
        ScenePresence wearer = SceneHelpers.AddScenePresence(scene, UUID.Random());

        SceneObjectGroup worn = SceneHelpers.CreateSceneObject(1, wearer.UUID, "worn", 0x10);
        worn.RootPart.Shape.State = 1;
        worn.FromItemID = item;
        worn.AttachedExperienceID = experience;
        // As it goes to another simulator
        SceneObjectGroup arriving = SceneObjectSerializer.FromXml2Format(SceneObjectSerializer.ToXml2Format(worn));
        arriving.ExtraFromXmlString(worn.ExtraToXmlString());
        Assert.True(scene.AddSceneObject(arriving));

        SceneObjectGroup attached = Assert.Single(wearer.GetAttachments());
        Assert.Equal(experience, attached.AttachedExperienceID);
        Assert.Equal(item, attached.FromItemID);
    }

    /// <summary>
    /// The attachments of a visitor from another grid can come after the avatar. Those that come first are looked at when
    /// it arrives.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatArrivesAfterTheAvatarIsLookedAtOnceItIsAttached(bool avatarIsHere)
    {
        Scene scene = new SceneHelpers().SetupScene();
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        config.Configs["Modules"].Set("EntityTransferModule", "BasicEntityTransferModule");
        var transfer = new EntityTransferModule();
        SceneHelpers.SetupSceneModules(scene, config, new AttachmentsModule(), new BasicInventoryAccessModule(), transfer);
        var experiences = DispatchProxy.Create<IExperienceModule, Checked>();
        scene.RegisterModuleInterface(experiences);
        ScenePresence wearer = SceneHelpers.AddScenePresence(scene, UUID.Random());
        wearer.IsChildAgent = !avatarIsHere;
        SceneObjectGroup worn = SceneHelpers.CreateSceneObject(1, wearer.UUID, "worn", 0x10);
        worn.RootPart.Shape.State = 1;
        worn.FromItemID = UUID.Random();
        worn.AttachedExperienceID = UUID.Random();

        Assert.True(transfer.HandleIncomingAttachments(wearer, new List<SceneObjectGroup> { worn }));

        Assert.Same(worn, Assert.Single(wearer.GetAttachments()));
        Assert.Equal(avatarIsHere ? new[] { worn.AttachedExperienceID } : Array.Empty<UUID>(), ((Checked)(object)experiences).Worn);
    }

    public class Checked : DispatchProxy
    {
        public readonly List<UUID> Worn = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IExperienceModule.CheckAttachments))
                Worn.AddRange(((ScenePresence)args![0]!).GetAttachments().Select(a => a.AttachedExperienceID));
            return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }

    [Theory]
    [InlineData("", false, false)]
    [InlineData(null, false, false)]
    [InlineData("<ExtraFromItemID>{0}</ExtraFromItemID>", true, false)]   // from a simulator that doesn't send the other
    [InlineData("<ExtraFromItemID>{0}", true, false)]
    [InlineData("<ExtraExperienceID>{1}</ExtraExperienceID>", false, true)]
    [InlineData("<ExtraFromItemID>{0}</ExtraFromItemID><ExtraExperienceID>{1}</ExtraExperienceID>", true, true)]
    [InlineData("<ExtraFromItemID>x</ExtraFromItemID><ExtraExperienceID>", false, false)]
    public void WhatComesWithAnObjectIsReadAsFarAsItIsThere(string? extra, bool hasItem, bool hasExperience)
    {
        UUID item = UUID.Random(), experience = UUID.Random();
        SceneObjectGroup group = SceneHelpers.CreateSceneObject(1, UUID.Random());
        group.FromItemID = group.AttachedExperienceID = UUID.Random();

        group.ExtraFromXmlString(extra is null ? null : string.Format(extra, item, experience));

        Assert.Equal(hasItem ? item : UUID.Zero, group.FromItemID);
        Assert.Equal(hasExperience ? experience : UUID.Zero, group.AttachedExperienceID);
    }
}
