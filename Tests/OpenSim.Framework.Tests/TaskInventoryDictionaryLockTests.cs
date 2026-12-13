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

namespace OpenSim.Framework.Tests;

/// <summary>
/// The prim inventory lock. A thread that asks for it while already holding the write lock gives up that hold,
/// logs it with its stack, and takes the lock afresh, so a hold leaked by an earlier exception on the thread is
/// released by the thread's next pair of calls.
/// </summary>
public class TaskInventoryDictionaryLockTests
{
    [Fact]
    public void IsWriteLockedByMeIsTrueOnlyForTheHoldingThread()
    {
        using var inventory = new TaskInventoryDictionary();
        Assert.False(inventory.IsWriteLockedByMe());

        inventory.LockItemsForWrite(true);
        bool heldElsewhere = true;
        var other = new Thread(() => heldElsewhere = inventory.IsWriteLockedByMe());
        other.Start();
        other.Join();
        Assert.True(inventory.IsWriteLockedByMe());
        Assert.False(heldElsewhere);

        inventory.LockItemsForWrite(false);
        Assert.False(inventory.IsWriteLockedByMe());
    }

    [Fact]
    public void AWriteHoldLeftByAnExceptionIsReleasedByTheThreadsNextWrite()
    {
        using var inventory = new TaskInventoryDictionary();
        try
        {
            inventory.LockItemsForWrite(true);
            throw new KeyNotFoundException();   // as an indexer read of a removed item did, with no finally
        }
        catch (KeyNotFoundException)
        {
        }
        Assert.True(inventory.IsWriteLockedByMe());

        inventory.LockItemsForWrite(true);
        inventory.LockItemsForWrite(false);

        Assert.False(inventory.IsWriteLockedByMe());
        bool otherGotIt = false;
        var other = new Thread(() =>
        {
            inventory.LockItemsForWrite(true);
            otherGotIt = inventory.IsWriteLockedByMe();
            inventory.LockItemsForWrite(false);
        });
        other.Start();
        Assert.True(other.Join(TimeSpan.FromSeconds(10)));
        Assert.True(otherGotIt);
    }

    [Fact]
    public void AReadUnderTheThreadsOwnWriteHoldDoesNotThrow()
    {
        using var inventory = new TaskInventoryDictionary();
        inventory.Add(UUID.Random(), new TaskInventoryItem());

        inventory.LockItemsForWrite(true);
        inventory.LockItemsForRead(true);
        Assert.Single(inventory);
        inventory.LockItemsForRead(false);
        inventory.LockItemsForWrite(false);

        Assert.False(inventory.IsWriteLockedByMe());
        Assert.False(inventory.IsReadLockedByMe());
    }
}
