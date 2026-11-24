import json, os, sys
import urllib.request, urllib.error, urllib.parse

TOKEN = os.environ.get("GC_TOKEN", "")
if not TOKEN:
    sys.exit("缺少环境变量 GC_TOKEN（GitCode access token）")
BASE = "https://api.gitcode.com/api/v5"
REPO = "TMR2333/stj-media-viewer"

tag, name, size, out = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4]
q = urllib.parse.urlencode({"access_token": TOKEN, "file_name": name})
url = f"{BASE}/repos/{REPO}/releases/{tag}/upload_url?{q}"
with urllib.request.urlopen(url, timeout=90) as r:
    info = json.loads(r.read().decode())

lines = [f'url = "{info["url"]}"']
headers = dict(info.get("headers") or {})
headers["Content-Length"] = size
for k, v in headers.items():
    lines.append(f'header = "{k}: {v}"')
open(out, "w", encoding="utf-8").write("\n".join(lines) + "\n")
print(info["url"])