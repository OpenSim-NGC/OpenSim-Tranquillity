using System.Collections.Concurrent;
using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using Caps = OpenSim.Framework.Capabilities.Caps;
using System.Text;
using System.Collections.Specialized;
using System.Web;
using OpenSim.Framework;
using OpenSim.Services.Interfaces;
using System.Net;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.ClientStack.LindenCaps;

/// <summary>Scene-scoped operations for caps registered by one region of a shared module.</summary>
internal interface ISceneExperienceModule
{
    UUID[] GetAdminExperiences(Scene scene, UUID agent_id);
    UUID[] GetConributorExperiences(Scene scene, UUID agent_id);
    bool IsExperienceAdmin(Scene scene, UUID agent_id, UUID experience_id);
    bool IsExperienceContributor(Scene scene, UUID agent_id, UUID experience_id);
    bool SetExperiencePermissions(Scene scene, UUID avatar_id, UUID experience_id, bool allow);
    ExperienceInfo GetExperienceInfo(Scene scene, UUID experience_id, bool fetch = false);
    ExperienceInfo UpdateExperienceInfo(Scene scene, ExperienceInfo info);
}

public class ExperienceModule : IExperienceModule, ISharedRegionModule, IRegionExperienceModule, ISceneExperienceModule, IExperienceConsentModule
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    // Dictionary of Agent IDs, with a dictionary of experience permissions and their bools.
    // Several scenes share this module, and clients can connect concurrently, so every
    // access goes through m_permissionsLock (the nested dictionaries are not thread-safe).
    private readonly object m_permissionsLock = new();
    private Dictionary<UUID, Dictionary<UUID, bool>> m_ExperiencePermissions = new Dictionary<UUID, Dictionary<UUID, bool>>();
    /// <summary>
    /// Avatars that are not here, or were not a moment ago: what they allow can have changed elsewhere, and is to be read
    /// again when they come.
    /// </summary>
    private readonly HashSet<UUID> m_away = new();
    // Avatars that came, and whose permissions were not read since: what is known can be from an earlier visit
    private readonly HashSet<UUID> m_unread = new();
    // Attachments that a check is taking off now
    private readonly HashSet<SceneObjectGroup> m_comingOff = new();

    // Held from the store's read or write until m_ExperiencePermissions has its result, so what an avatar just
    // blocked is not overwritten by a slower read that began before. One per avatar, as the store can be slow.
    private readonly ConcurrentDictionary<UUID, object> m_permissionsStoreLocks = new();

    private object PermissionsStoreLock(UUID avatar_id)
        => m_permissionsStoreLocks.GetOrAdd(avatar_id, _ => new object());

    // Keyed by service as well as experience: distinct regions can run distinct
    // services, and a UUID cached from one must never be served to another.
    private ExpiringCache<(IExperienceService, UUID), ExperienceInfo> m_ExperienceInfoCache = new();

    private IExperienceService m_ExperienceService = null;


    protected Scene m_scene = null;

    // A shared module can serve several scenes. Keep the registry and the legacy scene
    // pointer under one lock so a removed or replaced scene cannot leave stale policy behind.
    private readonly object m_sceneLock = new();
    private readonly Dictionary<UUID, Scene> m_scenes = new();
    private readonly Dictionary<Scene, EventManager.RegisterCapsEvent> m_capsHandlers = new();
    private readonly Dictionary<Scene, EventManager.OnNewClientDelegate> m_clientHandlers = new();
    private readonly Dictionary<Scene, IExperienceService> m_services = new();

    private bool m_Enabled = false;

    private int CacheTimeout = 1 * 60;

    // Acquire policy: who may create ("Acquire an Experience") via the viewer. SL gates on
    // Premium; here the gate is grid-configurable instead
    // ([Experience] ExperienceCreators). Values: EstateManagersAndRegionOwners
    // (default) | Anyone | AdminsOnly.
    private string m_AcquirePolicy = "EstateManagersAndRegionOwners";

    public void Initialise(IConfigSource source)
    {
        IConfig config = source.Configs["Experience"];
        if (config == null)
            return;

        if (config != null && config.GetString("Enabled", "false") == "true")
        {
            m_Enabled = true;
        }

        if (!m_Enabled)
            return;

        // Acquire policy (default estate-managers + region-owners), from the
        // [Experience] ExperienceCreators key.
        m_AcquirePolicy = config.GetString("ExperienceCreators", "EstateManagersAndRegionOwners");

        m_log.LogInformation("[Experience] Plugin enabled!");
    }

    #region ISharedRegionModule

    public void AddRegion(Scene scene)
    {
        if (!m_Enabled)
            return;

        lock (m_sceneLock)
        {
            UUID regionId = scene.RegionInfo.RegionID;
            if (m_scenes.TryGetValue(regionId, out Scene previous))
            {
                if (ReferenceEquals(previous, scene))
                {
                    m_scene = scene;
                    return;
                }

                // A replacement must not leave the old scene's callbacks active.
                RemoveRegionEvents(previous);
            }

            m_scenes[regionId] = scene;
            m_scene = scene;
            scene.EventManager.OnAvatarEnteringNewParcel += EventManager_OnAvatarEnteringNewParcel;
            scene.EventManager.OnMakeRootAgent += EventManager_OnMakeRootAgent;
            scene.EventManager.OnExperienceLandChanged += EventManager_OnExperienceLandChanged;
            scene.EventManager.OnMakeChildAgent += EventManager_OnMakeChildAgent;
        }
    }

    private void EventManager_OnAvatarEnteringNewParcel(ScenePresence avatar, int localLandID, UUID regionID)
    {
        UpdateScriptExperiencePerms(avatar, false, UUID.Zero);
    }

    /// <summary>
    /// The estate's or a parcel's lists were edited. A grant ends when its Experience can't run any more where the script
    /// is or where the avatar is, and an attachment it put on comes off.
    /// </summary>
    private void EventManager_OnExperienceLandChanged(Scene scene)
    {
        var lists = new Dictionary<LandData, HashSet<UUID>>();
        bool RunsAt(Vector3 position, UUID experience)
        {
            LandData land = scene.LandChannel?.GetLandObject(position)?.LandData;
            if (land == null)
                return true;   // crossing a border, or the parcels are being loaded
            if (!lists.TryGetValue(land, out HashSet<UUID> allowed))
                lists[land] = allowed = ExperiencesAllowedAt(scene, land);
            return allowed.Contains(experience);
        }

        EndExperienceGrants(scene, false, (part, item) => GivenInYEngine(item)
            && !(RunsAt(part.AbsolutePosition, item.ExperienceID)
                && (!scene.TryGetScenePresence(item.PermsGranter, out ScenePresence avatar) || avatar.IsChildAgent
                    || RunsAt(avatar.AbsolutePosition, item.ExperienceID))));

        foreach (ScenePresence avatar in scene.GetScenePresences())
        {
            if (avatar.IsChildAgent)
                continue;
            foreach (SceneObjectGroup attachment in avatar.GetAttachments())
            {
                if (attachment.AttachedExperienceID.IsNotZero() && !RunsAt(avatar.AbsolutePosition, attachment.AttachedExperienceID))
                    TakeOff(avatar, attachment);
            }
        }
    }

    /// <summary>
    /// An avatar that walks back in from a neighbouring simulator can have kept its child agent here all along: no new
    /// client comes, so what it blocked there is read now. Not on this thread, which is making the crossing: a script that
    /// asks before that is done reads it itself (GrantUnlessBlocked).
    /// </summary>
    private void EventManager_OnMakeRootAgent(ScenePresence avatar)
    {
        if (avatar.IsNPC || ServiceFor(avatar.Scene) is not IExperienceService service)
            return;
        UUID agentId = avatar.UUID;
        lock (m_permissionsLock)
            m_unread.Add(agentId);
        Util.FireAndForget(_ =>
        {
            ReadPermissions(service, agentId);
            // When it entered the parcel, only what the land allows was known
            if (!avatar.IsChildAgent)
                CheckAttachments(avatar);
        }, null, "ExperienceModule.OnMakeRootAgent");
    }

    // Noted when it leaves, as scripts see the avatar before the event that says it is back
    private void EventManager_OnMakeChildAgent(ScenePresence avatar) => NoteAway(avatar.UUID);

    private void NoteAway(UUID avatar_id)
    {
        lock (m_permissionsLock)
            m_away.Add(avatar_id);
    }

    public void RemoveRegion(Scene scene)
    {
        if (!m_Enabled)
            return;

        lock (m_sceneLock)
        {
            UUID regionId = scene.RegionInfo.RegionID;
            if (m_scenes.TryGetValue(regionId, out Scene registered) && ReferenceEquals(registered, scene))
                m_scenes.Remove(regionId);

            // Removing an old scene must not evict a replacement registered under the same ID.
            if (ReferenceEquals(m_scene, scene))
                m_scene = m_scenes.Values.FirstOrDefault(s => !ReferenceEquals(s, scene));

            RemoveRegionEvents(scene);
        }
    }

    private void RemoveRegionEvents(Scene scene)
    {
        scene.EventManager.OnAvatarEnteringNewParcel -= EventManager_OnAvatarEnteringNewParcel;
        scene.EventManager.OnMakeRootAgent -= EventManager_OnMakeRootAgent;
        scene.EventManager.OnExperienceLandChanged -= EventManager_OnExperienceLandChanged;
        scene.EventManager.OnMakeChildAgent -= EventManager_OnMakeChildAgent;

        if (m_capsHandlers.TryGetValue(scene, out EventManager.RegisterCapsEvent capsHandler))
        {
            scene.EventManager.OnRegisterCaps -= capsHandler;
            m_capsHandlers.Remove(scene);
        }

        if (m_clientHandlers.TryGetValue(scene, out EventManager.OnNewClientDelegate clientHandler))
        {
            scene.EventManager.OnNewClient -= clientHandler;
            m_clientHandlers.Remove(scene);
        }

        m_services.Remove(scene);

        // Retain compatibility with the original RegisterCaps method-group subscription.
        scene.EventManager.OnRegisterCaps -= RegisterCaps;
    }

    public void RegionLoaded(Scene scene)
    {
        if (!m_Enabled)
            return;

        IExperienceService service = scene.RequestModuleInterface<IExperienceService>();
        if (service == null)
        {
            m_log.LogInformation("[EXPERIENCE]: Module disabled becuase IExperienceService was not found!");
            return;
        }

        // Capture the scene in the delegate. The shared module's legacy m_scene is allowed to
        // change when another region loads, and must not redirect this region's capabilities.
        EventManager.RegisterCapsEvent capsHandler = (agent, caps) => RegisterCaps(scene, agent, caps);
        EventManager.OnNewClientDelegate clientHandler = client => OnNewClient(scene, service, client);

        lock (m_sceneLock)
        {
            UUID regionId = scene.RegionInfo.RegionID;
            if (!m_scenes.TryGetValue(regionId, out Scene registered) || !ReferenceEquals(registered, scene))
                return;
            if (m_capsHandlers.ContainsKey(scene))
                return;

            m_ExperienceService = service;
            m_services[scene] = service;
            scene.RegisterModuleInterface<IExperienceModule>(this);
            scene.EventManager.OnRegisterCaps += capsHandler;
            scene.EventManager.OnNewClient += clientHandler;
            m_capsHandlers.Add(scene, capsHandler);
            m_clientHandlers.Add(scene, clientHandler);
        }
    }

    private void OnNewClient(Scene scene, IExperienceService service, IClientAPI client)
    {
        if (service == null || client == null)
            return;

        ReadPermissions(service, client.AgentId);
    }

    /// <summary>What the service has stored for the avatar replaces what is known here.</summary>
    private void ReadPermissions(IExperienceService service, UUID avatar_id)
    {
        lock (PermissionsStoreLock(avatar_id))
        {
            // Before the read: if the avatar leaves during it, it is read again. It can have left before, or be a child
            // agent for long, and act in the next region meanwhile.
            lock (m_permissionsLock)
                m_away.Remove(avatar_id);
            if (!RegisteredScenes().Any(s => s.TryGetScenePresence(avatar_id, out ScenePresence avatar) && !avatar.IsChildAgent))
                NoteAway(avatar_id);

            Dictionary<UUID, bool> permissions = null;
            try
            {
                permissions = service.FetchExperiencePermissions(avatar_id);
            }
            catch (Exception e)
            {
                m_log.LogWarning("[EXPERIENCE]: Could not read the experience permissions of {Agent}: {Error}", avatar_id, e.Message);
            }

            HashSet<UUID> newBlocks;
            lock (m_permissionsLock)
            {
                m_ExperiencePermissions.TryGetValue(avatar_id, out Dictionary<UUID, bool> known);
                newBlocks = permissions?.Where(x => !x.Value && !(known != null && known.TryGetValue(x.Key, out bool allowed) && !allowed))
                    .Select(x => x.Key).ToHashSet();
                if (permissions == null)
                    m_unread.Add(avatar_id);
                else if (!m_away.Contains(avatar_id))
                    m_unread.Remove(avatar_id);
                if (permissions != null)
                    m_ExperiencePermissions[avatar_id] = permissions;
                else if (m_ExperiencePermissions.TryGetValue(avatar_id, out Dictionary<UUID, bool> old))
                {
                    // What the avatar allowed on an earlier visit can be blocked by now; what it blocked stays blocked
                    foreach (UUID experience in old.Where(x => x.Value).Select(x => x.Key).ToArray())
                        old.Remove(experience);
                }
            }

            // Blocked on another simulator since the last visit: scripts here can still hold what the avatar gave them then
            if (newBlocks?.Count > 0)
                EndExperienceGrants(avatar_id, newBlocks.Contains);
        }
    }

    public void PostInitialise() {}

    public void Close() {}

    public string Name { get { return "ExperienceModule"; } }

    public Type ReplaceableInterface
    {
        get { return null; }
    }

    #endregion

    public void RegisterCaps(UUID agent, Caps caps)
    {
        RegisterCaps(GetLegacyScene(), agent, caps);
    }

    private void RegisterCaps(Scene scene, UUID agent, Caps caps)
    {
        UUID? regionId = scene == null ? null : scene.RegionInfo.RegionID;

        caps.RegisterHandler("GetExperiences", new GetExperiencesGetHandler(agent, this));
        caps.RegisterHandler("GetAdminExperiences", new GetAdminExperiencesGetHandler(agent, this, scene));
        caps.RegisterHandler("GetCreatorExperiences", new GetCreatorExperiencesGetHandler(agent, this, scene));
        // AgentExperiences is GET (Owned tab) AND POST (Acquire).
        // RegisterSimpleHandler method-dispatches both on one cap URL (like ExperiencePreferences),
        // replacing the former GET-only handler. POST creates an experience owned by the agent when
        // the acquire policy permits; the `purchase` key (emitted only for permitted agents) is what
        // enables the viewer's Acquire button (llfloaterexperiences.cpp:240).
        caps.RegisterSimpleHandler("AgentExperiences",
            new SimpleStreamHandler(string.Format("/caps/{0}", UUID.Random()), delegate (IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
            {
                HandleAgentExperiences(scene, httpRequest, httpResponse, agent);
            }));
        caps.RegisterHandler("GetExperienceInfo", new GetExperienceInfoGetHandler(agent, this));
        caps.RegisterHandler("IsExperienceAdmin", new IsExperienceAdminGetHandler(agent, this, scene));
        caps.RegisterHandler("IsExperienceContributor", new IsExperienceContributorGetHandler(agent, this, scene));
        caps.RegisterHandler("RegionExperiences", new RegionExperiencesGetHandler(agent, this, regionId));
        caps.RegisterHandler("UpdateExperience", new UpdateExperiencePostHandler(agent, this, scene));
        caps.RegisterHandler("GetMetadata", new GetMetadataPostHandler(agent, this, scene));
        caps.RegisterHandler("GroupExperiences", new GroupExperiencesGetHandler(agent, this));
        caps.RegisterHandler("FindExperienceByName", new FindExperienceByNameGetHandler(agent, this));
        // A documented no-op: SL uses ExperienceQuery to clear
        // experience-driven per-agent ENVIRONMENT injections that are no longer permitted on the
        // agent's new parcel. Tranquillity's per-agent EEP (llSetAgentEnvironment/
        // llReplaceAgentEnvironment) is STUBBED (log-only), so no injection ever exists to police —
        // we answer every queried experience as permitted (true), so the viewer clears nothing.
        caps.RegisterHandler("ExperienceQuery", new ExperienceQueryGetHandler(agent, this));

        caps.RegisterSimpleHandler("ExperiencePreferences",
            new SimpleStreamHandler(string.Format("/caps/{0}", UUID.Random()), delegate (IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
            {
                HandleExperiencePreferences(scene, httpRequest, httpResponse, agent);
            }));
    }


    private void HandleExperiencePreferences(Scene scene, IOSHttpRequest request, IOSHttpResponse response, UUID agentID)
    {
        switch (request.HttpMethod)
        {
            case "PUT":
                HandlePutExperiencePreferences(scene, request, response, agentID);
                return;
            case "GET":
                HandleGetExperiencePreferences(request, response, agentID);
                return;
            case "DELETE":
                HandleDeleteExperiencePreferences(request, response, agentID);
                return;
            default:
                {
                    response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                    return;
                }
        }
    }

    private void HandleDeleteExperiencePreferences(IOSHttpRequest request, IOSHttpResponse response, UUID agentID)
    {
        byte[] response_bytes = new byte[0];

        string[] split = request.Url.ToString().Split(new[] { request.UriPath.ToString() }, StringSplitOptions.None);

        if (split.Length == 2)
        {
            string key_str = split[1].StartsWith("?") ? split[1].Remove(0, 1) : split[1];

            UUID experience_id = UUID.Parse(key_str);

            ForgetExperiencePermissions(agentID, experience_id);

            string response_str = "<llsd><map><key>blocked</key><undef /><key>experiences</key><undef /></map></llsd>";

            response_bytes = Encoding.UTF8.GetBytes(response_str);
        }

        response.RawBuffer = response_bytes;
        response.StatusCode = (int)HttpStatusCode.OK;
    }

    private void HandleGetExperiencePreferences(IOSHttpRequest request, IOSHttpResponse response, UUID agentID)
    {
        byte[] response_bytes = new byte[0];

        string[] split = request.Url.ToString().Split(new[] { request.UriPath.ToString() }, StringSplitOptions.None);

        if (split.Length == 2)
        {
            string key_str = split[1].StartsWith("?") ? split[1].Remove(0, 1) : split[1];

            UUID experience_id = UUID.Parse(key_str);

            ExperiencePermission experiencePermission = GetExperiencePermission(agentID, experience_id);

            string response_str = "<llsd><map><key>blocked</key><array>" +
                (experiencePermission == ExperiencePermission.Blocked ? string.Format("<uuid>{0}</uuid>", experience_id) : "<undef />") +
                "</array><key>experiences</key><array>" +
                (experiencePermission == ExperiencePermission.Allowed ? string.Format("<uuid>{0}</uuid>", experience_id) : "<undef />") +
                "</array></map></llsd>";

            response_bytes = Encoding.UTF8.GetBytes(response_str);
        }

        response.RawBuffer = response_bytes;
        response.StatusCode = (int)HttpStatusCode.OK;
    }

    private void HandlePutExperiencePreferences(Scene scene, IOSHttpRequest request, IOSHttpResponse response, UUID agentID)
    {
        OSDMap map = (OSDMap)OSDParser.DeserializeLLSDXml(request.InputStream);

        byte[] response_bytes = new byte[0];

        if (map.Keys.Count == 1)
        {
            string first_key = map.Keys.First();
            UUID experience_id = UUID.Parse(first_key);

            OSDMap m = (OSDMap)map[first_key];

            if (m.ContainsKey("permission"))
            {
                bool allowed = m["permission"].AsString() == "Allow";

                if (!((ISceneExperienceModule)this).SetExperiencePermissions(scene, agentID, experience_id, allowed))
                {
                    // Not saved: the avatar must not be told that it blocked the Experience
                    response.RawBuffer = response_bytes;
                    response.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return;
                }

                string response_str = "<llsd><map><key>blocked</key><array>" +
                (allowed == false ? string.Format("<uuid>{0}</uuid>", experience_id) : "<undef />") +
                    "</array><key>experiences</key><array>" +
                (allowed ? string.Format("<uuid>{0}</uuid>", experience_id) : "<undef />") +
                    "</array></map></llsd>";

                response_bytes = Encoding.UTF8.GetBytes(response_str);
            }
        }

        response.RawBuffer = response_bytes;
        response.StatusCode = (int)HttpStatusCode.OK;
    }

    // AgentExperiences GET/POST. GET returns the agent's OWNED experiences
    // (viewer Owned tab). POST is "Acquire an Experience": when the acquire policy permits, create a
    // fresh experience owned by the agent; the viewer snapshots its owned ids, POSTs, diffs the
    // returned experience_ids, and opens the profile (edit mode) on the new id for the user to name
    // it (llfloaterexperiences.cpp:246-264).
    private void HandleAgentExperiences(Scene scene, IOSHttpRequest request, IOSHttpResponse response, UUID agentID)
    {
        bool canAcquire = CanAcquireExperience(scene, agentID);

        if (request.HttpMethod == "POST")
        {
            if (canAcquire)
            {
                // Fresh random public_id per acquire -> a brand-new experience row. Tranquillity's
                // uniqueness guard is on the KEY, not the name, so no name trick is needed to get past
                // a name-uniqueness guard (two acquirers never collide
                // on the random UUID). Empty name is still correct SL behaviour: the user names it in
                // the profile the viewer opens. Grid-wide + enabled (Disabled bit clear), owner = agent.
                ExperienceInfo created = new ExperienceInfo
                {
                    public_id = UUID.Random(),
                    owner_id = agentID,
                    name = string.Empty,
                    properties = (int)ExperienceFlags.Grid
                };
                ExperienceInfo stored = ((ISceneExperienceModule)this).UpdateExperienceInfo(scene, created);
                if (stored != null)
                    m_log.LogInformation("[EXPERIENCE]: agent {0} acquired experience {1} (policy={2})",
                        agentID, created.public_id, m_AcquirePolicy);
                else
                    m_log.LogWarning("[EXPERIENCE]: agent {0} acquire failed to persist (policy={1})",
                        agentID, m_AcquirePolicy);
            }
            else
            {
                // Defensive: a non-permitted POST creates nothing (the viewer already keeps the button
                // disabled via the missing `purchase` key; this guards a hand-crafted request).
                m_log.LogWarning("[EXPERIENCE]: agent {0} not permitted to acquire an experience (policy={1}) — no create",
                    agentID, m_AcquirePolicy);
            }
        }

        UUID[] owned = ServiceFor(scene)?.GetAgentExperiences(agentID) ?? Array.Empty<UUID>(); // owner_id = agent (the agent's OWNED experiences)

        string response_str = "<llsd><map><key>experience_ids</key>";
        if (owned.Length > 0)
        {
            response_str += "<array>";
            foreach (UUID id in owned)
                response_str += string.Format("<uuid>{0}</uuid>", id);
            response_str += "</array>";
        }
        else response_str += "<undef />";

        // The `purchase` key's PRESENCE (not its value) enables the viewer's Acquire button
        // (llfloaterexperiences.cpp:240 enableButton(content.has("purchase"))). Emit it ONLY for a
        // permitted agent so a non-permitted agent's button stays disabled. 0 = no cost.
        if (canAcquire)
            response_str += "<key>purchase</key><integer>0</integer>";

        response_str += "</map></llsd>";

        response.RawBuffer = Encoding.UTF8.GetBytes(response_str);
        response.StatusCode = (int)HttpStatusCode.OK;
    }

    // Acquire policy check. Default EstateManagersAndRegionOwners uses the estate-command
    // gate (estate owner/manager OR god). Grid-configurable via [Experience]
    // ExperienceCreators; Anyone -> always, AdminsOnly -> god/administrator only.
    private bool CanAcquireExperience(Scene scene, UUID agentId)
    {
        switch (m_AcquirePolicy)
        {
            case "Anyone": return true;
            case "AdminsOnly": return scene?.Permissions.IsAdministrator(agentId) == true;
            case "EstateManagersAndRegionOwners":
            default: return scene?.Permissions.CanIssueEstateCommand(agentId, false) == true;
        }
    }

    #region IExperienceModule

    public ExperiencePermission GetExperiencePermission(UUID avatar_id, UUID experience_id)
    {
        lock (m_permissionsLock)
        {
            if (m_ExperiencePermissions.TryGetValue(avatar_id, out Dictionary<UUID, bool> perms)
                && perms.TryGetValue(experience_id, out bool allowed))
                return allowed ? ExperiencePermission.Allowed : ExperiencePermission.Blocked;
        }
        return ExperiencePermission.None;
    }

    public bool SetExperiencePermissions(UUID avatar_id, UUID experience_id, bool allow)
        => ((ISceneExperienceModule)this).SetExperiencePermissions(GetLegacyScene(), avatar_id, experience_id, allow);

    bool ISceneExperienceModule.SetExperiencePermissions(Scene scene, UUID avatar_id, UUID experience_id, bool allow)
    {
        if (!IsSceneRegistered(scene))
            return false;

        IExperienceService service = ServiceFor(scene);
        if (service == null)
            return false;

        lock (PermissionsStoreLock(avatar_id))
        {
            bool updated = service.UpdateExperiencePermissions(avatar_id, experience_id, allow ? ExperiencePermission.Allowed : ExperiencePermission.Blocked);
            if (!updated)
                return false;
            CachePermission(avatar_id, experience_id, allow);

            // A block ends every grant the avatar gave to a script of this Experience, whatever mask the script engine
            // recorded for it: the item carries no other mark of an Experience grant. The script can be in a region the
            // avatar has left. This needs nothing of the parcel, which can change or go meanwhile, and is under the lock
            // so that it never ends a grant made after the avatar allowed the Experience again.
            if (!allow)
                EndExperienceGrants(avatar_id, x => x == experience_id);
        }

        if (!allow && scene.TryGetScenePresence(avatar_id, out ScenePresence blocking))
            UpdateScriptExperiencePerms(blocking, true, experience_id);
        return true;
    }

    public ExperiencePermission GrantUnlessBlocked(UUID regionId, UUID avatar_id, UUID experience_id, bool save, Action grant)
    {
        IExperienceService service = ServiceFor(regionId);
        if (service == null)
            return ExperiencePermission.None;

        // SetExperiencePermissions saves a block and ends the grants it finds under the same lock
        lock (PermissionsStoreLock(avatar_id))
        {
            try
            {
                bool away;
                lock (m_permissionsLock)
                    away = m_away.Contains(avatar_id);
                if (away)   // it just came, and the reading for that has not begun
                    ReadPermissions(service, avatar_id);

                ExperiencePermission known = GetExperiencePermission(avatar_id, experience_id);
                // An answer is saved only over what is stored now, as a block can come from another simulator
                if (known != ExperiencePermission.Blocked && (save || known == ExperiencePermission.None))
                {
                    if (ReadStored(service, avatar_id, experience_id) is not ExperiencePermission stored)
                        return ExperiencePermission.None;
                    if (stored != ExperiencePermission.None)
                        known = stored;
                }
                if (known == ExperiencePermission.Blocked)
                    return ExperiencePermission.Blocked;

                if (!save)
                {
                    // The avatar may have forgotten the Experience since the script asked
                    if (known != ExperiencePermission.Allowed)
                        return ExperiencePermission.None;
                }
                else
                {
                    if (!service.UpdateExperiencePermissions(avatar_id, experience_id, ExperiencePermission.Allowed))
                        return ExperiencePermission.None;
                    CachePermission(avatar_id, experience_id, true);
                }
            }
            catch (Exception e)
            {
                m_log.LogWarning("[EXPERIENCE]: Could not read or save whether {Agent} allows experience {Experience}: {Error}", avatar_id, experience_id, e.Message);
                return ExperiencePermission.None;
            }

            grant();
            return ExperiencePermission.Allowed;
        }
    }

    public bool ForgetUnlessBlocked(UUID regionId, UUID avatar_id, UUID experience_id)
    {
        IExperienceService service = ServiceFor(regionId);
        if (service == null)
            return false;

        lock (PermissionsStoreLock(avatar_id))
        {
            try
            {
                ExperiencePermission? stored = ReadStored(service, avatar_id, experience_id);
                if (stored is null or ExperiencePermission.Blocked)
                    return false;
                if (stored == ExperiencePermission.Allowed
                    && !service.UpdateExperiencePermissions(avatar_id, experience_id, ExperiencePermission.None))
                    return false;
            }
            catch (Exception e)
            {
                m_log.LogWarning("[EXPERIENCE]: Could not forget that {Agent} allows experience {Experience}: {Error}", avatar_id, experience_id, e.Message);
                return false;
            }

            UncachePermission(avatar_id, experience_id);
            foreach (Scene region in RegisteredScenes())
                EndExperienceGrants(region, avatar_id, true, item => GivenByExperience(item) && item.ExperienceID == experience_id);
            return true;
        }
    }

    public ExperiencePermission? ReadPermission(UUID regionId, UUID avatar_id, UUID experience_id)
    {
        IExperienceService service = ServiceFor(regionId);
        if (service == null)
            return null;

        lock (PermissionsStoreLock(avatar_id))
        {
            try
            {
                return ReadStored(service, avatar_id, experience_id);
            }
            catch (Exception e)
            {
                m_log.LogWarning("[EXPERIENCE]: Could not read whether {Agent} allows experience {Experience}: {Error}", avatar_id, experience_id, e.Message);
                return null;
            }
        }
    }

    /// <summary>
    /// What the service has stored, noted here; null when it gave no answer. A block set on another simulator ends the
    /// grants here. Under <see cref="PermissionsStoreLock"/>.
    /// </summary>
    private ExperiencePermission? ReadStored(IExperienceService service, UUID avatar_id, UUID experience_id)
    {
        Dictionary<UUID, bool> stored = service.FetchExperiencePermissions(avatar_id);
        if (stored == null)
            return null;
        if (!stored.TryGetValue(experience_id, out bool allowed))
        {
            UncachePermission(avatar_id, experience_id);
            return ExperiencePermission.None;
        }
        bool known = GetExperiencePermission(avatar_id, experience_id) == ExperiencePermission.Blocked;
        CachePermission(avatar_id, experience_id, allowed);
        if (allowed)
            return ExperiencePermission.Allowed;
        // Those of a block known before ended with it. A script can ask often, and this looks at every object.
        if (!known)
            EndExperienceGrants(avatar_id, x => x == experience_id);
        return ExperiencePermission.Blocked;
    }

    private void CachePermission(UUID avatar_id, UUID experience_id, bool allow)
    {
        lock (m_permissionsLock)
        {
            if (!m_ExperiencePermissions.TryGetValue(avatar_id, out Dictionary<UUID, bool> perms))
                m_ExperiencePermissions[avatar_id] = perms = new Dictionary<UUID, bool>();
            perms[experience_id] = allow;
        }
    }

    /// <summary>
    /// What YEngine (408628) or Phlox (0x1C34) gets from an Experience, also after the script released the controls or the
    /// avatar stood up, which takes the camera away. Anything else is from llRequestPermissions.
    /// </summary>
    private static bool GivenByExperience(TaskInventoryItem item) => GivenInYEngine(item) || WholeGrant(item) == 0x1C34;

    /// <summary>The same for YEngine only: where an Experience can run, Phlox looks after its own grants.</summary>
    private static bool GivenInYEngine(TaskInventoryItem item) => WholeGrant(item) == 408628;

    private static int WholeGrant(TaskInventoryItem item)
        => item.PermsMask | 4 /*ScriptBaseClass.PERMISSION_TAKE_CONTROLS*/ | 0x800 /*PERMISSION_CONTROL_CAMERA*/;

    private void UncachePermission(UUID avatar_id, UUID experience_id)
    {
        lock (m_permissionsLock)
        {
            if (m_ExperiencePermissions.TryGetValue(avatar_id, out Dictionary<UUID, bool> perms))
                perms.Remove(experience_id);
        }
    }

    public bool ForgetExperiencePermissions(UUID avatar_id, UUID experience_id)
    {
        // The store is authoritative: forgetting must reach it even when this avatar is not in
        // the local cache (a bulk clear walks persisted rows, most of which are uncached).
        IExperienceService service = ServiceFor(GetLegacyScene());
        if (service == null)
            return false;

        lock (PermissionsStoreLock(avatar_id))
        {
            bool updated = service.UpdateExperiencePermissions(avatar_id, experience_id, ExperiencePermission.None);
            if (updated)
                UncachePermission(avatar_id, experience_id);
            return updated;
        }
    }

    public UUID[] GetAllowedExperiences(UUID avatar_id)
    {
        lock (m_permissionsLock)
        {
            if (m_ExperiencePermissions.TryGetValue(avatar_id, out Dictionary<UUID, bool> perms))
                return perms.Where(x => x.Value).Select(x => x.Key).ToArray();
        }
        return new UUID[0];
    }

    public UUID[] GetBlockedExperiences(UUID avatar_id)
    {
        lock (m_permissionsLock)
        {
            if (m_ExperiencePermissions.TryGetValue(avatar_id, out Dictionary<UUID, bool> perms))
                return perms.Where(x => !x.Value).Select(x => x.Key).ToArray();
        }
        return new UUID[0];
    }

    public UUID[] GetAgentExperiences(UUID agent_id)
    {
        return m_ExperienceService.GetAgentExperiences(agent_id);
    }

    public Dictionary<UUID, bool> FetchExperiencePermissions(UUID agent_id)
        => ServiceFor(GetLegacyScene())?.FetchExperiencePermissions(agent_id) ?? new Dictionary<UUID, bool>();

    public ExperienceInfo GetExperienceInfo(UUID experience_id, bool fetch)
        => ((ISceneExperienceModule)this).GetExperienceInfo(GetLegacyScene(), experience_id, fetch);

    ExperienceInfo ISceneExperienceModule.GetExperienceInfo(Scene scene, UUID experience_id, bool fetch)
        => GetExperienceInfo(ServiceFor(scene), experience_id, fetch);

    private ExperienceInfo GetExperienceInfo(IExperienceService service, UUID experience_id, bool fetch)
    {
        if (service == null)
            return null;

        if (!fetch && m_ExperienceInfoCache.TryGetValue((service, experience_id), out ExperienceInfo cached))
            return cached;

        ExperienceInfo[] infos = service.GetExperienceInfos(new UUID[] { experience_id });
        if (infos.Length == 1)
        {
            m_ExperienceInfoCache.AddOrUpdate((service, experience_id), infos[0], CacheTimeout);
            return infos[0];
        }
        else return null;
    }

    public ExperienceInfo[] GetExperienceInfos(UUID[] experience_ids, bool fetch)
    {
        List<ExperienceInfo> infos = new List<ExperienceInfo>();
        List<UUID> missing = new List<UUID>();

        IExperienceService service = m_ExperienceService;
        if (service == null)
            return Array.Empty<ExperienceInfo>();

        if (!fetch)
        {
            foreach (var key in experience_ids)
            {
                ExperienceInfo info;
                if (m_ExperienceInfoCache.TryGetValue((service, key), out info))
                {
                    infos.Add(info);
                }
                else
                {
                    missing.Add(key);
                }
            }
        }
        else missing.AddRange(experience_ids);

        // MySQL refuses a query for no ids at all
        if (missing.Count == 0)
            return infos.ToArray();

        ExperienceInfo[] retrieved = service.GetExperienceInfos(missing.ToArray());

        foreach(var info in retrieved)
        {
            m_ExperienceInfoCache.AddOrUpdate((service, info.public_id), info, CacheTimeout);
        }

        infos.AddRange(retrieved);

        return infos.ToArray();
    }

    public bool SetExperiencePermission(UUID avatar_id, UUID experience_id, ExperiencePermission perm)
    {
        if (perm == ExperiencePermission.None)
            ForgetExperiencePermissions(avatar_id, experience_id);
        else
            SetExperiencePermissions(avatar_id, experience_id, perm == ExperiencePermission.Allowed);
        return true;
    }

    public ExperienceInfo[] FindExperiencesByName(string query)
    {
        return m_ExperienceService.FindExperiencesByName(query);
    }

    public UUID[] GetGroupExperiences(UUID group_id)
    {
        return m_ExperienceService.GetGroupExperiences(group_id);
    }

    public ExperienceInfo UpdateExperienceInfo(ExperienceInfo info)
        => ((ISceneExperienceModule)this).UpdateExperienceInfo(GetLegacyScene(), info);

    ExperienceInfo ISceneExperienceModule.UpdateExperienceInfo(Scene scene, ExperienceInfo info)
    {
        if (!IsSceneRegistered(scene))
            return null;

        IExperienceService service = ServiceFor(scene);
        if (service == null)
            return null;

        ExperienceInfo updated = service.UpdateExperienceInfo(info);
        if (updated != null)
            m_ExperienceInfoCache.AddOrUpdate((service, updated.public_id), updated, CacheTimeout);
        return updated;
    }

    public UUID[] GetAdminExperiences(UUID agent_id)
        => ((ISceneExperienceModule)this).GetAdminExperiences(GetLegacyScene(), agent_id);

    UUID[] ISceneExperienceModule.GetAdminExperiences(Scene scene, UUID agent_id)
    {
        if (!IsSceneRegistered(scene))
            return Array.Empty<UUID>();

        IExperienceService service = ServiceFor(scene);
        if (service == null)
            return Array.Empty<UUID>();

        var experiences = new List<UUID>();

        experiences.AddRange(service.GetAgentExperiences(agent_id));

        List<UUID> groups = new List<UUID>();

        var presence = scene?.GetScenePresence(agent_id);
        if(presence != null)
        {
            var powers = presence.ControllingClient.GetGroupPowers();
            foreach(var pair in powers)
            {
                if((pair.Value & (ulong)GroupPowers.ExperienceAdmin) != 0)
                {
                    groups.Add(pair.Key);
                }
            }
        }

        if (groups.Count == 0)
            return experiences.ToArray();

        var fetched_groups = service.GetExperiencesForGroups(groups.ToArray());
        return experiences.Union(fetched_groups).ToArray();
    }

    public UUID[] GetConributorExperiences(UUID agent_id)
        => ((ISceneExperienceModule)this).GetConributorExperiences(GetLegacyScene(), agent_id);

    UUID[] ISceneExperienceModule.GetConributorExperiences(Scene scene, UUID agent_id)
    {
        if (!IsSceneRegistered(scene))
            return Array.Empty<UUID>();

        IExperienceService service = ServiceFor(scene);
        if (service == null)
            return Array.Empty<UUID>();

        var experiences = new List<UUID>();

        experiences.AddRange(service.GetAgentExperiences(agent_id));

        List<UUID> groups = new List<UUID>();

        var presence = scene?.GetScenePresence(agent_id);
        if (presence != null)
        {
            var powers = presence.ControllingClient.GetGroupPowers();
            foreach (var pair in powers)
            {
                if ((pair.Value & (ulong)GroupPowers.ExperienceCreator) != 0)
                {
                    groups.Add(pair.Key);
                }
            }
        }

        if (groups.Count == 0)
            return experiences.ToArray();

        var fetched_groups = service.GetExperiencesForGroups(groups.ToArray());
        return experiences.Union(fetched_groups).ToArray();
    }

    public bool IsExperienceAdmin(UUID agent_id, UUID experience_id)
        => ((ISceneExperienceModule)this).IsExperienceAdmin(GetLegacyScene(), agent_id, experience_id);

    public bool IsExperienceAdmin(UUID regionId, UUID agent_id, UUID experience_id)
        => SceneOf(regionId) is Scene scene && ((ISceneExperienceModule)this).IsExperienceAdmin(scene, agent_id, experience_id);

    bool ISceneExperienceModule.IsExperienceAdmin(Scene scene, UUID agent_id, UUID experience_id)
    {
        if (!IsSceneRegistered(scene))
            return false;

        ExperienceInfo info = GetExperienceInfo(ServiceFor(scene), experience_id, true);
        // Guard an unresolved experience (unknown id) so the caps that surface this predicate
        // return {status:false} rather than NRE'ing into a 500 the viewer can't parse.
        if (info == null || agent_id == UUID.Zero)
            return false;
        if (info.owner_id == agent_id)
            return true;

        if(info.group_id != UUID.Zero)
        {
            var presence = scene?.GetScenePresence(agent_id);
            if (presence != null)
            {
                var powers = presence.ControllingClient.GetGroupPowers(info.group_id);
                if ((powers & (ulong)GroupPowers.ExperienceAdmin) != 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public bool IsExperienceContributor(UUID agent_id, UUID experience_id)
        => ((ISceneExperienceModule)this).IsExperienceContributor(GetLegacyScene(), agent_id, experience_id);

    bool ISceneExperienceModule.IsExperienceContributor(Scene scene, UUID agent_id, UUID experience_id)
    {
        if (!IsSceneRegistered(scene))
            return false;

        ExperienceInfo info = GetExperienceInfo(ServiceFor(scene), experience_id, true);
        // The same unresolved-experience guard as IsExperienceAdmin. The owner ∪ GP_EXPERIENCE_CREATOR
        // predicate below is unchanged, and so is the cap surface ({status:bool}).
        if (info == null || agent_id == UUID.Zero)
            return false;
        if (info.owner_id == agent_id)
            return true;

        if (info.group_id != UUID.Zero)
        {
            var presence = scene?.GetScenePresence(agent_id);
            if (presence != null)
            {
                var powers = presence.ControllingClient.GetGroupPowers(info.group_id);
                if ((powers & (ulong)GroupPowers.ExperienceCreator) != 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private IExperienceService ServiceFor(Scene scene)
    {
        if (scene != null)
        {
            lock (m_sceneLock)
            {
                // An explicitly supplied scene that is not registered must fail closed:
                // falling back to the last-loaded service would write through another
                // region's backend. The null-scene legacy path keeps the fallback.
                return m_services.TryGetValue(scene, out IExperienceService service) ? service : null;
            }
        }

        return m_ExperienceService;
    }

    private bool IsSceneRegistered(Scene scene)
    {
        if (scene?.RegionInfo == null)
            return false;

        lock (m_sceneLock)
            return m_scenes.TryGetValue(scene.RegionInfo.RegionID, out Scene registered)
                && ReferenceEquals(registered, scene);
    }

    private Scene GetLegacySceneLocked()
    {
        // The parameterless API predates multi-region modules. Preserve its last-scene
        // behavior only while that scene is still owned by this module.
        if (m_scene != null && m_scenes.Values.Any(s => ReferenceEquals(s, m_scene)))
            return m_scene;
        return m_scenes.Values.FirstOrDefault();
    }

    /// <summary>The service of a region that this module serves, else null.</summary>
    private IExperienceService ServiceFor(UUID regionId)
        => SceneOf(regionId) is Scene scene ? ServiceFor(scene) : null;

    private Scene SceneOf(UUID regionId)
    {
        lock (m_sceneLock)
            return m_scenes.TryGetValue(regionId, out Scene scene) ? scene : null;
    }

    private Scene GetLegacyScene()
    {
        lock (m_sceneLock)
            return GetLegacySceneLocked();
    }

    private UUID[] GetEstateExperiences(UUID? regionId, Func<Scene, UUID[]> selector)
    {
        lock (m_sceneLock)
        {
            Scene scene;
            if (regionId.HasValue)
                m_scenes.TryGetValue(regionId.Value, out scene);
            else
                scene = GetLegacySceneLocked();

            // Read the policy while holding the same lock as removal. A call that starts
            // after removal therefore cannot observe the removed scene's old lists.
            if (scene?.RegionInfo?.EstateSettings == null)
                return Array.Empty<UUID>();
            return selector(scene) ?? Array.Empty<UUID>();
        }
    }

    public UUID[] GetEstateAllowedExperiences(UUID regionId)
        => GetEstateExperiences(regionId, s => s.RegionInfo.EstateSettings.AllowedExperiences);

    public UUID[] GetEstateKeyExperiences(UUID regionId)
        => GetEstateExperiences(regionId, s => s.RegionInfo.EstateSettings.KeyExperiences);

    public UUID[] GetEstateBlockedExperiences(UUID regionId)
        => GetEstateExperiences(regionId, s => s.RegionInfo.EstateSettings.BlockedExperiences);

    public UUID[] GetEstateAllowedExperiences()
        => GetEstateExperiences(null, s => s.RegionInfo.EstateSettings.AllowedExperiences);

    public UUID[] GetEstateKeyExperiences()
        => GetEstateExperiences(null, s => s.RegionInfo.EstateSettings.KeyExperiences);

    public UUID[] GetEstateBlockedExperiences()
        => GetEstateExperiences(null, s => s.RegionInfo.EstateSettings.BlockedExperiences);

    public (UUID[] Allowed, UUID[] Trusted, UUID[] Blocked) GetEstateExperiences(UUID regionId)
    {
        lock (m_sceneLock)
        {
            if (!m_scenes.TryGetValue(regionId, out Scene scene)
                || scene?.RegionInfo?.EstateSettings == null)
                return (Array.Empty<UUID>(), Array.Empty<UUID>(), Array.Empty<UUID>());

            EstateSettings settings = scene.RegionInfo.EstateSettings;
            return (settings.AllowedExperiences ?? Array.Empty<UUID>(),
                    settings.KeyExperiences ?? Array.Empty<UUID>(),
                    settings.BlockedExperiences ?? Array.Empty<UUID>());
        }
    }


    // Legacy parcel allow marker: a ParcelAccessList entry whose AgentID is an Experience and whose
    // Flags is 8 allowed that Experience on the parcel. Kept as a read-only alias alongside
    // LandData.AllowedExperiences; new parcel lists live on LandData.
    public const int ACCESS_LIST_ALLOWED = (int)LandData.ExperienceAllowedFlag;

    /// <summary>
    /// Ends the Experience grants the avatar gave that may no longer stand. via_agent is true when the avatar
    /// blocked blockedExperience (SL: experience_permissions_denied is raised when "The agent has blocked the
    /// experience from the experience profile"), false when the avatar entered a new parcel. The grants of the blocked
    /// Experience itself have ended before (SetExperiencePermissions).
    /// </summary>
    private void UpdateScriptExperiencePerms(ScenePresence avatar, bool via_agent, UUID blockedExperience)
    {
        var scene = avatar.Scene;

        HashSet<UUID> allowedHere = null;
        try
        {
            allowedHere = ExperiencesAllowedAround(avatar);

            // Todo: fix the enum and make a constant for the perm mask
            if (allowedHere != null)
                EndExperienceGrants(scene, avatar.UUID, via_agent, item => GivenInYEngine(item)
                    && !AllowedHere(avatar.UUID, item.ExperienceID, allowedHere, blockedExperience));
        }
        finally
        {
            // Last, as a temporary attachment and its scripts are gone then.
            TakeOffAttachments(avatar, allowedHere, blockedExperience);
        }
    }

    public void CheckAttachments(ScenePresence avatar) => TakeOffAttachments(avatar, ExperiencesAllowedAround(avatar), UUID.Zero);

    /// <summary>
    /// What Experiences put on the avatar comes off, unless they may run here. Without <paramref name="allowedHere"/> only
    /// what the blocked one put on.
    /// </summary>
    private void TakeOffAttachments(ScenePresence avatar, HashSet<UUID> allowedHere, UUID blockedExperience)
    {
        // A shared module receives parcel events from every scene in the process.
        // The presence owns the ordered snapshot, including temporary attachments.
        foreach (var attachment in avatar.GetAttachments())
        {
            UUID experience = attachment.AttachedExperienceID;
            if (experience != UUID.Zero && (allowedHere == null ? experience == blockedExperience
                    : !AllowedHere(avatar.UUID, experience, allowedHere, blockedExperience)))
                TakeOff(avatar, attachment);
        }
    }

    /// <summary>
    /// The attachment comes off once. The checks run on several threads, and taking it off waits for its scripts, so no
    /// lock is held then: who finds it being taken off leaves it. One that fails doesn't keep the others on.
    /// </summary>
    private void TakeOff(ScenePresence avatar, SceneObjectGroup attachment)
    {
        lock (m_comingOff)
        {
            if (!m_comingOff.Add(attachment))
                return;
        }
        try
        {
            if (avatar.GetAttachments().Contains(attachment))
                avatar.Scene.AttachmentsModule?.DetachSingleAttachmentToInv(avatar, attachment);
        }
        catch (Exception e)
        {
            m_log.LogError(e, "[EXPERIENCE]: Can't take {Attachment} off {Avatar}", attachment.Name, avatar.Name);
        }
        finally
        {
            lock (m_comingOff)
                m_comingOff.Remove(attachment);
        }
    }

    /// <summary>
    /// The land allows the Experience, and the avatar does. This is looked up each time: the avatar can allow it again
    /// meanwhile, and a script be given a new grant. Of an avatar that just came, only the land counts until its permissions
    /// are read: it can have allowed the Experience elsewhere, and a temporary attachment that comes off is gone.
    /// </summary>
    private bool AllowedHere(UUID avatar_id, UUID experience, HashSet<UUID> allowedHere, UUID blockedExperience)
    {
        if (!allowedHere.Contains(experience))
            return false;
        lock (m_permissionsLock)
        {
            if (experience != blockedExperience && m_unread.Contains(avatar_id))
                return true;
        }
        return GetExperiencePermission(avatar_id, experience) == ExperiencePermission.Allowed;
    }

    /// <summary>
    /// The Experiences that the estate or the parcel the avatar is on allows. Null while its parcel is not known: it is
    /// crossing a border, or the region's parcels are being loaded.
    /// </summary>
    private static HashSet<UUID> ExperiencesAllowedAround(ScenePresence avatar)
    {
        var scene = avatar.Scene;
        var parcel = scene.LandChannel.GetLandObject(avatar.AbsolutePosition)?.LandData;
        if (parcel == null)
            return null;

        return ExperiencesAllowedAt(scene, parcel);
    }

    private Scene[] RegisteredScenes()
    {
        lock (m_sceneLock)
            return m_scenes.Values.ToArray();
    }

    /// <summary>The avatar blocked or forgot these Experiences: every grant it gave to their scripts ends, in all regions of the simulator.</summary>
    private void EndExperienceGrants(UUID avatar_id, Func<UUID, bool> experiences)
    {
        foreach (Scene region in RegisteredScenes())
            EndExperienceGrants(region, avatar_id, true, item => item.PermsMask != 0 && experiences(item.ExperienceID));
    }

    private static void EndExperienceGrants(Scene scene, UUID avatar_id, bool via_agent, Func<TaskInventoryItem, bool> ends)
        => EndExperienceGrants(scene, via_agent, (_, item) => item.PermsGranter == avatar_id && ends(item));

    private static void EndExperienceGrants(Scene scene, bool via_agent, Func<SceneObjectPart, TaskInventoryItem, bool> ends)
    {
        var engines = scene.RequestModuleInterfaces<IScriptModule>();

        scene.ForEachSOG(sog =>
        {
            sog.ForEachPart(part =>
            {
                foreach (TaskInventoryItem item in part.Inventory.GetInventoryItems())
                {
                    int revokedMask;
                    UUID granter;
                    // The engines write a script's grant under this lock: another avatar's new one is not taken for this one
                    lock (item)
                    {
                        granter = item.PermsGranter;
                        if (granter.IsZero() || !ends(part, item))
                            continue;
                        revokedMask = item.PermsMask;
                        item.PermsGranter = UUID.Zero;
                        item.PermsMask = 0;
                    }
                    // Without the grant the script cannot let go of the controls any more, and would keep the avatar's movement keys
                    if ((revokedMask & 4 /*ScriptBaseClass.PERMISSION_TAKE_CONTROLS*/) != 0)
                        scene.GetScenePresence(granter)?.UnRegisterControlEventsToScript(part.LocalId, item.ItemID);
                    TellGrantEnded(scene, engines, part, item, granter, revokedMask, via_agent);
                }
            });
        });
    }

    /// <summary>
    /// The Experiences that the estate or the parcel allows, less those either blocks. On a parcel, entries of the access
    /// list with an Experience's flag count as well: older viewers and regions stored them there.
    /// </summary>
    private static HashSet<UUID> ExperiencesAllowedAt(Scene scene, LandData land)
    {
        EstateSettings estate = scene.RegionInfo.EstateSettings;
        IEnumerable<UUID> allowed = estate.AllowedExperiences.Union(estate.KeyExperiences);
        IEnumerable<UUID> blocked = estate.BlockedExperiences;
        if (land != null)
        {
            allowed = allowed.Union(land.ExperiencesWith(LandData.ExperienceAllowedFlag));
            blocked = blocked.Union(land.ExperiencesWith(LandData.ExperienceBlockedFlag));
        }

        // A block wins over every allow, as when a script asks for the permission
        return allowed.Except(blocked).ToHashSet();
    }

    public bool IsExperienceAllowedAt(Scene scene, UUID avatar_id, UUID experience_id, Vector3 position)
    {
        if (scene == null || experience_id.IsZero())
            return false;
        LandData land = scene.LandChannel?.GetLandObject(position)?.LandData;
        return ExperiencesAllowedAt(scene, land).Contains(experience_id)
            && GetExperiencePermission(avatar_id, experience_id) == ExperiencePermission.Allowed;
    }

    private static void TellGrantEnded(Scene scene, IScriptModule[] engines, SceneObjectPart part, TaskInventoryItem item, UUID agent, int revokedMask, bool via_agent)
    {
        // I've decided to just hard code the ints rather than include Shared.Api.Runtime in LindenCaps
        int reason = via_agent ? 4 /*ScriptBaseClass.XP_ERROR_NOT_PERMITTED*/ : 17 /*ScriptBaseClass.XP_ERROR_NOT_PERMITTED_LAND*/;

        foreach (var e in engines)
        {
            e.PostScriptEvent(item.ItemID, "experience_permissions_denied", new Object[] {
                agent.ToString(),
                reason
            });
        }

        scene.EventManager.TriggerExperiencePermissionsRevoked(part.UUID, item.ItemID, agent, item.ExperienceID, revokedMask, reason);
    }

    public bool IsExperienceEnabled(UUID experience_id)
    {
        ExperienceInfo info = GetExperienceInfo(experience_id, false);
        if(info != null)
        {
            return (info.properties & (int)(ExperienceFlags.Disabled | ExperienceFlags.Suspended)) == 0;
        }
        return false;
    }

    public string GetKeyValue(UUID experience, string key)
    {
        return m_ExperienceService.GetKeyValue(experience, key);
    }

    public string CreateKeyValue(UUID experience, string key, string value)
    {
        return m_ExperienceService.CreateKeyValue(experience, key, value);
    }

    public string UpdateKeyValue(UUID experience, string key, string val, bool check, string original)
    {
        return m_ExperienceService.UpdateKeyValue(experience, key, val, check, original);
    }

    public string DeleteKey(UUID experience, string key)
    {
        return m_ExperienceService.DeleteKey(experience, key);
    }

    public int GetKeyCount(UUID experience)
    {
        return m_ExperienceService.GetKeyCount(experience);
    }

    public string[] GetKeys(UUID experience, int start, int count)
    {
        return m_ExperienceService.GetKeys(experience, start, count);
    }

    public int GetSize(UUID experience)
    {
        return m_ExperienceService.GetSize(experience);
    }

    #endregion
}

#region Cap HTTP Handlers

public class FindExperienceByNameGetHandler : BaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;

    public FindExperienceByNameGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule)
    {
    }

    public FindExperienceByNameGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        //m_log.LogInformation("[EXPERIENCE] FindExperienceByName path = {0}", path);

        NameValueCollection query = HttpUtility.ParseQueryString(httpRequest.Url.Query);

        string query_str = query.Get("query") ?? string.Empty;

        // Pagination. The picker's `page` param is 1-BASED: it sends page=1 for
        // the first search and onPage() clamps to >=1 (llpanelexperiencepicker.cpp:443-446).
        // Treating it as 0-based dropped every result. Clamp <1 to page one; page_size defaults 30.
        int page = 0, page_size = 30;
        int.TryParse(query.Get("page"), out page);
        if (!int.TryParse(query.Get("page_size"), out page_size) || page_size <= 0) page_size = 30;
        if (page < 1) page = 1;

        // Tranquillity's data-layer FindExperiences has no SQL LIMIT (returns every match), so we
        // page over the full set in-handler — no row is unreachable, and the storage layer is
        // unchanged. Start of this page, one window wide.
        ExperienceInfo[] results = m_ExperienceModule.FindExperiencesByName(query_str)
            ?? new ExperienceInfo[0];
        int start = (page - 1) * page_size;
        int end = start + page_size;
        if (end > results.Length) end = results.Length;
        bool hasNext = results.Length > page * page_size;

        string new_str = "<?xml version=\"1.0\" ?><llsd><map><key>experience_keys</key><array>";

        for (int i = start; i < end; i++)
        {
            ExperienceInfo info = results[i];
            string extended_meta = string.Format("<llsd><map><key>logo</key><uuid>{0}</uuid><key>marketplace</key>{1}</map></llsd>", info.logo, info.marketplace != string.Empty ? string.Format("<string>{0}</string>", info.marketplace) : "<string />");

            new_str += string.Format("<map>" +
                "<key>public_id</key><uuid>{0}</uuid>" +
                "<key>description</key><string>{1}</string>" +
                "<key>name</key><string>{2}</string>" +
                "<key>quota</key><integer>128</integer>" +
                "<key>slurl</key><string>{6}</string>" +
                "<key>maturity</key><integer>{7}</integer>" +
                "<key>expiration</key><integer>600</integer>" +
                "<key>extended_metadata</key><string>{5}</string>" +
                "<key>group_id</key><uuid>{3}</uuid>" +
                "<key>properties</key><integer>{8}</integer>" +
                "<key>agent_id</key><uuid>{4}</uuid>" +
                "</map>", info.public_id, info.description, info.name, info.group_id, info.owner_id, HttpUtility.HtmlEncode(extended_meta), info.slurl, info.maturity, info.properties);
        }

        new_str += "</array>";

        // The picker enables its page buttons purely on the PRESENCE of these keys
        // (llpanelexperiencepicker.cpp:248-249) and re-requests via ?page=N±1; the values are
        // never dereferenced, but we emit real re-query URLs so they are correct if one ever is.
        string basePath = httpRequest.Url.AbsolutePath;
        if (hasNext)
            new_str += string.Format("<key>next_page_url</key><string>{0}</string>",
                HttpUtility.HtmlEncode(PageUrl(basePath, query_str, page + 1, page_size)));
        if (page > 1)
            new_str += string.Format("<key>previous_page_url</key><string>{0}</string>",
                HttpUtility.HtmlEncode(PageUrl(basePath, query_str, page - 1, page_size)));

        new_str += "</map></llsd>";

        return Encoding.UTF8.GetBytes(new_str);
    }

    private static string PageUrl(string basePath, string query, int page, int pageSize)
    {
        return (basePath ?? string.Empty) + "?page=" + page + "&page_size=" + pageSize +
               "&query=" + Uri.EscapeDataString(query ?? string.Empty);
    }
}

// ExperienceQuery cap, a documented no-op.
// SL calls this (llenvironment.cpp testExperiencesOnParcelCoro) to learn which of a set of
// experiences may still inject a per-agent ENVIRONMENT on the agent's current parcel; a
// `false` answer makes the viewer clearInjections(). Tranquillity's per-agent EEP
// (llSetAgentEnvironment / llReplaceAgentEnvironment) is STUBBED (log-only — see
// Phlox.ScriptEngine/LSLSystemAPI.cs), so no injection ever exists to police. We answer every
// queried experience as permitted (true) so the viewer clears nothing. GET
// ?experiences=<uuid>,<uuid>,... -> { experiences: { <uuid>: true, ... } }.
public class ExperienceQueryGetHandler : BaseStreamHandler
{
    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;

    public ExperienceQueryGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule)
    {
    }

    public ExperienceQueryGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        NameValueCollection query = HttpUtility.ParseQueryString(httpRequest.Url.Query);
        string csv = query.Get("experiences");

        string response_str = "<?xml version=\"1.0\" ?><llsd><map><key>experiences</key><map>";
        if (!string.IsNullOrEmpty(csv))
        {
            foreach (string part in csv.Split(','))
            {
                UUID id;
                if (UUID.TryParse(part.Trim(), out id))
                    response_str += string.Format("<key>{0}</key><boolean>true</boolean>", id);
            }
        }
        response_str += "</map></map></llsd>";

        return Encoding.UTF8.GetBytes(response_str);
    }
}

public class GroupExperiencesGetHandler : BaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;

    public GroupExperiencesGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule)
    {
    }

    public GroupExperiencesGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        string response_str = "<llsd><map><key>experience_ids</key><array>";

        if (httpRequest.Query.ContainsKey(""))
        {
            UUID group_id = UUID.Parse(httpRequest.Query[""].ToString());

            UUID[] experiences = m_ExperienceModule.GetGroupExperiences(group_id);

            foreach(UUID id in experiences)
            {
                response_str += string.Format("<uuid>{0}</uuid>", id);
            }
        }

        response_str += "</array></map></llsd>";

        return Encoding.UTF8.GetBytes(response_str);
    }
}

public class GetMetadataPostHandler : ReadBaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;
    private Scene m_Scene = null;

    public GetMetadataPostHandler(UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : this(string.Format("/caps/{0}", UUID.Random()),agent_id, experienceModule, scene)
    {

    }

    public GetMetadataPostHandler(string path, UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : base("POST", path)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
        m_Scene = scene;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        byte[] data = ReadFully(request);

        //m_log.LogInformation("[EXPERIENCE] GetMetadata == {0}", Encoding.UTF8.GetString(data));

        OSDMap map = (OSDMap)OSDParser.DeserializeLLSDXml(data);

        UUID object_id = UUID.Zero;
        UUID item_id = UUID.Zero;

        OSD object_id_osd = null;
        if (map.TryGetValue("object-id", out object_id_osd))
        {
            object_id = object_id_osd.AsUUID();
        }

        OSD item_id_osd = null;
        if(map.TryGetValue("item-id", out item_id_osd))
        {
            item_id = item_id_osd.AsUUID();
        }


        if (m_Scene == null)
            return Encoding.UTF8.GetBytes("<llsd><undef/></llsd>");

        SceneObjectPart scene_object = m_Scene.GetSceneObjectPart(object_id);

        if(scene_object != null)
        {
            TaskInventoryItem inv_item = scene_object.Inventory.GetInventoryItem(item_id);

            if(inv_item != null)
            {
                string response_str = "<llsd><map>";

                // todo: iterate over fields and add the requested ones
                if (inv_item.ExperienceID != UUID.Zero)
                {
                    response_str += string.Format("<key>experience</key><uuid>{0}</uuid>", inv_item.ExperienceID);
                }
                response_str += "</map></llsd>";

                return Encoding.UTF8.GetBytes(response_str);
            }
        }

        return Encoding.UTF8.GetBytes("<llsd><undef/></llsd>");
    }
}

public class UpdateExperiencePostHandler : ReadBaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;
    private Scene m_Scene = null;

    public UpdateExperiencePostHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, null)
    {
    }

    public UpdateExperiencePostHandler(UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, scene)
    {
    }

    public UpdateExperiencePostHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : this(path, agent_id, experienceModule, null)
    {
    }

    public UpdateExperiencePostHandler(string path, UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : base("POST", path)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
        m_Scene = scene;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        byte[] read = ReadFully(request);

        OSDMap experience = (OSDMap)OSDParser.Deserialize(read);

        UUID public_id = experience["public_id"].AsUUID();
        UUID group_id = experience["group_id"].AsUUID();
        string name = experience["name"].AsString();
        string desc = experience["description"].AsString();
        string slurl = experience["slurl"].AsString();
        string metadata = experience["extended_metadata"].AsString();
        int maturity = experience["maturity"].AsInteger();
        int properties = experience["properties"].AsInteger();

        // 42 = adult, 21 = mature, 13 = general
        if (maturity != 42 && maturity != 13)
            maturity = 21;

        string decoded_meta = HttpUtility.HtmlDecode(metadata);

        OSDMap extended = (OSDMap)OSDParser.Deserialize(decoded_meta);

        UUID logo = extended["logo"].AsUUID();
        string marketplace = extended["marketplace"].AsString();

        ExperienceInfo currentInfo = m_ExperienceModule is ISceneExperienceModule scopedRead && m_Scene != null
            ? scopedRead.GetExperienceInfo(m_Scene, public_id)
            : m_ExperienceModule.GetExperienceInfo(public_id);

        // GATE: only an experience admin (owner OR group ExperienceAdmin) may edit. When NOT
        // an admin, the update block is skipped and the UNCHANGED experience is echoed back below
        // as the rejection; the viewer parses it and shows no edit.
        bool is_admin = m_ExperienceModule is ISceneExperienceModule scoped && m_Scene != null
            ? scoped.IsExperienceAdmin(m_Scene, m_AgentID, public_id)
            : m_ExperienceModule.IsExperienceAdmin(m_AgentID, public_id);

        if(is_admin)
        {
            currentInfo.name = name;
            currentInfo.description = desc;

            // GROUP FIELD IS OWNER-ONLY. SL's explicit rule: any experience administrator may
            // edit every field EXCEPT the group; only the experience OWNER may change the group.
            // Previously ANY admin could reassign it.
            if (group_id != currentInfo.group_id)
            {
                if (currentInfo.owner_id == m_AgentID)
                    currentInfo.group_id = group_id;
                // else: admin-but-not-owner -> keep the existing group (change ignored).
            }

            if (slurl != "last")
                currentInfo.slurl = slurl;

            currentInfo.marketplace = marketplace;
            currentInfo.logo = logo;
            currentInfo.maturity = maturity;

            if((properties & (int)ExperienceFlags.Disabled) != 0)
            {
                currentInfo.properties |= (int)ExperienceFlags.Disabled;
            }
            else
            {
                currentInfo.properties &= ~(int)ExperienceFlags.Disabled;
            }

            var updated_info = m_ExperienceModule is ISceneExperienceModule scopedWrite && m_Scene != null
                ? scopedWrite.UpdateExperienceInfo(m_Scene, currentInfo)
                : m_ExperienceModule.UpdateExperienceInfo(currentInfo);
            if(updated_info != null)
            {
                currentInfo = updated_info;
            }
        }

        string extended_meta = string.Format("<llsd><map><key>logo</key><uuid>{0}</uuid><key>marketplace</key>{1}</map></llsd>", currentInfo.logo, currentInfo.marketplace != string.Empty ? string.Format("<string>{0}</string>", currentInfo.marketplace) : "<string />");

        string response_str = string.Format("<llsd><map><key>experience_keys</key><array><map>" +
            "<key>public_id</key><uuid>{0}</uuid>" +
            "<key>description</key><string>{1}</string>" +
            "<key>name</key><string>{2}</string>" +
            "<key>quota</key><integer>128</integer>" + // was info.quota (default 16); SL's quota is 128
            "<key>slurl</key><string>{6}</string>" +
            "<key>maturity</key><integer>{7}</integer>" +
            "<key>expiration</key><integer>600</integer>" +
            "<key>extended_metadata</key><string>{5}</string>" +
            "<key>group_id</key><uuid>{3}</uuid>" +
            "<key>properties</key><integer>{8}</integer>" +
            "<key>agent_id</key><uuid>{4}</uuid>" +
            "</map></array></map></llsd>",
            currentInfo.public_id, currentInfo.description,
            currentInfo.name, currentInfo.group_id, currentInfo.owner_id,
            HttpUtility.HtmlEncode(extended_meta), currentInfo.slurl, currentInfo.maturity, currentInfo.properties);

        return Encoding.UTF8.GetBytes(response_str);
    }
}

public class IsExperienceContributorGetHandler : BaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;
    private Scene m_Scene = null;

    public IsExperienceContributorGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, null)
    {
    }

    public IsExperienceContributorGetHandler(UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, scene)
    {
    }

    public IsExperienceContributorGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : this(path, agent_id, experienceModule, null)
    {
    }

    public IsExperienceContributorGetHandler(string path, UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
        m_Scene = scene;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        bool is_contributor = false;

        if (httpRequest.Query.ContainsKey("experience_id"))
        {
            UUID experience_id;
            if(UUID.TryParse(httpRequest.Query["experience_id"].ToString(), out experience_id))
            {
                is_contributor = m_ExperienceModule is ISceneExperienceModule scoped && m_Scene != null
                    ? scoped.IsExperienceContributor(m_Scene, m_AgentID, experience_id)
                    : m_ExperienceModule.IsExperienceContributor(m_AgentID, experience_id);
            }
        }

        string response_str = "<?xml version=\"1.0\" ?><llsd><map><key>status</key><boolean>" + (is_contributor ? "true" : "false") + "</boolean></map></llsd>";

        return Encoding.UTF8.GetBytes(response_str);
    }
}

public class IsExperienceAdminGetHandler : BaseStreamHandler
{
    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;
    private Scene m_Scene = null;

    public IsExperienceAdminGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, null)
    {
    }

    public IsExperienceAdminGetHandler(UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, scene)
    {
    }

    public IsExperienceAdminGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : this(path, agent_id, experienceModule, null)
    {
    }

    public IsExperienceAdminGetHandler(string path, UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
        m_Scene = scene;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        bool is_admin = false;

        if (httpRequest.Query.ContainsKey("experience_id"))
        {
            UUID experience_id;
            if (UUID.TryParse(httpRequest.Query["experience_id"].ToString(), out experience_id))
            {
                is_admin = m_ExperienceModule is ISceneExperienceModule scoped && m_Scene != null
                    ? scoped.IsExperienceAdmin(m_Scene, m_AgentID, experience_id)
                    : m_ExperienceModule.IsExperienceAdmin(m_AgentID, experience_id);
            }
        }

        string response_str = "<?xml version=\"1.0\" ?><llsd><map><key>status</key><boolean>" + (is_admin ? "true" : "false") + "</boolean></map></llsd>";

        return Encoding.UTF8.GetBytes(response_str);
    }
}

public class RegionExperiencesGetHandler : BaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;
    private UUID? m_RegionId;

    public RegionExperiencesGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, null)
    {
    }

    public RegionExperiencesGetHandler(UUID agent_id, IExperienceModule experienceModule, UUID? regionId)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, regionId)
    {
    }

    public RegionExperiencesGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : this(path, agent_id, experienceModule, null)
    {
    }

    public RegionExperiencesGetHandler(string path, UUID agent_id, IExperienceModule experienceModule, UUID? regionId)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
        m_RegionId = regionId;
    }

    private UUID[] GetAllowed()
    {
        if (m_RegionId.HasValue && m_ExperienceModule is IRegionExperienceModule regional)
            return regional.GetEstateAllowedExperiences(m_RegionId.Value) ?? Array.Empty<UUID>();
        return m_ExperienceModule?.GetEstateAllowedExperiences() ?? Array.Empty<UUID>();
    }

    private UUID[] GetKey()
    {
        if (m_RegionId.HasValue && m_ExperienceModule is IRegionExperienceModule regional)
            return regional.GetEstateKeyExperiences(m_RegionId.Value) ?? Array.Empty<UUID>();
        return m_ExperienceModule?.GetEstateKeyExperiences() ?? Array.Empty<UUID>();
    }

    private UUID[] GetBlocked()
    {
        if (m_RegionId.HasValue && m_ExperienceModule is IRegionExperienceModule regional)
            return regional.GetEstateBlockedExperiences(m_RegionId.Value) ?? Array.Empty<UUID>();
        return m_ExperienceModule?.GetEstateBlockedExperiences() ?? Array.Empty<UUID>();
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        //m_log.LogInformation("[EXPERIENCE] RegionExperiences request on {0}", path);

        UUID[] allowed, key, blocked;
        if (m_RegionId.HasValue && m_ExperienceModule is IRegionExperienceModule regional)
        {
            var lists = regional.GetEstateExperiences(m_RegionId.Value);
            allowed = lists.Allowed ?? Array.Empty<UUID>();
            key = lists.Trusted ?? Array.Empty<UUID>();
            blocked = lists.Blocked ?? Array.Empty<UUID>();
        }
        else
        {
            allowed = GetAllowed();
            key = GetKey();
            blocked = GetBlocked();
        }

        string response_str = "<llsd><map><key>allowed</key>";
        if (allowed.Length > 0)
        {
            response_str += "<array>";
            foreach (UUID id in allowed)
            {
                response_str += string.Format("<uuid>{0}</uuid>", id);
            }
            response_str += "</array>";
        }
        else response_str += "<undef />";

        // The `blocked` list surfaces the estate's BlockedExperiences as a real array.
        // It was hardcoded <undef/>, so the
        // Region/Estate > Experiences Blocked editor always rendered empty even when experiences
        // were region-blocked. `default`/`disabled` stay omitted-shaped (Tranquillity models
        // neither; the panel reads them conditionally, so undef/empty is the correct "not set" wire).
        // Error shape: this GET only reads estate lists and always emits a well-formed LLSD map, so
        // it is already viewer-safe (never a parse-breaking response) — no error-case change needed.
        response_str += "<key>blocked</key>";
        if (blocked.Length > 0)
        {
            response_str += "<array>";
            foreach (UUID id in blocked)
            {
                response_str += string.Format("<uuid>{0}</uuid>", id);
            }
            response_str += "</array>";
        }
        else response_str += "<undef />";

        response_str += "<key>default</key><uuid /><key>disabled</key><undef /><key>trusted</key>";

        if (key.Length > 0)
        {
            response_str += "<array>";
            foreach (UUID id in key)
            {
                response_str += string.Format("<uuid>{0}</uuid>", id);
            }
            response_str += "</array>";
        }
        else response_str += "<undef />";

        response_str += "</map></llsd>";

        return Encoding.UTF8.GetBytes(response_str);
    }
}

public class GetExperienceInfoGetHandler : BaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;
    public GetExperienceInfoGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule)
    {
    }

    public GetExperienceInfoGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        //m_log.LogInformation("[EXPERIENCE] GetExperienceInfo request on {0}", path);

        NameValueCollection query = HttpUtility.ParseQueryString(httpRequest.Url.Query);
        string[] ids = query.GetValues("public_id");
        //m_log.LogInformation("[EXPERIENCE] GetExperienceInfo public_ids = {0}", string.Join(", ", ids));

        string response_str = "<?xml version=\"1.0\" ?><llsd><map><key>experience_keys</key><array>";

        foreach (string id in ids)
        {
            UUID experience_id = UUID.Parse(id);

            ExperienceInfo info = m_ExperienceModule.GetExperienceInfo(experience_id);

            if (info != null)
            {
                // This was hardcoding an EMPTY marketplace (dropping info.marketplace), so the
                // profile floater's Marketplace panel never showed a store link. Emit the real
                // value like FindExperienceByName/UpdateExperience do, logo and marketplace both.
                // quota stays the hardcoded 128 below, consistent with the Find/Update handlers,
                // which also emit 128.
                string extended_meta = string.Format("<llsd><map><key>logo</key><uuid>{0}</uuid><key>marketplace</key>{1}</map></llsd>", info.logo, info.marketplace != string.Empty ? string.Format("<string>{0}</string>", info.marketplace) : "<string />");

                response_str += string.Format("<map>" +
                    "<key>public_id</key><uuid>{0}</uuid>" +
                    "<key>description</key><string>{1}</string>" +
                    "<key>name</key><string>{2}</string>" +
                    "<key>quota</key><integer>128</integer>" +
                    "<key>slurl</key><string>{6}</string>" +
                    "<key>maturity</key><integer>{7}</integer>" +
                    "<key>expiration</key><integer>600</integer>" +
                    "<key>extended_metadata</key><string>{5}</string>" +
                    "<key>group_id</key><uuid>{3}</uuid>" +
                    "<key>properties</key><integer>{8}</integer>" +
                    "<key>agent_id</key><uuid>{4}</uuid>" +
                    "</map>", info.public_id, info.description, info.name, info.group_id, info.owner_id, HttpUtility.HtmlEncode(extended_meta), info.slurl, info.maturity, info.properties);
            }
        }

        response_str += "</array></map></llsd>";

        return Encoding.UTF8.GetBytes(response_str);
    }
}

public class GetCreatorExperiencesGetHandler : BaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;
    private Scene m_Scene = null;

    public GetCreatorExperiencesGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, null)
    {
    }

    public GetCreatorExperiencesGetHandler(UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, scene)
    {
    }

    public GetCreatorExperiencesGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : this(path, agent_id, experienceModule, null)
    {
    }

    public GetCreatorExperiencesGetHandler(string path, UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
        m_Scene = scene;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        //m_log.LogInformation("[EXPERIENCE] GetCreatorExperiences request on {0}", path);

        string response_str = "<llsd><map><key>experience_ids</key>";

        UUID[] agent_experiences = m_ExperienceModule is ISceneExperienceModule scoped && m_Scene != null
            ? scoped.GetConributorExperiences(m_Scene, m_AgentID)
            : m_ExperienceModule.GetConributorExperiences(m_AgentID);

        if (agent_experiences.Length > 0)
        {
            response_str += "<array>";

            foreach (UUID id in agent_experiences)
                response_str += string.Format("<uuid>{0}</uuid>", id);

            response_str += "</array>";
        }
        else
        {
            response_str += "<undef />";
        }

        response_str += "</map></llsd>";

        return Encoding.UTF8.GetBytes(response_str);
    }
}

public class GetAdminExperiencesGetHandler : BaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;
    private Scene m_Scene = null;

    public GetAdminExperiencesGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, null)
    {
    }

    public GetAdminExperiencesGetHandler(UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule, scene)
    {
    }

    public GetAdminExperiencesGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : this(path, agent_id, experienceModule, null)
    {
    }

    public GetAdminExperiencesGetHandler(string path, UUID agent_id, IExperienceModule experienceModule, Scene scene)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
        m_Scene = scene;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        //m_log.LogInformation("[EXPERIENCE] GetAdminExperiences request on {0}", path);

        string response_str = "<llsd><map><key>experience_ids</key>";

        UUID[] agent_experiences = m_ExperienceModule is ISceneExperienceModule scoped && m_Scene != null
            ? scoped.GetAdminExperiences(m_Scene, m_AgentID)
            : m_ExperienceModule.GetAdminExperiences(m_AgentID);

        if (agent_experiences.Length > 0)
        {
            response_str += "<array>";

            foreach (UUID id in agent_experiences)
                response_str += string.Format("<uuid>{0}</uuid>", id);

            response_str += "</array>";
        }
        else
        {
            response_str += "<undef />";
        }

        response_str += "</map></llsd>";

        return Encoding.UTF8.GetBytes(response_str);
    }
}

// B1 — the former AgentExperiencesGetHandler (GET-only) was superseded by the module's
// HandleAgentExperiences GET/POST delegate (RegisterCaps), which adds the Acquire (POST) path.

public class GetExperiencesGetHandler : BaseStreamHandler
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private UUID m_AgentID = UUID.Zero;
    private IExperienceModule m_ExperienceModule = null;

    public GetExperiencesGetHandler(UUID agent_id, IExperienceModule experienceModule)
        : this(string.Format("/caps/{0}", UUID.Random()), agent_id, experienceModule)
    {
    }

    public GetExperiencesGetHandler(string path, UUID agent_id, IExperienceModule experienceModule)
        : base("GET", path, null, null)
    {
        m_AgentID = agent_id;
        m_ExperienceModule = experienceModule;
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        //m_log.LogInformation("[EXPERIENCE] GetExperiences request on {0}", path);

        string response_str = "<llsd><map><key>blocked</key>";

        UUID[] allowed = m_ExperienceModule.GetAllowedExperiences(m_AgentID);
        UUID[] blocked = m_ExperienceModule.GetBlockedExperiences(m_AgentID);

        if(blocked.Length > 0)
        {
            response_str += "<array>";

            foreach (UUID id in blocked)
                response_str += string.Format("<uuid>{0}</uuid>", id);

            response_str += "</array>";
        }
        else
        {
            response_str += "<undef />";
        }

        response_str += "<key>experiences</key>";

        if (allowed.Length > 0)
        {
            response_str += "<array>";

            foreach (UUID id in allowed)
                response_str += string.Format("<uuid>{0}</uuid>", id);

            response_str += "</array>";
        }
        else
        {
            response_str += "<undef />";
        }

        response_str += "</map></llsd>";

        return Encoding.UTF8.GetBytes(response_str);
    }
}

#endregion

public class ReadBaseStreamHandler : BaseStreamHandler
{
    public ReadBaseStreamHandler(string method, string url) : base(method, url, null, null)
    {
    }

    protected static byte[] ReadFully(Stream stream)
    {
        byte[] buffer = new byte[1024];
        using (MemoryStream ms = new MemoryStream(1024 * 256))
        {
            while (true)
            {
                int read = stream.Read(buffer, 0, buffer.Length);

                if (read <= 0)
                {
                    return ms.ToArray();
                }

                ms.Write(buffer, 0, read);
            }
        }
    }
}

