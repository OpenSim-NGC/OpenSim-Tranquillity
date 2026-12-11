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

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Monitoring;
using OpenSim.Server.Base;
using OpenSim.Services.Interfaces;
using System.Reflection;
using System.Text;
using System.Web;

using Microsoft.Extensions.Logging;

namespace OpenSim.Services.Connectors;

public class XInventoryServicesConnector : BaseServiceConnector, IInventoryService
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    /// <summary>
    /// Number of requests made to the remote inventory service.
    /// </summary>
    public int RequestsMade { get; private set; }

    private string m_InventoryURL = string.Empty;

    /// <summary>
    /// Timeout for remote requests.
    /// </summary>
    /// <remarks>
    /// In this case, -1 is default timeout (100 seconds), not infinite.
    /// </remarks>
    private int m_requestTimeout = -1;
    private readonly string m_configName = "InventoryService";

    private const double CACHE_EXPIRATION_SECONDS = 30.0;
    private static readonly ExpiringCacheOS<UUID, InventoryItemBase> m_ItemCache = new(15000);

    // Raised before and after each move, delete, update, and folder delete or purge. An item read while one of them
    // was in flight may be the copy from before it, so a read caches what it got only if no change started or ended
    // while it was being read.
    private static long m_changeGeneration;

    public XInventoryServicesConnector()
    {
    }

    public XInventoryServicesConnector(string serverURI)
    {
        if (serverURI.EndsWith('/'))
            m_InventoryURL = serverURI + "xinventory";
        else
            m_InventoryURL = serverURI + "/xinventory";

    }

    public XInventoryServicesConnector(IConfigSource source, string configName)
        : base(source, configName)
    {
        m_configName = configName;
        Initialise(source);
    }

    public XInventoryServicesConnector(IConfigSource source)
        : base(source, "InventoryService")
    {
        Initialise(source);
    }

    public virtual void Initialise(IConfigSource source)
    {
        IConfig config = source.Configs[m_configName];
        if (config is null)
        {
            m_log.LogError("[INVENTORY CONNECTOR]: {0} missing from OpenSim.ini", m_configName);
            throw new Exception("Inventory connector init error");
        }

        string serviceURI = config.GetString("InventoryServerURI", string.Empty);
        if (serviceURI.Length == 0)
        {
            m_log.LogError("[INVENTORY CONNECTOR]: No Server URI named in section InventoryService");
            throw new Exception("Inventory connector init error");
        }
        if (serviceURI.EndsWith('/'))
            m_InventoryURL = serviceURI + "xinventory";
        else
            m_InventoryURL = serviceURI + "/xinventory";

         m_requestTimeout = 1000 * config.GetInt("RemoteRequestTimeout", -1);

        StatsManager.RegisterStat(
            new Stat(
            "RequestsMade",
            "Requests made",
            "Number of requests made to the remove inventory service",
            "requests",
            "inventory",
            serviceURI,
            StatType.Pull,
            MeasuresOfInterest.AverageChangeOverTime,
            s => s.Value = RequestsMade,
            StatVerbosity.Debug));
    }

    private static bool CheckReturn(Dictionary<string, object> ret)
    {
        if (ret is null || ret.Count == 0)
            return false;

        if (ret.TryGetValue("RESULT", out object retResult))
        {
            if (retResult is string sretResult)
            {
                if (bool.TryParse(sretResult, out bool result))
                    return result;
                return false;
            }
        }
        return true;
    }

    public bool CreateUserInventory(UUID principalID)
    {
        Dictionary<string,object> ret = MakeRequest(
            $"METHOD=CREATEUSERINVENTORY&PRINCIPAL={principalID}");

        return CheckReturn(ret);
    }

    public List<InventoryFolderBase> GetInventorySkeleton(UUID principalID)
    {
        Dictionary<string,object> ret = MakeRequest($"METHOD=GETINVENTORYSKELETON&PRINCIPAL={principalID}");

        if (!CheckReturn(ret))
            return null;

        Dictionary<string, object> folders = (Dictionary<string, object>)ret["FOLDERS"];

        List<InventoryFolderBase> fldrs = [];

        try
        {
            foreach (object o in folders.Values)
                fldrs.Add(BuildFolder((Dictionary<string, object>)o));
        }
        catch (Exception e)
        {
            m_log.LogError("[XINVENTORY SERVICES CONNECTOR]: Exception unwrapping folder list: " + e.Message);
        }

        return fldrs;
    }

    public List<InventoryItemBase> GetOrphanedItems(UUID userId)
    {
        var response = MakeRequest($"METHOD=GETORPHANEDITEMS&PRINCIPAL={userId}");
        if (response is null || !response.TryGetValue("ITEMS", out var value)
            || value is not Dictionary<string, object> items) return [];
        var result = new List<InventoryItemBase>();
        foreach (var entry in items.Values)
            if (entry is Dictionary<string, object> data && BuildItem(data) is { } item && item.Owner == userId)
                result.Add(item);
        return result;
    }

    public InventoryFolderBase GetRootFolder(UUID principalID)
    {
        Dictionary<string,object> ret = MakeRequest($"METHOD=GETROOTFOLDER&PRINCIPAL={principalID}");

        if (!CheckReturn(ret))
            return null;

        return BuildFolder((Dictionary<string, object>)ret["folder"]);
    }

    public InventoryFolderBase GetFolderForType(UUID principalID, FolderType type)
    {
        Dictionary<string,object> ret = MakeRequest(
            $"METHOD=GETFOLDERFORTYPE&PRINCIPAL={principalID}&TYPE={(int)type}");

        if (!CheckReturn(ret))
            return null;

        return BuildFolder((Dictionary<string, object>)ret["folder"]);
    }

    public InventoryCollection GetFolderContent(UUID principalID, UUID folderID)
    {
        InventoryCollection inventory = new()
        {
            Folders = [],
            Items = [],
            OwnerID = principalID
        };

        try
        {
            Dictionary<string,object> ret = MakeRequest(
                $"METHOD=GETFOLDERCONTENT&PRINCIPAL={principalID}&FOLDER={folderID}");

            if (!CheckReturn(ret))
                return null;

            if(ret.TryGetValue("FOLDERS", out object ofolders))
            {
                var folders = (Dictionary<string, object>)ofolders;
                foreach (object o in folders.Values) // getting the values directly, we don't care about the keys folder_i
                    inventory.Folders.Add(BuildFolder((Dictionary<string, object>)o));
            }
            if(ret.TryGetValue("ITEMS", out object oitems))
            {
                var items = (Dictionary<string, object>)oitems;
                foreach (object o in items.Values) // getting the values directly, we don't care about the keys item_i
                    inventory.Items.Add(ReadItem((Dictionary<string, object>)o));
            }
        }
        catch (Exception e)
        {
            m_log.LogWarning("[XINVENTORY SERVICES CONNECTOR]: Exception in GetFolderContent: " + e.Message);
        }

        return inventory;
    }

    public virtual InventoryCollection[] GetMultipleFoldersContent(UUID principalID, UUID[] folderIDs)
    {
        InventoryCollection[] inventoryArr = new InventoryCollection[folderIDs.Length];
        // m_log.LogDebug("[XXX]: In GetMultipleFoldersContent {0}", String.Join(",", folderIDs));
        try
        {
            Dictionary<string, object> resultSet = MakeRequest(
                $"METHOD=GETMULTIPLEFOLDERSCONTENT&PRINCIPAL={principalID}&FOLDERS={string.Join(',', folderIDs)}&COUNT={folderIDs.Length}");

            if (!CheckReturn(resultSet))
                return null;

            int i = 0;
            foreach (UUID u in folderIDs.AsSpan())
            {
                if(resultSet.TryGetValue($"F_{u}", out object oret) && oret is Dictionary<string, object> ret)
                {
                    UUID inventoryFolderID;
                    if (ret.TryGetValue("FID", out object retFID))
                    {
                        if (!UUID.TryParse((string)retFID, out inventoryFolderID))
                        {
                            m_log.LogWarning("[XINVENTORY SERVICES CONNECTOR]: Could not parse folder id {0}", retFID.ToString());
                            inventoryArr[i] = null;
                            continue;
                        }
                    }
                    else
                    {
                        inventoryArr[i] = null;
                        m_log.LogWarning("[XINVENTORY SERVICES CONNECTOR]: FID key not present in response");
                        continue;
                    }

                    if (!ret.TryGetValue("OWNER", out object retOwner) || 
                        !UUID.TryParse((string)retOwner, out UUID inventoryOwnerID))
                    {
                        inventoryArr[i] = null;
                        m_log.LogWarning($"[XINVENTORY SERVICES CONNECTOR]: Could not parse folder {retFID} owner id");
                        continue;
                    }

                    InventoryCollection inventory = new()
                    {
                        FolderID = inventoryFolderID,
                        OwnerID = inventoryOwnerID,
                        Folders = [],
                        Items = []
                    };

                    if (!ret.TryGetValue("VERSION", out object retVer) ||
                            !Int32.TryParse((string)retVer, out inventory.Version))
                        inventory.Version = -1;

                    //m_log.LogDebug("[XXX]: Received {0} ({1}) {2} {3}", inventory.FolderID, fid, inventory.Version, inventory.OwnerID);

                    if (ret.TryGetValue("FOLDERS", out object ofolders) && ofolders is Dictionary<string, object> folders)
                    {
                        foreach (object o in folders.Values) // getting the values directly, we don't care about the keys folder_i
                        {
                            inventory.Folders.Add(BuildFolder((Dictionary<string, object>)o));
                        }
                    }

                    if (ret.TryGetValue("ITEMS", out object oitems) && oitems is Dictionary<string, object> items)
                    {
                        foreach (object o in items.Values) // getting the values directly, we don't care about the keys item_i
                        {
                            inventory.Items.Add(ReadItem((Dictionary<string, object>)o));
                        }
                    }
                    inventoryArr[i] = inventory;
                }
                else
                {
                    inventoryArr[i] = null;
                    //m_log.LogWarning($"[XINVENTORY SERVICES CONNECTOR]: Folder {folderIDs[i]} not on reply");,
                }
                i++;
            }
        }
        catch (Exception e)
        {
            m_log.LogWarning("[XINVENTORY SERVICES CONNECTOR]: Exception in GetMultipleFoldersContent: {0}" + e.Message);
        }

        return inventoryArr;
    }

    public List<InventoryItemBase> GetFolderItems(UUID principalID, UUID folderID)
    {
        Dictionary<string,object> ret = MakeRequest(
            $"METHOD=GETFOLDERITEMS&PRINCIPAL={principalID}&FOLDER={folderID}");

        if (!CheckReturn(ret))
            return null;

        Dictionary<string, object> items = (Dictionary<string, object>)ret["ITEMS"];
        List<InventoryItemBase> fitems = new(items.Count);
        foreach (object o in items.Values) // getting the values directly, we don't care about the keys item_i
            fitems.Add(ReadItem((Dictionary<string, object>)o));

        return fitems;
    }

    public bool AddFolder(InventoryFolderBase folder)
    {
        Dictionary<string,object> ret = MakeRequest(InventoryMetadata.Write(folder,
                new Dictionary<string,object> {
                    { "METHOD", "ADDFOLDER"},
                    { "ParentID", folder.ParentID.ToString() },
                    { "Type", folder.Type.ToString() },
                    { "Version", folder.Version.ToString() },
                    { "Name", folder.Name.ToString() },
                    { "Owner", folder.Owner.ToString() },
                    { "ID", folder.ID.ToString() }
                }));

        return CheckReturn(ret);
    }

    public bool UpdateFolder(InventoryFolderBase folder)
    {
        var request = InventoryMetadata.Write(folder, new Dictionary<string, object>
        {
            ["METHOD"] = "UPDATEFOLDER",
            ["ParentID"] = folder.ParentID.ToString(),
            ["Type"] = folder.Type.ToString(),
            ["Version"] = folder.Version.ToString(),
            ["Name"] = folder.Name,
            ["Owner"] = folder.Owner.ToString(),
            ["ID"] = folder.ID.ToString(),
        });
        return CheckReturn(MakeRequest(request));
    }

    public bool MoveFolder(InventoryFolderBase folder)
    {
        Dictionary<string,object> ret = MakeRequest(
            $"METHOD=MOVEFOLDER&ParentID={folder.ParentID}&ID={folder.ID}&PRINCIPAL={folder.Owner}");
        return CheckReturn(ret);
    }

    public bool DeleteFolders(UUID principalID, List<UUID> folderIDs)
    {
        return DeleteFolders(principalID, folderIDs, true);
    }

    /// <remarks>
    /// ONLYIFTRASH is sent only when it is false, so an older Robust that does not know the field keeps its
    /// current trash-only behaviour and a newer one honours the flag (XInventoryInConnector defaults it to true
    /// when absent).
    /// </remarks>
    public bool DeleteFolders(UUID principalID, List<UUID> folderIDs, bool onlyIfTrash)
    {
        List<string> slist = [];

        foreach (UUID f in folderIDs)
            slist.Add(f.ToString());

        Dictionary<string,object> request = new()
        {
            { "METHOD", "DELETEFOLDERS"},
            { "PRINCIPAL", principalID.ToString() },
            { "FOLDERS", slist }
        };
        if (!onlyIfTrash)
            request["ONLYIFTRASH"] = "0";

        Dictionary<string,object> ret = MakeFolderRemovalRequest(principalID, request);

        return CheckReturn(ret);
    }

    public bool PurgeFolder(InventoryFolderBase folder)
    {
        Dictionary<string,object> ret = MakeFolderRemovalRequest(folder.Owner,
            new Dictionary<string,object> {
                { "METHOD", "PURGEFOLDER" },
                { "ID", folder.ID.ToString() }
            });
        return CheckReturn(ret);
    }

    /// <summary>
    /// Send a request that removes folders with everything below them (DELETEFOLDERS, PURGEFOLDER).
    /// </summary>
    /// <remarks>
    /// The items those folders held, at any depth, are gone on the server, but a cached item knows only its own
    /// folder, not where that folder sits in the tree. So every cached item of the owner is dropped, before the
    /// request and again after it, and the change counter keeps a read that overlapped the request from caching
    /// the copy it got from before. An owner of UUID.Zero drops the whole cache. The second drop is in a finally:
    /// the HTTP call throws on a failure or a timeout while the server may still have removed the folders.
    /// </remarks>
    private Dictionary<string,object> MakeFolderRemovalRequest(UUID owner, Dictionary<string,object> request)
    {
        Interlocked.Increment(ref m_changeGeneration);
        ForgetCachedItemsOf(owner);
        try
        {
            return MakeRequest(request);
        }
        finally
        {
            Interlocked.Increment(ref m_changeGeneration);
            ForgetCachedItemsOf(owner);
        }
    }

    private static void ForgetCachedItemsOf(UUID owner)
    {
        if (owner.IsZero())
        {
            m_ItemCache.Clear();
            return;
        }

        foreach (InventoryItemBase item in m_ItemCache.Values)
        {
            if (item is not null && item.Owner == owner)
                m_ItemCache.Remove(item.ID);
        }
    }

    public bool AddItem(InventoryItemBase item)
    {
        item.Description ??= string.Empty;
        item.CreatorData ??= string.Empty;
        item.CreatorId ??= string.Empty;
        Dictionary<string, object> ret = MakeRequest(InventoryMetadata.Write(item,
                new Dictionary<string,object> {
                    { "METHOD", "ADDITEM"},
                    { "AssetID", item.AssetID.ToString() },
                    { "AssetType", item.AssetType.ToString() },
                    { "Name", item.Name.ToString() },
                    { "Owner", item.Owner.ToString() },
                    { "ID", item.ID.ToString() },
                    { "InvType", item.InvType.ToString() },
                    { "Folder", item.Folder.ToString() },
                    { "CreatorId", item.CreatorId.ToString() },
                    { "CreatorData", item.CreatorData.ToString() },
                    { "Description", item.Description.ToString() },
                    { "NextPermissions", item.NextPermissions.ToString() },
                    { "CurrentPermissions", item.CurrentPermissions.ToString() },
                    { "BasePermissions", item.BasePermissions.ToString() },
                    { "EveryOnePermissions", item.EveryOnePermissions.ToString() },
                    { "GroupPermissions", item.GroupPermissions.ToString() },
                    { "GroupID", item.GroupID.ToString() },
                    { "GroupOwned", item.GroupOwned.ToString() },
                    { "SalePrice", item.SalePrice.ToString() },
                    { "SaleType", item.SaleType.ToString() },
                    { "Flags", item.Flags.ToString() },
                    { "CreationDate", item.CreationDate.ToString() },
                    { "ExperienceID", item.ExperienceID.ToString() }
                }));

        return CheckReturn(ret);
    }

    public bool UpdateItem(InventoryItemBase item)
    {
        item.CreatorData ??= string.Empty;

        // The server may keep fields it was sent (XInventoryService.UpdateItem keeps the invariant ones), and the
        // caller may change its object afterwards, so the item is dropped from the cache rather than replaced by the
        // caller's object: the next read asks the server for what it stored.
        Dictionary<string,object> ret = MakeItemChangeRequest(new[] { item.ID }, InventoryMetadata.Write(item,
                new Dictionary<string,object> {
                    { "METHOD", "UPDATEITEM"},
                    { "AssetID", item.AssetID.ToString() },
                    { "AssetType", item.AssetType.ToString() },
                    { "Name", item.Name },
                    { "Owner", item.Owner.ToString() },
                    { "ID", item.ID.ToString() },
                    { "InvType", item.InvType.ToString() },
                    { "Folder", item.Folder.ToString() },
                    { "CreatorId", item.CreatorId },
                    { "CreatorData", item.CreatorData },
                    { "Description", item.Description },
                    { "NextPermissions", item.NextPermissions.ToString() },
                    { "CurrentPermissions", item.CurrentPermissions.ToString() },
                    { "BasePermissions", item.BasePermissions.ToString() },
                    { "EveryOnePermissions", item.EveryOnePermissions.ToString() },
                    { "GroupPermissions", item.GroupPermissions.ToString() },
                    { "GroupID", item.GroupID.ToString() },
                    { "GroupOwned", item.GroupOwned.ToString() },
                    { "SalePrice", item.SalePrice.ToString() },
                    { "SaleType", item.SaleType.ToString() },
                    { "Flags", item.Flags.ToString() },
                    { "CreationDate", item.CreationDate.ToString() },
                    { "ExperienceID", item.ExperienceID.ToString() }
                }));

        return CheckReturn(ret);
    }

    public bool MoveItems(UUID principalID, List<InventoryItemBase> items)
    {
        List<string> idlist = new();
        List<string> destlist = new();
        List<UUID> ids = new(items.Count);

        foreach (InventoryItemBase item in items)
        {
            idlist.Add(item.ID.ToString());
            ids.Add(item.ID);
            destlist.Add(item.Folder.ToString());
        }

        Dictionary<string,object> ret = MakeItemChangeRequest(ids,
                new Dictionary<string,object> {
                    { "METHOD", "MOVEITEMS"},
                    { "PRINCIPAL", principalID.ToString() },
                    { "IDLIST", idlist },
                    { "DESTLIST", destlist }
                });

        return CheckReturn(ret);
    }

    public bool DeleteItems(UUID principalID, List<UUID> itemIDs)
    {
        List<string> slist = new();

        foreach (UUID f in itemIDs)
            slist.Add(f.ToString());

        Dictionary<string,object> ret = MakeItemChangeRequest(itemIDs,
            new Dictionary<string,object> {
                { "METHOD", "DELETEITEMS"},
                { "PRINCIPAL", principalID.ToString() },
                { "ITEMS", slist }
            });

        return CheckReturn(ret);
    }

    /// <summary>
    /// Sends a request that moves, deletes or updates items, and keeps the item cache from holding a copy of them
    /// from before the change.
    /// </summary>
    private Dictionary<string, object> MakeItemChangeRequest(IReadOnlyList<UUID> itemIDs, Dictionary<string, object> sendData)
    {
        Interlocked.Increment(ref m_changeGeneration);
        foreach (UUID id in itemIDs)
            m_ItemCache.Remove(id);

        try
        {
            return MakeRequest(sendData);
        }
        finally
        {
            // A read made while the request was on its way may have cached the copy from before the change. This also
            // runs when the request fails or times out, since the server may still have made the change.
            Interlocked.Increment(ref m_changeGeneration);
            foreach (UUID id in itemIDs)
                m_ItemCache.Remove(id);
        }
    }

    /// <summary>
    /// Caches an item read from the server if no move, delete or update started or ended since
    /// <paramref name="generation"/> was taken before the read.
    /// </summary>
    private static void CacheIfUnchanged(UUID itemID, InventoryItemBase item, long generation)
    {
        if (Interlocked.Read(ref m_changeGeneration) != generation)
            return;

        m_ItemCache.AddOrUpdate(itemID, item, CACHE_EXPIRATION_SECONDS);

        // A change that started between the check and the add may have evicted before the add. It raises the
        // counter before evicting, so seeing the counter unchanged here means its eviction comes after the add.
        if (Interlocked.Read(ref m_changeGeneration) != generation)
            m_ItemCache.Remove(itemID);
    }

    public InventoryItemBase GetItem(UUID principalID, UUID itemID)
    {
        if (m_ItemCache.TryGetValue(itemID, out InventoryItemBase retrieved))
            return retrieved;

        long generation = Interlocked.Read(ref m_changeGeneration);
        try
        {
            Dictionary<string, object> ret = MakeRequest($"METHOD=GETITEM&ID={itemID}&PRINCIPAL={principalID}");
            if (!CheckReturn(ret))
                return null;

            retrieved = ReadItem((Dictionary<string, object>)ret["item"]);
        }
        catch (Exception e)
        {
            // Not cached: the next GetItem asks the server again.
            m_log.LogError("[XINVENTORY SERVICES CONNECTOR]: Exception in GetItem: " + e.Message);
            return null;
        }

        if (retrieved is not null)
            CacheIfUnchanged(itemID, retrieved, generation);

        return retrieved;
    }

    public virtual InventoryItemBase[] GetMultipleItems(UUID principalID, UUID[] itemIDs)
    {
        //m_log.LogDebug("[XXX]: In GetMultipleItems {0}", String.Join(",", itemIDs));

        InventoryItemBase[] itemArr = new InventoryItemBase[itemIDs.Length];

        // Try to get them from the cache
        InventoryItemBase item;
        int i = 0;
        int pending = 0;

        StringBuilder sb = new(4096);
        sb.Append($"METHOD=GETMULTIPLEITEMS&PRINCIPAL={principalID}&ITEMS=");
        foreach (UUID id in itemIDs.AsSpan())
        {
            if (m_ItemCache.TryGetValue(id, out item))
                itemArr[i++] = item;
            else
            {
                sb.Append(id.ToString());
                sb.Append(',');
                pending++;
            }
        }
        if(pending == 0)
        {
            return itemArr;
        }

        sb.Remove(sb.Length - 1, 1);
        sb.Append($"&COUNT={pending}");

        long generation = Interlocked.Read(ref m_changeGeneration);
        try
        {
            Dictionary<string, object> resultSet = MakeRequest(sb.ToString());

            if (!CheckReturn(resultSet))
            {
                return i == 0 ? null : itemArr;
            }

            // carry over index i where we left above
            foreach (KeyValuePair<string, object> kvp in resultSet)
            {
                if (kvp.Key.StartsWith("item_"))
                {
                    if (kvp.Value is Dictionary<string, object> dic)
                    {
                        item = ReadItem(dic);
                        CacheIfUnchanged(item.ID, item, generation);
                        itemArr[i++] = item;
                    }
                    else
                        itemArr[i++] = null;
                }
            }
        }
        catch (Exception e)
        {
            m_log.LogWarning("[XINVENTORY SERVICES CONNECTOR]: Exception in GetMultipleItems: {0}", e.Message);
        }

        return itemArr;
    }

    public InventoryFolderBase GetFolder(UUID principalID, UUID folderID)
    {
        try
        {
            Dictionary<string, object> ret = MakeRequest(
                $"METHOD=GETFOLDER&ID={folderID}&PRINCIPAL={principalID}");

            if (!CheckReturn(ret))
                return null;

            return BuildFolder((Dictionary<string, object>)ret["folder"]);
        }
        catch (Exception e)
        {
            m_log.LogError("[XINVENTORY SERVICES CONNECTOR]: Exception in GetFolder: " + e.Message);
        }

        return null;
    }

    public List<InventoryItemBase> GetActiveGestures(UUID principalID)
    {
        Dictionary<string,object> ret = MakeRequest(
            $"METHOD=GETACTIVEGESTURES&PRINCIPAL={principalID}");

        if (!CheckReturn(ret))
            return null;

        if (ret["ITEMS"] is not Dictionary<string,object> itemsDict)
                return null;

        List<InventoryItemBase> items = new(itemsDict.Count);

        foreach (object o in itemsDict.Values)
            items.Add(ReadItem((Dictionary<string, object>)o));

        return items;
    }

    public int GetAssetPermissions(UUID principalID, UUID assetID)
    {
        Dictionary<string,object> ret = MakeRequest(
            $"METHOD=GETASSETPERMISSIONS&PRINCIPAL={principalID}&ASSET={assetID}");

        // We cannot use CheckReturn() here because valid values for RESULT are "false" (in the case of request failure) or an int
        if (ret is null)
            return 0;

        if (ret.TryGetValue("RESULT", out object retRes))
        {
            if (retRes is string res)
            {
                if (int.TryParse (res, out int intResult))
                    return intResult;
            }
        }

        return 0;
    }

    public bool HasInventoryForUser(UUID principalID)
    {
        return false;
    }

    // Helpers
    //
    private Dictionary<string, object> MakeRequest(Dictionary<string, object> sendData)
    {
        RequestsMade++;
        Dictionary<string, object> replyData = MakePostDicRequest(ServerUtils.BuildQueryString(sendData));

        return replyData;
    }

    private Dictionary<string, object> MakeRequest(string query)
    {
        RequestsMade++;
        Dictionary<string, object> replyData = MakePostDicRequest(query);

        return replyData;
    }

    private static InventoryFolderBase BuildFolder(Dictionary<string,object> data)
    {
        try
        {
            InventoryFolderBase folder = new()
            {
                ParentID = new UUID((string)data["ParentID"]),
                Type = short.Parse((string)data["Type"]),
                Version = ushort.Parse((string)data["Version"]),
                Name = (string)data["Name"],
                Owner = new UUID((string)data["Owner"]),
                ID = new UUID((string)data["ID"])
            };
            InventoryMetadata.Read(folder, data);
            return folder;
        }
        catch (Exception e)
        {
            m_log.LogError($"[XINVENTORY SERVICES CONNECTOR]: Exception building folder: {e.Message}");
        }

        return new InventoryFolderBase();
    }

    /// <summary>
    /// False for a connector to another grid's inventory server. That server cannot vouch for a script's
    /// Experience link (a script in a prim runs in its Experience), so items read through this connector
    /// have none.
    /// </summary>
    public bool AcceptsExperienceLinks { get; set; } = true;

    private InventoryItemBase ReadItem(Dictionary<string,object> data)
    {
        InventoryItemBase item = BuildItem(data);
        if (!AcceptsExperienceLinks)
            item.ExperienceID = UUID.Zero;
        return item;
    }

    private static InventoryItemBase BuildItem(Dictionary<string,object> data)
    {
        try
        {
            InventoryItemBase item = new()
            {
                AssetID = new UUID((string)data["AssetID"]),
                AssetType = int.Parse((string)data["AssetType"]),
                Name = (string)data["Name"],
                Owner = new UUID((string)data["Owner"]),
                ID = new UUID((string)data["ID"]),
                InvType = int.Parse((string)data["InvType"]),
                Folder = new UUID((string)data["Folder"]),
                CreatorId = (string)data["CreatorId"],
                NextPermissions = uint.Parse((string)data["NextPermissions"]),
                CurrentPermissions = uint.Parse((string)data["CurrentPermissions"]),
                BasePermissions = uint.Parse((string)data["BasePermissions"]),
                EveryOnePermissions = uint.Parse((string)data["EveryOnePermissions"]),
                GroupPermissions = uint.Parse((string)data["GroupPermissions"]),
                GroupID = new UUID((string)data["GroupID"]),
                GroupOwned = bool.Parse((string)data["GroupOwned"]),
                SalePrice = int.Parse((string)data["SalePrice"]),
                SaleType = byte.Parse((string)data["SaleType"]),
                Flags = uint.Parse((string)data["Flags"]),
                CreationDate = int.Parse((string)data["CreationDate"]),
                Description = (string)data["Description"]
            };
            if (data.TryGetValue("CreatorData", out object oCreatorData))
                item.CreatorData = (string)oCreatorData;
            // Absent from a server that predates the field: no Experience.
            if (data.TryGetValue("ExperienceID", out object oExperienceID) && UUID.TryParse(oExperienceID as string, out UUID experienceID))
                item.ExperienceID = experienceID;
            InventoryMetadata.Read(item, data);
            return item;
        }
        catch (Exception e)
        {
            m_log.LogError($"[XINVENTORY CONNECTOR]: Exception building item: {e.Message}");
        }
        return new InventoryItemBase();
    }
    public Dictionary<string, object> MakePostDicRequest(string obj)
    {
        if (WebUtil.DebugLevel >= 3)
            m_log.LogDebug($"[XInventory]: HTTP OUT SynchronousRestForms POST to {m_InventoryURL}");
        if (string.IsNullOrEmpty(obj))
        {
            m_log.LogWarning($"[XInventory]: empty post data");
            return new Dictionary<string, object>();
        }

        Dictionary<string, object> respDic = null;
        int ticks = Util.EnvironmentTickCount();
        int sendlen = 0;
        int rcvlen = 0;
        HttpResponseMessage responseMessage = null;
        HttpRequestMessage request = null;
        HttpClient client = null;
        try
        {
            client = WebUtil.GetNewGlobalHttpClient(m_requestTimeout);

            request = new(HttpMethod.Post, m_InventoryURL);

            m_Auth?.AddAuthorization(request.Headers);

            //if (keepalive)
            {
                request.Headers.TryAddWithoutValidation("Keep-Alive", "timeout=30, max=10");
                request.Headers.TryAddWithoutValidation("Connection", "Keep-Alive");
                request.Headers.ConnectionClose = false;
            }
            //else
            //    request.Headers.TryAddWithoutValidation("Connection", "close");

            request.Headers.ExpectContinue = false;
            request.Headers.TransferEncodingChunked = false;

            byte[] data = Util.UTF8NBGetbytes(obj);
            sendlen = data.Length;

            request.Content = new ByteArrayContent(data);
            request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/x-www-form-urlencoded");
            request.Content.Headers.TryAddWithoutValidation("Content-Length", sendlen.ToString());

            responseMessage = client.Send(request, HttpCompletionOption.ResponseHeadersRead);
            responseMessage.EnsureSuccessStatusCode();

            if ((responseMessage.Content.Headers.ContentLength is long contentLength) && contentLength != 0)
            {
                rcvlen = (int)contentLength;
                respDic = ServerUtils.ParseXmlResponse(responseMessage.Content.ReadAsStream());
            }
        }
        catch (Exception e)
        {
            m_log.LogInformation($"[XInventory]: Error receiving response from {m_InventoryURL}: {e.Message}");
            throw;
        }
        finally
        {
            request?.Dispose();
            responseMessage?.Dispose();
            client?.Dispose();
        }

        ticks = Util.EnvironmentTickCountSubtract(ticks);
        if (ticks > WebUtil.LongCallTime)
        {
            m_log.LogInformation($"[XInventory]: POST {m_InventoryURL} took {ticks}ms {sendlen}/{rcvlen}bytes");
        }

        return respDic ?? new Dictionary<string, object>();
    }
}
