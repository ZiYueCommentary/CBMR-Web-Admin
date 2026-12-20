# CBMR Web Admin — Feature Table

**All staff** means Main Admin, Regular Admin, Patroller, and Operator. **Moderation staff** means Main Admin, Regular Admin, and Patroller. **Full admins** means Main Admin and Regular Admin. **Players** means people using the game, not web portal accounts.

| Area | Feature | What it does | Who can use it |
| --- | --- | --- | --- |
| Web · Home | Portal overview | Shows the portal version and the time zone used by the portal. | Visitors and all staff |
| Web · Home | Server status and version | Shows known server status and game plugin version. Warns about a version mismatch when detected. | All staff |
| Web · Portal | Connection warning | Indicates when the portal is not connected to the game server. | Visitors and all staff |
| Web · Portal | About | Opens the project's public repository from the portal. | Visitors and all staff |
| Web · Account access | Sign in and out | Sign in with a staff account, optionally stay signed in, and sign out across tabs sharing that sign-in. A role or password change, or account deletion, invalidates that account's existing sign-ins. The sign-in form can reveal or hide the password as you type. | Staff account holders |
| Web · Account access | Access and error messages | Explains account lockout, access denial, or an application error when applicable. | Visitors and all staff |
| Web · User Settings | Portal language and time zone | Click your username in the left sidebar to choose the portal interface language and the time zone used for time displays and inputs. Both use the browser's settings by default, and the time zone selector names the detected browser time zone. | All staff |
| Web · Central Console | Server-wide broadcast | Sends a titled message to players through in-game chat. | All staff |
| Web · Central Console | Private player notice | Sends a titled chat message to one selected online player. | Moderation staff |
| Web · Central Console | Player warning | Sends a warning to an online player. Full admins can also address a warning by SteamID without requiring the player to be online. | Moderation staff; SteamID entry for full admins only |
| Web · Central Console | Player notice language | Chooses English or Simplified Chinese for the server's built-in player-facing messages. | Full admins |
| Web · Central Console | Elevator repair | Opens the relevant doors to restore elevator access. | All staff |
| Web · Central Console | Dropped-item cleanup | Clears uncollected items from the map. | All staff |
| Web · Central Console | Normal restart | Disconnects players with a supplied reason and requests a server restart. | Full admins and Operators |
| Web · Central Console | Force restart | Relaunches the game server when needed. Can also work after a disconnection if the portal already has the necessary server details. | Full admins and Operators |
| Web · Map | 2D facility connectivity map | Displays underground rooms by `(X, Z)` plane coordinates colored by zone (EZ / HCZ / LCZ), adjacent room connections with door status markers, and live player positions and headings with search, pan, and zoom, while separating the surface (`gate_a` + `gate_b` or `gate_a_b`) and separate dimensions (`dimension_106`, `dimension_1499`) into dedicated sections. On phones and tablets, drag with one finger to pan, pinch to zoom, and tap to select. Selecting a player opens kick, ban, mute, DM, and warning controls; selecting a room shows its players and connected rooms. Selecting a door marker opens a sidebar panel with its connected rooms, current state, and controls to open, close, lock, or unlock available, unbroken doors; these actions are audit logged. Only one room, door, or player can be selected at a time. | Main Admin, Regular Admin, Patroller |
| Web · Players | Online player list | Shows the online count and players' names and SteamIDs. | Moderation staff |
| Web · Players | Kick an online player | Removes an online player from the current session. A direct kick is not itself a ban. | Moderation staff |
| Web · Players and Central Console | Ban a player | Blocks joining until the ban expires or is revoked. Full admins can ban by SteamID; Patrollers can only ban online players and cannot set a permanent ban or one longer than seven days. | Moderation staff, with the stated limits |
| Web · Players and Central Console | Mute a player | Blocks text chat, voice chat, or both, temporarily or permanently. Full admins can mute by SteamID; Patrollers can mute online players. | Moderation staff, with the stated limits |
| Web · Banned Players | Ban history | Searches, sorts, and pages through active, expired, and revoked bans. | Full admins; Patrollers see their own bans only |
| Web · Banned Players | Edit or revoke a ban | Updates an active ban's reason or end time, or lifts the ban. | Full admins; Patrollers manage their own bans only |
| Web · Muted Players | Mute history | Shows active, expired, and revoked text and voice mutes. | Full admins; Patrollers see their own mutes only |
| Web · Muted Players | Edit or lift a mute | Changes the reason or end time of a mute that has not been revoked, even if it expired. Active mutes can also be lifted. | Full admins; Patrollers manage their own mutes only |
| Web · Chat | Recent player chat | Follows recent player text messages and reverses their time order. The view is not a full transcript and cannot send messages. | Moderation staff |
| Web · Reports | Report queue | Switches between pending and handled reports; filters by reporter, reported player, or time range, with sorting and pagination. | Moderation staff |
| Web · Reports | Reply with a decision | Accepts or rejects a report and sends a private reply to the reporter, or queues the reply if the reporter is offline. | Moderation staff |
| Web · Reports | Review a handled report | Revisits a decision, submits a review reply, or checks the current reply and its delivery status. | Moderation staff |
| Web · Reports | Report alerts | Shows the pending-report count in the sidebar. A toggle in the top bar next to About turns portal alerts and sound for pending and new reports on or off. | Moderation staff |
| Web · Announcements | Publish a join announcement | Creates a titled notice with an expiration date or no expiration. Unread notices are shown when a player joins. | Full admins |
| Web · Announcements | Browse and edit notices | Searches and pages through announcements, checks expiration, and edits active notices. An edit can be sent again to previous readers. | Full admins |
| Web · Announcements | Expire a notice early | Immediately stops future display of an active notice, including one with no scheduled expiry. The notice and its readership remain available in the expired list. | Full admins |
| Web · Announcements | Announcement readership | Shows which players have been shown an announcement. It does not certify that they read it. | Full admins |
| Web · Game Votes | Active and past votes | Shows votes in progress, historical results, and vote details. Kick votes show the initiator's stored SteamID alongside their name. Ended votes support pagination with configurable page size and filtering by type, result, search text (including initiator SteamID), and end time range. | Full admins |
| Web · Game Votes | View opinion-poll voters | Opens separate For and Against tabs from the poll details, each with a vote count and a list of player names and SteamIDs. Old ballots without names show only their SteamIDs. | Full admins |
| Web · Game Votes | Create a yes/no poll | Sets a question, optional description, and deadline, then starts without a second confirmation. Can announce the poll when it starts, show it to eligible players on join, or announce accepted ballots in chat (off by default). | Full admins |
| Web · Game Votes | Resolve a vote early | Force-passes or rejects an active kick vote, or closes an active poll before its deadline. | Full admins |
| Web · Game Votes | Configure kick voting | The checkbox above the **Kick votes** group controls whether players can start kick votes (on by default), without ending any active kick vote. Turning it off locks the group's controls without clearing their values: vote duration, initiation cooldown, participation and approval thresholds, temporary rejoin ban length, and whether new kick votes announce accepted ballots in chat (on by default). Saves settings without a second confirmation. | Full admins |
| Web · Admin Notes | Steam account notes | Searches, creates, edits, and deletes notes that group known Steam accounts under a player. | Moderation staff |
| Web · Admin Notes | Player behavior notes | Records and manages player behavior incidents, including the time and details. The SteamID is optional. | Moderation staff |
| Web · Audit Log | Administrative audit | Reviews administrative actions and sign-in events. New entries include private announcement, broadcast, join notice, and poll text, plus warning, ban, and mute reasons. The log supports filtering, sorting, and pagination. | Full admins |
| Web · Audit Log | Player session history | Finds joins and departures by player or event details and dates, with names, SteamIDs, IP addresses, and times. | Full admins |
| Web · Accounts | Manage staff accounts | Creates, edits, deletes, and assigns roles to staff accounts. A Main Admin cannot demote themselves, and at least one Main Admin must remain. | Main Admin only |
| Web · Accounts | Manage staff passwords | Generates a password when creating or editing an account and resets an existing account's password when needed. | Main Admin only |
| Game · Communication | Receive a broadcast | Sees server-wide staff messages in game chat. | Online players |
| Game · Communication | Receive a private notice | Sees an in-game notice addressed only to that player. | The selected online player |
| Game · Communication | Read join announcements | Sees unread and unexpired notices as pop-ups when joining. A notice is marked read when shown. | Joining players |
| Game · Moderation | Receive warnings | Receives a private staff warning while online or after returning if it could not be delivered immediately. | Warned players |
| Game · Moderation | Ban and mute enforcement | Blocks banned players from joining and restricts text or voice for muted players. Text-muted players can receive a private reason and time-remaining notice. | Affected players |
| Game · Reports | Submit a private report | Uses `/report` to select another player and enter a reason. Works even while text-muted; submissions have a per-player cooldown. | Players |
| Game · Reports | Receive a report decision | Receives a private reply or review result immediately if online, or after rejoining if offline. | The reporting player |
| Game · Voting | Start a kick vote | Uses `/kick` to select an online target and enter a reason. Only one kick vote can run at once, with a cooldown per initiator. If starting kick votes is disabled, the command sends a private notice instead of opening a dialog. | Eligible players |
| Game · Voting | Find an available poll | Uses `/polls` to see an available poll. Players can also see a poll on joining if the admin enabled that option. | Eligible players |
| Game · Voting | Cast a ballot | Uses `/vote yes` or `/vote no` to vote on the item shown in the top-right HUD without taking over the mouse. After an accepted ballot, the opinion poll hides for that player, while a kick vote stays visible. Voting commands remain available while text-muted. A background worker records each eligible player's ballot once without blocking the game thread on the database. | Eligible players |
| Game · Voting | Public ballot announcements | Only when enabled for that vote, game chat shows the player's name and choice after each accepted ballot. The HUD and any poll start broadcast warn players before voting. The portal details show whether this is enabled. Rejected and duplicate ballots are not announced. | Online players |
| Game · Voting | Kick-vote outcome | A successful vote removes the target if they are still online and temporarily prevents them from rejoining. The ban reason and kick message append `（玩家强制退场投票）` to the player's reason. Poll results do not punish players. | Players participating in the vote and its target |
