# MySQL RegionStore upgrades to version 74

Back up the region database before starting the upgraded region process. MySQL may rebuild the prims table when widening its columns. Allow time and free space for this operation. A rollback that requires the earlier schema needs the pre-upgrade backup.

NGC version 71 added parcel lookup indexes and version 72 added task inventory thumbnails. Some downstream installations used versions 71 to 73 for their own steps instead: larger keyframe-motion blobs, four-byte hover text, and the experience and sit-target columns. Steps 73 and 74 check the live schema before each change, so they are safe on either history:

- Step 73 adds `primitems.experienceID`, `prims.SitTargetActive` and `primitems.thumbnailID` where they are missing.
- Step 74 adds `primitems.thumbnailID` again where it is still missing (a database stamped 73 by the other history skips step 73), converts `prims.Name`, `Text`, `Description`, `SitName` and `TouchName` to utf8mb4, widens `KeyframeMotion` to MEDIUMBLOB unless it is already MEDIUMBLOB or LONGBLOB, and creates the parcel indexes where no index leads with `land.RegionUUID` or `landaccesslist.LandUUID`.

After startup, check that the `migrations` table shows RegionStore 74, that the five prim text columns are utf8mb4, that keyframe motion accepts at least 65,536 bytes, and that the two parcel indexes exist. No region configuration option is required.

## If a step stops part way

The migration runner records a step as done once it has run, even if one of its statements failed, and does not retry it. A failure in step 74 (for example the server running out of disk space while rebuilding prims) can therefore leave later statements in that step unapplied while the database already shows 74. To recover, fix the cause, restore the backup if the data is in doubt, then set the RegionStore row in `migrations` back to 73 and start the region again: every statement in step 74 checks the schema first, so running it again only applies what is missing.

Step 74 repeats the three column checks from step 73 in case a previous upgrade stopped partway through. It converts only prim text columns still using an older character set, retaining their declared widths, nullability, defaults and comments.
