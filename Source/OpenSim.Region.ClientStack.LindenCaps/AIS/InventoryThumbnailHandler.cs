/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Buffers.Binary;
using Microsoft.Extensions.Logging;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Framework.Servers.HttpServer;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS;

/// <summary>
/// The two-stage InventoryThumbnailUpload protocol in LLFloaterSimpleSnapshot::post_thumbnail_image_coro.
/// Upload tickets live under this agent's capability, so deregistering it revokes every outstanding upload.
/// </summary>
public sealed class InventoryThumbnailHandler : SimpleStreamHandler
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(InventoryThumbnailHandler));
    public const string CapName = "InventoryThumbnailUpload";
    public const int MaxImageBytes = 1024 * 1024;
    public const int MaxPendingUploads = 16;
    public static readonly TimeSpan UploadLifetime = TimeSpan.FromMinutes(2);
    private readonly UUID m_owner;
    private readonly IAisInventoryBackend m_inventory;
    private readonly Func<byte[], UUID> m_store;
    private readonly Func<byte[], bool> m_validate;
    private readonly TimeProvider m_time;
    private readonly Func<UUID, UUID, bool> m_canEditTask;
    private readonly Func<UUID, UUID, UUID, bool> m_updateTask;
    private readonly string m_capPath;
    private readonly string m_url;
    private readonly object m_sync = new();
    private readonly Dictionary<UUID, Ticket> m_pending = [];
    private sealed record Ticket(UUID Target, bool Folder, UUID Task, DateTimeOffset Expires);

    public InventoryThumbnailHandler(string path, string url, UUID owner, IAisInventoryBackend inventory,
        Func<byte[], UUID> store, Func<byte[], bool> validate, TimeProvider time = null,
        Func<UUID, UUID, bool> canEditTask = null, Func<UUID, UUID, UUID, bool> updateTask = null) : base(path)
    {
        m_capPath = path;
        m_url = url.TrimEnd('/');
        m_owner = owner;
        m_inventory = inventory;
        m_store = store;
        m_validate = validate;
        m_time = time ?? TimeProvider.System;
        m_canEditTask = canEditTask;
        m_updateTask = updateTask;
    }

    protected override void ProcessRequest(IOSHttpRequest request, IOSHttpResponse response)
    {
        try { Process(request, response); }
        catch (Exception error)
        {
            m_log.LogError(error, "[AIS]: Inventory thumbnail upload failed");
            Error(response, 500, "Unable to complete thumbnail upload");
        }
    }

    private void Process(IOSHttpRequest request, IOSHttpResponse response)
    {
        if (request.HttpMethod != "POST") { Error(response, 405, "POST required"); return; }
        var path = request.Url.AbsolutePath;
        if (path == m_capPath || path == m_capPath + "/")
        {
            var bytes = Read(request.InputStream, 4096);
            if (bytes is null) { Error(response, 413, "Request too large"); return; }
            OSD value;
            try { value = OSDParser.Deserialize(bytes); }
            catch { Error(response, 400, "Invalid request"); return; }
            if (value is not OSDMap body) { Error(response, 400, "Expected a map"); return; }
            Begin(body, response);
            return;
        }
        var prefix = m_capPath + "/upload/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)
            || !UUID.TryParse(path[prefix.Length..], out var token))
        { Error(response, 404, "Unknown upload"); return; }
        Ticket ticket;
        lock (m_sync)
        {
            if (!m_pending.Remove(token, out ticket) || ticket.Expires <= m_time.GetUtcNow())
            { Error(response, 404, "Upload expired or already used"); return; }
        }
        var image = Read(request.InputStream, MaxImageBytes);
        if (image is null) { Error(response, 413, "Image too large"); return; }
        if (!HasThumbnailDimensions(image) || !m_validate(image))
        { Error(response, 400, "Expected a JPEG2000 thumbnail from 64 to 256 pixels"); return; }
        Complete(ticket, image, response);
    }

    private void Begin(OSDMap body, IOSHttpResponse response)
    {
        bool folder = body.ContainsKey("category_id");
        UUID task = UUID.Zero;
        if (folder == body.ContainsKey("item_id")
            || (body.ContainsKey("task_id") && !UUID.TryParse(body["task_id"].AsString(), out task))
            || (folder && task.IsNotZero())
            || !UUID.TryParse(body[folder ? "category_id" : "item_id"].AsString(), out var id) || id.IsZero())
        { Error(response, 400, "Expected one inventory item or folder"); return; }
        if (task.IsZero() ? Find(id, folder) is null : m_canEditTask?.Invoke(task, id) != true || m_updateTask is null)
        { Error(response, 404, "Inventory entry not found"); return; }
        var now = m_time.GetUtcNow();
        UUID token;
        lock (m_sync)
        {
            foreach (var expired in m_pending.Where(entry => entry.Value.Expires <= now).Select(entry => entry.Key).ToArray())
                m_pending.Remove(expired);
            if (m_pending.Count >= MaxPendingUploads) { Error(response, 429, "Too many pending uploads"); return; }
            token = UUID.Random();
            m_pending.Add(token, new Ticket(id, folder, task, now + UploadLifetime));
        }
        Reply(response, 200, new OSDMap { ["state"] = "upload", ["uploader"] = m_url + "/upload/" + token });
    }

    private InventoryNodeBase Find(UUID id, bool folder)
    {
        InventoryNodeBase node = folder ? m_inventory.GetFolder(m_owner, id) : m_inventory.GetItem(m_owner, id);
        return node?.Owner == m_owner ? node : null;
    }

    private void Complete(Ticket ticket, byte[] image, IOSHttpResponse response)
    {
        if (ticket.Task.IsNotZero())
        {
            if (m_canEditTask?.Invoke(ticket.Task, ticket.Target) != true)
            { Error(response, 404, "Inventory entry not found"); return; }
            var thumbnail = m_store(image);
            if (thumbnail.IsZero() || m_updateTask?.Invoke(ticket.Task, ticket.Target, thumbnail) != true)
            { Error(response, 500, "Unable to update inventory"); return; }
            Reply(response, 200, new OSDMap { ["state"] = "complete", ["new_asset"] = thumbnail });
            return;
        }
        var node = Find(ticket.Target, ticket.Folder);
        if (node is null) { Error(response, 404, "Inventory entry not found"); return; }
        var lockId = node is InventoryItemBase item ? item.Folder : node.ID;
        if (!AisFolderLocks.TryEnter(m_owner, lockId)) { Error(response, 503, "Inventory busy"); return; }
        try
        {
            // Fetch again after taking the mutation lock; never overwrite edits made during the upload.
            node = Find(ticket.Target, ticket.Folder);
            if (node is null) { Error(response, 404, "Inventory entry not found"); return; }
            node = node is InventoryFolderBase existing
                ? new InventoryFolderBase(existing.ID, existing.Name, existing.Owner, existing.Type, existing.ParentID, existing.Version)
                    { ThumbnailID = existing.ThumbnailID, IsFavorite = existing.IsFavorite }
                : (InventoryItemBase)((InventoryItemBase)node).Clone();
            var asset = m_store(image);
            if (asset.IsZero()) { Error(response, 500, "Unable to store thumbnail"); return; }
            node.ThumbnailID = asset;
            bool saved = node is InventoryFolderBase category
                ? m_inventory.UpdateFolder(category) : m_inventory.UpdateItem((InventoryItemBase)node);
            if (!saved) { Error(response, 500, "Unable to update inventory"); return; }
            Reply(response, 200, new OSDMap { ["state"] = "complete", ["new_asset"] = asset });
        }
        finally { AisFolderLocks.Exit(m_owner, lockId); }
    }

    private static byte[] Read(Stream stream, int limit)
    {
        if (stream is null) return [];
        using (stream)
        using (var output = new MemoryStream())
        {
            var buffer = new byte[4096];
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + count > limit) return null;
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }
    }

    // Bound dimensions before invoking a decoder. LLImageJ2C emits a raw codestream; also accept a JP2 container.
    public static bool HasThumbnailDimensions(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 12 && BinaryPrimitives.ReadUInt32BigEndian(data[4..]) == 0x6a502020)
        {
            int offset = 0;
            bool found = false;
            while (offset <= data.Length - 8)
            {
                uint length = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
                uint type = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 4)..]);
                if (length == 0) length = (uint)(data.Length - offset);
                if (length < 8 || length > data.Length - offset) return false;
                if (type == 0x6a703263)
                {
                    data = data.Slice(offset + 8, (int)length - 8);
                    found = true;
                    break;
                }
                offset += (int)length;
            }
            if (!found) return false;
        }
        if (data.Length < 42 || BinaryPrimitives.ReadUInt32BigEndian(data) != 0xff4fff51) return false;
        uint width = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
        uint xOrigin = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
        uint yOrigin = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
        ushort components = BinaryPrimitives.ReadUInt16BigEndian(data[40..]);
        return xOrigin == 0 && yOrigin == 0 && width is >= 64 and <= 256 && height is >= 64 and <= 256
            && components is >= 1 and <= 4;
    }

    private static void Error(IOSHttpResponse response, int status, string message)
        => Reply(response, status, new OSDMap { ["state"] = "error", ["message"] = message });

    private static void Reply(IOSHttpResponse response, int status, OSDMap body)
    {
        response.StatusCode = status;
        response.ContentType = "application/llsd+xml";
        response.RawBuffer = OSDParser.SerializeLLSDXmlBytes(body);
    }
}
