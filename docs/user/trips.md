---
title: Plan and use Trips
---

# Plan and use Trips

Use a Trip to organize destinations, draw routes, carry travel notes and review
which planned Places you visited. Create and edit the plan in the web app, then
view it there or take it with you in [WayfarerMobile](mobile.md). You can also
[make limited changes to your own Trip on the phone](mobile.md#edit-your-own-trip)
while traveling.

## Review changes after importing a Trip

Updating an existing Trip from a file can put different stops or plans under
familiar names. Even if a note looks unchanged, it may now describe the wrong
stop. Wayfarer asks you to review older unsent Notes and Planning changes
before they can replace the imported information. Creating a separate Trip
leaves the original alone. Ordinary edits can continue without an import prompt.

1. Open **Review changes** in the updated web editor. Compare what is saved
   with what your change would keep, add or remove. Check the destination
   before applying or copying items.
2. Choose **Later** to keep your draft without sending it. When ready, choose
   **Use this comparison** where offered, then deliberately **Save**.
   Reviewing alone sends nothing. A further change may need another review.
3. If a stop or the whole Trip disappears, keep the draft. Copy your own
   text somewhere private if available. You can return through **My Trips**
   in the same browser and account. Discard only the draft you no longer want.
   Discard cannot undo a save already sent.

If a save may have gone through, use **Check server** or **Save Recovery**
before sending anything else. A successful earlier save may have been replaced
by the import. Check today's Trip separately.

**Before upgrading or reloading**, keep the old tab open. Copy unsent text
you may keep to a private place and verify your work in the updated editor
in the same browser and account. An older page may hold the only copy.
Do not clear site data to unlock saving. Keep the original device and its data
for [pending phone edits](mobile.md#edit-your-own-trip).

## Build a simple Trip

Open **Trips** from your name menu and choose **Create New Trip**. Give it a name
and save. New Trips are private. Add a description, tags or a cover image when
they help you recognize and organize the plan.

![Personal Trips list with create, import, view and edit actions](../images/user-trips.JPG)

A Trip contains four kinds of content:

| Item | Use it for |
| --- | --- |
| **Region** | Group related content, such as a city or one stage of a journey. |
| **Place** | A destination at one position, with a name, notes and optional marker styling. |
| **Area** | A polygon marking a zone, boundary or area of interest. |
| **Segment** | A journey from one saved Place to another, optionally through intermediate Places, with a route and travel information. |

Start with a Region, add two Places, then connect them with a Segment. Add more
detail as you need it. An Area in a Trip is planning content; it does not have the
privacy effect of a Timeline Hidden Area.

Trip Settings retains your draft and its original values in this browser if
another device changes an edited field. Use **Recover Trip save** to check the
result and compare your draft with current settings. If a field changed,
explicitly adopt the current comparison for that field before saving again.
Unrelated settings can still be saved independently. Use **Cancel / Reset**
to discard your local changes and return to the values shown by the editor.

## Check an unconfirmed Trip submission

For Trip creation, deletion, cloning, versioning, comparison, copying or KML
import, open **Save Recovery** from the signed-in menu and select **Check saved
result**. Use the same account and browser that submitted the action. You can
check the result after your role changes. If you still have access to the saved
Trip, choose **Edit Trip** to open it. Your newer drafts stay available for review.

If Wayfarer says it cannot include all required credits, no copy was created.
If the result is uncertain, keep checking the original submission. Once an
attempt can no longer run, a private copy might still exist. Review **My Trips**
before choosing **Acknowledge duplicate risk**. Cancel to keep the attempt on
hold. Confirming releases only that attempt after another account check. The
original outcome stays unknown. Creating another copy requires a separate
Clone confirmation.

![Save Recovery asking you to review My Trips](../images/clone-retired.png)

[Greek prompt](../images/clone-retired-el.png) ·
[Greek confirmation after release](../images/clone-released-el.png)

For Trip Settings, Region, Place, Area, Segment or Planning saves, open
**Recover Trip saves and drafts** in **My Trips** or use the recovery controls in
the Trip Editor. Select **Check server** for structure or Planning, or
**Recover Trip save** for Trip Settings. When asked, review the current values
and explicitly accept a new comparison before saving again.

For an unconfirmed KML import, keep the original browser tab open through recovery.
You can check the result after reloading the tab without selecting the file. To
retry an eligible submission from My Trips, use the recovery file selector to
choose a byte-identical copy of the original KML and confirm the retry.

## Adjust the sidebar

On desktops wider than 900 CSS pixels, the Trip Editor and map Viewer offer
**Sidebar width**: **Standard** (500px), **Half** (half the Trip workspace), and
**Full** (the whole workspace). Full stays inside Wayfarer. Choose another preset
or **Hide** to return to the map; **Show sidebar** restores your last open width.
The Viewer labels its floating Show action **MAP LEGEND**.

In the Viewer, Full and widths leaving less than 240px of map space overlay the
map. Route selection fits the retained map canvas; a nearly covering panel can
still obscure the route. **Hide** reveals the fitted route. Smaller map canvases
use smaller navigation margins so route fitting keeps usable width and height.

Drag the narrow right edge, marked by a small centered grip, for **Custom** width,
down to 420px. With the edge focused, use Left/Right for 20px steps,
Shift+Left/Right for 100px, Home for the
minimum, and End for the whole workspace. Escape cancels a drag. Each app remembers
its own width on this browser. A temporary smaller window does not overwrite your
preferred Custom width. Blocked browser storage still allows changes for this visit.

Layout changes keep your selected item, Notes and unsaved Editor forms. Save and
Cancel keep their usual meaning. Expanded Editor and map-work controls take priority;
returning to the docked editor restores your width. Compact stacks and phone drawers
keep their existing layouts. Embedded Viewers still start collapsed, and print
hides the panels and layout controls.

![Desktop Trip Viewer sidebar controls](../images/trip-sidebar-viewer.png)

![Desktop Trip Editor sidebar controls](../images/trip-sidebar-editor.png)

## Optional private dates and times

After saving an object, open its existing Trip settings, Region, Place, Area or
Segment editor and expand **Planning**. Choose **Add date**, use the date picker
or **Month only**, optionally add an end date or time, then **Save planning**.
Planning has its own save inside the editor, so ordinary Notes and route edits
remain independent. **Save settings & Continue/Exit** saves Trip settings, tags and
sharing; it does not save Planning or another editor's Notes/routes. Shared status
and exit confirmation include unsaved, pending and unconfirmed Planning.
Leaving Planning unused changes nothing about ordinary editing.

Saved values appear in the Planning summary. Open it again to refine an existing
entry without re-entering its date; **Add another date** keeps separate visits.
**More** offers an optional label, meaning, elapsed allocation or deliberately
unknown/flexible timing. You can leave all meanings unspecified. A period can have
only an end: set its start information to **Unspecified**. End means an endpoint,
not “leave by.” To remove saved planning, remove its entries and save planning.

Dates preserve their entered precision. Clock times may leave the zone unspecified
or explicitly use UTC/an IANA zone. Repeated clocks can remain unresolved or select
an occurrence offset. Removing finer precision asks before losing it. No device zone,
midnight, duration, attendance or travel meaning is filled in automatically.

Rough, incomplete and overlapping plans save normally. Parent dates do not restrict
child saves. Malformed dates, invalid zone clocks and provably reversed periods
reject without changing saved planning; the complete draft remains editable.
A conflict retains your draft and its original comparison. **Review current
comparison** explicitly adopts a fresh comparison while retaining your draft;
saving then replaces that object's complete planning, including all entries.

If a save cannot be confirmed, Wayfarer retains the attempt, draft and original
comparison in this browser for the same account. You can switch editors, reload,
or return through **My Trips**. Use **Check server** in Planning recovery to check
the earlier result and load current values. Overlapping saves stay paused while
the outcome is unconfirmed. When the current values differ, explicitly review
and adopt the new comparison before saving again.

If the target was deleted, use the retained draft to copy your Planning entries.
**Discard this Planning draft** requires confirmation and affects only that draft.
Pending attempts stay held until there is a known outcome. Exit protection stays
active while the editor has unresolved work.

Private Planning stays out of public URLs,
downloads or another user's copy. Dates written into ordinary Notes keep the
visibility of those Notes. Personal planning export/import uses [native v5 files](import-export.md#move-trip-plans).

## Read your Trip Schedule

Open your own Trip from **My Trips** and choose the calendar beside Read.
Schedule reads your saved Planning, including on a Trip you share. Visitors
and anyone opening the public link see Schedule only if you approve a guide.

Start with ideas in **Flexible and undated** or **Unplanned**. As you add
dates, Schedule opens at the earliest Trip date, falling back to the earliest
date on its contents. A month without a day opens Month. Select any day, even
an empty one, or use **Go to** with a year, month or date such as
`2027`, `2027-08` or `2027-08-15`. Week scrolls through all 24 hours.
Expand **Week agenda** to read simultaneous or short activities in full.

A plan for August stays in **Planned for August** when you open August 15.
Only plans with a relevant day appear in that day's count. Times use the saved
local clocks. A derived end uses your allocation. A missing duration stays
unknown. Travel estimates remain separate from your schedule. Week shows
cross-zone departures and arrivals at their own local times. Either point
opens the same plan.

Search by name, Planning label or journey. The filter button adds object type,
precision and date filters. Select a match to see it highlighted, then use
**Back to results** to continue searching. Select an agenda item to go to the
original object. If Unassigned Places has no places, saved plans still appear
in Schedule with a note explaining why there is no sidebar link.
Close Schedule to return to the same map. Reopening on the
same page remembers your position and reads saved plans again.

![Month with activity counts and the selected day’s agenda](../images/trip-schedule-month.png)

[Overlapping activities in Week](../images/trip-schedule-week.png) ·
[Search with filters](../images/trip-schedule-search.png) ·
[Go to a date on a phone](../images/trip-schedule-phone-jump.png) ·
[Month-only and flexible plans on a phone](../images/trip-schedule-phone-context.png)

## Share a suggested itinerary

Open your public Trip in **View** and choose **Share Schedule**. Every Trip
starts **Hidden**. The map still opens first and Read keeps the story in its
original order. Sharing progress is a separate choice.

1. Choose **Relative days** to omit all times or **Relative days with times**
   to allow times. Search by name, private label or month and year
   (for example, August 2027). The number beside each private visit follows
   its saved order on that object, even during search. Compare zones, selected
   offsets and durations before choosing **Use current**. Check
   each local start or end time you want to show. Switching back to timed
   sharing requires fresh checks.
2. Choose **Preview all**. Review the whole result, including entries outside
   your search. The earliest selected date becomes Day 1. A museum on the
   10th and a ferry on the 12th appear on Days 1 and 3. Including an activity
   on the 9th moves them to Days 2 and 4. Check ordering before choosing
   **Confirm publication**.
3. Readers open Schedule beside Read. They can jump between days, search
   approved activities and open the corresponding objects. Stays and windows
   can span days. Month-only and undated suggestions have their own section.
   A flight across time zones shows departure and arrival separately.
   Arrival can fall on Day 1 even when departure is on Day 2.
   Readers see no Planning labels, calendar dates or bookings. Check ordinary
   public names, Notes and photos separately for details you want to keep private.

[Owner review](../images/trip-guide-review.png) · [Reader view](../images/trip-guide-reader.png) · [Phone](../images/trip-guide-phone.png)

Save private edits normally. **Private differences** is a quiet comparison.
**Review & sync** lets you reconsider every excluded activity, keep the old
approved timing even after clearing Planning, update just one visit or remove
it. A withheld time can remain different. If another tab changed the guide,
reopen review before confirming again. **Hide now** revokes the whole guide.

If a connection drops, reopen review to see current sharing. An earlier
change may still be unconfirmed. You can use **Hide now** to revoke sharing
even then. If the guide changed in the meantime, reopen review and check
the latest state before deciding again.

Renames and public images follow the live Trip. Losing a public object
removes its stops. For example, an Area moved to empty Unassigned Places
needs fresh approval after Places return. Recreating an object also requires
new approval. Making the Trip
private or replacing it by native import clears approval. Publishing the Trip
again requires a new selection. Copies, versions and combinations never
carry over approvals or add stops to a destination guide.

## See several Trips in My Schedule

Open your name menu and choose **My Schedule**. Day starts on your device's
local date. **Today** brings you back. Week starts near the current time
when today is selected. Saved clocks keep their original local times.

Open **Trips** and check one or more names to see them together. Use the
box above the list to find a Trip. Choose **All** to remove the Trip filter.
Search also matches Trip names. Combine it with a date, object type or
precision to narrow your results. Clear search to keep browsing that date.
Expand the separate collections below the agenda for loose ideas and
unplanned objects.

You can start reading while more Trips load. Counts can change until
**Complete** appears. If loading stops, you can still select a result
and return to the list. Choose **Retry** to load a fresh copy. A blank
day may still have activities while the list is incomplete.

Choose a result, then select its highlighted card to open the saved
occurrence in its Trip in a new tab. Allow pop-ups for Wayfarer if needed.
**Return to My Schedule** closes that tab. Your filters, selected date and
results stay in the original tab. If a match changed or disappeared,
reload the My Schedule page. Only the owner can use either schedule.

![Two Trips on the same day](../images/my-schedule-day.png)

[Choose several Trips](../images/my-schedule-filters.png) ·
[Day on a phone in dark mode](../images/my-schedule-phone.png)

## Check plan when it helps

Choose **Check plan** in the Web editor to review every current saved entry in
the Trip. **Check this entity only** limits the review to the open entity and
shows the rest as unassessed. Ordinary editing and saving never need a check or
warning acknowledgement.

Saved information produces results immediately: completed checks, definite or
possible mismatches, timing contradictions, estimate risks and Unknown appear
together. **Coverage and targeted check inputs** lists all saved entries, including
rough dates and explicitly excluded alternatives. Supply only what an unresolved
check needs, or choose **Leave unresolved/Skip**. Changing these inputs does not
change saved planning. Use the normal Planning form to save a durable refinement.

For context, explicitly choose the relevant parent windows. Their union retains
gaps: a visit from 10:30 to 11:30 against 10:00–11:00 is 30 minutes outside;
10:30–12:30 against 10:00–11:00 and 12:00–13:00 is 60 minutes outside. Parent
ownership itself is not a time constraint. Stay availability and planning windows
can overlap activities. A physical contradiction requires assessed presence,
incompatible locations and an explicit one-traveller premise.
Explicit zero-minute presence counts as a moment: equal moments or a moment inside
an occupied interval can conflict. An interval's end is exclusive; unknown dwell
remains Unknown.

For movement, select release → arrival entries and a relevant saved or manual
estimate. A Segment is optional and no route provider is called. Confirm whether
allowance/connection time is additional, already included in the selected estimate,
unnecessary or unknown. Account for each rest once; other saved activities are not
automatically deducted from this pair's gap. A 60-minute gap minus 30 minutes of
travel and 15 additional minutes leaves **15 minutes estimated slack**. A missing
estimate, dwell, necessary zone or connection remains Unknown. End is an endpoint,
not an arrival deadline. Estimates do not guarantee arrival or attention compatibility.

**Add Arrive by deadline for this check** supplies a separate structured target,
including for a destination with only an End. Results label saved **Intended
arrival** and check-only **Arrive by** separately. For release 11:00, intended
arrival 13:00, deadline 12:00 and 90 minutes travel with no extras, the deadline
has **30 minutes estimate risk** while the saved intention stays unchanged.
Change/remove the deadline here; minute precision and a resolved zone are needed
for elapsed comparison. It follows the same private setup rules below.

![Current source confirmation and check-only Arrive by input](../images/trip-check-arrival-deadline.png)

If you have drafts, choose **Save and check**, **Check saved version**, or **Return
to editing**. Saves use their existing protection; unconfirmed saves or later
typing remain unsaved and cannot become acknowledged facts merely by checking.
Later edits mark the displayed review stale.

The latest check setup can be reused on this device for the same owner and Trip.
**Using last inputs · review/change** shows reused and reopened assumptions.
Changed locations, route estimates, membership, clocks or rules reopen affected
questions. Source confirmation
shows current read-only anchors, mode, estimate and provenance from the check.
After choosing a new source, check saved version to load it before confirming
relevance. A further change reopens the assessment; your editor drafts remain
separate. A current-release what-if lasts at most 30 minutes on the same UTC day
and changes no planning, route estimate or observed history. **Clear latest private
inputs** removes the setup. Another owner/Trip cannot reuse it; it is never exported,
copied or publicly displayed. Cleared/unavailable device storage needs fresh inputs.

**Dismiss for this review** collapses a finding while retaining its count.
**Check again** recomputes and resurfaces persistent findings. Unknown and excluded
entries remain explicit; completed scoped checks never certify the whole Trip.
Mobile implementation and qualification remain owned by the mobile agents.

![Check plan partial results beside Unknown](../images/trip-check-plan-results.png)

![Explicit choice when drafts are unsaved](../images/trip-check-plan-drafts.png)

## Add Places and Areas

In the editor, select a Region and add a Place. Pick its position on the map or
enter coordinates, then give it a useful name. Add notes, an icon and a color to
make the plan easier to read. The **Wiki** action helps you look up related
Wikipedia articles.

Map search runs when you submit a search. Choose a result and review its position
before using it. Search sends the query to an external service: configured,
verified Geoapify when available under its usage guard, or public Nominatim in
the supported fallback cases. Do not put confidential information into a search.
See [Trip search and providers](location-providers.md#trip-search) for the choice
and failure rules. Manual Place entry always remains available.

For an Area, draw the polygon on the map, name it and add notes or styling. Use it
to show a park, neighborhood or boundary rather than as a route between points.

## Set the map view people start with

Pan or zoom the map in normal navigation mode to capture a proposed default view.
Open **Edit Trip** and use **Save & Continue** or **Save & Exit** to save it. Moving
the map alone does not save the Trip's default view. You can also enter the center
and zoom in Trip settings.

**Fit All**, **Recenter Saved Trip View**, **Focus Active Entity**, Place selection
and search previews help you navigate without changing that default-view draft.
Drawing an Area or editing a route also leaves it unchanged. **Cancel / Reset**
discards the settings draft without moving the map.

The editor URL can preserve your current map view when shared or reopened. Opening
such a link does not overwrite the Trip's saved default. If you move the map while
a settings save is underway, a newer view can remain unsaved; the editor stays
open when another save is needed.

## Connect Places with Segments

Choose saved Places for **From** and **To**. Add saved **Intermediate places** in
the order you want to pass through them; these are the **Via** points of one
Segment. Use the move controls to reorder them.

A Via Place cannot repeat another Via or either endpoint. From and To may be the
same Place for a loop. For example, **Hotel → Museum → Market → Hotel** is one
Segment with two intermediate Places.

Choose a transport profile for planning and add notes. That choice describes the
journey and can supply an automatic planning speed. It does not choose an external
routing provider or its routing mode.

### Draw or change the route manually

From, every Via and To remain fixed route anchors. Add, move or remove route points
between those anchors to draw the path you want. Save the Segment to keep it.

**Clear Route** removes custom geometry while keeping the saved Place connections.
Wayfarer then connects all anchors in From/Via/To order. Those straight connections
are a planning fallback, not a calculated road route. Cloning and native Trip
exports preserve the ordered Places; see [Trip file compatibility](import-export.md#metadata-and-format-compatibility).

### Preview a provider-generated route

After [configuring a directions provider](location-providers.md#directions-and-routing),
select a supported provider mode under **External routed path** and choose
**Generate routed path**. Wayfarer shows a temporary dashed proposal with proposed
distance and estimated travel time.

Review the line, stops and estimates. **Save Segment** commits the generated route
together with your other Segment edits. **Discard proposal** removes the preview
and leaves the current route unchanged. Generating a preview alone does not replace
your saved route or ordinary draft fields.

If you have an explicit manual duration override, saving the proposal keeps that
duration. A failed save keeps the preview available for retry or discard. If the
proposal is no longer usable, discard it or explicitly generate a fresh one. You
can continue manual planning if the provider is unavailable or its guard is full.

### Read distance and duration

Distance is read-only. For manual routes it is calculated from the saved geometry,
or the ordered anchor connections when there is no custom geometry. A saved
provider route can retain the provider's distance and travel-time estimates.
The accepted saved result remains authoritative through reload, export, import
and copying. Provider unavailability and planning-speed changes do not replace a
saved provider estimate. Changing the route or its anchors establishes a new
result and clears attribution that described the previous route.

**Use automatic estimate** calculates manual-plan duration using the selected
transport profile's planning speed. An incomplete route or missing planning speed
can leave that estimate unavailable. **Manual** lets you enter a duration, including
zero; it remains your choice when the route or profile changes until you explicitly
select automatic estimation again. Provider travel-time estimates and planning
estimates are guidance rather than a promised arrival time.
Manual intent also survives generating a new provider route. For a saved provider
route with a qualified estimate for its current route and transport profile,
**Use automatic estimate** restores that saved provider duration without contacting
the provider. If the editor reports that the original Automatic estimate is
unavailable, generate and save a new provider route to obtain one.

## Record and review visits

Plan Places, record locations with a [connected app](connect-apps.md) or a manual
entry, then review detected visits to compare the plan with your journey. Trip
progress shows visited and unvisited Places; visit history lets you inspect and
correct the evidence. For journeys already in your Timeline, use backfill below.

On **My Trips**, choose **Set as active** beside the Trip you are traveling.
The selection applies across your account. **Clear Active Trip** pauses automatic
visits while location recording continues. You can still run Backfill for any
owned Trip. Switching starts a fresh confirmation period. Observations captured
before or at the switch remain available for Backfill if recorded.

If a change loses its reply, **Change pending** identifies the request. **Last
checked** shows the last selection read from the server. Reopen My Trips or use
**Check current selection** to recover the result. A retry applies the original
request with its original revision.

As fresh location observations arrive, Wayfarer checks whether they are near
Places in the selected Trip. With default settings, two nearby observations within the detection
rules confirm a visit; they need not become two saved Timeline rows. Your
administrator controls detection settings. Sparse or inaccurate observations and
closely spaced Places can miss or misidentify a visit. Arrival, departure and
dwell time are inferred, and proximity does not prove that you entered a venue.

Open **Trip Visit History** from your name menu to search by Trip, Place, Region,
date or open/closed status. Review arrival, departure, dwell time and contributing
locations. You can edit or delete visits and follow their location records to
check the evidence. Visit records keep a snapshot of the Place even if the plan
changes later. Stays with the same arrival time now have a consistent order
as you page through unchanged results.

You can record one Visit per linked Place for each UTC arrival date.
If you choose a date already used by another Visit to that Place, the Web
editor keeps your edits. Choose a different arrival date and save again.
Both Visits and their photo sharing settings stay unchanged until you save
a valid correction. After changing the arrival, end time or pin, review
the edited Visit’s photos again before sharing them.

Leave departure blank to reopen a Visit. When Wayfarer closes it automatically,
it uses the later of your saved arrival and the last recorded observation.
If you moved arrival past that observation, the Visit ends at arrival and
shows zero elapsed time. The original observation stays unchanged. With
matching enabled, you can still use **Find photos** around that instant.
Closing a Visit never searches for photos or restores sharing.

Compatible mobile clients can look up private saved Visits from any year.
Date filters use the UTC arrival day. You can still find a stay after a
Place moves or disappears. The saved pin may be missing. A Trip ID search
can include older versions of a Trip. Refresh after reconnecting or editing.
Open large omitted content on the Web. Visit photos require online access.
Sharing a Trip leaves your private history private.

Compatible clients can show current Trip Progress without downloading all
your Visits. Open and repeat stays count, but each Place counts once
toward completion, including Places in Unassigned. Removing a Place leaves
saved stays in history. Deleting its last Visit removes credit for a
remaining Place. Refresh to see changes. Above 25,000 Places only totals
are available. If your device has pending edits or an older plan, server
totals may differ from your map. Keep your edits and check again after
refreshing the plan.

If a saved Visit photo's Immich preview changes, open **All photos** or **Albums**
in the Visit editor. Select the replacement, choose **Review placement**,
then **Confirm** in **Replace saved photo privately**. This retires the old public link and clears any delay or
Hidden Area exceptions. To share the replacement, use **Review inclusion** and
confirm its indexed point and time.

[Mobile visit alerts and spoken cues](mobile.md#visit-alerts-and-spoken-cues) can
help you notice detected arrivals while traveling. Review visits here when you
need to check the evidence or correct progress.

### Find visits in older history

Use **Backfill Visits** in the Trip's menu to analyze locations already in your
Timeline. Choose a date range if useful, then run the analysis. Review its tabs:

- **Confirmed**: matches that meet the detection requirements.
- **Consider Also**: possible visits with weaker or sparse location evidence.
- **Stale**: recorded visits whose Place was deleted or moved.
- **Existing**: visits already recorded for the Trip.

Select the additions or deletions you want. Open a row's context map to compare
the Place with contributing recordings, then review the action summary and choose
**Apply**. Analysis alone does not make those changes. Suggestions indicate
proximity; they do not establish that you entered a venue.

![Visit backfill preview with match categories and an action summary](../images/trip-visits-backfill-analysis-tool.JPG)

**Clear All Visits** removes the Trip's visit records. Use it only when you intend
to discard that progress; it does not remove your Timeline locations.

### Follow your progress

The Trip editor's progress header shows the visited count and percentage. Its
visit report can show all, visited or unvisited Places, with a Region breakdown
and visit details. Use these views while traveling or when reviewing the journey.

## Publish, embed or copy a Trip

Make a Trip public when you want visitors to read the plan without signing in.
Review its notes, Places and routes first. A public Trip can appear in discovery,
be copied by signed-in users and be retained in exported or downloaded files.

**Share Visit Progress** is a separate option for a public Trip. Enable it only
when you also want visitors to see your visits and journey progress. Public
Timeline delays and Hidden Areas do not protect this Trip content or progress.

If Trip Settings reports **Sharing change not confirmed**, use **Recover Trip
save** in the Editor or **Recover Trip saves and drafts** on **My Trips**. The
browser retains the earlier attempt, its originals, and your latest sharing
choice for the same account across reloads. That includes a disable chosen
during or after the unconfirmed save. Conflicting writes stay paused while the
outcome is unconfirmed. Recovery checks the earlier result, then loads current
settings for review. Explicitly adopt a fresh comparison if prompted and save
any newer sharing choice in a separate action.

Switching away from Trip Settings cancels its pending **Save & Exit** navigation
so a later successful reply cannot discard a newer editor draft. Any save-triggered
exit also checks the current unsaved drafts before leaving.

Use the public sharing menu to copy a link, **Copy embed URL** or **Copy embed
HTML**. Copy at your instance's public HTTPS address. Trip embeds let ordinary
scrolling move the containing page; deliberate map gestures and **Open full view**
work as described in [Timeline embedding](timeline.md#share-a-link-or-embed-the-timeline).
Making the Trip private stops its public Wayfarer view but cannot recall copies.

Browse public Trips from the top-level **Trips** link. Search names and descriptions,
filter tags using all/any matching, and choose a sort or grid/list view. Sign in
with a User account to **Clone** a public Trip into your own plans. Edit your copy
independently. Wayfarer shortens long names to fit **(Copy)** and keeps the full
source title in the credits. The original stays unchanged.

For KML imports, reusable exports and printable PDF guides, see
[Trip import and export](import-export.md#move-trip-plans).

[User guide](index.md) · [Documentation home](../README.md)


## Keep a public Trip offline

On a compatible mobile app and server, open another traveller’s public Trip
and choose **Download** before you leave. The author must allow reuse under
CC BY 4.0 or CC0 1.0. Browsing alone saves nothing. Use **Clone** if you
want a separate editable Trip.

The download stays read-only and available to your account until you remove it.
If the author changes the licence, makes the Trip private or deletes it, you
can still open the saved itinerary and follow eligible saved routes. Check
**Credits** for the author, source, licence and any earlier contributors’ terms.

The copy includes the itinerary and formatted Notes. Images, private plans,
Schedule, Visit history and personal Progress stay out. Map tiles have their
own availability and storage rules. Missing tiles do not erase your itinerary.
Some routes can be displayed but lack permission or information for guidance.

Choose **Refresh** to request a current copy and check its terms. Reconnecting
alone changes nothing. If an update fails or permission is withdrawn, keep
using the previous copy. Retry later. If the server cannot confirm support,
check for an upgrade. A different Trip at the old link needs its own download.
Removing one download leaves the original and your other Trips alone.

## Create a version or compare Trips

In **My Trips**, choose **Compare & combine / New version**. For a new version,
select **Create an independent new version of A**, choose your source and optionally
name it or add a private change note. Your planning is retained unless you clear
that choice. The new private Trip opens in the ordinary editor with no comparison
workspace to complete.

For composition, choose owned **A** and an owned or public reuse-eligible **B**.
Search by name to refine the source lists. Private, unlicensed and public view-only
Trips belonging to other people are unavailable. **Start New composition** saves an
independent private **C**, initially containing A. If this source pair already has
unfinished work, **Continue Existing** resumes that same C; a further Start New
requires deliberate confirmation. A and B remain unchanged.

### Review on the shared map

The map shows **A in blue, B in orange and C in green**, with labelled independent
layer controls. Expand either source's Regions to find its direct Places and Areas;
**Trip-level Segments** has its own section. The source hierarchy stays intact.
Select an item to fit its actual centre/children, point, complete polygon including
holes, or route and available anchors. Empty or unlocated content has no invented
position. Use the contextual inspector for the captured source and current C.

Drag the quiet grip beside **Collapse comparison**, or focus **Resize comparison
drawer** and use Up/Down arrows. Shift changes the larger step; Home/End select the
limits and Escape cancels a drag. Collapsing gives the map more room. Narrow screens
switch between Source A, Source B and Inspector tabs while retaining the map.

**Possible match—review needed** is a suggestion, not proof of identity. Inspect its
name, distance, polygon or route evidence, or use manual counterpart search. Select
a current C counterpart to review reuse; its fields default **Keep** and its Region
and position stay unchanged. Choose **Copy / keep separate** for a distinct idea and
explicitly approve a same-name/additional copy when applicable. **Skip** excludes an
unimported idea; removing an included counterpart requires current consequence
review. Excluded or removed ideas return only through deliberate **re-add**.

For a copy, retain the original name or enter a custom name. Region scope can be
**Region only** or **Region and direct Places/Areas**, with each child's own choice.
Segments never belong to Regions. A standalone Area needs a normal destination
Region, which can be created with that copy. A Place with no selected Region goes
to C's canonical **Unassigned Places**.

Choose **Append**, **At start** or **After selection** independently of the Region.
The result line identifies the destination and position before apply. **Add this
reviewed item to block** collects multiple selections from one source. Open the
block to inspect every item in order and its destination/position. New siblings
sharing a destination list require the same placement and enter as one contiguous
block; reused counterparts stay put. Mixed lists have independent placements.
The item draft and its collected block draft are independent. Opening either one
shows that draft's Notes; applying the block keeps the unapplied item choices.
A directly selected Place/Area and the same Region child become one block choice.
If both have different authored choices, adding the item is refused and both drafts
stay intact. Keep Region only, or open the block and remove the conflicting choice
before adding the Region with children again.

Select only the fields to adopt: **Keep**, **Use source**, supported **Edit value**
or explicit **Clear**. Notes use the shared rich editor and replace one complete
value. Location, names, Notes, styling, planning and route intent stay independent;
copying a child does not adopt unrelated Trip metadata. Own B planning is an
explicit choice. Another person's planning is never shown or inferred.

The complete-route comparison shows the saved distance, duration and duration
source for the source idea, reviewed original C and current C. Missing estimates
remain unavailable; zero is displayed as zero. Expand **Saved profile & provenance**
for retained provider/profile evidence. Difference labels identify changed saved
facts; From/Via/To dependencies still require their own explicit review, even when
the saved measurements agree. Copying never recalculates an estimate.

On a narrow screen, activating a source row opens the inspector at its selected
heading with visible keyboard focus. **Source A** / **Source B** return to the
retained source hierarchy; switching sections preserves selection and local drafts.

For a Segment, approve every From/To/ordered Via dependency. Choose current C
Places or explicitly approve separate source-coordinate Places and their Regions.
To customise a new dependency's name or fields in the same atomic action, include
that Place in the reviewed block and approve the same Region in the Segment.
This also works for copied direct Places inside a reused Region's child scope:
approve that Region in the Segment and the block creates each shared Place once.
Conflicting destination approvals must be resolved before Apply.
Close semantic matches can still be incompatible route anchors. Use **Edit C /
publish** or the inspector's ordinary-editor link for planning, polygon/route
editing, route clearing and consequence review, then return to compare again.
Copying never silently moves Places, clears captured geometry or regenerates a
route. A captured misaligned source route needs repair and a deliberately new
comparison to capture that repair; a saved snapshot does not silently refresh.

### Saved actions, resume and Finish

**Apply reviewed action to C** saves that action immediately. There is no final bulk
Save. C is available for ordinary editing and publication throughout comparison;
public-content saves update its existing public Trip without republishing. Use the
compact **Sources & credits** section to review inherited terms separately from
your contribution policy. Omitted media needs explicit eligible reselection in C.

**Edit C / publish** opens ordinary editing with **Return to saved comparison**.
Source selection, expansion, drawer state and local choices remain in this
server/account/comparison partition on this browser. C itself, its decisions and
source snapshots are saved on the server. My Trips identifies unfinished work and
provides **Continue Composition**, including after navigation, sign-out or restart.

After refresh or ordinary edit/return, **Reviewed original C** remains the baseline
you approved, while **Current C** shows the latest saved value. A change since your
review is flagged without replacing your typed choices or renewing the originals.

A delayed reply does not replace newer typing. If originals or placement changed,
your choices remain: refresh saved C, then deliberately **Review current C / refresh
originals**, inspect the changed differences and apply again. A communication error
does not prove rollback. Inspect or refresh C/My Trips before another creation or
copy; the app does not replay it automatically.

**Finish comparison** keeps C's saved content, visibility and credits, removes the
comparison payload and explains that this historical comparison cannot reopen.
Unapplied local choices are not applied by Finish. C remains an ordinary editable
Trip. If Finish cannot be confirmed, the workspace and choices remain available;
inspect or refresh saved C before deciding what to do next.
**Delete C** uses normal permanent-deletion confirmation and removes its
workspace with it; A, B and independent copies remain unchanged. There is no
separate Abandon action or inactivity expiry.


## Copy ideas into an existing Trip

In **My Trips**, choose **Copy to existing Trip**. The ordinary editor also offers
**Copy ideas into this Trip**, and eligible source viewers offer the source-bound
copy entry. Choose an owned or publicly reusable source and a destination you own,
then **Preview copy choices**. This does not create another Trip or require a
comparison workspace.

Select Regions, Places, Areas or Trip-level Segments from the source hierarchy.
Review the source geography and destination on the preview map. Each selected item
has an explicit copy/reuse choice, original/custom name, destination container,
and **Append**, **At start** or **After selection** position. Select a counterpart
to keep its identity and adopt only named fields; unselected fields Keep. A Region
can include individually reviewed direct Places/Areas with their own Notes, style,
address/location and applicable field controls, including explicit own planning.
Selecting a child in that scope edits the same choice. A Segment requires approval
for every missing From/To/Via Place; a Place already selected in the block can be
shared in its reviewed container. Reused objects do not move. Mixed lists keep
separate positions; new siblings form a block in displayed order.
Turning children off retains their authored names, fields and decisions. Selecting
a child independently reopens that choice; turning children on folds it back once.
The child result line shows its effective Region and insertion position. If an
earlier After reference belongs to another list, deliberately choose Append/At start
or a compatible reference, or turn children off to cancel the fold. Fields stay
retained; placement is never silently reset.

Review Notes, selected fields, applicable source credits/notices and the proposed
container/position before **Apply reviewed copy to destination**. Existing Trip
identity, visibility, owner contribution policy and unrelated content stay.
Source Trip metadata is not adopted. Own personal planning is copied only when
explicitly selected; another owner's planning is never shown. Unqualified source
media is omitted with feedback, and cannot be rehosted merely because it is viewable.

A refusal keeps local choices. **Refresh and review current values** explicitly
renews reviewed originals; it never silently changes a destination or placement.
Changing the source/destination pair requires confirmation to replace its choices.
If you edit, select or expand content during that confirmation or preview wait,
the earlier review stays intact in its original context; preview again and confirm
replacement when ready. Its destination originals never transfer to the new Trip.
Later selections/typing remain unsaved when an earlier action succeeds. A connection
failure means the save could not be confirmed: use **Edit / inspect destination
Trip** before trying again. Do not blindly resubmit. Successful content changes are
saved immediately, including on public Trips at their existing URL. The editing
link opens the same destination. Destructive cross-Trip moves are separate work.
