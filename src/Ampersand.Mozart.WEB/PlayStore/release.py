"""Releases a bundle that is already in the Google Play library to everyone.
python release.py <service account key.json> <package> <version code> [--check]
Works only when the owner gave the key the right to release to production in Play Console; otherwise Google answers 403.
The games' own publish.py stores the bundle and never releases, so this step lives in the panel."""
import argparse, sys
from google.auth.transport.requests import AuthorizedSession
from google.oauth2 import service_account

a = argparse.ArgumentParser()
a.add_argument('key'); a.add_argument('package'); a.add_argument('version', type=int); a.add_argument('--check', action='store_true')
a = a.parse_args()
s = AuthorizedSession(service_account.Credentials.from_service_account_file(a.key, scopes=['https://www.googleapis.com/auth/androidpublisher']))
API = f'https://androidpublisher.googleapis.com/androidpublisher/v3/applications/{a.package}/edits'


def ask(method, url, **k):
    r = s.request(method, url, timeout=120, **k)
    if not r.ok:
        sys.exit(f'{method} {url}\n{r.status_code} {r.text[:800]}')
    return r.json() if r.text else {}


edit = ask('POST', API, json={})['id']
ask('PUT', f'{API}/{edit}/tracks/production', json={'track': 'production', 'releases': [{'status': 'completed', 'versionCodes': [str(a.version)]}]})
ask('POST', f'{API}/{edit}:' + ('validate' if a.check else 'commit'))
print('checked' if a.check else 'released', a.version)
