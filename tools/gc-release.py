import json, os, sys
import urllib.request, urllib.error, urllib.parse

TOKEN = os.environ.get("GC_TOKEN", "")
if not TOKEN:
    sys.exit("缺少环境变量 GC_TOKEN（GitCode access token）")
BASE = "https://api.gitcode.com/api/v5"
REPO = "TMR2333/stj-media-viewer"


def api(method, path, payload=None):
    url = f"{BASE}/repos/{REPO}{path}?access_token={TOKEN}"
    data = json.dumps(payload, ensure_ascii=True).encode("ascii") if payload is not None else None
    req = urllib.request.Request(url, data=data, method=method,
                                 headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=90) as r:
            return r.status, r.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode("utf-8", "replace")


def upload_url(tag, name):
    st, t = api("GET", f"/releases/{tag}/upload_url?file_name={urllib.parse.quote(name)}")
    if st != 200:
        print("upload_url failed", st, t[:80])
        return None
    return json.loads(t)


def delete_all(tag, keep=()):
    st, t = api("GET", f"/releases/tags/{tag}")
    if st != 200:
        print("get release failed", st)
        return
    info = json.loads(t)
    for a in (info.get("assets") or []):
        if a.get("type") != "attach" or a.get("name") in keep:
            continue
        code, body = api("DELETE", f"/releases/assets/{a.get('id')}")
        print("delete", a.get("name"), code, body[:40])


def info(tag):
    st, t = api("GET", f"/releases/tags/{tag}")
    if st != 200:
        return {}
    return {a.get("name"): a.get("size") for a in (json.loads(t).get("assets") or [])
            if a.get("type") == "attach"}


if __name__ == "__main__":
    cmd = sys.argv[1]
    if cmd == "upload-url":
        print(json.dumps(upload_url(sys.argv[2], sys.argv[3])))
    elif cmd == "delete-all":
        delete_all(sys.argv[2], tuple(sys.argv[3:]))
    elif cmd == "list":
        print(json.dumps(info(sys.argv[2])))
    elif cmd == "patch":
        st, t = api("PATCH", f"/releases/{sys.argv[2]}", json.load(open(sys.argv[3], encoding="utf-8")))
        print("patch", st, t[:60])
    elif cmd == "asset-ids":
        st, t = api("GET", f"/releases/tags/{sys.argv[2]}")
        for a in (json.loads(t).get("assets") or []):
            if a.get("type") == "attach":
                print(a.get("name"), a.get("id"), a.get("size"))