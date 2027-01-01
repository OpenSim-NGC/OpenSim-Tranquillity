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
using OpenMetaverse.StructuredData;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.Framework.Interfaces;

/// <summary>
/// A module that registers ChatSessionRequest for this scene and delegates
/// voice requests to IVoiceChatSessionHandler. Register when adding the
/// region and unregister when removing it, before the next caps registration.
/// </summary>
public interface IChatSessionRequestOwner { }

/// <summary>
/// The voice side of the ChatSessionRequest capability.
///
/// ChatSessionRequest is one capability shared by conferences, group chat and voice, and a
/// capability can have only one handler per agent. When a conference module owns it, the voice
/// module registers this interface instead and the owner hands it the voice requests
/// ("start p2p voice", "call", "decline p2p voice"). Without this, the owner has no way to answer
/// them, and a 403 on "start p2p voice" - which the viewer sends every time a person-to-person IM
/// window opens - shows "voice not allowed" in that window.
/// </summary>
public interface IVoiceChatSessionHandler
{
    /// <summary>
    /// Answer one ChatSessionRequest whose LLSD body has already been read.
    /// </summary>
    /// <param name="agentID">The agent the capability belongs to.</param>
    /// <param name="scene">The region the request arrived in.</param>
    /// <param name="body">The parsed request body.</param>
    /// <param name="response">The response to fill in.</param>
    void ServeVoiceChatSession(UUID agentID, Scene scene, OSDMap body, IOSHttpResponse response);
}
