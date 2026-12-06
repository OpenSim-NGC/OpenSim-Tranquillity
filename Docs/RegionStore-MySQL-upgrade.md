# MySQL RegionStore upgrades from versions 71 and 72

Back up the region database before starting the upgraded region process. MySQL may rebuild the prims table when widening its columns. Allow time and free space for this operation. A rollback that requires the earlier schema needs the pre-upgrade backup.

NGC version 71 added parcel lookup indexes. Some downstream installations used version 71 for larger keyframe-motion blobs and four-byte hover text. Step 72 supplies missing experience and sit-target columns. Step 73 checks the actual prim column types and leading parcel index columns before applying each change. An existing MEDIUMBLOB or LONGBLOB meets the motion-data requirement.

The target is RegionStore 73. After startup, verify that prim hover text is utf8mb4, keyframe motion accepts at least 65,536 bytes, and that land.RegionUUID and landaccesslist.LandUUID are leading index columns. No region configuration option is required.
