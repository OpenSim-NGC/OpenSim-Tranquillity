/* Copyright (c) 2026 Utopia Skye, LLC
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;

namespace OpenSim.Framework.Tests;

public class MoneyRequestAuthTests
{
    private const string Secret = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void Validate_AcceptsSignedRequestOnlyOnce()
    {
        Hashtable request = new() { ["sender"] = "alice", ["amount"] = 25 };

        Assert.True(MoneyRequestAuth.Sign(request, "TransferMoney", Secret));
        Assert.True(MoneyRequestAuth.Validate(request, "TransferMoney", Secret));
        Assert.False(MoneyRequestAuth.Validate(request, "TransferMoney", Secret));
    }

    [Fact]
    public void Validate_RejectsChangedMethodOrPayload()
    {
        Hashtable request = new() { ["sender"] = "alice", ["amount"] = 25 };
        Assert.True(MoneyRequestAuth.Sign(request, "TransferMoney", Secret));

        request["amount"] = 26;
        Assert.False(MoneyRequestAuth.Validate(request, "TransferMoney", Secret));
        Assert.True(MoneyRequestAuth.Sign(request, "TransferMoney", Secret));
        Assert.False(MoneyRequestAuth.Validate(request, "ForceTransferMoney", Secret));
    }
}
