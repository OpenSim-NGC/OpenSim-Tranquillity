/* Copyright (c) 2026 Utopia Skye, LLC
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using System.Runtime.CompilerServices;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Groups;
using OpenSim.Tests.Common.Mock;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Security;

public class GroupsNoticeSecurityTests
{
    [Fact]
    public void GetGroupNotice_WhenRequesterIsNotMember_ReturnsNothing()
    {
        TestGroupsDataPlugin data = new(string.Empty, string.Empty);
        GroupsService service = (GroupsService)RuntimeHelpers.GetUninitializedObject(typeof(GroupsService));
        typeof(GroupsServiceBase)
            .GetField("m_Database", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(service, data);
        UUID groupId = UUID.Random();
        UUID noticeId = UUID.Random();
        string memberId = UUID.Random().ToString();
        data.StoreMember(new MembershipData
        {
            GroupID = groupId,
            PrincipalID = memberId,
            Data = new Dictionary<string, string>()
        });
        data.StoreNotice(new NoticeData
        {
            GroupID = groupId,
            NoticeID = noticeId,
            Data = new Dictionary<string, string>
            {
                ["FromName"] = "member",
                ["Subject"] = "private",
                ["Message"] = "member-only notice",
                ["HasAttachment"] = "0",
                ["TMStamp"] = "1"
            }
        });

        Assert.Null(service.GetGroupNotice(UUID.Random().ToString(), noticeId));
        Assert.NotNull(service.GetGroupNotice(memberId, noticeId));
        Assert.Empty(service.GetGroupNotices(UUID.Random().ToString(), groupId));
        Assert.Single(service.GetGroupNotices(memberId, groupId));
    }
}
