using Nini.Config;
using Nwc.XmlRpc;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using System.Collections;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Xml;

using Microsoft.Extensions.Logging;
using DirFindFlags = OpenMetaverse.DirectoryManager.DirFindFlags;

namespace OpenSimSearch.Modules.OpenSearch;

public class OpenSearchModule : ISearchModule, ISharedRegionModule
{
    //
    // Log module
    //
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    //
    // Module vars
    //
    private List<Scene> m_Scenes = new List<Scene>();
    private string m_SearchServer = "";
    private bool m_Enabled = true;

    #region IRegionModuleBase implementation
    public void Initialise(IConfigSource config)
    {
        IConfig searchConfig = config.Configs["Search"];

        if (searchConfig == null)
        {
            m_Enabled = false;
            return;
        }
        if (searchConfig.GetString("Module", "OpenSimSearch") != "OpenSimSearch")
        {
            m_Enabled = false;
            return;
        }

        m_SearchServer = searchConfig.GetString("SearchURL", "");
        if (m_SearchServer == "")
        {
            m_log.LogError("[SEARCH] No search server, disabling search");
            m_Enabled = false;
            return;
        }

        m_log.LogInformation("[SEARCH] OpenSimSearch module is active");
        m_Enabled = true;
    }

    public void AddRegion(Scene scene)
    {
        if (!m_Enabled)
            return;

        // Hook up events
        scene.EventManager.OnNewClient += OnNewClient;

        // Take ownership of the ISearchModule service
        scene.RegisterModuleInterface<ISearchModule>(this);

        // Add our scene to our list...
        lock (m_Scenes)
        {
            m_Scenes.Add(scene);
        }
    }

    public void RemoveRegion(Scene scene)
    {
        if (!m_Enabled)
            return;

        scene.UnregisterModuleInterface<ISearchModule>(this);
        m_Scenes.Remove(scene);
    }

    public void RegionLoaded(Scene scene)
    {
    }

    public Type ReplaceableInterface
    {
        get { return null; }
    }

    public void PostInitialise()
    {
    }

    public void Close()
    {
    }

    public string Name
    {
        get { return "OpenSimSearch"; }
    }

    public bool IsSharedModule
    {
        get { return true; }
    }
    #endregion

    /// New Client Event Handler
    private void OnNewClient(IClientAPI client)
    {
        // Subscribe to messages
        client.OnDirPlacesQuery += DirPlacesQuery;
        client.OnDirFindQuery += DirFindQuery;
        client.OnDirPopularQuery += DirPopularQuery;
        client.OnDirLandQuery += DirLandQuery;
        client.OnDirClassifiedQuery += DirClassifiedQuery;
        // Response after Directory Queries
        client.OnEventInfoRequest += EventInfoRequest;
        client.OnClassifiedInfoRequest += ClassifiedInfoRequest;
        client.OnMapItemRequest += HandleMapItemRequest;
    }

    /// <summary>
    /// A reply member as text. The XML-RPC parser reads an empty string member as null, so a null member is an
    /// empty string here rather than a NullReferenceException that fails the whole reply.
    /// </summary>
    private static string Text(object value) => value?.ToString() ?? string.Empty;

    //
    // Make external XMLRPC request
    //
    private Hashtable GenericXMLRPCRequest(Hashtable ReqParams, string method)
    {
        ArrayList SendParams = new ArrayList();
        SendParams.Add(ReqParams);

        // Send Request
        XmlRpcResponse Resp;
        try
        {
            XmlRpcRequest Req = new XmlRpcRequest(method, SendParams);
            using HttpClient client = WebUtil.GetLegacyHttpClient(30000);
            Resp = Req.Send(m_SearchServer, client);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or WebException)
        {
            m_log.LogError("[SEARCH]: Unable to connect to Search " +
                    "Server {0}.  Exception {1}", m_SearchServer, ex);

            Hashtable ErrorHash = new Hashtable();
            ErrorHash["success"] = false;
            ErrorHash["errorMessage"] = "Unable to search at this time. ";
            ErrorHash["errorURI"] = "";

            return ErrorHash;
        }
        catch (SocketException ex)
        {
            m_log.LogError(
                    "[SEARCH]: Unable to connect to Search Server {0}. " +
                    "Exception {1}", m_SearchServer, ex);

            Hashtable ErrorHash = new Hashtable();
            ErrorHash["success"] = false;
            ErrorHash["errorMessage"] = "Unable to search at this time. ";
            ErrorHash["errorURI"] = "";

            return ErrorHash;
        }
        catch (XmlException ex)
        {
            m_log.LogError(
                    "[SEARCH]: Unable to connect to Search Server {0}. " +
                    "Exception {1}", m_SearchServer, ex);

            Hashtable ErrorHash = new Hashtable();
            ErrorHash["success"] = false;
            ErrorHash["errorMessage"] = "Unable to search at this time. ";
            ErrorHash["errorURI"] = "";

            return ErrorHash;
        }
        if (Resp.IsFault)
        {
            Hashtable ErrorHash = new Hashtable();
            ErrorHash["success"] = false;
            ErrorHash["errorMessage"] = "Unable to search at this time. ";
            ErrorHash["errorURI"] = "";
            return ErrorHash;
        }
        Hashtable RespData = (Hashtable)Resp.Value;

        return RespData;
    }

    /// <summary>
    /// The rows of a search reply. A search service answers a query that matches nothing with success and no "data"
    /// member (opensim-helpers query.php does), which is no rows: the viewer is still sent its reply, empty.
    /// </summary>
    private static ArrayList ResultRows(Hashtable result)
    {
        return result["data"] as ArrayList ?? new ArrayList();
    }

    protected void DirPlacesQuery(IClientAPI remoteClient, UUID queryID,
            string queryText, int queryFlags, int category, string simName,
            int queryStart)
    {
        Hashtable ReqHash = new Hashtable();
        ReqHash["text"] = queryText;
        ReqHash["flags"] = queryFlags.ToString();
        ReqHash["category"] = category.ToString();
        ReqHash["sim_name"] = simName;
        ReqHash["query_start"] = queryStart.ToString();

        Hashtable result = GenericXMLRPCRequest(ReqHash,
                "dir_places_query");

        if (!Convert.ToBoolean(result["success"]))
        {
            remoteClient.SendAgentAlertMessage(
                    Text(result["errorMessage"]), false);
            return;
        }

        ArrayList dataArray = ResultRows(result);

        int count = dataArray.Count;
        if (count > 100)
            count = 101;

        DirPlacesReplyData[] data = new DirPlacesReplyData[count];

        int i = 0;

        foreach (Object o in dataArray)
        {
            Hashtable d = (Hashtable)o;

            data[i] = new DirPlacesReplyData();
            data[i].parcelID = new UUID(Text(d["parcel_id"]));
            data[i].name = Text(d["name"]);
            data[i].forSale = Convert.ToBoolean(d["for_sale"]);
            data[i].auction = Convert.ToBoolean(d["auction"]);
            data[i].dwell = Convert.ToSingle(d["dwell"]);

            if (++i >= count)
                break;
        }

        remoteClient.SendDirPlacesReply(queryID, data);
    }

    public void DirPopularQuery(IClientAPI remoteClient, UUID queryID, uint queryFlags)
    {
        Hashtable ReqHash = new Hashtable();
        ReqHash["flags"] = queryFlags.ToString();

        Hashtable result = GenericXMLRPCRequest(ReqHash,
                "dir_popular_query");

        if (!Convert.ToBoolean(result["success"]))
        {
            remoteClient.SendAgentAlertMessage(
                    Text(result["errorMessage"]), false);
            return;
        }

        ArrayList dataArray = ResultRows(result);

        int count = dataArray.Count;
        if (count > 100)
            count = 101;

        DirPopularReplyData[] data = new DirPopularReplyData[count];

        int i = 0;

        foreach (Object o in dataArray)
        {
            Hashtable d = (Hashtable)o;

            data[i] = new DirPopularReplyData();
            data[i].parcelID = new UUID(Text(d["parcel_id"]));
            data[i].name = Text(d["name"]);
            data[i].dwell = Convert.ToSingle(d["dwell"]);

            if (++i >= count)
                break;
        }

        remoteClient.SendDirPopularReply(queryID, data);
    }

    public void DirLandQuery(IClientAPI remoteClient, UUID queryID,
            uint queryFlags, uint searchType, int price, int area,
            int queryStart)
    {
        Hashtable ReqHash = new Hashtable();
        ReqHash["flags"] = queryFlags.ToString();
        ReqHash["type"] = searchType.ToString();
        ReqHash["price"] = price.ToString();
        ReqHash["area"] = area.ToString();
        ReqHash["query_start"] = queryStart.ToString();

        Hashtable result = GenericXMLRPCRequest(ReqHash,
                "dir_land_query");

        if (!Convert.ToBoolean(result["success"]))
        {
            remoteClient.SendAgentAlertMessage(
                    Text(result["errorMessage"]), false);
            return;
        }

        ArrayList dataArray = ResultRows(result);
        int count = 0;

        /* Count entries in dataArray with valid region name to */
        /* prevent allocating data array with too many entries. */
        foreach (Object o in dataArray)
        {
            Hashtable d = (Hashtable)o;

            if (d["name"] != null)
                ++count;
        }

        if (count > 100)
            count = 101;

        DirLandReplyData[] data = new DirLandReplyData[count];

        int i = 0;

        foreach (Object o in dataArray)
        {
            Hashtable d = (Hashtable)o;

            if (d["name"] == null)
                continue;

            data[i] = new DirLandReplyData();
            data[i].parcelID = new UUID(Text(d["parcel_id"]));
            data[i].name = Text(d["name"]);
            data[i].auction = Convert.ToBoolean(d["auction"]);
            data[i].forSale = Convert.ToBoolean(d["for_sale"]);
            data[i].salePrice = Convert.ToInt32(d["sale_price"]);
            data[i].actualArea = Convert.ToInt32(d["area"]);

            if (++i >= count)
                break;
        }

        remoteClient.SendDirLandReply(queryID, data);
    }

    public void DirFindQuery(IClientAPI remoteClient, UUID queryID,
            string queryText, uint queryFlags, int queryStart)
    {
        if (((DirFindFlags)queryFlags & DirFindFlags.DateEvents) == DirFindFlags.DateEvents)
        {
            DirEventsQuery(remoteClient, queryID, queryText, queryFlags,
                    queryStart);
            return;
        }
    }

    public void DirEventsQuery(IClientAPI remoteClient, UUID queryID,
            string queryText, uint queryFlags, int queryStart)
    {
        Hashtable ReqHash = new Hashtable();
        ReqHash["text"] = queryText;
        ReqHash["flags"] = queryFlags.ToString();
        ReqHash["query_start"] = queryStart.ToString();

        Hashtable result = GenericXMLRPCRequest(ReqHash,
                "dir_events_query");

        if (!Convert.ToBoolean(result["success"]))
        {
            remoteClient.SendAgentAlertMessage(
                    Text(result["errorMessage"]), false);
            return;
        }

        ArrayList dataArray = ResultRows(result);

        int count = dataArray.Count;
        if (count > 100)
            count = 101;

        DirEventsReplyData[] data = new DirEventsReplyData[count];

        int i = 0;

        foreach (Object o in dataArray)
        {
            Hashtable d = (Hashtable)o;

            data[i] = new DirEventsReplyData();
            data[i].ownerID = new UUID(Text(d["owner_id"]));
            data[i].name = Text(d["name"]);
            data[i].eventID = Convert.ToUInt32(d["event_id"]);
            data[i].date = Text(d["date"]);
            data[i].unixTime = Convert.ToUInt32(d["unix_time"]);
            data[i].eventFlags = Convert.ToUInt32(d["event_flags"]);

            if (++i >= count)
                break;
        }

        remoteClient.SendDirEventsReply(queryID, data);
    }

    public void DirClassifiedQuery(IClientAPI remoteClient, UUID queryID,
            string queryText, uint queryFlags, uint category,
            int queryStart)
    {
        Hashtable ReqHash = new Hashtable();
        ReqHash["text"] = queryText;
        ReqHash["flags"] = queryFlags.ToString();
        ReqHash["category"] = category.ToString();
        ReqHash["query_start"] = queryStart.ToString();

        Hashtable result = GenericXMLRPCRequest(ReqHash,
                "dir_classified_query");

        if (!Convert.ToBoolean(result["success"]))
        {
            remoteClient.SendAgentAlertMessage(
                    Text(result["errorMessage"]), false);
            return;
        }

        ArrayList dataArray = ResultRows(result);

        int count = dataArray.Count;
        if (count > 100)
            count = 101;

        DirClassifiedReplyData[] data = new DirClassifiedReplyData[count];

        int i = 0;

        foreach (Object o in dataArray)
        {
            Hashtable d = (Hashtable)o;

            data[i] = new DirClassifiedReplyData();
            data[i].classifiedID = new UUID(Text(d["classifiedid"]));
            data[i].name = Text(d["name"]);
            data[i].classifiedFlags = Convert.ToByte(d["classifiedflags"]);
            data[i].creationDate = Convert.ToUInt32(d["creation_date"]);
            data[i].expirationDate = Convert.ToUInt32(d["expiration_date"]);
            data[i].price = Convert.ToInt32(d["priceforlisting"]);

            if (++i >= count)
                break;
        }

        remoteClient.SendDirClassifiedReply(queryID, data);
    }

    public void EventInfoRequest(IClientAPI remoteClient, uint queryEventID)
    {
        Hashtable ReqHash = new Hashtable();
        ReqHash["eventID"] = queryEventID.ToString();

        Hashtable result = GenericXMLRPCRequest(ReqHash,
                "event_info_query");

        if (!Convert.ToBoolean(result["success"]))
        {
            remoteClient.SendAgentAlertMessage(
                    Text(result["errorMessage"]), false);
            return;
        }

        ArrayList dataArray = ResultRows(result);
        if (dataArray.Count == 0)
        {
            // something bad happened here, if we could return an
            // event after the search,
            // we should be able to find it here
            // TODO do some (more) sensible error-handling here
            remoteClient.SendAgentAlertMessage("Couldn't find this event.",
                    false);
            return;
        }

        Hashtable d = (Hashtable)dataArray[0];
        EventData data = new EventData();
        data.eventID = Convert.ToUInt32(d["event_id"]);
        data.creator = Text(d["creator"]);
        data.name = Text(d["name"]);
        data.category = Text(d["category"]);
        data.description = Text(d["description"]);
        data.date = Text(d["date"]);
        data.dateUTC = Convert.ToUInt32(d["dateUTC"]);
        data.duration = Convert.ToUInt32(d["duration"]);
        data.cover = Convert.ToUInt32(d["covercharge"]);
        data.amount = Convert.ToUInt32(d["coveramount"]);
        data.simName = Text(d["simname"]);
        Vector3.TryParse(Text(d["globalposition"]), out data.globalPos);
        data.eventFlags = Convert.ToUInt32(d["eventflags"]);

        remoteClient.SendEventInfoReply(data);
    }

    public void ClassifiedInfoRequest(UUID queryClassifiedID, IClientAPI remoteClient)
    {
        Hashtable ReqHash = new Hashtable();
        ReqHash["classifiedID"] = queryClassifiedID.ToString();

        Hashtable result = GenericXMLRPCRequest(ReqHash,
                "classifieds_info_query");

        if (!Convert.ToBoolean(result["success"]))
        {
            remoteClient.SendAgentAlertMessage(
                    Text(result["errorMessage"]), false);
            return;
        }

        //The viewer seems to issue an info request even when it is
        //creating a new classified which means the data hasn't been
        //saved to the database yet so there is no info to find.
        ArrayList dataArray = ResultRows(result);
        if (dataArray.Count == 0)
        {
            // Something bad happened here if we could not return an
            // event after the search. We should be able to find it here.
            // TODO do some (more) sensible error-handling here
            //                remoteClient.SendAgentAlertMessage("Couldn't find data for classified ad.",
            //                        false);
            return;
        }

        Hashtable d = (Hashtable)dataArray[0];

        Vector3 globalPos = new Vector3();
        Vector3.TryParse(Text(d["posglobal"]), out globalPos);

        remoteClient.SendClassifiedInfoReply(
                new UUID(Text(d["classifieduuid"])),
                new UUID(Text(d["creatoruuid"])),
                Convert.ToUInt32(d["creationdate"]),
                Convert.ToUInt32(d["expirationdate"]),
                Convert.ToUInt32(d["category"]),
                Text(d["name"]),
                Text(d["description"]),
                new UUID(Text(d["parceluuid"])),
                Convert.ToUInt32(d["parentestate"]),
                new UUID(Text(d["snapshotuuid"])),
                Text(d["simname"]),
                globalPos,
                Text(d["parcelname"]),
                Convert.ToByte(d["classifiedflags"]),
                Convert.ToInt32(d["priceforlisting"]));
    }

    public void HandleMapItemRequest(IClientAPI remoteClient, uint flags,
                                     uint EstateID, bool godlike,
                                     uint itemtype, ulong regionhandle)
    {
        //The following constant appears to be from GridLayerType enum
        //defined in OpenMetaverse/GridManager.cs of libopenmetaverse.
        if (itemtype == (uint)OpenMetaverse.GridItemType.LandForSale)
        {
            Hashtable ReqHash = new Hashtable();

            //The flags are: SortAsc (1 << 15), PerMeterSort (1 << 17)
            ReqHash["flags"] = "163840";
            ReqHash["type"] = "4294967295"; //This is -1 in 32 bits
            ReqHash["price"] = "0";
            ReqHash["area"] = "0";
            ReqHash["query_start"] = "0";

            Hashtable result = GenericXMLRPCRequest(ReqHash,
                                                    "dir_land_query");

            if (!Convert.ToBoolean(result["success"]))
            {
                remoteClient.SendAgentAlertMessage(
                    Text(result["errorMessage"]), false);
                return;
            }

            ArrayList dataArray = ResultRows(result);

            int count = dataArray.Count;
            if (count > 100)
                count = 101;

            List<mapItemReply> mapitems = new List<mapItemReply>();
            string ParcelRegionUUID;
            string[] landingpoint;

            foreach (Object o in dataArray)
            {
                Hashtable d = (Hashtable)o;

                if (d["name"] == null)
                    continue;

                mapItemReply mapitem = new mapItemReply();

                ParcelRegionUUID = d["region_UUID"]?.ToString();
                bool located = true;

                foreach (Scene scene in m_Scenes)
                {
                    if (scene.RegionInfo.RegionID.ToString() == ParcelRegionUUID)
                    {
                        // "x/y/z" in the region. A parcel whose landing point cannot be read is left out.
                        landingpoint = d["landing_point"]?.ToString().Split('/');
                        if (landingpoint == null || landingpoint.Length < 2 ||
                            !decimal.TryParse(landingpoint[0], NumberStyles.Float, CultureInfo.InvariantCulture, out decimal landingX) ||
                            !decimal.TryParse(landingpoint[1], NumberStyles.Float, CultureInfo.InvariantCulture, out decimal landingY))
                        {
                            located = false;
                            break;
                        }

                        mapitem.x = (uint)((scene.RegionInfo.RegionLocX * 256) + landingX);
                        mapitem.y = (uint)((scene.RegionInfo.RegionLocY * 256) + landingY);
                        break;
                    }
                }

                if (!located)
                    continue;

                mapitem.id = new UUID(Text(d["parcel_id"]));
                mapitem.Extra = Convert.ToInt32(d["area"]);
                mapitem.Extra2 = Convert.ToInt32(d["sale_price"]);
                mapitem.name = Text(d["name"]);

                mapitems.Add(mapitem);
            }

            remoteClient.SendMapItemReply(mapitems.ToArray(), itemtype, flags);
            mapitems.Clear();
        }

        if (itemtype == (uint)OpenMetaverse.GridItemType.PgEvent ||
            itemtype == (uint)OpenMetaverse.GridItemType.MatureEvent ||
            itemtype == (uint)OpenMetaverse.GridItemType.AdultEvent)
        {
            Hashtable ReqHash = new Hashtable();

            //Find the maturity level
            int maturity = (1 << 24);

            //Find the maturity level
            if (itemtype == (uint)OpenMetaverse.GridItemType.MatureEvent)
                maturity = (1 << 25);
            else
            {
                if (itemtype == (uint)OpenMetaverse.GridItemType.AdultEvent)
                    maturity = (1 << 26);
            }

            //The flags are: SortAsc (1 << 15), PerMeterSort (1 << 17)
            maturity |= 163840;

            //Character before | is number of days before/after current date
            //Characters after | is the number for a category
            ReqHash["text"] = "0|0";
            ReqHash["flags"] = maturity.ToString();
            ReqHash["query_start"] = "0";

            Hashtable result = GenericXMLRPCRequest(ReqHash,
                                                    "dir_events_query");

            if (!Convert.ToBoolean(result["success"]))
            {
                remoteClient.SendAgentAlertMessage(
                    Text(result["errorMessage"]), false);
                return;
            }

            ArrayList dataArray = ResultRows(result);

            List<mapItemReply> mapitems = new List<mapItemReply>();
            int event_id;
            string[] landingpoint;

            foreach (Object o in dataArray)
            {
                Hashtable d = (Hashtable)o;

                if (d["name"] == null)
                    continue;

                mapItemReply mapitem = new mapItemReply();

                // "x,y,z" on the grid. An event whose landing point cannot be read is left out.
                landingpoint = d["landing_point"]?.ToString().Split(',');
                if (landingpoint == null || landingpoint.Length < 2 ||
                    !uint.TryParse(landingpoint[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out mapitem.x) ||
                    !uint.TryParse(landingpoint[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out mapitem.y))
                    continue;

                //This is a crazy way to pass the event ID back to the
                //viewer but that is the way it wants the information.
                event_id = Convert.ToInt32(d["event_id"]);
                mapitem.id = new UUID("00000000-0000-0000-0000-0000" +
                                        event_id.ToString("X8"));

                mapitem.Extra = Convert.ToInt32(d["unix_time"]);
                mapitem.Extra2 = 0; //FIXME: No idea what to do here
                mapitem.name = Text(d["name"]);

                mapitems.Add(mapitem);
            }

            remoteClient.SendMapItemReply(mapitems.ToArray(), itemtype, flags);
            mapitems.Clear();
        }
    }

    public void Refresh()
    {
    }
}
