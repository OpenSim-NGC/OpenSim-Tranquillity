/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

/*
 * The operations the region module needs from the non-spatial session engine, so the engine can run
 * in the region process (NonSpatialVoiceSessionEngine over an in-memory store) or behind the grid
 * session service (GridNonSpatialSessions). Sessions returned by Get, GetByRoomKey and the outcomes are
 * for reading: the in-process engine hands back its live objects, the grid client hands back copies.
 */
using System.Collections.Generic;
using OpenMetaverse;

namespace osWebRtcVoice.NonSpatial
{
    public interface INonSpatialSessions
    {
        /// <summary>
        /// The session, for reading. <paramref name="agent"/> is who is asking: through the grid service the
        /// call's credential is in the copy only when that agent is a member of the session or was invited
        /// to it. The in-process engine holds the credential itself and ignores it.
        /// </summary>
        NonSpatialVoiceSession Get(UUID sessionId, UUID agent = default);

        /// <summary>
        /// As <see cref="Get(UUID, UUID)"/>, and says whether a null result is because the store could not be
        /// reached (no answer, a timeout, a refused connection or an open breaker) rather than because it holds
        /// no such session. The in-process engine always answers.
        /// </summary>
        NonSpatialVoiceSession Get(UUID sessionId, UUID agent, out bool unavailable);

        NonSpatialVoiceSession GetByRoomKey(string roomKey, UUID agent = default);

        /// <summary>
        /// As <see cref="GetByRoomKey(string, UUID)"/>, and says whether a null result is because the store could not
        /// be reached rather than because it holds no such session.
        /// </summary>
        NonSpatialVoiceSession GetByRoomKey(string roomKey, UUID agent, out bool unavailable)
        {
            unavailable = false;
            return GetByRoomKey(roomKey, agent);
        }

        SessionOutcome Redial(UUID sessionId, UUID caller, UUID peer, UUID originRegion);

        SessionOutcome Start(NonSpatialSessionType type, UUID creator, UUID otherOrOwner,
                             UUID tempSessionId, UUID originRegion, int requestedCap = 0);

        SessionOutcome StartAdhoc(UUID creator, UUID tempSessionId, UUID originRegion,
                                  IReadOnlyList<UUID> invitees = null, int requestedCap = 0);

        SessionOutcome CheckInviteCount(UUID sessionId, UUID inviter, IReadOnlyCollection<UUID> asked);

        SessionOutcome Invite(UUID sessionId, UUID inviter, UUID invitee);

        SessionOutcome Accept(UUID sessionId, UUID agent, UUID originRegion, string viewerSession = null);

        SessionOutcome MarkPresent(UUID sessionId, UUID agent, UUID originRegion, string viewerSession = null);

        SessionOutcome Decline(UUID sessionId, UUID agent);

        SessionOutcome Depart(UUID sessionId, UUID agent, DepartureReason reason);

        SessionOutcome LeaveChat(UUID sessionId, UUID agent);

        IReadOnlyList<NonSpatialVoiceSession> DepartByViewerSession(UUID agent, string viewerSession, DepartureReason reason);

        IReadOnlyList<NonSpatialVoiceSession> DepartAll(UUID agent, DepartureReason reason);

        SessionOutcome AdoptRemoteRing(UUID groupId, string carriedRoomKey, string token, int cap,
                                       UUID creator, IEnumerable<UUID> alreadyRung,
                                       NonSpatialSessionType type = NonSpatialSessionType.Group);

        /// <summary>
        /// True when the store itself says whether a ring is genuine (<see cref="VerifyRing"/>), so a region need not
        /// trust, or adopt anything from, a ring it received. False for the in-process engine, which can only adopt.
        /// </summary>
        bool StoreVerifiesRings { get; }

        /// <summary>
        /// Ask the store whether a ring received for <paramref name="target"/> is genuine, and use it up. Genuine means
        /// the session exists with the ring's type, its ring was sent, <paramref name="claimedCaller"/> holds a seat in it,
        /// the target was marked invited, and the target has not already used this ring. Nothing is created or changed
        /// except using the ring up. The session returned is as the target may see it, credential included.
        /// </summary>
        SessionOutcome VerifyRing(UUID sessionId, UUID target, UUID claimedCaller, NonSpatialSessionType type);

        /// <summary>
        /// True when the store keeps the key that signs a conference's text lines across region servers, so those
        /// regions need no shared secret. False for the in-process engine.
        /// </summary>
        bool StoreIssuesCarrierKeys { get; }

        /// <summary>
        /// The key a conference's text lines are signed with, for an agent who holds a seat in it; null for anyone
        /// else, for a session that is not a conference, and when the store could not be reached.
        /// </summary>
        string CarrierKey(UUID sessionId, UUID agent);

        /// <summary>
        /// Record a moderator's decision (a mute of one agent's voice or text, or of the whole call's voice). Whether the
        /// asker may moderate is decided by the caller. The outcome says whether the record changed.
        /// </summary>
        SessionOutcome Moderate(UUID sessionId, UUID by, ModerationOp op, UUID target, bool on,
                                string reason = null, System.TimeSpan? lifetime = null);

        /// <summary>
        /// Whether the agent has been removed from this call and is still barred, as the session stands now. Asked of a
        /// copy a region just read, so it costs no extra trip to the store.
        /// </summary>
        bool IsRemoved(NonSpatialVoiceSession session, UUID agent);

        /// <summary>
        /// The calls this region can list: every call when the record is held in the process, and the calls with a seat
        /// this region holds when it lives in the grid service. Copies, for reading.
        /// </summary>
        IReadOnlyList<NonSpatialVoiceSession> Listing();

        string IssueToken(UUID sessionId, UUID agent);

        /// <summary>As <see cref="IssueToken(UUID, UUID)"/>, and says whether a null result is because the store could not be reached.</summary>
        string IssueToken(UUID sessionId, UUID agent, out bool unavailable);

        void MarkInvited(UUID sessionId, IEnumerable<UUID> agents);

        bool TryTakeConferenceRequest(UUID agent);

        /// <summary>
        /// As <see cref="TryTakeConferenceRequest(UUID)"/>; when it answers false, <paramref name="unavailable"/> says
        /// the store could not be reached rather than that the agent's bucket is empty.
        /// </summary>
        bool TryTakeConferenceRequest(UUID agent, out bool unavailable)
        {
            unavailable = false;
            return TryTakeConferenceRequest(agent);
        }
    }
}
