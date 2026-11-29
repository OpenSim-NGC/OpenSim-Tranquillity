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

using OpenMetaverse;

namespace OpenSim.Framework;

public interface ISceneObject
{
    string Name { get; }

    UUID UUID { get; }

    /// <summary>
    /// The owner of this object.
    /// </summary>
    UUID OwnerID { get; set; }

    ISceneObject CloneForNewScene();
    string ToXml2();
    string ExtraToXmlString();
    void ExtraFromXmlString(string xmlstr);
    string GetStateSnapshot();
    void SetState(string xmlstr, IScene s);
    bool HasGroupChanged { get; set; }

    // The three crossing members have default bodies, so that an implementer written without them still compiles: it
    // has no sample age, no cut and no avatars aboard, and what is set on it is ignored.

    /// <summary>
    /// For an object crossing to another region: how long ago (ms) the position and velocity it is sent with were taken.
    /// While the sending region holds the object it is measured on that region's own clock; the region that takes it in
    /// is given it as a duration, so no two clocks are ever compared. NaN when not known.
    /// </summary>
    double CrossingSampleAgeMs { get => double.NaN; set { } }

    /// <summary>
    /// For an object crossing to another region: how far (m) the position it is sent with was cut back from where its
    /// engine's last step took it (PhysicsActor.CrossingCutOffset). A region that takes the object in with the sample's
    /// age decides how much of it to add, in x and y and kept inside the region, unless it holds the object for its
    /// riders: a physical object is placed at the position it is given and its engine adds the cut when nothing is in
    /// that way (PhysicsActor.CrossedIn); any other object is placed with the cut added. Zero when nothing was cut or the
    /// age is not known.
    /// </summary>
    Vector3 CrossingCutOffset { get => Vector3.Zero; set { } }

    /// <summary>
    /// For an object crossing to another region: whether it has avatars seated or standing on it. A region that takes
    /// such an object in does not let the cut (<see cref="CrossingCutOffset"/>) move it into another parcel than the one
    /// at the position it was sent to, which is the one the avatars' access was checked for.
    /// </summary>
    bool CrossingCarriesAvatars { get => false; set { } }
}
