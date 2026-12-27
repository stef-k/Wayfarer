"""Authenticated lifecycle requests through the managed Caddy listener."""
from datetime import datetime, timezone
import json
import re
import tempfile
from urllib.parse import urlencode
from uuid import uuid4

from qualify_ingress_inputs import native_evidence

CONTRACT = native_evidence.CONTRACT
CREATE = '/api/trip-lifecycle/web/trip-create'
REFUSAL = dict(status=409, code='trip-write-upgrade-required')


def sql(journey, query):
    """Read fixture state from the active Compose database."""
    return journey.compose('exec', '-T', 'db', 'psql', '-XAt', '-v', 'ON_ERROR_STOP=1',
                           '-U', 'postgres', '-d', 'wayfarer', '-c', query).strip()


def form_session(journey, cookie, grant_user=False):
    """Use a real signed cookie and the current Create form's antiforgery token."""
    if grant_user:
        # The disposable bootstrap administrator starts with only the Admin role.
        sql(journey, """INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
                       SELECT u."Id", r."Id" FROM "AspNetUsers" u CROSS JOIN "AspNetRoles" r
                       WHERE u."NormalizedUserName" = 'ADMIN' AND r."NormalizedName" = 'USER'
                       ON CONFLICT DO NOTHING""")
    journey.authenticate(cookie)
    page = journey.curl('/User/Trip/Create', '-b', cookie, '-c', cookie)
    token = re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"', page).group(1)
    return token


def trip_count(journey, trip):
    """Count the single fixture Trip identity in the currently active database."""
    return int(sql(journey, f"""SELECT count(*) FROM "Trips" WHERE "Id" = '{trip}'"""))


def observed_at():
    """Record the driver clock separately from service and database timestamps."""
    return datetime.now(timezone.utc).isoformat().replace('+00:00', 'Z')


def protected_create(journey, cookie, token):
    """Discard the write body, recover the correlated receipt and check its committed Trip and Region."""
    trip = str(uuid4())
    subject = sql(journey, """SELECT "Id" FROM "AspNetUsers" WHERE "NormalizedUserName" = 'ADMIN'""")
    fields = dict(receiptContract=CONTRACT, Id=trip, Name='Managed protected Create')
    request = native_evidence.create_permit_input(subject, fields)
    auth = ('-b', cookie, '-H', 'RequestVerificationToken: ' + token)
    permit = json.loads(journey.curl(CREATE + '/operations', *auth, '-H', 'Content-Type: application/json',
                                     '--data-binary', json.dumps(request)))
    assert all(permit[key] == value for key, value in request.items())
    assert (permit['subjectId'], permit['adapter'], permit['kind']) == (subject, 'web', 'trip-create')
    proof = ('-H', 'X-Wayfarer-Trip-Attempt: ' + permit['proof'])
    started = observed_at()
    status = journey.curl(CREATE + '/write', *auth, *proof, '--data-binary', urlencode(fields),
                          '-o', '/dev/null', '-w', '%{http_code}')
    acknowledged = observed_at()
    assert status == '200'
    recovered = json.loads(journey.curl(CREATE + '/operations/' + permit['operationId'], '-b', cookie, *proof))
    result = recovered['result']
    assert trip_count(journey, trip) == 1
    region = sql(journey, f"""SELECT "Id" FROM "Regions" WHERE "TripId" = '{trip}' AND "Name" = 'Unassigned Places'""")
    assert region and region == result['fallbackRegionId'] and '\n' not in region
    write = dict(writeStatus=int(status), writeBodyDiscarded=True, receipt=recovered, tripRows=1, regionId=region,
                 permit=native_evidence.public_permit(permit), tripId=trip,
                 startedAt=started, acknowledgedAt=acknowledged)
    native_evidence.check_create(write)
    return write


def request_status(journey, path, *args):
    """Read a response from real Caddy without treating expected refusals as curl errors."""
    body, status = journey.curl(path, '--no-fail', *args, '-w', '\n%{http_code}').rsplit('\n', 1)
    return int(status), body


def proxy_refusals(journey, fallback=False):
    """Check all superseded cookie route shapes and one protected POST in the restored mode."""
    trip = str(uuid4())
    routes = native_evidence.refusal_routes(trip)
    observations = []
    if fallback:
        routes.append(CREATE + '/operations')
    for path in routes:
        status, body = request_status(journey, path, '-X', 'POST', '-H', 'X-Wayfarer-Verified-Trip-Ingress: 6')
        assert status == 409 and json.loads(body) == REFUSAL, (path, status)
        observations.append(dict(path=path, status=status, body=json.loads(body)))
    return observations


def delayed_delete(journey, cookie):
    """Freeze the published client's authenticated Delete before the bridge fences the old writer."""
    token = form_session(journey, cookie, grant_user=True)
    requests = []
    for name in ('Legacy Delete control', 'Legacy Delete delayed'):
        trip = str(uuid4())
        status, _ = request_status(journey, '/User/Trip/Create', '-b', cookie, '--data-binary',
                                   urlencode(dict(__RequestVerificationToken=token, Id=trip, Name=name, submitAction='save')))
        assert status == 302 and trip_count(journey, trip) == 1
        requests.append((trip, ('-b', cookie, '-F', '__RequestVerificationToken=' + token, '-F', 'id=' + trip)))
    control, submit = requests[0]
    status, _ = request_status(journey, '/User/Trip/Delete', *submit)
    assert status == 302 and trip_count(journey, control) == 0
    return requests[1]


def restored_delete(journey, delayed):
    """Send the original v1.9.22 request after restore and check its Trip still exists."""
    trip, submit = delayed
    assert trip_count(journey, trip) == 1
    status, body = request_status(journey, '/User/Trip/Delete', *submit)
    assert status == 409 and json.loads(body) == REFUSAL
    assert trip_count(journey, trip) == 1
    return dict(status=status, refusal=json.loads(body), tripId=trip, tripRowsBefore=1, tripRowsAfter=1,
                sourceControlDeleted=True)


def fresh_create(journey):
    """Exercise one authenticated protected write after the fresh operator setup."""
    with tempfile.NamedTemporaryFile() as cookie:
        token = form_session(journey, cookie.name, grant_user=True)
        create = protected_create(journey, cookie.name, token)
        result = protected_notes(journey, cookie.name, token, create['tripId'])
        native_evidence.check_replacement(result, create)
        return dict(create=create, replacement=result)


def fallback_refusals(journey):
    """Observe the recovered listener before forward repair, including the response cache policy."""
    rows = []
    for method, path in native_evidence.fallback_routes():
        response = journey.curl(path, '--no-fail', '-X', method, '-H', 'X-Wayfarer-Verified-Trip-Ingress: 6',
                                '-w', '\n%{http_code}\n%header{cache-control}')
        body, status, cache = response.rsplit('\n', 2)
        rows.append(dict(method=method, path=path, status=int(status), cache=cache, body=json.loads(body)))
    native_evidence.fallback_refusals(rows)
    # The static order route shares the Segment item prefix, but never changes Notes.
    order = '/api/trips/00000000-0000-0000-0000-000000000000/editor/segments/order/receipt'
    for method, path in [('PUT', order), ('POST', order + '/operations')]:
        status, _ = request_status(journey, path, '-X', method)
        assert status in (302, 400, 401, 403, 404, 405), (path, status)
    return rows


def protected_notes(journey, cookie, token, trip):
    """Prove opt-in, marked execution and persisted readback without retaining cookie or proof."""
    path = f'/api/trips/{trip}/editor/metadata/conditional'
    read = ('-b', cookie, '-H', 'X-Wayfarer-Trip-Replacement: 1')
    start = json.loads(journey.curl(path, *read))
    contract = 'trip-metadata-receipt-1'
    body = json.dumps(dict(receiptContract=contract, replacementBase=start['replacementBase'],
                           expected=dict(notesHtml=start['metadata']['originalValues']['notesHtml']),
                           changes=dict(notesHtml='Gate')))
    digest = native_evidence.frame_digest([contract, 'metadata', 'web', start['subjectId'], trip, body])
    auth = ('-b', cookie, '-H', 'RequestVerificationToken: ' + token, '-H', 'Content-Type: application/json')
    request = dict(contract=contract, requestDigest=digest, replacementCheck=1)
    permit = json.loads(journey.curl(path + '/operations', *auth, '--data-binary', json.dumps(request)))
    assert all(permit[key] == value for key, value in request.items())
    proof = ('-H', 'X-Wayfarer-Trip-Attempt: ' + permit['proof'])
    saved = json.loads(journey.curl(path, *auth, *proof, '-X', 'PATCH', '--data-binary', body))
    after = json.loads(journey.curl(path, *read))
    assert saved['operationId'] == permit['operationId'] and after['replacementBase'] == start['replacementBase']
    return dict(tripId=trip, replacementCheck=permit['replacementCheck'], state=saved['state'],
                replacementBase=after['replacementBase'], notesHtml=after['metadata']['originalValues']['notesHtml'])
