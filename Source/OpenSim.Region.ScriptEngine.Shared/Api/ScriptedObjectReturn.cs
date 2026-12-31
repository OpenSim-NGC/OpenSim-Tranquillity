/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Ported from LSL_Api.cs
 * Massively adapted by InWorldz, LLC in March 2011
 */

/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 *
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 *
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

// Adapted from the Phlox integration by Legion Builds.
using Microsoft.Extensions.Logging;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using static OpenSim.Region.ScriptEngine.Shared.ScriptBase.ScriptBaseClass;

namespace OpenSim.Region.ScriptEngine.Shared.Api;

/// <summary>Performs scripted parcel returns through the scene's inventory return path.
/// Both engines charge the same region-wide hourly allowance.</summary>
public sealed class ScriptedObjectReturn(Scene scene, SceneObjectPart host, UUID scriptId, Action<string> reportError, ILogger log)
{
    // A script controls its call frequency. Log one successful return per function per minute.
    private static readonly RateLimitedLog s_returnByOwnerLog = new();
    private static readonly RateLimitedLog s_returnByIdLog = new();

    /// <summary>
    /// Who granted PERMISSION_RETURN_OBJECTS. SL: "If the script is owned by an agent, PERMISSION_RETURN_OBJECTS may be
    /// granted by the owner. If the script is owned by a group, this permission may be granted by an agent belonging
    /// to the group's 'Owners' role." Any other granter, or none, is ERR_RUNTIME_PERMISSIONS. (Halcyon's
    /// canUseReturnPermission answers ERR_PARCEL_PERMISSIONS for a group granter outside the Owners role; the rule is
    /// about who may grant, so SL's runtime-permission code is used.)
    /// </summary>
    private int CheckReturnPermission(TaskInventoryItem item)
    {
        if ((item.PermsMask & PERMISSION_RETURN_OBJECTS) == 0 || item.PermsGranter.IsZero())
            return ERR_RUNTIME_PERMISSIONS;
        // The script's owner is its object's owner (a group for a deeded object), as the other permission checks
        // here read it.
        UUID scriptOwner = host.OwnerID;
        bool groupOwned = !host.GroupID.IsZero() && scriptOwner == host.GroupID;
        if (!groupOwned)
            return item.PermsGranter == scriptOwner ? 0 : ERR_RUNTIME_PERMISSIONS;
        return IsInGroupOwnersRole(item.PermsGranter, host.GroupID) ? 0 : ERR_RUNTIME_PERMISSIONS;
    }

    /// <summary>The agent holds the group's Owners role (GroupRecord.OwnerRoleID). No groups module: false.</summary>
    private bool IsInGroupOwnersRole(UUID agent, UUID group)
    {
        IGroupsModule groups = scene.RequestModuleInterface<IGroupsModule>();
        GroupRecord rec = groups?.GetGroupRecord(group);
        if (rec == null || rec.OwnerRoleID.IsZero()) return false;
        // GroupRoleDataRequest(agent, group) lists the group's roles, not the agent's; the role-member pairs say who
        // holds which. The granter's own client is the requester when it is here.
        IClientAPI client = scene.GetScenePresence(agent)?.ControllingClient;
        List<GroupRoleMembersData> members = groups.GroupRoleMembersRequest(client, group);
        return members != null && members.Any(m => m.MemberID == agent && m.RoleID == rec.OwnerRoleID);
    }

    /// <summary>
    /// The script owner may return objects over this parcel: it owns the parcel, or it is the estate owner or an
    /// estate manager (SL lsl_definitions: the script's owner qualifies by owning the parcel, or by being an estate
    /// manager or the region owner; llReturnObjectsByID, https://wiki.secondlife.com/wiki/LlReturnObjectsByID: when
    /// an estate owner or manager owns the script, the function works on objects over any parcel in the region; in
    /// any other case it can return only objects over land the script's owner owns). Halcyon never lets an EO/EM
    /// act on a parcel it does not own; SL is followed.
    /// </summary>
    private bool MayReturnOnParcel(ILandObject parcel)
        => parcel != null && (parcel.LandData.OwnerID == host.OwnerID || IsEstateOwnerOrManager(host.OwnerID));

    private bool IsEstateOwnerOrManager(UUID id)
        => !id.IsZero() && scene.RegionInfo.EstateSettings.IsEstateManagerOrOwner(id);

    /// <summary>
    /// SL: "Parcel owner, estate owner and estate managers can not have their objects returned by this method."
    /// </summary>
    private bool IsExemptFromReturn(SceneObjectGroup grp, ILandObject parcel)
        => grp.OwnerID == parcel.LandData.OwnerID || IsEstateOwnerOrManager(grp.OwnerID);

    /// <summary>
    /// SL: "Throttled at max parcel land impact capacity region-wide per hour." Per region, over a rolling hour, the
    /// prims returned may not go over the region's object capacity (MaxPrims, the most any parcel can hold).
    /// </summary>
    private sealed class ReturnThrottle
    {
        public readonly Queue<(DateTime At, int Prims)> Returned = new();
        public int Total;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, ReturnThrottle> s_returnThrottles = new();
    private static readonly TimeSpan ReturnThrottleWindow = TimeSpan.FromHours(1);

    /// <summary>
    /// Return <paramref name="groups"/> to their owners, as the core's parcel autoreturn does. Stops at the first
    /// object the hourly throttle has no room for. The count of objects handed to the return, or ERR_THROTTLED when
    /// the throttle stopped it before any, or ERR_GENERIC when the region has no inventory access module (the core's
    /// deleter would remove the objects and never copy them, so nothing is touched).
    /// </summary>
    private int ReturnGroupsToOwners(List<SceneObjectGroup> groups, string reason)
    {
        if (groups.Count == 0) return 0;
        if (scene.RequestModuleInterface<IInventoryAccessModule>() == null)
        {
            log.LogWarning("[SCRIPT OBJECT RETURN]: object return refused: the region has no inventory access module");
            return ERR_GENERIC;
        }

        var ids = new List<uint>();
        bool throttled = false;
        ReturnThrottle throttle = s_returnThrottles.GetValue(scene, _ => new ReturnThrottle());
        lock (throttle)
        {
            DateTime now = DateTime.UtcNow;
            while (throttle.Returned.Count > 0 && now - throttle.Returned.Peek().At >= ReturnThrottleWindow)
                throttle.Total -= throttle.Returned.Dequeue().Prims;
            int capacity = scene.RegionInfo.ObjectCapacity;
            foreach (SceneObjectGroup grp in groups)
            {
                if (grp.PrimCount > capacity - throttle.Total) { throttled = true; break; }
                throttle.Total += grp.PrimCount;
                throttle.Returned.Enqueue((now, grp.PrimCount));
                // Group-owned objects go back to the last owner (InventoryAccessModule.CreateItemForObject).
                scene.AddReturn(grp.OwnerID == grp.GroupID ? grp.LastOwnerID : grp.OwnerID, grp.Name, grp.AbsolutePosition, reason);
                ids.Add(grp.RootPart.LocalId);
            }
        }
        // One object per call, as Halcyon's by-ID return does (LandObject.cs:1425-1431): with the region's
        // CoalesceMultipleObjectsToInventory on, one call would fold all of an owner's objects into one item.
        foreach (uint id in ids)
            scene.DeRezObjects(null, new List<uint> { id }, UUID.Zero, DeRezAction.Return, UUID.Zero, false);
        if (ids.Count == 0 && throttled) return ERR_THROTTLED;
        return ids.Count;
    }

    /// <summary>
    /// Halcyon llReturnObjectsByOwner's finally (LSLSystemAPI.cs:18415-18431) - its LSLError for
    /// each failure code it reports; the code is returned as before.
    /// </summary>
    private int ReturnObjectsError(int rc)
    {
        switch (rc)
        {
            case ERR_GENERIC: reportError("No parcel found for permissions to return objects"); break;
            case ERR_PARCEL_PERMISSIONS: reportError("No parcel/region permission to return objects"); break;
            case ERR_RUNTIME_PERMISSIONS: reportError("No permissions to return objects"); break;
            case ERR_MALFORMED_PARAMS: reportError("Bad parameters on scripted call to return objects"); break;
        }
        return rc;
    }

    public int ByOwner(string owner, int scope)
    {
        // Order of the checks as Halcyon (LSLSystemAPI.cs:18348-18436).
        if (!UUID.TryParse(owner, out UUID targetAgentID))
            return ERR_MALFORMED_PARAMS;
        if (targetAgentID.IsZero()) return 0;

        TaskInventoryItem item = host.Inventory.GetInventoryItem(scriptId);
        if (item == null) { reportError("No item found from which to run script"); return ERR_GENERIC; }   // Halcyon :18356-18360

        int rc = CheckReturnPermission(item);
        if (rc != 0) return ReturnObjectsError(rc);

        if (scope != OBJECT_RETURN_PARCEL && scope != OBJECT_RETURN_PARCEL_OWNER && scope != OBJECT_RETURN_REGION)
            return ERR_MALFORMED_PARAMS;

        try
        {
            Vector3 currentPos = host.ParentGroup.AbsolutePosition;
            ILandObject currentParcel = scene.LandChannel.GetLandObject(currentPos.X, currentPos.Y);
            // Halcyon reports this one only for OBJECT_RETURN_REGION (:18388-18391; the parcel scopes fail on
            // its null parcel and return ERR_GENERIC unreported).
            if (currentParcel == null) return scope == OBJECT_RETURN_REGION ? ReturnObjectsError(ERR_GENERIC) : ERR_GENERIC;

            // The parcels in scope, by local id.
            var inScope = new HashSet<int>();
            switch (scope)
            {
                case OBJECT_RETURN_PARCEL:
                    // SL: "all objects on the same parcel as the script"; lsl_definitions: "Requires the script owner
                    // to be an estate manager or the parcel owner."
                    if (!MayReturnOnParcel(currentParcel)) return ReturnObjectsError(ERR_PARCEL_PERMISSIONS);
                    inScope.Add(currentParcel.LandData.LocalID);
                    break;
                case OBJECT_RETURN_PARCEL_OWNER:
                    // SL: "over parcels owned by the owner of the script".
                    foreach (ILandObject p in scene.LandChannel.AllParcels())
                        if (p.LandData.OwnerID == host.OwnerID) inScope.Add(p.LandData.LocalID);
                    if (inScope.Count == 0) return ReturnObjectsError(ERR_PARCEL_PERMISSIONS);
                    break;
                case OBJECT_RETURN_REGION:
                    // lsl_definitions: "Only works if the script is owned by the estate owner or an estate manager."
                    // (Halcyon walks every parcel and stops at the first the owner may not touch.)
                    if (!IsEstateOwnerOrManager(host.OwnerID)) return ReturnObjectsError(ERR_PARCEL_PERMISSIONS);
                    break;
            }

            // SL: "Parcel owner, estate owner and estate managers can not have their objects returned by this method."
            if (IsEstateOwnerOrManager(targetAgentID)) return 0;

            var toReturn = new List<SceneObjectGroup>();
            foreach (EntityBase ent in scene.GetEntities())
            {
                if (ent is not SceneObjectGroup sog || sog.IsDeleted || sog.IsDeletePending || sog.IsAttachment) continue;
                if (sog.OwnerID != targetAgentID) continue;

                Vector3 objPos = sog.AbsolutePosition;
                ILandObject objParcel = scene.LandChannel.GetLandObject(objPos.X, objPos.Y);
                if (objParcel == null) continue;
                if (scope != OBJECT_RETURN_REGION && !inScope.Contains(objParcel.LandData.LocalID)) continue;

                if (IsExemptFromReturn(sog, objParcel)) continue;
                // SL: "Objects which are owned by the group the land is set to will not be returned by this method."
                if (!objParcel.LandData.GroupID.IsZero() && sog.OwnerID == objParcel.LandData.GroupID) continue;

                toReturn.Add(sog);
            }

            rc = ReturnGroupsToOwners(toReturn, "scripted parcel owner return");
            if (rc > 0)
                s_returnByOwnerLog.Log(log, LogLevel.Information, "[SCRIPT OBJECT RETURN]: llReturnObjectsByOwner returned {0} objects owned by {1}, granted by {2} for {3}",
                    rc, targetAgentID, item.PermsGranter, host.OwnerID);
            return rc;
        }
        catch (Exception e)
        {
            log.LogWarning("[SCRIPT OBJECT RETURN]: llReturnObjectsByOwner exception: {0}", e.Message);
            return ERR_GENERIC;
        }
    }

    public int ById(int count, Func<int, string> keyAt)
    {
        // Order of the checks as Halcyon (LSLSystemAPI.cs:18438-18497).
        try
        {
            TaskInventoryItem item = host.Inventory.GetInventoryItem(scriptId);
            if (item == null) { reportError("No item found from which to run script"); return ERR_GENERIC; }   // Halcyon :18445-18449

            int rc = CheckReturnPermission(item);
            if (rc != 0) return ReturnObjectsError(rc);   // Halcyon :18456-18460

            // Every element must be a key before anything moves (Halcyon :18463-18465).
            var ids = new List<UUID>(count);
            for (int i = 0; i < count; i++)
            {
                if (!UUID.TryParse(keyAt(i), out UUID targetId))
                    return ERR_MALFORMED_PARAMS;
                ids.Add(targetId);
            }

            var toReturn = new List<SceneObjectGroup>();
            var visited = new HashSet<UUID>();
            bool parcelRefused = false;
            foreach (UUID targetId in ids)
            {
                if (targetId.IsZero()) continue;
                SceneObjectPart part = scene.GetSceneObjectPart(targetId);
                SceneObjectGroup sog = part?.ParentGroup;
                if (sog == null || sog.IsDeleted || sog.IsDeletePending || sog.IsAttachment) continue;
                if (!visited.Add(sog.UUID)) continue;   // a linkset once, whichever of its keys is given

                Vector3 pos = sog.AbsolutePosition;
                ILandObject parcel = scene.LandChannel.GetLandObject(pos.X, pos.Y);
                if (parcel == null) continue;

                // SL: "... can not have their objects returned by this method, except when the object returns itself."
                if (sog != host.ParentGroup && IsExemptFromReturn(sog, parcel)) continue;
                if (!MayReturnOnParcel(parcel)) { parcelRefused = true; continue; }

                toReturn.Add(sog);
            }

            // Nothing returnable because of whose land the objects are on: SL's ERR_PARCEL_PERMISSIONS ("Permission
            // lacked to perform task on specified parcel."). Halcyon adds that code into its count instead.
            if (toReturn.Count == 0 && parcelRefused) return ERR_PARCEL_PERMISSIONS;

            rc = ReturnGroupsToOwners(toReturn, "scripted parcel owner return by ID");
            if (rc > 0)
                s_returnByIdLog.Log(log, LogLevel.Information, "[SCRIPT OBJECT RETURN]: llReturnObjectsByID returned {0} objects, granted by {1} for {2}",
                    rc, item.PermsGranter, host.OwnerID);
            return rc;
        }
        catch (Exception e)
        {
            log.LogWarning("[SCRIPT OBJECT RETURN]: llReturnObjectsByID exception: {0}", e.Message);
            return ERR_GENERIC;
        }
    }
}
