# Recorded Timeline photos

Timeline photos use the existing optional Immich connection, four read scopes, origin authority, folder rules and normalized previews. This surface is separate from Trip photos, Groups, embeds, interchange, visits and journals.

[Mobile owner photos](mobile-owner-photos.md#open-photos-for-a-timeline-location)
lets an owner view saved placements online through Wayfarer, including manual
photos without GPS. Select the Location again after a correction and refresh
its list. A previously downloaded Trip image grants no Timeline access.
Selection, changes and sharing remain Web actions. Visitors need both public
Location access and a currently admitted shared image, even on a warm URL.

## Private Web workflow

Matching starts off. On a private Day, the saved settings apply to the selected recorded-date or viewer-zone day, regardless of record filters, paging and map movement. The defaults are 100 metres and ±15 elapsed minutes. Installation options under `TripPhotos` are `TimelineMinimumMetres`, `TimelineMaximumMetres`, `TimelineMinimumMinutes`, and `TimelineMaximumMinutes`. Supported ranges are 50–5,000 metres and 1–120 minutes. An owner may also browse owned images manually, including images without matching metadata. The all-history map offers manual placement and an Open day link.

One scan step makes up to three sequential 100-row metadata requests, reserving part of the 12-second budget for revalidation. Individual requests use the existing six-second/two-MiB transport limits. A server-owned cursor binds to the account, provider, day, basis, zone, preferences and complete matching input snapshot. Partial or interrupted work can resume for 15 minutes after its last use. The provider cursor is an offset, so changes to the Immich index during traversal can move rows; repeats do not count as additional suggestions. A process restart can require a fresh scan. Previews are requested only when the owner opens them.

The indexed point and time are evidence from the provider, not proof of capture. In particular, Immich v3.4.2 can set its two indexed timestamps from file dates. Only confirm indexed values when the point and time are both known to be right. Sharing is a distinct action. A stop can stay visible to visitors while a photo is withheld because of a Hidden Area, the photo's independent delay, current provider facts, folder eligibility or preview changes.

## Persistence and rollback

Migration `20261204120000_TimelinePhotos` assigns lifetimes and versioned matching inputs to existing Locations. It creates private matching settings, per-asset placement state, per-stop dismissals and bounded historical receipts. Detached asset revision rows prevent stale writes but do not constitute an attachment. The Location trigger clears sharing for saved pin or event-time corrections, and retires attachments and dismissals on deletion or ownership change. Notes-only edits preserve the link. Moving, unsharing, removing and re-sharing never reuse a retired URL. Recovery after an ambiguous response reads the original receipt first and the asset's current placement separately. It never writes.

Downgrade removes Timeline photo settings, placements, dismissals, receipts and the Location trigger and columns. It does not change saved Location points, times, Notes, Immich originals, or existing Trip/Planning photos. The removed Timeline choices and URLs are not recreated by re-upgrading.
