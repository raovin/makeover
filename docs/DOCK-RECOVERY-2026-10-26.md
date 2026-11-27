# Dock disappearance and recovery, October 26

The user reported that the Dock had disappeared. The installed Dock was still
running (PID 18172), but its status was `NativeTaskbar` with the error
`Dock work-area reservations were not restored within five seconds.` An explicit
request to return to Dock repeated that failure.

Restarting Dock alone did not recover it. The replacement remained in a transition
longer than five seconds, and a graceful exit request to the original process had
also failed to complete within eight seconds. Restarting Explorer allowed the
transition to finish; a subsequent Dock request succeeded. A desktop capture
confirmed the visible Dock and the restored bottom work area. No installed files,
pin settings, or Windows taskbar preferences were changed.

The evidence points to an Explorer/AppBar interaction stall. The exact native call
was not captured, so this is a recovery, not a confirmed permanent fix.
`SHAppBarMessage` and taskbar `ShowWindow` calls run synchronously on the UI thread.
The controller checks its five-second limit only after surface operations return;
it cannot interrupt a blocked native call. Independent read-only review confirmed
this limitation. A suspected cached `Screen` issue was not established.

The first profile after recovery caught a visible Explorer taskbar behind Dock;
the desktop capture showed Dock correctly placed. Retain this failed observation
alongside the later checks. Evidence is under `qa/dock-missing-20261026`, including
status responses, profile output, and before/after captures.

After recovery settled, the preflight passed with live audio omitted. The final
live profile (`profile-acceptance.txt`) passed in Dock mode with one resident Dock
process, PID 47496. An overlapping diagnostic sample also caught a temporary
test process and is retained as failed evidence; acceptance used a subsequent
profile with no component tests running.

For a recurrence, collect phase timings around surface preparation, taskbar
visibility, and AppBar registration/positioning, plus fresh monitor work-area
values before fallback. Increasing the timeout alone would not address a blocked
synchronous operation. Any implementation change needs staged tests, independent
review, and the existing interactive promotion workflow.
