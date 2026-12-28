/*
 * From HalcyonGrid/phlox (Source/Halcyon.Phlox/VM/PostedEvent.cs, commit e805a56).
 * Licence: Apache License 2.0, see ThirdPartyLicenses/Phlox.txt.
 * Modified 2026 by Legion Builds.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using InWorldz.Phlox.Types;

namespace InWorldz.Phlox.VM
{
    public class PostedEvent
    {
        public const int NO_TRANSITION = -1;

        public SupportedEventList.Events EventType;
        public object[] Args;
        public DetectVariables[] DetectVars;
        public int TransitionToState = NO_TRANSITION;

        /// <summary>
        /// Invoked exactly once by the scheduler when this event is DONE with - its handler
        /// finished, or it was dropped (no handler, script disabled, queue full, script not loaded,
        /// terminated). Not serialized. on_damage is the one SL event the region waits on.
        /// </summary>
        public Action Completed;

        /// <summary>
        /// The scheduler's count when an object event was handed to a pool thread on its way here; 0 for one posted
        /// directly. The script's queue may be cleared in between, by a state change or a reset, and then the event goes
        /// with the rest. Never serialized.
        /// </summary>
        public long PostedAt;

        /// <summary>
        /// A dataserver answer to a request that another script of the prim made, decided when it is posted. The
        /// scheduler queues such an answer only while the script's queue is under half its limit. Never serialized: a
        /// restored event is not marked.
        /// </summary>
        public bool AnswersOtherScript;

        /// <summary>
        /// A touch_start or touch_end whose change to the script's touch state (the touch() repeat) has been made. The
        /// scheduler makes it once: when the event arrives, or, for one queued without it (a script held for a
        /// crossing, a restored queue), when it is taken from the queue. Never serialized: a restored event is not
        /// marked.
        /// </summary>
        public bool TouchStateApplied;

        /// <summary>
        /// A touch() that was checked against the script's touch state when it arrived and was kept: it came before any
        /// touch_end that arrives after it, so it keeps its place in the script's queue and runs when taken. A touch()
        /// queued without that check (a script held for a crossing, a restored queue) is checked when it is taken.
        /// Never serialized.
        /// </summary>
        public bool TouchCheckedOnArrival;

        public void SignalCompleted()
        {
            Action c = Completed;
            Completed = null;
            c?.Invoke();
        }

        public void Normalize()
        {
            if (Args != null)
            {
                for (int i = 0; i < Args.Length; i++)
                {
                    object obj = Args[i];

                    object[] objarr = obj as object[];
                    if (objarr != null)
                    {
                        Args[i] = new LSLList(objarr);
                    }
                }
            }
        }
    }
}
