/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenMetaverse.StructuredData;

namespace OpenSim.Framework.Tests
{
    /// <summary>
    /// The animations an agent is playing travel in the "animations" array of its agent data. An entry that is
    /// not a map carries no animation: it is skipped, and the entries that are maps are still read.
    /// </summary>
    // Pure unpacking; no process-wide state.
    public class AgentDataAnimationsTests
    {
        [Fact]
        public void Unpack_AnimationsEntryNotAMap_SkipsItAndKeepsTheOthers()
        {
            UUID first = UUID.Random();
            UUID second = UUID.Random();
            var sender = new AgentData
            {
                AgentID = UUID.Random(),
                RegionID = UUID.Random(),
                SessionID = UUID.Random(),
                Anims = [new Animation(first, 3, UUID.Zero), new Animation(second, 7, UUID.Zero)],
            };
            OSDMap packed = sender.Pack(new EntityTransferContext());
            var anims = (OSDArray)packed["animations"];
            anims.Insert(1, OSD.FromString("not an animation"));

            var back = new AgentData();
            back.Unpack(packed, null!, new EntityTransferContext());

            Assert.True(Array.TrueForAll(back.Anims, a => a != null),
                $"Anims holds a null: [{string.Join(", ", Array.ConvertAll(back.Anims, a => a == null ? "null" : a.AnimID.ToString()))}]");
            Assert.Equal([first, second], Array.ConvertAll(back.Anims, a => a.AnimID));
            Assert.Equal([3, 7], Array.ConvertAll(back.Anims, a => a.SequenceNum));
        }
    }
}
