"""Authenticated lifecycle requests through the managed Caddy listener."""
import hashlib
import json
import re
import tempfile
from urllib.parse import urlencode
from uuid import uuid4


CONTRACT = 'trip-lifecycle-receipt-1'
CREATE = '/api/trip-lifecycle/web/trip-create'
REFUSAL = dict(status=409, code='trip-write-upgrade-required')


def create_permit_input(subject, fields):
    """Hash the published form fields as ordered length-prefixed frames."""
    registry = ('receiptContract', 'Id', 'Name', 'Notes', 'IsPublic', 'ShareProgressEnabled',
                'CenterLat', 'CenterLon', 'Zoom', 'CoverImageUrl', 'submitAction')
    frames = [CONTRACT, 'trip-create', 'web', subject, 'form', bytes(4)]
    for field in registry:
        frames.extend((field, int(field in fields).to_bytes(4, 'big')))
        if field in fields:
            frames.append(fields[field])
    digest = hashlib.sha256()
    for frame in frames:
        data = frame.encode() if isinstance(frame, str) else frame
        digest.update(len(data).to_bytes(4, 'big'))
        digest.update(data)
    return dict(contract=CONTRACT, scope=[], requestDigest='sha256:' + digest.hexdigest())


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


def protected_create(journey, cookie, token):
    """Discard the write body, recover the correlated receipt and check its committed Trip and Region."""
    trip = str(uuid4())
    subject = sql(journey, """SELECT "Id" FROM "AspNetUsers" WHERE "NormalizedUserName" = 'ADMIN'""")
    fields = dict(receiptContract=CONTRACT, Id=trip, Name='Managed protected Create')
    request = create_permit_input(subject, fields)
    auth = ('-b', cookie, '-H', 'RequestVerificationToken: ' + token)
    permit = json.loads(journey.curl(CREATE + '/operations', *auth, '-H', 'Content-Type: application/json',
                                     '--data-binary', json.dumps(request)))
    assert all(permit[key] == value for key, value in request.items())
    assert (permit['subjectId'], permit['adapter'], permit['kind']) == (subject, 'web', 'trip-create')
    proof = ('-H', 'X-Wayfarer-Trip-Attempt: ' + permit['proof'])
    status = journey.curl(CREATE + '/write', *auth, *proof, '--data-binary', urlencode(fields),
                          '-o', '/dev/null', '-w', '%{http_code}')
    assert status == '200'
    recovered = json.loads(journey.curl(CREATE + '/operations/' + permit['operationId'], '-b', cookie, *proof))
    assert all(recovered[key] == value for key, value in permit.items() if key != 'proof')
    result = recovered['result']
    assert (recovered['state'], recovered['futureEffects'], result['outcome'], result['tripId']) == (
        'applied', False, 'created', trip)
    assert trip_count(journey, trip) == 1
    region = sql(journey, f"""SELECT "Id" FROM "Regions" WHERE "TripId" = '{trip}' AND "Name" = 'Unassigned Places'""")
    assert region and '\n' not in region
    return dict(writeStatus=int(status), writeBodyDiscarded=True, receipt=recovered, tripRows=1, regionId=region)


def request_status(journey, path, *args):
    """Read a response from real Caddy without treating expected refusals as curl errors."""
    body, status = journey.curl(path, '--no-fail', *args, '-w', '\n%{http_code}').rsplit('\n', 1)
    return int(status), body


def proxy_refusals(journey, fallback=False):
    """Check all superseded cookie route shapes and one protected POST in the restored mode."""
    trip = str(uuid4())
    routes = ['/uSeR/tRiP/cReAtE/', f'/USER/TRIP/DELETE/{trip}/', '/User/Trip/Clone',
              '/user/trip/IMPORT/', '/User/Trip/ToggleShareProgress', '/API/TRIP-COMPOSITIONS/versions/',
              '/api/TRIP-COMPOSITIONS/', f'/api/trip-compositions/{trip.replace("-", "")}/ACTIONS/',
              f'/api/trip-compositions/{trip}/finish/', '/api/trip-compositions/COPY/']
    if fallback:
        routes.append(CREATE + '/operations')
    for path in routes:
        status, body = request_status(journey, path, '-X', 'POST', '-H', 'X-Wayfarer-Verified-Trip-Ingress: 6')
        assert status == 409 and json.loads(body) == REFUSAL, (path, status)
    return routes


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
        return protected_create(journey, cookie.name, token)
