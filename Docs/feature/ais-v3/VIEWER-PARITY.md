# AIS viewer compatibility work

This work extends the AIS implementation already on `develop`; AIS remains opt-in. The comparison uses
Linden Lab's `secondlife/viewer` checkout at `ff75ab037607d8fe305f43f8b1f43126693ba2db` and Tranquillity at
`1f43fcd826`. The pinned checkout is the reference, not a claim that every later viewer release has been
checked.

## Implementation coverage

| Area | Added behavior | Main regression coverage |
| --- | --- | --- |
| Recursive subset and category fetch | Expand requested branches to the requested depth, capped at 50; category-only fetches do not claim items were fetched; cycles stop. | `AisFetchRoutesHttpTests`, inventory and library HTTP routes |
| Sale information | Accept viewer names `not`, `orig`, `copy`, `cntn` as well as legacy numeric types. | `AisMutationHttpTests.UpdateItem_ViewerSaleTypeName_PreservesSaleOnRename` |
| Item/folder metadata | Persist thumbnail and favorite; set, clear and return explicit values; preserve omissions from older writers. AIS and legacy HTTP fetches expose metadata. | Mutation HTTP tests, `InventoryMetadataTests`, legacy fetch coverage in `InventoryThumbnailTests` |
| System-folder aliases | Resolve the names used by `FetchCategoryChildren(string)` through the agent-bound backend. | Alias HTTP tests |
| Link targets | Read library item targets without granting ordinary cross-owner access; embed folder-link target categories without claiming their contents were fetched. Folder links use category inventory type. | `AisLibraryLinkTargetTests`, folder-link HTTP tests |
| Orphan items | Owner-scoped inventory-service query, Robust connectors and AIS item/link replies; zero reply parent triggers viewer recovery. | Orphan HTTP, SQLite and MySQL/PostgreSQL service tests |
| Thumbnail upload | Two-stage `InventoryThumbnailUpload` for items, folders and task inventory; owner/object permissions checked again at completion; JPEG2000 decoded before storage. | `InventoryThumbnailTests`, including real encoder/decoder round trip, expiry, reuse, malformed images and permission changes |
| Folder types | Permit transitions between viewer-defined unprotected types while retaining protected-type restrictions. | HTTP and storage transition tests |
| Mutation retries | Same `tid` and request replays the original reply, including partial failures; conflicting reuse and concurrent duplicates are refused. | HTTP retry tests and `AisTransactionsTests` |
| Create validation | Validate category/link collection shapes and entries before writes. | Malformed-body HTTP tests asserting no writes |
| Task inventory persistence | Preserve thumbnails in region databases, object XML, task inventory text and inventory transfers; omitted old-writer values preserve metadata. | `InventoryMetadataTests`, real database tests |
| Archives | Preserve item metadata, folder metadata/type and thumbnail assets in IAR; include task thumbnails when gathering object assets. | `InventoryMetadataArchiveTests`, serializer/storage tests |

The library-target implementation and its tests are adapted from the sibling `exotic-tranquility` checkout
at `26b8dc6a22ef813f06e8af40e80be8da1a2059f5`; copyright headers are retained and tests use xUnit v3.

## Protocol references

- `indra/newview/llaisapi.cpp`: request builders and `AISUpdate` determine routes, transaction IDs,
  embedded target shapes, depth, orphan recovery and response bookkeeping.
- `indra/newview/llinventorymodelbackgroundfetch.cpp`: `bulkFetchViaAis` sends recursive subset requests
  for incomplete inventory and library folders.
- `indra/llinventory/llsaleinfo.cpp` and `llpermissions.cpp`: sale-type strings and permission LLSD keys.
- `indra/newview/llviewerinventory.cpp`: full update bodies, folder-type transitions and remaining UDP paths;
  item/category LLSD unpackers delegate to base inventory readers.
- `indra/newview/llfloaterchangeitemthumbnail.cpp` and `llfloatersimplesnapshot.cpp`: thumbnail set/clear
  and the upload handshake, including object inventory targets.
- `indra/newview/llinventoryfunctions.cpp`: `favorite_send` sends a toggled map or undefined to clear.
- `indra/llinventory/llinventory.cpp` and `llfoldertype.cpp`: thumbnail/favorite readers and protected types.

## Storage and upgrade

Both inventory tables gain `thumbnailID` (zero UUID by default) and `isFavorite` (0 by default). Task
inventory gains `primitems.thumbnailID`. Existing rows retain their other data and begin with empty metadata.

| Provider | Inventory migration | Region migration |
| --- | --- | --- |
| MySQL | InventoryStore 9 | RegionStore 72 |
| PostgreSQL | InventoryStore 12 | RegionStore 63 |
| SQLite | XInventoryStore 4 | RegionStore 49 |

Upgrade the inventory service before regions which send metadata. An older grid service ignores the new
optional fields and cannot persist them. New services preserve stored metadata when older regions omit
fields; explicit zero/false clears them. Nullable domain properties distinguish omission from clearing;
database fields remain non-nullable. Protected folders permit metadata changes without relaxing their
name/type restrictions. UDP packet layouts are unchanged.

Object XML and item IAR XML carry optional thumbnail fields. Folder IAR metadata uses optional
`inventory-metadata/<archived-folder-path>/folder.xml` sidecars after the corresponding folder entry.
Older readers ignore the sidecars and still load ordinary inventory, but do not restore folder metadata.
Thumbnail textures are included in archive asset gathering. No archive format version is changed.

## Resource bounds and protocol boundaries

- Upload tickets are scoped to an agent capability: at most 16 pending, two-minute expiry, one use each.
  Uploads are capped at 1 MiB, with image dimensions from 64 to 256 pixels checked before and after decoding.
- Mutation receipts are scoped to a capability: at most 128, 8 MiB total reply storage, five minutes after
  completion. Pending operations are not expired. Full caches refuse new transactions until space becomes
  available. An oversized reply leaves a receipt that refuses re-execution. Receipts are not durable across
  restarts, capability replacement or expiry; this is a bounded retry guarantee, not indefinite deduplication.
- `CreateInventory` with non-empty ordinary `items` remains 501. The pinned stock viewer compiles that path
  out behind `USE_AIS_FOR_NC` and uses existing UDP/upload capabilities. Folder and link creation use AIS.
- Moving inventory still follows the viewer's existing UDP operation. AIS does not replace every inventory
  transport merely because the capability is enabled.
- Restricted Hypergrid services return no orphan items: without a parent, suitcase membership cannot be
  established. Recovery runs at home. Existing Hypergrid folder-deletion restrictions remain in force.
- `LibraryAPIv3` retains its existing COPY path into owned inventory; other writes to library inventory are
  refused. Read-only link target resolution grants no write access.

## Validation and audit status

Test projects, with the change (failed / passed):

| Test project | Passed | Failed | Skipped | Notes |
| --- | ---: | ---: | ---: | --- |
| LindenCaps.AIS | 295 | 0 | 0 | |
| LindenCaps | 92 | 0 | 0 | |
| Capabilities.Handlers | 11 | 0 | 0 | |
| Server.Handlers | 313 | 0 | 38 | optional database cases skipped |
| Services.HypergridService | 89 | 0 | 0 | |
| Framework | 314 | 0 | 0 | |
| Region.CoreModules | 1,048 | 0 | 0 | the runner also reports `Xunit.Sdk.TestPipelineException`, as it does on develop |
| Region.Framework | 1,235 | 1 | 71 | `EntityManagerTests.T011_ThreadAddRemoveTest` is order dependent and fails on develop too; the same pipeline exception |

A clean Release build of the whole solution (115 projects) succeeds with no compiler warning in a changed file.

The opt-in MySQL 8.4 and PostgreSQL 17 service tests (inventory metadata, orphan discovery, task metadata, region
schema upgrades over existing rows) were run against disposable databases and passed; CI skips them.

Regression runs demonstrated pre-fix failures for recursive fetches, sale-type names, metadata PATCHes,
aliases, library/folder link targets, orphan items, folder-type transitions, retries, malformed creates and
legacy metadata responses. Binary viewer flags already worked; their new test verifies existing behavior.

**Code review.** An independent review found four defects, now fixed, each with a test that failed before the fix
(except the third, which needs an SSL listener):
- a mutation refused because its folder lock was busy cached the 503, so a retry with the same `tid` kept getting
  it; the receipt is now dropped when nothing ran;
- task thumbnails were not gathered when an object in inventory is exported to an IAR (the serialized-object
  scanner read only `AssetID`);
- the thumbnail uploader URL used `caps.HostName`, which differs from the advertised SSL authority; it now uses
  `CapsHandlers.BaseURL`;
- folder type 55 (`FT_MARKETPLACE_VERSION`) could be set by a retype but was then refused on delete; deletion now
  uses the same unprotected-type set.

**Live check (no viewer).** A Ferrobot scenario on a local four-region SQLite grid set favorite and thumbnail on a
folder and an item through PATCH, read them back through AIS, `FetchInventory2` and `FetchInventoryDescendents2`,
logged out and in, read them again, then cleared them: 23 of 23 steps passed in two runs; develop refuses the PATCH
(400). The inventory store gained both columns on its tables. The regression suite (moves, sessions, content,
people, avatar, land, load) showed no change attributable to AIS.

**Viewer verification is pending.** Use `A5-LIVE-CHECKLIST.md` on a local test grid, recording the exact viewer
build. Include empty-cache inventory/library fetch, outfit changes, permissions/sale settings,
create/copy/delete/purge, all thumbnail workflows, favorites, relog/restart, folder types, orphan recovery and
archive round trips. Keep the feature opt-in and issue #69 open until that evidence exists.
