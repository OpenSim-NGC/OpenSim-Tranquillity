# Prim-to-prim email across simulators

Scripts can send to `<recipient-prim-uuid>@lsl.opensim.local` or the existing `@lsl.secondlife.com` alias. A receiver handles the LSL `email` event and calls `llGetNextEmail` to read its queue. A script can reply to the sender address carried by the event. If the region uses a custom `internal_object_host`, configure the same value on each participating simulator.

## Enable shared mailboxes

1. Build and install the patched region server on both ends. The distribution includes changes to the CoreModules and Region.Framework assemblies.
2. Create a dedicated private MySQL database for this grid. Apply `config-include/object-mail.mysql.sql` once using the schema administrator. Give the simulator account SELECT, INSERT, UPDATE and DELETE access to the two mail tables. Use the grid's protected database connection and credentials.
3. In the private region configuration, select `DefaultEmailModule` via `[Startup] emailmodule`. In `[SMTP]`, set `enabled = true`, `enableEmailToExternalObjects = true`, and set `ObjectMailConnectionString` to the private database connection string. Use the same database on both regions. Set `enableEmailToSMTP = false` if only prim mail is wanted. Regions already using Internet email can retain their SMTP settings.
4. Restart the participating simulators through their normal region agent. For an in-world check, put a receiving script on one region and a sender on another simulator process. Send to the receiving prim's UUID, then reply to the sender address supplied by the event. Check the subjects, message bodies and sender identities on both objects.

With no shared connection configured, the module uses its original process-local queues. Shared mode stores local and remote mail in the same queue, so each prim has one delivery order and one remaining-message count. Old and unconfigured simulators can exchange mail only within their own processes. Each grid needs its own database.

A prim gets a mailbox when one of its scripts first has an `email` event, and keeps it until the last such script is removed from the prim. Changing state does not remove it: mail sent while the script is in a state without an `email` event waits in the queue, as in Second Life. The shared queue accepts mail for registered mailboxes, up to 50 messages per prim. The oldest message matching both filters is returned. An empty sender or subject matches any value in that field. Messages expire after 30 minutes. Listener removal and normal simulator shutdown clear the corresponding mailboxes. Following an unclean shutdown, stale mailbox leases expire after a day. This transport is intended for communication between active objects. Updaters that require confirmation should exchange an application-level acknowledgement.

Configured shared delivery depends on database availability. Each polling script with a registered mailbox performs a database lookup. Choose polling intervals appropriate to the application. Database failures produce a rate-limited `[EMAIL]` warning. To roll back shared mode, remove the private connection setting and restart both simulators. Existing scripts then use the process-local queue.

## Trust model

Every simulator that shares the database is trusted equally. A mailbox row names the simulator that currently holds the prim, and registering a prim moves its row to the registering simulator, which is how mail follows an object that crosses to a region on another process. Any process with the database credentials can therefore claim any prim's mailbox and read or delete its mail, and can insert mail with any sender. Give the credentials only to the simulators of one grid, use a database that holds nothing else, and do not use shared object mail between grids or with simulators run by other people. The sender address carried in mail is what the sending simulator says it is; a script that acts on mail should check the sender against what it expects.
