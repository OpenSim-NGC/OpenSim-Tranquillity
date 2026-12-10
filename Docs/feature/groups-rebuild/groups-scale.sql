-- Groups on a grid: how big, how clean, how slow. Every statement here only reads.
-- Used by ROLLOUT-groups-v2.md in this folder.
-- Run as a read-only MySQL user, against the database that holds the groups tables.
-- Part A is for Groups V2 (os_groups_* tables, the Robust Groups service).
-- Part B is for XmlRpcGroups (the Flotsam PHP server's os* tables). Run the part whose tables exist:
SHOW TABLES LIKE 'os_groups_%';
SHOW TABLES LIKE 'osgroup%';

-- ===================================================================== Part A: Groups V2 (os_groups_*)

-- A1. Sizes
SELECT (SELECT COUNT(*) FROM os_groups_groups)          AS `groups`,
       (SELECT COUNT(*) FROM os_groups_membership)      AS memberships,
       (SELECT COUNT(DISTINCT PrincipalID) FROM os_groups_membership) AS members,
       (SELECT COUNT(*) FROM os_groups_roles)           AS roles,
       (SELECT COUNT(*) FROM os_groups_rolemembership)  AS role_memberships,
       (SELECT COUNT(*) FROM os_groups_notices)         AS notices,
       (SELECT COUNT(*) FROM os_groups_invites)         AS invites;

-- A2. The 25 biggest groups (member list cost is about 2 queries per member)
SELECT g.Name, COUNT(*) AS members
FROM os_groups_membership m JOIN os_groups_groups g ON g.GroupID = m.GroupID
GROUP BY m.GroupID, g.Name ORDER BY members DESC LIMIT 25;

-- A3. Group size distribution
SELECT CASE WHEN n < 10 THEN '1-9' WHEN n < 100 THEN '10-99' WHEN n < 1000 THEN '100-999'
            WHEN n < 5000 THEN '1000-4999' ELSE '5000+' END AS size, COUNT(*) AS `groups`
FROM (SELECT GroupID, COUNT(*) n FROM os_groups_membership GROUP BY GroupID) t
GROUP BY size ORDER BY MIN(n);

-- A4. Groups per avatar (each costs about 4 queries at every region arrival)
SELECT n AS groups_joined, COUNT(*) AS avatars
FROM (SELECT PrincipalID, COUNT(*) n FROM os_groups_membership GROUP BY PrincipalID) t
GROUP BY n ORDER BY n DESC LIMIT 25;

-- A5. Roles per group (the viewer allows 10)
SELECT g.Name, COUNT(*) AS roles FROM os_groups_roles r JOIN os_groups_groups g ON g.GroupID = r.GroupID
GROUP BY r.GroupID, g.Name ORDER BY roles DESC LIMIT 10;

-- A6. Notices: how many, how old, which groups post most (retention is a hard-coded 14 days)
SELECT COUNT(*), FROM_UNIXTIME(MIN(TMStamp)) AS oldest, FROM_UNIXTIME(MAX(TMStamp)) AS newest FROM os_groups_notices;
SELECT g.Name, COUNT(*) AS notices FROM os_groups_notices n JOIN os_groups_groups g ON g.GroupID = n.GroupID
GROUP BY n.GroupID, g.Name ORDER BY notices DESC LIMIT 10;

-- A7. Hypergrid members (stored as "uuid;home-uri;name", not a bare UUID)
SELECT COUNT(*) AS foreign_memberships, COUNT(DISTINCT PrincipalID) AS foreign_members
FROM os_groups_membership WHERE LENGTH(PrincipalID) > 36;

-- A8. Integrity: each count should be 0
SELECT 'membership without group' AS problem, COUNT(*) FROM os_groups_membership m
  LEFT JOIN os_groups_groups g ON g.GroupID = m.GroupID WHERE g.GroupID IS NULL
UNION ALL SELECT 'role membership without membership', COUNT(*) FROM os_groups_rolemembership r
  LEFT JOIN os_groups_membership m ON m.GroupID = r.GroupID AND m.PrincipalID = r.PrincipalID WHERE m.GroupID IS NULL
UNION ALL SELECT 'role membership without role', COUNT(*) FROM os_groups_rolemembership r
  LEFT JOIN os_groups_roles ro ON ro.GroupID = r.GroupID AND ro.RoleID = r.RoleID WHERE ro.RoleID IS NULL
UNION ALL SELECT 'group with no members', COUNT(*) FROM os_groups_groups g
  WHERE NOT EXISTS (SELECT 1 FROM os_groups_membership m WHERE m.GroupID = g.GroupID)
UNION ALL SELECT 'group with no owner', COUNT(*) FROM os_groups_groups g
  WHERE NOT EXISTS (SELECT 1 FROM os_groups_rolemembership r WHERE r.GroupID = g.GroupID AND r.RoleID = g.OwnerRoleID)
UNION ALL SELECT 'member outside the Everyone role', COUNT(*) FROM os_groups_membership m
  WHERE NOT EXISTS (SELECT 1 FROM os_groups_rolemembership r WHERE r.GroupID = m.GroupID AND r.PrincipalID = m.PrincipalID
                    AND r.RoleID = '00000000-0000-0000-0000-000000000000')
UNION ALL SELECT 'title role the member does not hold', COUNT(*) FROM os_groups_membership m
  WHERE m.SelectedRoleID <> '00000000-0000-0000-0000-000000000000'
    AND NOT EXISTS (SELECT 1 FROM os_groups_rolemembership r WHERE r.GroupID = m.GroupID AND r.PrincipalID = m.PrincipalID
                    AND r.RoleID = m.SelectedRoleID)
UNION ALL SELECT 'active group the avatar is not in', COUNT(*) FROM os_groups_principals p
  WHERE p.ActiveGroupID <> '00000000-0000-0000-0000-000000000000'
    AND NOT EXISTS (SELECT 1 FROM os_groups_membership m WHERE m.GroupID = p.ActiveGroupID AND m.PrincipalID = p.PrincipalID)
UNION ALL SELECT 'stale invites (over 2 weeks)', COUNT(*) FROM os_groups_invites WHERE TMStamp < NOW() - INTERVAL 2 WEEK;

-- A9. Parcels owned by or set to a group that no longer exists (issue #60). Needs the region database;
--     run there if it is a separate schema.
SELECT COUNT(*) AS parcels_with_missing_group FROM land l
WHERE l.GroupUUID <> '00000000-0000-0000-0000-000000000000'
  AND NOT EXISTS (SELECT 1 FROM os_groups_groups g WHERE g.GroupID = l.GroupUUID);

-- A10. Table sizes
SELECT table_name, table_rows, ROUND((data_length + index_length) / 1048576, 1) AS mb
FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name LIKE 'os_groups_%';

-- A11. Slow queries. Needs performance_schema on (it is by default on MySQL 5.7+ and MariaDB 10.5+ when enabled).
--      Shows the groups statements that cost the most total time since the server started.
SELECT LEFT(DIGEST_TEXT, 160) AS statement, COUNT_STAR AS calls,
       ROUND(SUM_TIMER_WAIT / 1e12, 1) AS total_s, ROUND(AVG_TIMER_WAIT / 1e9, 2) AS avg_ms,
       SUM_ROWS_EXAMINED AS rows_examined
FROM performance_schema.events_statements_summary_by_digest
WHERE DIGEST_TEXT LIKE '%os_groups%' OR DIGEST_TEXT LIKE '%`GridUser`%'
ORDER BY SUM_TIMER_WAIT DESC LIMIT 20;

-- A12. How the hottest lookups are planned (replace the ids with a real big group and one of its members).
EXPLAIN SELECT * FROM os_groups_rolemembership WHERE GroupID = 'GROUP-ID' AND PrincipalID = 'MEMBER-ID';
EXPLAIN SELECT * FROM os_groups_membership WHERE GroupID = 'GROUP-ID';
EXPLAIN SELECT * FROM os_groups_groups WHERE ShowInList = 1 AND (Name LIKE '%test%');

-- ===================================================================== Part B: XmlRpcGroups (Flotsam PHP)

SELECT (SELECT COUNT(*) FROM osgroup) AS `groups`,
       (SELECT COUNT(*) FROM osgroupmembership) AS memberships,
       (SELECT COUNT(DISTINCT AgentID) FROM osgroupmembership) AS members,
       (SELECT COUNT(*) FROM osrole) AS roles,
       (SELECT COUNT(*) FROM osgrouprolemembership) AS role_memberships,
       (SELECT COUNT(*) FROM osgroupnotice) AS notices,
       (SELECT COUNT(*) FROM osgroupinvite) AS invites;

SELECT g.Name, COUNT(*) AS members FROM osgroupmembership m JOIN osgroup g ON g.GroupID = m.GroupID
GROUP BY m.GroupID, g.Name ORDER BY members DESC LIMIT 25;

SELECT n AS groups_joined, COUNT(*) AS avatars
FROM (SELECT AgentID, COUNT(*) n FROM osgroupmembership GROUP BY AgentID) t GROUP BY n ORDER BY n DESC LIMIT 25;

SELECT 'membership without group' AS problem, COUNT(*) FROM osgroupmembership m
  LEFT JOIN osgroup g ON g.GroupID = m.GroupID WHERE g.GroupID IS NULL
UNION ALL SELECT 'group with no owner', COUNT(*) FROM osgroup g
  WHERE NOT EXISTS (SELECT 1 FROM osgrouprolemembership r WHERE r.GroupID = g.GroupID AND r.RoleID = g.OwnerRoleID)
UNION ALL SELECT 'group with no members', COUNT(*) FROM osgroup g
  WHERE NOT EXISTS (SELECT 1 FROM osgroupmembership m WHERE m.GroupID = g.GroupID);

SELECT table_name, table_rows, ROUND((data_length + index_length) / 1048576, 1) AS mb
FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name LIKE 'os%group%';
