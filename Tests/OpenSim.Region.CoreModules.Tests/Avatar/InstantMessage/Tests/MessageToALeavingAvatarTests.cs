/*
 * Copyright (c) 2026 Legion Builds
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

using System.Collections;
using System.Reflection;
using Nini.Config;
using Nwc.XmlRpc;
using OpenMetaverse;
using Xunit;

using OpenSim.Framework;
using OpenSim.Region.CoreModules.Avatar.InstantMessage;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.CoreModules.Avatar.InstantMessage.Tests;

/// <summary>
/// An instant message to an avatar whose viewer is leaving goes to the offline path, not to the closing client.
/// </summary>
/// <remarks>
/// The presence stays in the scene for a second or more after its client starts to close: the viewer asked to log
/// out (the UDP server sets IsLoggingOut, then closes the agent) or its connection timed out (IsActive is cleared
/// first). A message handed to that client was lost and, counted as delivered, never stored offline.
/// </remarks>
public class MessageToALeavingAvatarTests : OpenSimTestCase
{
    private static readonly UUID RecipientId = new("3c8f51a2-7d04-4e9b-b6a1-0e52d9c7f834");
    private static readonly UUID SenderId = new("a41d6e08-92b3-4f75-8c1e-5d7302fa9b61");

    /// <summary>The message transfer module, its grid calls answered by its own XML-RPC handler, as when the
    /// presence service still places the recipient in this region.</summary>
    private sealed class LoopbackMessageTransferModule : MessageTransferModule
    {
        public int GridCalls;

        protected override Task<bool> doIMSendingAsync(OpenSim.Services.Interfaces.GridRegion reginfo, Hashtable xmlrpcdata)
        {
            GridCalls++;
            return Task.FromResult(Incoming(xmlrpcdata));
        }

        public bool Incoming(Hashtable data)
        {
            XmlRpcRequest request = new("grid_instant_message", new ArrayList { data });
            XmlRpcResponse response = processXMLRPCGridInstantMessage(request, null!);
            return (string)((Hashtable)response.Value)["success"]! == "TRUE";
        }

        public Hashtable ToXmlRpc(GridInstantMessage im) => ConvertGridInstantMessageToXMLRPC(im);
    }

    /// <summary>The hypergrid transfer module, its IM service a stand-in that reaches no one.</summary>
    private sealed class LocalHGMessageTransferModule : HGMessageTransferModule
    {
        public LocalHGMessageTransferModule(params Scene[] scenes)
        {
            m_Enabled = true;
            m_Scenes.AddRange(scenes);
            m_IMService = DispatchProxy.Create<IInstantMessage, Unreachable>();
        }
    }

    public class Unreachable : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => false;
    }

    private readonly List<GridInstantMessage> m_received = new();
    private readonly List<bool> m_results = new();
    private int m_undelivered;
    private int m_incomingEvents;

    public enum Leaving { LoggingOut, ConnectionLost }

    public static IEnumerable<object[]> Cases()
    {
        foreach (string module in new[] { "MessageTransferModule", "HGMessageTransferModule" })
            foreach (Leaving how in Enum.GetValues<Leaving>())
                yield return new object[] { module, how };
    }

    private static void StartLeaving(ScenePresence sp, Leaving how)
    {
        if (how == Leaving.LoggingOut)
            sp.ControllingClient.IsLoggingOut = true;
        else
            sp.ControllingClient.IsActive = false;
    }

    private IMessageTransferModule Transfer(string module, params Scene[] scenes)
    {
        IMessageTransferModule transfer;
        if (module == "MessageTransferModule")
        {
            // Not PostInitialise: it registers an XML-RPC handler on the process-wide HTTP server.
            LoopbackMessageTransferModule mtm = new();
            mtm.Initialise(new IniConfigSource());
            foreach (Scene s in scenes)
                mtm.AddRegion(s);
            foreach (Scene s in scenes)
                mtm.RegionLoaded(s);
            transfer = mtm;
        }
        else
        {
            transfer = new LocalHGMessageTransferModule(scenes);
        }
        transfer.OnUndeliveredMessage += _ => Interlocked.Increment(ref m_undelivered);
        foreach (Scene s in scenes)
            s.EventManager.OnIncomingInstantMessage += _ => Interlocked.Increment(ref m_incomingEvents);
        return transfer;
    }

    private ScenePresence Recipient(Scene scene, bool child = false)
    {
        ScenePresence sp = child
            ? SceneHelpers.AddChildScenePresence(scene, RecipientId)
            : SceneHelpers.AddScenePresence(scene, RecipientId);
        ((TestClient)sp.ControllingClient).OnReceivedInstantMessage += im => { lock (m_received) m_received.Add(im); };
        return sp;
    }

    private static GridInstantMessage Message() => new()
    {
        fromAgentID = SenderId.Guid, toAgentID = RecipientId.Guid, dialog = (byte)InstantMessageDialog.MessageFromAgent,
        message = "are you there?", fromAgentName = "Test Sender", imSessionID = UUID.Random().Guid,
    };

    private void Send(IMessageTransferModule transfer)
    {
        transfer.SendInstantMessage(Message(), ok => { lock (m_results) m_results.Add(ok); });

        // the grid lookup runs on another thread
        for (int i = 0; i < 200; i++)
        {
            lock (m_results)
                if (m_results.Count > 0)
                    return;
            Thread.Sleep(25);
        }
        Assert.Fail("The message transfer module gave no result.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AMessageToAnAvatarWhoseViewerIsLeavingIsStoredOffline(string module, Leaving how)
    {
        Scene scene = new SceneHelpers().SetupScene();
        IMessageTransferModule transfer = Transfer(module, scene);
        ScenePresence recipient = Recipient(scene);
        StartLeaving(recipient, how);

        Send(transfer);

        Assert.Empty(m_received);                  // not handed to the closing client
        Assert.Equal(1, m_undelivered);            // the offline module's turn
        Assert.Equal(new[] { true }, m_results);   // as for anyone offline: the sender is not told it failed

        // the presence service still placed them here: this region's own grid handler refused it, then gave up
        if (transfer is LoopbackMessageTransferModule loopback)
            Assert.Equal(1, loopback.GridCalls);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AChildAgentElsewhereDoesNotTakeTheMessageOfAnAvatarWhoseViewerIsLeaving(string module, Leaving how)
    {
        SceneHelpers sh = new();
        Scene a = sh.SetupScene("Alpha", UUID.Random(), 1000, 1000);
        Scene b = sh.SetupScene("Beta", UUID.Random(), 1001, 1000);
        IMessageTransferModule transfer = Transfer(module, a, b);
        Recipient(b, child: true);
        ScenePresence root = Recipient(a);
        StartLeaving(root, how);

        Send(transfer);

        Assert.Empty(m_received);
        Assert.Equal(1, m_undelivered);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AnAvatarStillHereGetsTheMessage(string module, Leaving how)
    {
        _ = how;
        Scene scene = new SceneHelpers().SetupScene();
        IMessageTransferModule transfer = Transfer(module, scene);
        Recipient(scene);

        Send(transfer);

        Assert.Single(m_received);
        Assert.Equal(0, m_undelivered);
        Assert.Equal(new[] { true }, m_results);
    }

    /// <summary>
    /// A client whose presence is closed on another thread the moment its state is checked: the close's Dispose
    /// clears sp.ControllingClient. Re-implements IClientAPI so the check reads this IsLoggingOut.
    /// </summary>
    private sealed class ClosedWhileCheckedClient : TestClient, IClientAPI
    {
        public ScenePresence? Presence;

        public ClosedWhileCheckedClient(AgentCircuitData acd, Scene scene) : base(acd, scene) { }

        public new bool IsLoggingOut
        {
            get
            {
                if (Presence is not null)
                    Presence.ControllingClient = null;
                return false;
            }
            set { }
        }
    }

    // The check took sp.ControllingClient once, then the message was sent to sp.ControllingClient read again: a
    // logout closing the presence in between left it null, and SendInstantMessage threw NullReferenceException
    // before the sender was given a result. The client that was checked is now the one used.
    [Theory]
    [InlineData("MessageTransferModule", false)]
    [InlineData("MessageTransferModule", true)]
    [InlineData("HGMessageTransferModule", false)]
    [InlineData("HGMessageTransferModule", true)]
    public void SendInstantMessage_PresenceClosedAfterTheCheck_UsesTheCheckedClient(string module, bool child)
    {
        Scene scene = new SceneHelpers().SetupScene();
        IMessageTransferModule transfer = Transfer(module, scene);
        AgentCircuitData acd = SceneHelpers.GenerateAgentData(RecipientId);
        acd.child = child;
        ClosedWhileCheckedClient client = new(acd, scene);
        client.OnReceivedInstantMessage += im => { lock (m_received) m_received.Add(im); };
        ScenePresence sp;
        if (child)
        {
            Assert.True(scene.NewUserConnection(acd, (uint)TeleportFlags.ViaLogin, null, out _));
            scene.AddNewAgent(client, PresenceType.User);
            sp = scene.GetScenePresence(RecipientId);
        }
        else
            sp = SceneHelpers.AddScenePresence(scene, client, acd);
        Assert.Equal(child, sp.IsChildAgent);
        client.Presence = sp;

        Exception? thrown = Record.Exception(() => Send(transfer));

        Assert.Null(thrown);
        Assert.Null(sp.ControllingClient);
        Assert.Single(m_received);
        Assert.Equal(new[] { true }, m_results);
    }

    [Theory]
    [InlineData(Leaving.LoggingOut)]
    [InlineData(Leaving.ConnectionLost)]
    public void AMessageFromAnotherRegionIsRefusedForAnAvatarWhoseViewerIsLeaving(Leaving how)
    {
        Scene scene = new SceneHelpers().SetupScene();
        LoopbackMessageTransferModule transfer = (LoopbackMessageTransferModule)Transfer("MessageTransferModule", scene);
        ScenePresence recipient = Recipient(scene);
        Hashtable data = transfer.ToXmlRpc(Message());

        Assert.True(transfer.Incoming(data));      // here: taken
        Assert.Equal(1, m_incomingEvents);

        StartLeaving(recipient, how);
        Assert.False(transfer.Incoming(data));     // leaving: refused, so the sending region stores it offline
        Assert.Equal(1, m_incomingEvents);
    }

    [Theory]
    [InlineData(Leaving.LoggingOut)]
    [InlineData(Leaving.ConnectionLost)]
    public void AHypergridMessageIsRefusedForAnAvatarWhoseViewerIsLeaving(Leaving how)
    {
        Scene scene = new SceneHelpers().SetupScene();
        LocalHGMessageTransferModule transfer = (LocalHGMessageTransferModule)Transfer("HGMessageTransferModule", scene);
        ScenePresence recipient = Recipient(scene);

        Assert.True(transfer.SendInstantMessage(Message()));
        Assert.Equal(1, m_incomingEvents);

        StartLeaving(recipient, how);
        Assert.False(transfer.SendInstantMessage(Message()));
        Assert.Equal(1, m_incomingEvents);
    }
}
