---
title: Immich Trip photos
---

# Immich Trip photos

Wayfarer connects directly to Immich v3.4.2. It does not need Media Gateway,
does not read the owner's storage directories, and does not download originals.
Attachments belong to the lifetime of the selected Trip. They are not copied,
exported, imported, embedded or included in mobile interchange.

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

The owner gallery accepts up to 30 photos. A protected edit compares the Trip
lifetime and gallery revision and has an exact-request receipt. A write permit
expires after 15 minutes. A retained outcome can be checked for seven days. The
original browser tab keeps the exact unconfirmed attempt across reload. Receipt
lookup does not resend a write or replace the separate current gallery read.
If the receipt is no longer retained, the previous outcome remains unknown.
Refresh the owner gallery successfully before making another photo edit.

## Database migration

`20261203120000_TripPhotos` adds three PostgreSQL tables for owner profiles,
Trip galleries and exact-attempt receipts, plus a trigger to retire a gallery
if its Trip owner or lifetime changes. Existing Trips need no backfill. The
down migration removes all three tables and the trigger, dropping saved
connections, gallery entries and receipts without changing existing Trips.
