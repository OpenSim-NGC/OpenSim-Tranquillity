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

using System.Xml;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Serialization.External;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.World.Archiver.Tests;

/// <summary>
/// A parcel element whose value cannot be read is skipped, and the reader goes on with the next element. It never
/// leaves the element that contains the bad one, so the elements after it are still read and a load does not stall.
/// </summary>
public class LandDataSerializerReadErrorTests : OpenSimTestCase
{
    private const string Agent1 = "62d65d45-c91a-4f77-862c-46557d978b6c";
    private const string Agent2 = "ec2a8d18-2378-4fe0-8b68-2a31b57c481e";

    // The serializer writes no whitespace between elements, so neither do these documents.
    private static string Entry(string agent, string accessList) =>
        $"<ParcelAccessEntry><AgentID>{agent}</AgentID><Time>0</Time><AccessList>{accessList}</AccessList></ParcelAccessEntry>";

    /// <summary>
    /// Deserializes on another thread, so that a reader that spins fails the test instead of hanging it.
    /// </summary>
    private static async Task<LandData> DeserializeAsync(string xml)
    {
        return await Task.Run(() => LandDataSerializer.Deserialize(xml), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Deserialize_BadValueInLastElement_KeepsTheEarlierElements()
    {
        string xml = "<LandData><Name>Kept</Name><SalePrice>50</SalePrice><Area>not a number</Area></LandData>";

        LandData ld = await DeserializeAsync(xml);

        Assert.Equal("Kept", ld.Name);
        Assert.Equal(50, ld.SalePrice);
    }

    [Fact]
    public async Task Deserialize_EnvironmentThatCannotBeRead_KeepsTheEarlierElements()
    {
        string xml = "<LandData><Name>Kept</Name><SalePrice>50</SalePrice><Environment>not an environment</Environment></LandData>";

        LandData ld = await DeserializeAsync(xml);

        Assert.Equal("Kept", ld.Name);
        Assert.Equal(50, ld.SalePrice);
    }

    [Fact]
    public async Task Deserialize_EmptyLandData_ThrowsWithoutStalling()
    {
        await Assert.ThrowsAsync<XmlException>(() => DeserializeAsync("<LandData/>"));
    }

    [Fact]
    public async Task Deserialize_BadValueInLastElementOfAccessEntry_ReadsTheLaterEntriesAndElements()
    {
        string xml = "<LandData><ParcelAccessList>" + Entry(Agent1, "bad") + Entry(Agent2, "1") +
            "</ParcelAccessList><SalePrice>50</SalePrice></LandData>";

        LandData ld = await DeserializeAsync(xml);

        Assert.Equal(2, ld.ParcelAccessList.Count);
        Assert.Equal(UUID.Parse(Agent1), ld.ParcelAccessList[0].AgentID);
        Assert.Equal(UUID.Parse(Agent2), ld.ParcelAccessList[1].AgentID);
        Assert.Equal(AccessList.Access, ld.ParcelAccessList[1].Flags);
        Assert.Equal(50, ld.SalePrice);
    }

    [Fact]
    public async Task Deserialize_AccessEntryValueWithChildElements_ReadsTheLaterEntriesAndElements()
    {
        string xml = "<LandData><ParcelAccessList>" +
            "<ParcelAccessEntry><AgentID><Nested>" + Agent1 + "</Nested></AgentID><Time>0</Time><AccessList>2</AccessList></ParcelAccessEntry>" +
            Entry(Agent2, "1") + "</ParcelAccessList><SalePrice>50</SalePrice></LandData>";

        LandData ld = await DeserializeAsync(xml);

        Assert.Equal(2, ld.ParcelAccessList.Count);
        Assert.Equal(AccessList.Ban, ld.ParcelAccessList[0].Flags);
        Assert.Equal(UUID.Parse(Agent2), ld.ParcelAccessList[1].AgentID);
        Assert.Equal(50, ld.SalePrice);
    }

    [Fact]
    public async Task Deserialize_OtherElementInAccessList_IsSkipped()
    {
        string xml = "<LandData><ParcelAccessList><Other>x</Other>" + Entry(Agent1, "2") +
            "</ParcelAccessList><SalePrice>50</SalePrice></LandData>";

        LandData ld = await DeserializeAsync(xml);

        LandAccessEntry entry = Assert.Single(ld.ParcelAccessList);
        Assert.Equal(UUID.Parse(Agent1), entry.AgentID);
        Assert.Equal(50, ld.SalePrice);
    }

    [Fact]
    public async Task Deserialize_SerializedParcelWithAccessList_RoundTrips()
    {
        var land = new LandData { Name = "Round trip", SalePrice = 50 };
        land.ParcelAccessList.Add(new LandAccessEntry { AgentID = UUID.Parse(Agent1), Flags = AccessList.Ban });
        land.ParcelAccessList.Add(new LandAccessEntry { AgentID = UUID.Parse(Agent2), Flags = AccessList.Access });
        string xml = LandDataSerializer.Serialize(land, new Dictionary<string, object>());

        LandData ld = await DeserializeAsync(xml);

        Assert.Equal("Round trip", ld.Name);
        Assert.Equal(50, ld.SalePrice);
        Assert.Equal(2, ld.ParcelAccessList.Count);
        Assert.Equal(AccessList.Access, ld.ParcelAccessList[1].Flags);
    }
}
