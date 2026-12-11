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


using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Avatar.Friends.Tests;

/// <summary>
/// Ending a Hypergrid friendship deletes it on this grid and tells the friend's grid, at the address in the friend's
/// universal identifier. The address was taken from the wrong field (the last name), so the other grid was sent
/// "Last/hgfriends", never heard of the end, and kept the friendship.
/// </summary>
public class HGFriendshipEndTests : OpenSimTestCase
{
    [Theory]
    [InlineData("2b0f0000-0000-4000-8000-00000000f00d;http://172.17.0.1:9700/;Bravo Friend;s3cr3t", "http://172.17.0.1:9700/", "s3cr3t")]
    [InlineData("4f0c8d2e-7a51-4b8e-9c3d-2e6f1a0b7c55;http://grid.example:8002/;Test User;abc", "http://grid.example:8002/", "abc")]
    public void TryGetFriendsService_GivesTheFriendsGridAndSecret(string uui, string url, string secret)
    {
        TestHelpers.InMethod();
        Assert.True(HGFriendsModule.TryGetFriendsService(uui, out string gotUrl, out string gotSecret));
        Assert.Equal(url, gotUrl);
        Assert.Equal(secret, gotSecret);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2b0f0000-0000-4000-8000-00000000f00d")]
    [InlineData("not-a-uuid-at-all-not-a-uuid-at-all-x;http://grid.example:8002/;A B;s")]
    public void TryGetFriendsService_NotAForeignFriend_IsFalse(string uui)
    {
        TestHelpers.InMethod();
        Assert.False(HGFriendsModule.TryGetFriendsService(uui, out string url, out _));
        Assert.Equal(string.Empty, url);
    }
}
