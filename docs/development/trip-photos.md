---
title: Immich Trip photos
---

# Immich Trip photos

Wayfarer connects directly to Immich v3.4.2. It does not need Media Gateway,
does not read the owner's storage directories, and does not download originals.
Attachments belong to the lifetime of the selected Trip. They are not copied,
exported, imported, embedded or included in mobile interchange.

## Private mobile viewing

A bearer owner can discover and view saved galleries and Immich covers through
[Mobile owner photos](mobile-owner-photos.md), including private photos on a
public Trip. Keep photo setup, selection and replacement in the Web application.
Changing public sharing leaves private access intact. Disconnecting or switching
provider retires affected offline copies at the next successful reconciliation.
A temporary outage preserves previously admitted Trip copies.

## Installation settings

Set `TripPhotos:Enabled` to `true` to make the owner settings and picker
available. An enabled instance allows ordinary public HTTPS origins unless
`TripPhotos:RestrictToListedOrigins` is set. An explicit LAN grant requires the
exact HTTPS origin and a private CIDR. Put the optional proxy base path in the
owner's endpoint, not the administrative origin.

~~~json
{
  "TripPhotos": {
    "Enabled": true,
    "RestrictToListedOrigins": true,
    "Origins": [
      {
        "Origin": "https://photos.example.net"
      },
      {
        "Origin": "https://immich.home.example.net:8443",
        "PrivateNetworks": ["192.168.10.8/32"]
      }
    ]
  }
}
~~~

Wayfarer validates all DNS answers and connects directly to an approved address.
Use a certificate trusted by the Wayfarer installation and valid for the URL's
hostname. Redirects, system proxies, loopback and link-local destinations are
not supported. Each request uses a fresh TLS connection. Configuration reload
and profile changes invalidate outstanding authority before a result can take
effect. On multi-instance installations, update the outbound policy on every
application instance. A local configuration reload is authoritative only for
that process. Use the existing durable, shared Data Protection configuration
for the server-side credential and operation proofs.

## Owner workflow

Open an owned Trip and choose **Immich settings**. Enter the HTTPS address and a
read-only API key with `user.read`, `asset.read`, `album.read` and `asset.view`.
Choose **Add photos** to pick ordered images from **All photos** or **Albums**.
New photos are owner-only. **Show on public Trip** is a separate saved choice.

In **Publication folders**, add named roots using Immich's reported absolute
POSIX paths. A rule is a single directory name, such as `post`, not a path such
as `Crete/post`. It matches a complete parent-directory component below
a configured root and never matches `post-old` or a filename. Rules can apply to
all roots or only named roots. Preview a draft against the Trip's attachments,
or against the first owned catalog page when the Trip has none. Remove all
rules to deny publication without changing saved attachment choices.

Both the visitor list and each image request verify current Trip and provider
authority, ownership, lifecycle, folder eligibility and the exact generated
preview representation. They never serve cached stale bytes or an unauthorized
conditional response. Outages and moved images may temporarily hide a photo.
A changed representation under the same ID requires explicit reselection and
starts owner-only with a new link. The Trip itself remains available.
Unsharing another attachment does not invalidate a pending visitor image
request whose own attachment and authority are unchanged.

After a shared preview refresh, public catalogue, Trip, planning, Timeline and
Visit listings re-read each surviving preview's digest and provider metadata
within the remaining deadline. Only completed checks enter the final Wayfarer
privacy and authority check. Immich supplies independent per-image reads, not an
atomic snapshot. A photo can change after its last observation and before the
response is sent, so each image request checks eligibility again.
The public Trip gallery builds its labels and navigation from loaded previews.
If every image is withheld, the gallery disappears.

The owner gallery accepts up to 30 photos. A protected edit compares the Trip
lifetime and gallery revision and has an exact-request receipt. A write permit
expires after 15 minutes. A retained outcome can be checked for seven days. The
original browser tab keeps the exact unconfirmed attempt across reload. Receipt
lookup does not resend a write or replace the separate current gallery read.
Once the open target's gallery is verified, the picker can browse and keep
selections while an earlier save is being checked. Saving stays blocked until
the outcome is settled and a new read verifies the same target. If the receipt
is no longer retained, the previous outcome remains unknown.

## Database migration

`20261203120000_TripPhotos` adds three PostgreSQL tables for owner profiles,
Trip galleries and exact-attempt receipts, plus a trigger to retire a gallery
if its Trip owner or lifetime changes. Existing Trips need no backfill. The
down migration removes all three tables and the trigger, dropping saved
connections, gallery entries and receipts without changing existing Trips.

## Planning photos and covers

Saved Places, normal Regions and Areas have independent ordered galleries.
All photos and Albums include images without GPS. A single underlying photo
can be used in several galleries and covers. Each use starts owner-only and
has an independent share choice. No attachment changes Visits or progress.
The gallery has its own save and does not submit the open entity form.

A saved Trip or normal Region can have an authored HTTP(S) URL, a single Immich
photo, or no cover. Selecting a photo stages it until **Save cover**. Dismissing
the picker leaves the previous draft intact. **Save URL cover** and **Clear
cover** replace an Immich cover without needing an Immich read. Separately saved
sharing applies only to the Immich use. After recovery the saved source is
shown separately from the form's URL draft. If the saved cover changed, the
draft keeps its original comparison until **Use saved cover as new comparison**.
On an existing Region with an Immich cover, **Save Region** directs URL
replacement to **Save URL cover** and leaves other edits unsaved.
Public grid/list slots recheck on
re-entry, foreground return and reload. The ordinary map or placeholder stays
as the fallback. Quick View keeps map priority. Public API summaries and
details expose admitted previews separately as `liveCoverPreviewUrl`. The
`/images` display slot can return the live URL. Public API reads omit any
legacy live photo link stored as an authored URL, so it cannot hide an
independently shared cover. Owners can still clear or replace the saved value.
Live photo links don't go through the ordinary cache or snapshot pipeline, and
they aren't transferred by copy, clone, import, export, or print.

### Nearby

Search explicitly from a Place with a saved pin. The default radius is 500 m.
Set `TripPhotos:NearbyMinimumMetres`, `NearbyMaximumMetres` or
`NearbyDefaultMetres` within the supported 50–5,000 m range. Nearby can be
disabled in the picker. It checks up to three sequential pages of 100 metadata
rows per step, for up to 12 seconds total and six seconds or 2 MiB per
provider request. There is no Trip-date or album filter. Continuations expire
after 15 idle minutes. Turning Nearby off or changing radius clears its tiles
and returns to All photos without changing the order of deliberate selections.
Changing the saved pin, source profile or policy invalidates a continuation. Immich
uses an offset, so a changing library may change a scan's coverage.

### Loss approval and migration

Web deletion and native Upsert review the exact saved references before
permanent loss, even without Immich. Kept children retain their galleries.
Native Upsert reconstructs children even when the file repeats their UUIDs. A
surviving Trip keeps its Immich cover when the file omits a cover URL, but an
ordinary URL cover is cleared. A competing imported URL requires an explicit
source choice. Affected media is retired only in the same transaction as the
reviewed destructive write. Unsupported callers receive a no-change refusal.

`20261203123000_PlanningPhotos` adds saved entity lifetimes, saved-pin and URL
cover generations, the independent-use table and database guards. PostgreSQL
assigns lifetime/version UUIDs to existing rows. The migration does not copy
credentials, change authored URLs or modify Slice 1 photo records. Rolling
back drops Slice 2 galleries and cover references and does not restore a
previous authored URL that an owner replaced. Schedule schema changes using
the normal PostgreSQL migration workflow because existing entity tables are
altered.
