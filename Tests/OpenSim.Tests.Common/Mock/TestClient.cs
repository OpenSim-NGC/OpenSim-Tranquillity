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

using System.Net;

using OpenMetaverse;
using OpenMetaverse.Packets;

using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Framework.Client;

namespace OpenSim.Tests.Common;

public class TestClient : IClientAPI, IClientCore
{
    EventWaitHandle wh = new EventWaitHandle (false, EventResetMode.AutoReset);

    private Scene m_scene;

    // Properties so that we can get at received data for test purposes
    public List<uint> ReceivedKills { get; private set; }
    public List<UUID> ReceivedClearFollowCams { get; private set; }
    public List<UUID> ReceivedOfflineNotifications { get; private set; }
    public List<UUID> ReceivedOnlineNotifications { get; private set; }
    public List<UUID> ReceivedFriendshipTerminations { get; private set; }

    public List<ImageDataPacket> SentImageDataPackets { get; private set; }
    public List<ImagePacketPacket> SentImagePacketPackets { get; private set; }
    public List<ImageNotInDatabasePacket> SentImageNotInDatabasePackets { get; private set; }

    // Test client specific events - for use by tests to implement some IClientAPI behaviour.
    public event Action<RegionInfo, Vector3, Vector3> OnReceivedMoveAgentIntoRegion;
    public event Action<ulong, IPEndPoint> OnTestClientInformClientOfNeighbour;
    public event TestClientOnSendRegionTeleportDelegate OnTestClientSendRegionTeleport;
    public event Action<ulong, IPEndPoint> OnTestClientCrossRegion;
    /// <summary>A TeleportLocal sent to the viewer: the position it was told.</summary>
    public event Action<Vector3> OnTestClientSendLocalTeleport;

    public event Action<ISceneEntity, PrimUpdateFlags> OnReceivedEntityUpdate;

    public event OnReceivedChatMessageDelegate OnReceivedChatMessage;
    public event Action<GridInstantMessage> OnReceivedInstantMessage;

    public event Action<UUID> OnReceivedSendRebakeAvatarTextures;

    public event Action<string> OnReceivedAlertMessage;
    public event Action<string, bool> OnReceivedAgentAlertMessage;
    public event Action<UUID, int, UUID[], uint> OnReceivedEstateList;
    public event Action<UUID, EstateBan[], uint> OnReceivedBannedUserList;

    public delegate void TestClientOnSendRegionTeleportDelegate(
        ulong regionHandle, byte simAccess, IPEndPoint regionExternalEndPoint,
        uint locationID, uint flags, string capsURL);

    public delegate void OnReceivedChatMessageDelegate(
        string message, byte type, Vector3 fromPos, string fromName,
        UUID fromAgentID, UUID ownerID, byte source, byte audible);


// disable warning: public events, part of the public API
#pragma warning disable 67

    public event Action<IClientAPI> OnLogout;
    public event ObjectPermissions OnObjectPermissions;

    public event MoneyTransferRequest OnMoneyTransferRequest;
    public event ParcelBuy OnParcelBuy;
    public event Action<IClientAPI> OnConnectionClosed;
    public event MoveItemsAndLeaveCopy OnMoveItemsAndLeaveCopy;
    public event ImprovedInstantMessage OnInstantMessage;
    public event ChatMessage OnChatFromClient;
    public event TextureRequest OnRequestTexture;
    public event RezObject OnRezObject;
    public event ModifyTerrain OnModifyTerrain;
    public event BakeTerrain OnBakeTerrain;
    public event SetAppearance OnSetAppearance;
    public event AvatarNowWearing OnAvatarNowWearing;
    public event RezSingleAttachmentFromInv OnRezSingleAttachmentFromInv;
    public event RezMultipleAttachmentsFromInv OnRezMultipleAttachmentsFromInv;
    public event UUIDNameRequest OnDetachAttachmentIntoInv;
    public event ObjectAttach OnObjectAttach;
    public event ObjectDeselect OnObjectDetach;
    public event ObjectDrop OnObjectDrop;
    public event StartAnim OnStartAnim;
    public event StopAnim OnStopAnim;
    public event ChangeAnim OnChangeAnim;
    public event LinkObjects OnLinkObjects;
    public event DelinkObjects OnDelinkObjects;
    public event RequestMapBlocks OnRequestMapBlocks;
    public event RequestMapName OnMapNameRequest;
    public event TeleportLocationRequest OnTeleportLocationRequest;
    public event TeleportLandmarkRequest OnTeleportLandmarkRequest;
    public event TeleportCancel OnTeleportCancel;
    public event DisconnectUser OnDisconnectUser;
    public event RequestAvatarProperties OnRequestAvatarProperties;
    public event SetAlwaysRun OnSetAlwaysRun;

    public event DeRezObject OnDeRezObject;
    public event RezRestoreToWorld OnRezRestoreToWorld;
    public event Action<IClientAPI> OnRegionHandShakeReply;
    public event GenericCall1 OnRequestWearables;
    public event Action<IClientAPI, bool> OnCompleteMovementToRegion;
    public event UpdateAgent OnPreAgentUpdate;
    public event UpdateAgent OnAgentUpdate;
    public event UpdateAgent OnAgentCameraUpdate;
    public event AgentRequestSit OnAgentRequestSit;
    public event AgentSit OnAgentSit;
    public event AvatarPickerRequest OnAvatarPickerRequest;
    public event Action<IClientAPI> OnRequestAvatarsData;
    public event AddNewPrim OnAddPrim;
    public event RequestGodlikePowers OnRequestGodlikePowers;
    public event GodKickUser OnGodKickUser;
    public event ObjectDuplicate OnObjectDuplicate;
    public event GrabObject OnGrabObject;
    public event DeGrabObject OnDeGrabObject;
    public event MoveObject OnGrabUpdate;
    public event SpinStart OnSpinStart;
    public event SpinObject OnSpinUpdate;
    public event SpinStop OnSpinStop;
    public event ViewerEffectEventHandler OnViewerEffect;

    public event AgentDataUpdate OnAgentDataUpdateRequest;
    public event TeleportLocationRequest OnSetStartLocationRequest;

    public event UpdateShape OnUpdatePrimShape;
    public event ObjectExtraParams OnUpdateExtraParams;
    public event RequestObjectPropertiesFamily OnRequestObjectPropertiesFamily;
    public event ObjectSelect OnObjectSelect;
    public event ObjectRequest OnObjectRequest;
    public event GenericCall7 OnObjectDescription;
    public event GenericCall7 OnObjectName;
    public event GenericCall7 OnObjectClickAction;
    public event GenericCall7 OnObjectMaterial;
    public event UpdatePrimFlags OnUpdatePrimFlags;
    public event UpdatePrimTexture OnUpdatePrimTexture;
    public event ClientChangeObject onClientChangeObject;
    public event UpdateVector OnUpdatePrimGroupPosition;
    public event UpdateVector OnUpdatePrimSinglePosition;
    public event UpdatePrimRotation OnUpdatePrimGroupRotation;
    public event UpdatePrimSingleRotation OnUpdatePrimSingleRotation;
    public event UpdatePrimSingleRotationPosition OnUpdatePrimSingleRotationPosition;
    public event UpdatePrimGroupRotation OnUpdatePrimGroupMouseRotation;
    public event UpdateVector OnUpdatePrimScale;
    public event UpdateVector OnUpdatePrimGroupScale;
    public event StatusChange OnChildAgentStatus;
    public event GenericCall2 OnStopMovement;
    public event Action<UUID> OnRemoveAvatar;

    public event CreateNewInventoryItem OnCreateNewInventoryItem;
    public event LinkInventoryItem OnLinkInventoryItem;
    public event CreateInventoryFolder OnCreateNewInventoryFolder;
    public event UpdateInventoryFolder OnUpdateInventoryFolder;
    public event MoveInventoryFolder OnMoveInventoryFolder;
    public event RemoveInventoryFolder OnRemoveInventoryFolder;
    public event RemoveInventoryItem OnRemoveInventoryItem;
    public event FetchInventoryDescendents OnFetchInventoryDescendents;
    public event PurgeInventoryDescendents OnPurgeInventoryDescendents;
    public event FetchInventory OnFetchInventory;
    public event RequestTaskInventory OnRequestTaskInventory;
    public event UpdateInventoryItem OnUpdateInventoryItem;
    public event CopyInventoryItem OnCopyInventoryItem;
    public event MoveInventoryItem OnMoveInventoryItem;
    public event UDPAssetUploadRequest OnAssetUploadRequest;
    public event RequestTerrain OnRequestTerrain;
    public event RequestTerrain OnUploadTerrain;
    public event XferReceive OnXferReceive;
    public event RequestXfer OnRequestXfer;
    public event ConfirmXfer OnConfirmXfer;
    public event AbortXfer OnAbortXfer;
    public event RezScript OnRezScript;
    public event UpdateTaskInventory OnUpdateTaskInventory;
    public event MoveTaskInventory OnMoveTaskItem;
    public event RemoveTaskInventory OnRemoveTaskItem;
    public event RequestAsset OnRequestAsset;
    public event GenericMessage OnGenericMessage;
    public event UUIDNameRequest OnNameFromUUIDRequest;
    public event UUIDNameRequest OnUUIDGroupNameRequest;

    public event ParcelPropertiesRequest OnParcelPropertiesRequest;
    public event ParcelDivideRequest OnParcelDivideRequest;
    public event ParcelJoinRequest OnParcelJoinRequest;
    public event ParcelPropertiesUpdateRequest OnParcelPropertiesUpdateRequest;
    public event ParcelAbandonRequest OnParcelAbandonRequest;
    public event ParcelGodForceOwner OnParcelGodForceOwner;
    public event ParcelReclaim OnParcelReclaim;
    public event ParcelReturnObjectsRequest OnParcelReturnObjectsRequest;
    public event ParcelAccessListRequest OnParcelAccessListRequest;
    public event ParcelAccessListUpdateRequest OnParcelAccessListUpdateRequest;
    public event ParcelSelectObjects OnParcelSelectObjects;
    public event ParcelObjectOwnerRequest OnParcelObjectOwnerRequest;
    public event ParcelDeedToGroup OnParcelDeedToGroup;
    public event ObjectDeselect OnObjectDeselect;
    public event RegionInfoRequest OnRegionInfoRequest;
    public event EstateCovenantRequest OnEstateCovenantRequest;
    public event EstateChangeInfo OnEstateChangeInfo;
    public event EstateManageTelehub OnEstateManageTelehub;
    public event CachedTextureRequest OnCachedTextureRequest;

    public event ObjectDuplicateOnRay OnObjectDuplicateOnRay;

    public event FriendActionDelegate OnApproveFriendRequest;
    public event FriendActionDelegate OnDenyFriendRequest;
    public event FriendshipTermination OnTerminateFriendship;
    public event GrantUserFriendRights OnGrantUserRights;

    public event EconomyDataRequest OnEconomyDataRequest;
    public event MoneyBalanceRequest OnMoneyBalanceRequest;
    public event UpdateAvatarProperties OnUpdateAvatarProperties;

    public event ObjectIncludeInSearch OnObjectIncludeInSearch;
    public event UUIDNameRequest OnTeleportHomeRequest;

    public event ScriptAnswer OnScriptAnswer;
    public event RequestPayPrice OnRequestPayPrice;
    public event ObjectSaleInfo OnObjectSaleInfo;
    public event ObjectBuy OnObjectBuy;
    public event BuyObjectInventory OnBuyObjectInventory;
    public event AgentSit OnUndo;
    public event AgentSit OnRedo;
    public event LandUndo OnLandUndo;

    public event ForceReleaseControls OnForceReleaseControls;

    public event GodLandStatRequest OnLandStatRequest;
    public event RequestObjectPropertiesFamily OnObjectGroupRequest;

    public event DetailedEstateDataRequest OnDetailedEstateDataRequest;
    public event SetEstateFlagsRequest OnSetEstateFlagsRequest;
    public event SetEstateTerrainBaseTexture OnSetEstateTerrainBaseTexture;
    public event SetEstateTerrainDetailTexture OnSetEstateTerrainDetailTexture;
    public event SetEstateTerrainTextureHeights OnSetEstateTerrainTextureHeights;
    public event CommitEstateTerrainTextureRequest OnCommitEstateTerrainTextureRequest;
    public event SetRegionTerrainSettings OnSetRegionTerrainSettings;
    public event EstateRestartSimRequest OnEstateRestartSimRequest;
    public event EstateChangeCovenantRequest OnEstateChangeCovenantRequest;
    public event UpdateEstateAccessDeltaRequest OnUpdateEstateAccessDeltaRequest;
    public event SimulatorBlueBoxMessageRequest OnSimulatorBlueBoxMessageRequest;
    public event EstateBlueBoxMessageRequest OnEstateBlueBoxMessageRequest;
    public event EstateDebugRegionRequest OnEstateDebugRegionRequest;
    public event EstateTeleportOneUserHomeRequest OnEstateTeleportOneUserHomeRequest;
    public event EstateTeleportAllUsersHomeRequest OnEstateTeleportAllUsersHomeRequest;
    public event ScriptReset OnScriptReset;
    public event GetScriptRunning OnGetScriptRunning;
    public event SetScriptRunning OnSetScriptRunning;
    public event Action<Vector3, bool, bool> OnAutoPilotGo;

    public event TerrainUnacked OnUnackedTerrain;

    public event RegionHandleRequest OnRegionHandleRequest;
    public event ParcelInfoRequest OnParcelInfoRequest;

    public event ActivateGesture OnActivateGesture;
    public event DeactivateGesture OnDeactivateGesture;
    public event ObjectOwner OnObjectOwner;

    public event DirPlacesQuery OnDirPlacesQuery;
    public event DirFindQuery OnDirFindQuery;
    public event DirLandQuery OnDirLandQuery;
    public event DirPopularQuery OnDirPopularQuery;
    public event DirClassifiedQuery OnDirClassifiedQuery;
    public event EventInfoRequest OnEventInfoRequest;
    public event ParcelSetOtherCleanTime OnParcelSetOtherCleanTime;

    public event MapItemRequest OnMapItemRequest;

    public event OfferCallingCard OnOfferCallingCard;
    public event AcceptCallingCard OnAcceptCallingCard;
    public event DeclineCallingCard OnDeclineCallingCard;

    public event SoundTrigger OnSoundTrigger;

    public event StartLure OnStartLure;
    public event TeleportLureRequest OnTeleportLureRequest;
    public event NetworkStats OnNetworkStatsUpdate;

    public event ClassifiedInfoRequest OnClassifiedInfoRequest;
    public event ClassifiedInfoUpdate OnClassifiedInfoUpdate;
    public event ClassifiedDelete OnClassifiedDelete;
    public event ClassifiedGodDelete OnClassifiedGodDelete;

    public event EventNotificationAddRequest OnEventNotificationAddRequest;
    public event EventNotificationRemoveRequest OnEventNotificationRemoveRequest;
    public event EventGodDelete OnEventGodDelete;

    public event ParcelDwellRequest OnParcelDwellRequest;

    public event UserInfoRequest OnUserInfoRequest;
    public event UpdateUserInfo OnUpdateUserInfo;

    public event RetrieveInstantMessages OnRetrieveInstantMessages;

    public event PickDelete OnPickDelete;
    public event PickGodDelete OnPickGodDelete;
    public event PickInfoUpdate OnPickInfoUpdate;
    public event AvatarNotesUpdate OnAvatarNotesUpdate;

    public event MuteListRequest OnMuteListRequest;

    public event AvatarInterestUpdate OnAvatarInterestUpdate;

    public event PlacesQuery OnPlacesQuery;

    public event FindAgentUpdate OnFindAgent;
    public event TrackAgentUpdate OnTrackAgent;
    public event NewUserReport OnUserReport;
    public event SaveStateHandler OnSaveState;
    public event GroupAccountSummaryRequest OnGroupAccountSummaryRequest;
    public event GroupAccountDetailsRequest OnGroupAccountDetailsRequest;
    public event GroupAccountTransactionsRequest OnGroupAccountTransactionsRequest;
    public event FreezeUserUpdate OnParcelFreezeUser;
    public event EjectUserUpdate OnParcelEjectUser;
    public event ParcelBuyPass OnParcelBuyPass;
    public event ParcelGodMark OnParcelGodMark;
    public event GroupActiveProposalsRequest OnGroupActiveProposalsRequest;
    public event GroupVoteHistoryRequest OnGroupVoteHistoryRequest;
    public event SimWideDeletesDelegate OnSimWideDeletes;
    public event SendPostcard OnSendPostcard;
    public event ChangeInventoryItemFlags OnChangeInventoryItemFlags;
    public event MuteListEntryUpdate OnUpdateMuteListEntry;
    public event MuteListEntryRemove OnRemoveMuteListEntry;
    public event GodlikeMessage onGodlikeMessage;
    public event GodUpdateRegionInfoUpdate OnGodUpdateRegionInfoUpdate;
    public event GenericCall2 OnUpdateThrottles;
    public event AgentFOV OnAgentFOV;
    public event UpdateEstateExperienceDeltaRequest OnUpdateEstateExperienceDeltaRequest;

#pragma warning restore 67

    /// <value>
    /// This agent's UUID
    /// </value>
    private UUID m_agentId;

    public ISceneAgent SceneAgent { get; set; }

    public bool SupportObjectAnimations { get; set; }

    /// <value>
    /// The last caps seed url that this client was given.
    /// </value>
    public string CapsSeedUrl;

    private Vector3 startPos = new Vector3(((int)Constants.RegionSize * 0.5f), ((int)Constants.RegionSize * 0.5f), 2);

    public virtual Vector3 StartPos
    {
        get { return startPos; }
        set { }
    }

    public float StartFar { get; set; }

    public virtual UUID AgentId
    {
        get { return m_agentId; }
    }

    public UUID SessionId { get; set; }

    public UUID SecureSessionId { get; set; }

    public virtual string FirstName
    {
        get { return m_firstName; }
    }
    private string m_firstName;

    public virtual string LastName
    {
        get { return m_lastName; }
    }
    private string m_lastName;

    public virtual String Name
    {
        get { return FirstName + " " + LastName; }
    }

    public int PingTimeMS { get; set; }

    public bool IsActive { get; set; } = true;

    public bool IsLoggingOut { get; set; }

    public UUID ActiveGroupId
    {
        get { return UUID.Zero; }
        set { }
    }

    public string ActiveGroupName
    {
        get { return String.Empty; }
        set { }
    }

    public ulong ActiveGroupPowers
    {
        get { return 0; }
        set { }
    }

    /// <summary>
    /// Test seam: the groups this client is a member of, with its powers in each. Empty by default.
    /// </summary>
    public Dictionary<UUID, ulong> GroupMemberships { get; } = new();

    public bool IsGroupMember(UUID groupID)
    {
        return GroupMemberships.ContainsKey(groupID);
    }

    public Dictionary<UUID, ulong> GetGroupPowers()
    {
        return new Dictionary<UUID, ulong>(GroupMemberships);
    }

    public void SetGroupPowers(Dictionary<UUID, ulong> powers) { }

    public ulong GetGroupPowers(UUID groupID)
    {
        return GroupMemberships.TryGetValue(groupID, out ulong powers) ? powers : 0;
    }

    public virtual int NextAnimationSequenceNumber
    {
        get { return 1; }
        set { }
    }

    public IScene Scene
    {
        get { return m_scene; }
    }

    public UUID ScopeId
    {
        get { return UUID.Zero; }
    }

    public bool SendLogoutPacketWhenClosing
    {
        set { }
    }

    private uint m_circuitCode;

    public uint CircuitCode
    {
        get { return m_circuitCode; }
        set { m_circuitCode = value; }
    }

    /// <summary>The viewer's source address reported by <see cref="RemoteEndPoint"/>; loopback unless a test sets it.</summary>
    public IPAddress RemoteAddress { get; set; } = IPAddress.Loopback;

    public IPEndPoint RemoteEndPoint
    {
        get { return new IPEndPoint(RemoteAddress, (ushort)m_circuitCode); }
    }

    public List<uint> SelectedObjects {get; private set;}

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="agentData"></param>
    /// <param name="scene"></param>
    /// <param name="sceneManager"></param>
    public TestClient(AgentCircuitData agentData, Scene scene)
    {
        m_agentId = agentData.AgentID;
        m_firstName = agentData.firstname;
        m_lastName = agentData.lastname;
        m_circuitCode = agentData.circuitcode;
        m_scene = scene;
        SessionId = agentData.SessionID;
        SecureSessionId = agentData.SecureSessionID;
        CapsSeedUrl = agentData.CapsPath;

        ReceivedKills = new List<uint>();
        ReceivedClearFollowCams = new List<UUID>();
        ReceivedOfflineNotifications = new List<UUID>();
        ReceivedOnlineNotifications = new List<UUID>();
        ReceivedFriendshipTerminations = new List<UUID>();

        SentImageDataPackets = new List<ImageDataPacket>();
        SentImagePacketPackets = new List<ImagePacketPacket>();
        SentImageNotInDatabasePackets = new List<ImageNotInDatabasePacket>();
    }

    /// <summary>
    /// Trigger chat coming from this connection.
    /// </summary>
    /// <param name="channel"></param>
    /// <param name="type"></param>
    /// <param name="message"></param>
    public bool Chat(int channel, ChatTypeEnum type, string message)
    {
        ChatMessage handlerChatFromClient = OnChatFromClient;

        if (handlerChatFromClient != null)
        {
            OSChatMessage args = new OSChatMessage();
            args.Channel = channel;
            args.From = Name;
            args.Message = message;
            args.Type = type;

            args.Scene = Scene;
            args.Sender = this;
            args.SenderUUID = AgentId;

            handlerChatFromClient(this, args);
        }

        return true;
    }

    /// <summary>
    /// Attempt a teleport to the given region.
    /// </summary>
    /// <param name="regionHandle"></param>
    /// <param name="position"></param>
    /// <param name="lookAt"></param>
    public void Teleport(ulong regionHandle, Vector3 position, Vector3 lookAt)
    {
        OnTeleportLocationRequest(this, regionHandle, position, lookAt, 16);
    }

    public void CompleteMovement()
    {
        if (OnCompleteMovementToRegion != null)
            OnCompleteMovementToRegion(this, true);
    }

    /// <summary>
    /// Emulate sending an IM from the viewer to the simulator.
    /// </summary>
    /// <param name='im'></param>
    public void HandleImprovedInstantMessage(GridInstantMessage im)
    {
        ImprovedInstantMessage handlerInstantMessage = OnInstantMessage;

        if (handlerInstantMessage != null)
            handlerInstantMessage(this, im);
    }

    public virtual void ActivateGesture(UUID assetId, UUID gestureId)
    {
    }

    public virtual void SendWearables(AvatarWearable[] wearables, int serial)
    {
    }

    public virtual void SendAppearance(UUID agentID, byte[] visualParams, byte[] textureEntry, float hover, int cofVersion)
    {
    }


    public virtual void SendAppearance(UUID agentID, byte[] visualParams, byte[] textureEntry, float hover)
    {
    }

    public void SendCachedTextureResponse(ISceneEntity avatar, int serial, List<CachedTextureResponseArg> cachedTextures)
    {

    }

    public virtual void Kick(string message)
    {
    }

    public virtual void SendAvatarPickerReply(UUID QueryID, List<UserData> users)
    {
    }

    public virtual void SendAgentDataUpdate(UUID agentid, UUID activegroupid, string firstname, string lastname, ulong grouppowers, string groupname, string grouptitle)
    {
    }

    public virtual void SendKillObject(List<uint> localID)
    {
        ReceivedKills.AddRange(localID);
    }

    public void SendPartFullUpdate(ISceneEntity ent, uint? parentID)
    {
    }

    public virtual void SetChildAgentThrottle(byte[] throttle)
    {
    }

    public virtual void SetChildAgentThrottle(byte[] throttle, float factor)
    {
    }

    public void SetAgentThrottleSilent(int throttle, int setting)
    {
    }

    public int GetAgentThrottleSilent(int throttle)
    {
        return 0;
    }

    public byte[] GetThrottlesPacked(float multiplier)
    {
        return Array.Empty<byte>();
    }

    public virtual void SendAnimations(UUID[] animations, int[] seqs, UUID sourceAgentId, UUID[] objectIDs)
    {
    }

    public virtual void SendChatMessage(
        string message, byte type, Vector3 fromPos, string fromName,
        UUID fromAgentID, UUID ownerID, byte source, byte audible)
    {
//            Console.WriteLine("mmm {0} {1} {2}", message, Name, AgentId);
        if (OnReceivedChatMessage != null)
            OnReceivedChatMessage(message, type, fromPos, fromName, fromAgentID, ownerID, source, audible);
    }

    public void SendInstantMessage(GridInstantMessage im)
    {
        if (OnReceivedInstantMessage != null)
            OnReceivedInstantMessage(im);
    }

    public void SendGenericMessage(string method, UUID invoice, List<string> message)
    {

    }

    public void SendGenericMessage(string method, UUID invoice, List<byte[]> message)
    {

    }

    public virtual bool CanSendLayerData()
    {
        return false;
    }

    public virtual void SendLayerData()
    {
    }

    public void SendLayerData(int[] map)
    {
    }

    public virtual void SendWindData(int version, Vector2[] windSpeeds) { }

    public virtual void MoveAgentIntoRegion(RegionInfo regInfo, Vector3 pos, Vector3 look)
    {
        if (OnReceivedMoveAgentIntoRegion != null)
            OnReceivedMoveAgentIntoRegion(regInfo, pos, look);
    }

    public virtual AgentCircuitData RequestClientInfo()
    {
        AgentCircuitData agentData = new AgentCircuitData();
        agentData.AgentID = AgentId;
        agentData.SessionID = SessionId;
        agentData.SecureSessionID = UUID.Zero;
        agentData.circuitcode = m_circuitCode;
        agentData.child = false;
        agentData.firstname = m_firstName;
        agentData.lastname = m_lastName;

        ICapabilitiesModule capsModule = m_scene.RequestModuleInterface<ICapabilitiesModule>();
        if (capsModule != null)
        {
            agentData.CapsPath = capsModule.GetCapsPath(m_agentId);
            agentData.ChildrenCapSeeds = new Dictionary<ulong, string>(capsModule.GetChildrenSeeds(m_agentId));
        }

        return agentData;
    }

    public virtual void InformClientOfNeighbour(ulong neighbourHandle, IPEndPoint neighbourExternalEndPoint)
    {
        if (OnTestClientInformClientOfNeighbour != null)
            OnTestClientInformClientOfNeighbour(neighbourHandle, neighbourExternalEndPoint);
    }

    public virtual void SendRegionTeleport(
        ulong regionHandle, byte simAccess, IPEndPoint regionExternalEndPoint,
        uint locationID, uint flags, string capsURL)
    {
        CapsSeedUrl = capsURL;

        if (OnTestClientSendRegionTeleport != null)
            OnTestClientSendRegionTeleport(
                regionHandle, simAccess, regionExternalEndPoint, locationID, flags, capsURL);
    }

    /// <summary>The reasons given to the client by SendTeleportFailed, oldest first.</summary>
    public List<string> TeleportFailedReasons { get; } = new();

    public virtual void SendTeleportFailed(string reason)
    {
        lock (TeleportFailedReasons)
            TeleportFailedReasons.Add(reason);
    }

    public virtual void CrossRegion(ulong newRegionHandle, Vector3 pos, Vector3 lookAt,
                                    IPEndPoint newRegionExternalEndPoint, string capsURL)
    {
        // This is supposed to send a packet to the client telling it's ready to start region crossing.
        // Instead I will just signal I'm ready, mimicking the communication behavior.
        // It's ugly, but avoids needless communication setup. This is used in ScenePresenceTests.cs.
        // Arthur V.

        OnTestClientCrossRegion?.Invoke(newRegionHandle, newRegionExternalEndPoint);
        wh.Set();
    }

    public virtual void SendMapBlock(List<MapBlockData> mapBlocks, uint flag)
    {
    }

    public virtual void SendLocalTeleport(Vector3 position, Vector3 lookAt, uint flags)
    {
        OnTestClientSendLocalTeleport?.Invoke(position);
    }

    public virtual void SendTeleportStart(uint flags)
    {
    }

    public void SendTeleportProgress(uint flags, string message)
    {
    }

    public virtual void SendMoneyBalance(UUID transaction, bool success, byte[] description, int balance, int transactionType, UUID sourceID, bool sourceIsGroup, UUID destID, bool destIsGroup, int amount, string item)
    {
    }

    public virtual void SendPayPrice(UUID objectID, int[] payPrice)
    {
    }

    public virtual void SendCoarseLocationUpdate(List<UUID> users, List<Vector3> CoarseLocations)
    {
    }

    public virtual void SendDialog(string objectname, UUID objectID, UUID ownerID, string ownerFirstName, string ownerLastName, string msg, UUID textureID, int ch, string[] buttonlabels)
    {
    }

    public void SendEntityFullUpdateImmediate(ISceneEntity ent)
    {
    }

    public void SendEntityTerseUpdateImmediate(ISceneEntity ent)
    {
    }

    public void SendEntityUpdate(ISceneEntity entity, PrimUpdateFlags updateFlags)
    {
        if (OnReceivedEntityUpdate != null)
            OnReceivedEntityUpdate(entity, updateFlags);
    }

    public void ReprioritizeUpdates()
    {
    }

    public void FlushPrimUpdates()
    {
    }

    public void SendInventoryFolderDetails(UUID ownerID, UUID folderID,
                                           List<InventoryItemBase> items,
                                           List<InventoryFolderBase> folders,
                                           int version,
                                           int descendents,
                                           bool fetchFolders,
                                           bool fetchItems)
    {
    }

    public void SendInventoryItemDetails(InventoryItemBase[] items)
    {
    }

    public void SendInventoryItemCreateUpdate(InventoryItemBase Item, uint callbackID)
    {
    }

    public void SendInventoryItemCreateUpdate(InventoryItemBase Item, UUID transactionID, uint callbackId)
    {
    }

    public void SendRemoveInventoryItem(UUID itemID)
    {
    }

    public void SendRemoveInventoryItems(UUID[] items)
    {
    }

    public void SendBulkUpdateInventory(InventoryNodeBase node, UUID? transactionID = null)
    {
    }

    public void SendBulkUpdateInventory(InventoryFolderBase[] folders, InventoryItemBase[] items)
    {
    }

    /// <summary>Runs when the viewer is told that a script takes or releases controls.</summary>
    public Action OnSendTakeControls;

    public void SendTakeControls(int controls, bool passToAgent, bool TakeControls)
    {
        OnSendTakeControls?.Invoke();
    }

    public virtual void SendTaskInventory(UUID taskID, short serial, byte[] fileName)
    {
    }

    public virtual void SendXferPacket(ulong xferID, uint packet,
            byte[] XferData, int XferDataOffset, int XferDatapktLen, bool isTaskInventory)
    {
    }

    public virtual void SendAbortXferPacket(ulong xferID)
    {
        OnSentAbortXfer?.Invoke(xferID);
    }

    public virtual void SendEconomyData(float EnergyEfficiency, int ObjectCapacity, int ObjectCount, int PriceEnergyUnit,
        int PriceGroupCreate, int PriceObjectClaim, float PriceObjectRent, float PriceObjectScaleFactor,
        int PriceParcelClaim, float PriceParcelClaimFactor, int PriceParcelRent, int PricePublicObjectDecay,
        int PricePublicObjectDelete, int PriceRentLight, int PriceUpload, int TeleportMinPrice, float TeleportPriceExponent)
    {
    }

    public virtual void SendNameReply(UUID profileId, string firstname, string lastname)
    {
    }

    public virtual void SendPreLoadSound(UUID objectID, UUID ownerID, UUID soundID)
    {
    }

    public virtual void SendPlayAttachedSound(UUID soundID, UUID objectID, UUID ownerID, float gain,
                                              byte flags)
    {
    }

    /// <summary>
    /// Test seam: raise <see cref="OnAvatarNowWearing"/> as if an AgentIsNowWearing packet had arrived.
    /// </summary>
    public void TriggerAvatarNowWearing(AvatarWearingArgs e)
    {
        OnAvatarNowWearing?.Invoke(this, e);
    }

    /// <summary>
    /// Test seam: raise <see cref="OnModifyTerrain"/> as if a ModifyLand packet had arrived.
    /// </summary>
    public void TriggerModifyTerrain(float height, float seconds, float brushSize, byte action,
                                     float north, float west, float south, float east, int parcelLocalID)
    {
        OnModifyTerrain?.Invoke(AgentId, height, seconds, brushSize, action, north, west, south, east, parcelLocalID);
    }

    /// <summary>
    /// Test seam: raise <see cref="OnUpdateEstateAccessDeltaRequest"/> as if an EstateOwnerMessage
    /// "estateaccessdelta" had arrived.
    /// </summary>
    public void TriggerEstateAccessDelta(UUID invoice, int estateAccessType, UUID user)
    {
        OnUpdateEstateAccessDeltaRequest?.Invoke(this, invoice, estateAccessType, user);
    }

    /// <summary>
    /// Test seam: raise <see cref="OnEstateChangeCovenantRequest"/> as LLClientView does for an EstateOwnerMessage
    /// "estatechangecovenantid" from an estate manager.
    /// </summary>
    public void TriggerEstateChangeCovenant(UUID covenant)
    {
        OnEstateChangeCovenantRequest?.Invoke(this, covenant);
    }

    public void SendTriggeredSound(UUID soundID, UUID ownerID, UUID objectID, UUID parentID, ulong handle, Vector3 position, float gain)
    {
    }

    public void SendAttachedSoundGainChange(UUID objectID, float gain)
    {

    }

    public void SendAlertMessage(string message)
    {
        OnReceivedAlertMessage?.Invoke(message);
    }

    public void SendAgentAlertMessage(string message, bool modal)
    {
        OnReceivedAgentAlertMessage?.Invoke(message, modal);
    }

    public void SendAlertMessage(string message, string info)
    {
    }
    public void SendAlertMessage(string message, string info, byte[] extra)
    {
    }
    
    public void SendSystemAlertMessage(string message)
    {
    }

    public void SendLoadURL(string objectname, UUID objectID, UUID ownerID, bool groupOwned, string message,
                            string url)
    {
    }

    public virtual void SendRegionHandshake()
    {
        if (OnRegionHandShakeReply != null)
        {
            OnRegionHandShakeReply(this);
        }
    }

    public void SendAssetUploadCompleteMessage(sbyte AssetType, bool Success, UUID AssetFullID)
    {
    }

    /// <summary>Test seam: the xfer messages the region sends this client.</summary>
    public event Action<ulong, uint> OnSentConfirmXfer;
    public event Action<ulong> OnSentAbortXfer;
    public event Action<ulong, string> OnSentXferRequest;

    public void SendConfirmXfer(ulong xferID, uint PacketID)
    {
        OnSentConfirmXfer?.Invoke(xferID, PacketID);
    }

    public void SendXferRequest(ulong XferID, short AssetType, UUID vFileID, byte FilePath, byte[] FileName)
    {
        OnSentXferRequest?.Invoke(XferID, Utils.BytesToString(FileName));
    }

    /// <summary>
    /// Test seam: raise <see cref="OnUploadTerrain"/> as if the estate tools had asked to upload a terrain file.
    /// </summary>
    public void TriggerUploadTerrain(string clientFileName)
    {
        OnUploadTerrain?.Invoke(this, clientFileName);
    }

    /// <summary>
    /// Test seam: raise <see cref="OnAgentCameraUpdate"/> as if the viewer had sent an agent update that moved its camera.
    /// </summary>
    public void TriggerAgentCameraUpdate(AgentUpdateArgs args)
    {
        OnAgentCameraUpdate?.Invoke(this, args);
    }

    public void SendInitiateDownload(string simFileName, string clientFileName)
    {
    }

    public void SendImageFirstPart(ushort numParts, UUID ImageUUID, uint ImageSize, byte[] ImageData, byte imageCodec)
    {
        ImageDataPacket im = new ImageDataPacket();
        im.Header.Reliable = false;
        im.ImageID.Packets = numParts;
        im.ImageID.ID = ImageUUID;

        if (ImageSize > 0)
            im.ImageID.Size = ImageSize;

        im.ImageData.Data = ImageData;
        im.ImageID.Codec = imageCodec;
        im.Header.Zerocoded = true;
        SentImageDataPackets.Add(im);
    }

    public void SendImageNextPart(ushort partNumber, UUID imageUuid, byte[] imageData)
    {
        ImagePacketPacket im = new ImagePacketPacket();
        im.Header.Reliable = false;
        im.ImageID.Packet = partNumber;
        im.ImageID.ID = imageUuid;
        im.ImageData.Data = imageData;
        SentImagePacketPackets.Add(im);
    }

    public void SendImageNotFound(UUID imageid)
    {
        ImageNotInDatabasePacket p = new ImageNotInDatabasePacket();
        p.ImageID.ID = imageid;

        SentImageNotInDatabasePackets.Add(p);
    }

    public void SendShutdownConnectionNotice()
    {
    }

    public void SendSimStats(SimStats stats)
    {
    }

    public void SendObjectPropertiesFamilyData(ISceneEntity Entity, uint RequestFlags)
    {
    }

    /// <summary>Every entity this client was sent full ObjectProperties for, in order.</summary>
    public readonly List<ISceneEntity> ObjectPropertiesSent = new List<ISceneEntity>();

    public void SendObjectPropertiesReply(ISceneEntity entity)
    {
        ObjectPropertiesSent.Add(entity);
    }

    public void SendAgentOffline(UUID[] agentIDs)
    {
        ReceivedOfflineNotifications.AddRange(agentIDs);
    }

    public void SendAgentOnline(UUID[] agentIDs)
    {
        ReceivedOnlineNotifications.AddRange(agentIDs);
    }

    public void SendFindAgent(UUID HunterID, UUID PreyID, double GlobalX, double GlobalY)
    {
    }

    public void SendSitResponse(UUID TargetID, Vector3 OffsetPos,
                    Quaternion SitOrientation, bool autopilot,
                    Vector3 CameraAtOffset, Vector3 CameraEyeOffset, bool ForceMouseLook)
    {
    }

    public void SendAdminResponse(UUID Token, uint AdminLevel)
    {
    }

    public void SendGroupMembership(GroupMembershipData[] GroupMembership)
    {
    }

    public void SendViewerTime(Vector3 sunDir, float sunphase)
    {
    }

    public void SendViewerEffect(ViewerEffectPacket.EffectBlock[] effectBlocks)
    {
    }

    public void SendAvatarProperties(UUID avatarID, string aboutText, string bornOn, Byte[] membershipType,
                                     string flAbout, uint flags, UUID flImageID, UUID imageID, string profileURL,
                                     UUID partnerID)
    {
    }

    public int DebugPacketLevel { get; set; }
    public float FOV { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public int viewHeight { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public int viewWidth { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public ViewerFlags ViewerFlags => throw new NotImplementedException();

    public void InPacket(object NewPack)
    {
    }

    public void ProcessInPacket(Packet NewPack)
    {
    }

    /// <summary>
    /// This is a TestClient only method to do shutdown tasks that are normally carried out by LLUDPServer.RemoveClient()
    /// </summary>
    public void Logout()
    {
        // We must set this here so that the presence is removed from the PresenceService by the PresenceDetector
        IsLoggingOut = true;

        Close();
    }

    public void Close()
    {
        Close(true, false);
    }

    public void Close(bool sendStop, bool force)
    {
        // Fire the callback for this connection closing
        // This is necesary to get the presence detector to notice that a client has logged out.
        if (OnConnectionClosed != null)
            OnConnectionClosed(this);

        m_scene.RemoveClient(AgentId, true);
    }

    public void Start()
    {
        throw new NotImplementedException();
    }

    public void Stop()
    {
    }

    public void SendBlueBoxMessage(UUID FromAvatarID, String FromAvatarName, String Message)
    {

    }
    public void SendLogoutPacket()
    {
    }

    public void Terminate()
    {
    }

    public ClientInfo GetClientInfo()
    {
        return null;
    }

    public void SetClientInfo(ClientInfo info)
    {
    }

    public void SendScriptQuestion(UUID objectID, string taskName, string ownerName, UUID itemID, int question)
    {
    }
    public void SendHealth(float health)
    {
    }

    public void SendTelehubInfo(UUID ObjectID, string ObjectName, Vector3 ObjectPos, Quaternion ObjectRot, List<Vector3> SpawnPoint)
    {
    }

    public void SendEstateList(UUID invoice, int code, UUID[] Data, uint estateID)
    {
        OnReceivedEstateList?.Invoke(invoice, code, Data, estateID);
    }

    public void SendBannedUserList(UUID invoice, EstateBan[] banlist, uint estateID)
    {
        OnReceivedBannedUserList?.Invoke(invoice, banlist, estateID);
    }

    public void SendRegionInfoToEstateMenu(RegionInfoForEstateMenuArgs args)
    {
    }

    public void SendEstateCovenantInformation(UUID covenant)
    {
    }

    public void SendDetailedEstateData(UUID invoice, string estateName, uint estateID, uint parentEstate, uint estateFlags, uint sunPosition, UUID covenant, uint covenantChanged, string abuseEmail, UUID estateOwner)
    {
    }

    /// <summary>
    /// Test seam: the ParcelProperties the region sends this client (sequence id, parcel).
    /// </summary>
    public event Action<int, ILandObject> OnSentLandProperties;

    /// <summary>
    /// Test seam: the region flags sent with the last ParcelProperties.
    /// </summary>
    public uint LastSentLandRegionFlags { get; private set; }

    public void SendLandProperties(int sequence_id, bool snap_selection, int request_result, ILandObject lo, float simObjectBonusFactor, int parcelObjectCapacity, int simObjectCapacity, uint regionFlags)
    {
        LastSentLandRegionFlags = regionFlags;
        OnSentLandProperties?.Invoke(sequence_id, lo);
    }

    /// <summary>Test seam: the access-list replies sent to this client, in order.</summary>
    public List<(List<LandAccessEntry> Entries, uint Flag, int LocalID)> SentAccessLists { get; } = new();

    public void SendLandAccessListData(List<LandAccessEntry> accessList, uint accessFlag, int localLandID)
    {
        SentAccessLists.Add((new List<LandAccessEntry>(accessList), accessFlag, localLandID));
    }

    public void SendForceClientSelectObjects(List<uint> objectIDs)
    {
    }

    public void SendCameraConstraint(Vector4 ConstraintPlane)
    {
    }

    public void SendLandObjectOwners(LandData land, List<UUID> groups, Dictionary<UUID, int> ownersAndCount)
    {
    }

    public void SendLandParcelOverlay(byte[] data, int sequence_id)
    {
    }

    public void SendParcelMediaCommand(uint flags, ParcelMediaCommandEnum command, float time)
    {
    }

    public void SendParcelMediaUpdate(string mediaUrl, UUID mediaTextureID, byte autoScale, string mediaType,
                                      string mediaDesc, int mediaWidth, int mediaHeight, byte mediaLoop)
    {
    }

    public void SendGroupNameReply(UUID groupLLUID, string GroupName)
    {
    }

    public void SendLandStatReply(uint reportType, uint requestFlags, uint resultCount, LandStatReportItem[] lsrpia)
    {
    }

    public void SendScriptRunningReply(UUID objectID, UUID itemID, bool running)
    {
        ScriptRunningReplies.Add((objectID, itemID, running, ScriptCompileTarget.Unspecified));
    }

    /// <summary>Every script running reply sent to this client, with the compile target it carried.</summary>
    public readonly List<(UUID ObjectID, UUID ItemID, bool Running, ScriptCompileTarget Target)> ScriptRunningReplies = new();

    public void SendScriptRunningReply(UUID objectID, UUID itemID, bool running, ScriptCompileTarget target)
    {
        ScriptRunningReplies.Add((objectID, itemID, running, target));
    }

    public void SendAsset(AssetRequestToClient req)
    {
    }

    public void SendTexture(AssetBase TextureAsset)
    {

    }

    public void SendSetFollowCamProperties (UUID objectID, SortedDictionary<int, float> parameters)
    {
    }

    public void SendClearFollowCamProperties (UUID objectID)
    {
        ReceivedClearFollowCams.Add(objectID);
    }

    public void SendRegionHandle (UUID regoinID, ulong handle)
    {
    }

    public void SendParcelInfo (RegionInfo info, LandData land, UUID parcelID, uint x, uint y)
    {
    }

    public void SetClientOption(string option, string value)
    {
    }

    public string GetClientOption(string option)
    {
        return string.Empty;
    }

    public void SendScriptTeleportRequest(string objName, string simName, Vector3 pos, Vector3 lookAt)
    {
    }

    public void SendDirPlacesReply(UUID queryID, DirPlacesReplyData[] data)
    {
    }

    public void SendDirPeopleReply(UUID queryID, DirPeopleReplyData[] data)
    {
    }

    public void SendDirEventsReply(UUID queryID, DirEventsReplyData[] data)
    {
    }

    public void SendDirGroupsReply(UUID queryID, DirGroupsReplyData[] data)
    {
    }

    public void SendDirClassifiedReply(UUID queryID, DirClassifiedReplyData[] data)
    {
    }

    public void SendDirLandReply(UUID queryID, DirLandReplyData[] data)
    {
    }

    public void SendDirPopularReply(UUID queryID, DirPopularReplyData[] data)
    {
    }

    public void SendMapItemReply(mapItemReply[] replies, uint mapitemtype, uint flags)
    {
    }

    public void SendEventInfoReply (EventData info)
    {
    }

    /// <summary>Raised for each calling card offer sent to this client: who it is from, and the card's item id.</summary>
    public event Action<UUID, UUID> OnReceivedOfferCallingCard;

    public void SendOfferCallingCard (UUID destID, UUID transactionID)
    {
        OnReceivedOfferCallingCard?.Invoke(destID, transactionID);
    }

    public void SendAcceptCallingCard (UUID transactionID)
    {
    }

    public void SendDeclineCallingCard (UUID transactionID)
    {
    }

    public void SendAvatarGroupsReply(UUID avatarID, GroupMembershipData[] data)
    {
    }

    public void SendAgentGroupDataUpdate(UUID avatarID, GroupMembershipData[] data)
    {
    }

    public void SendJoinGroupReply(UUID groupID, bool success)
    {
    }

    public void SendEjectGroupMemberReply(UUID agentID, UUID groupID, bool succss)
    {
    }

    public void SendLeaveGroupReply(UUID groupID, bool success)
    {
    }

    public void SendTerminateFriend(UUID exFriendID)
    {
        ReceivedFriendshipTerminations.Add(exFriendID);
    }

    public bool AddGenericPacketHandler(string MethodName, GenericMessage handler)
    {
        //throw new NotImplementedException();
        return false;
    }

    public void SendAvatarClassifiedReply(UUID targetID, UUID[] classifiedID, string[] name)
    {
    }

    public void SendClassifiedInfoReply(UUID classifiedID, UUID creatorID, uint creationDate, uint expirationDate, uint category, string name, string description, UUID parcelID, uint parentEstate, UUID snapshotID, string simName, Vector3 globalPos, string parcelName, byte classifiedFlags, int price)
    {
    }

    /// <summary>The groups the client was told to drop (AgentDropGroup).</summary>
    public event Action<UUID> OnReceivedAgentDropGroup;

    public void SendAgentDropGroup(UUID groupID)
    {
        OnReceivedAgentDropGroup?.Invoke(groupID);
    }

    public void SendAvatarNotesReply(UUID targetID, string text)
    {
    }

    public void SendAvatarPicksReply(UUID targetID, Dictionary<UUID, string> picks)
    {
    }

    public void SendAvatarClassifiedReply(UUID targetID, Dictionary<UUID, string> classifieds)
    {
    }

    public void SendParcelDwellReply(int localID, UUID parcelID, float dwell)
    {
    }

    public void SendUserInfoReply(bool imViaEmail, bool visible, string email)
    {
    }

    public void SendCreateGroupReply(UUID groupID, bool success, string message)
    {
    }

    public void RefreshGroupMembership()
    {
    }

    public void UpdateGroupMembership(GroupMembershipData[] data)
    {
    }

    public void GroupMembershipRemove(UUID GroupID)
    {
    }

    public void GroupMembershipAddReplace(UUID GroupID,ulong GroupPowers)
    {
    }

    public void SendUseCachedMuteList()
    {
    }

    public void SendEmpytMuteList()
    {
    }

    public void SendMuteListUpdate(string filename)
    {
    }

    public void SendPickInfoReply(UUID pickID,UUID creatorID, bool topPick, UUID parcelID, string name, string desc, UUID snapshotID, string user, string originalName, string simName, Vector3 posGlobal, int sortOrder, bool enabled)
    {
    }

    public bool TryGet<T>(out T iface)
    {
        iface = default(T);
        return false;
    }

    public T Get<T>()
    {
        return default(T);
    }

    public void Disconnect(string reason)
    {
    }

    public void Disconnect()
    {
    }

    public void SendRebakeAvatarTextures(UUID textureID)
    {
        if (OnReceivedSendRebakeAvatarTextures != null)
            OnReceivedSendRebakeAvatarTextures(textureID);
    }

    public void SendAvatarInterestsReply(UUID avatarID, uint wantMask, string wantText, uint skillsMask, string skillsText, string languages)
    {
    }

    public void SendGroupAccountingDetails(IClientAPI sender,UUID groupID, UUID transactionID, UUID sessionID, int amt)
    {
    }

    public void SendGroupAccountingSummary(IClientAPI sender,UUID groupID, uint moneyAmt, int totalTier, int usedTier)
    {
    }

    public void SendGroupTransactionsSummaryDetails(IClientAPI sender,UUID groupID, UUID transactionID, UUID sessionID,int amt)
    {
    }

    public void SendGroupVoteHistory(UUID groupID, UUID transactionID, GroupVoteHistory[] Votes)
    {
    }

    public void SendGroupActiveProposals(UUID groupID, UUID transactionID, GroupActiveProposals[] Proposals)
    {
    }

    public void SendChangeUserRights(UUID agentID, UUID friendID, int rights)
    {
    }

    public void SendTextBoxRequest(string message, int chatChannel, string objectname, UUID ownerID, string ownerFirstName, string ownerLastName, UUID objectId)
    {
    }

    public void SendAgentTerseUpdate(ISceneEntity presence)
    {
    }

    public void SendPlacesReply(UUID queryID, UUID transactionID, PlacesReplyData[] data)
    {
    }

    public void SendSelectedPartsProprieties(List<ISceneEntity> parts)
    {
    }

    public void SendPartPhysicsProprieties(ISceneEntity entity)
    {
    }

    public uint GetViewerCaps()
    {
        return 0x1000;
    }

    public void SendGenericMessageForExperience(UUID experience_id, UUID avatar_id, int action, string obj_name, string parcel, bool is_attachment = false)
    {
    }

    /// <summary>Every permission question sent to this client, so a test can assert one was (or was not) asked.</summary>
    public List<(UUID TaskID, UUID ItemID, int Question)> ScriptQuestions { get; } = new();

    public void SendScriptQuestion(UUID taskID, string taskName, string ownerName, UUID itemID, int question, UUID experience)
    {
        lock (ScriptQuestions) ScriptQuestions.Add((taskID, itemID, question));
    }

    /// <summary>Answer a permission question the way the viewer's ScriptAnswerYes packet does.</summary>
    public void FireScriptAnswer(UUID taskID, UUID itemID, int answer)
        => OnScriptAnswer?.Invoke(this, taskID, itemID, answer);

    /// <summary>Every estate Experience lists reply sent to this client.</summary>
    public List<(UUID Invoice, UUID[] Allowed, UUID[] Key, UUID[] Blocked, uint EstateID)> EstateExperienceReplies { get; } = new();

    public void SendEstateExperiences(UUID invoice, UUID[] allowed, UUID[] key, UUID[] blocked, uint estateID)
    {
        lock (EstateExperienceReplies) EstateExperienceReplies.Add((invoice, allowed, key, blocked, estateID));
    }

    public void SendPickInfoReply(UUID pickID, UUID creatorID, bool topPick, UUID parcelID, string name, string desc, UUID snapshotID, string user, string originalName, string simName, Vector3d posGlobal, int sortOrder, bool enabled)
    {
        throw new NotImplementedException();
    }

    public void SendScriptTeleportRequest(string objName, string simName, Vector3 pos, int options)
    {
        throw new NotImplementedException();
    }
}
