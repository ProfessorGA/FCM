"""Run the FCM social scenarios against a disposable local API and pickup mailbox."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import http.cookiejar
import json
from pathlib import Path
import re
import secrets
import time
from urllib.error import HTTPError
from urllib.parse import urlencode, urlparse
from urllib.request import HTTPCookieProcessor, Request, build_opener
from uuid import uuid4


class Api:
    def __init__(self, origin):
        self.origin = origin
        self.cookies = http.cookiejar.CookieJar()
        self.opener = build_opener(HTTPCookieProcessor(self.cookies))

    def request(self, method, route, data=None, expected=(200,)):
        headers = {"Origin": "http://localhost:4200"}
        if data is not None:
            headers["Content-Type"] = "application/json"
        request = Request(self.origin + "/api/v1" + route,
                          json.dumps(data).encode() if data is not None else None,
                          headers, method=method)
        try:
            response = self.opener.open(request, timeout=25)
        except HTTPError as error:
            response = error
        with response:
            raw = response.read()
            status = response.status
        if status not in expected:
            raise AssertionError(f"{method} {route.split('?')[0]} returned {status}; expected {expected}")
        return status, json.loads(raw) if raw else None

    def get(self, route):
        return self.request("GET", route)[1]

    def post(self, route, body, *expected):
        return self.request("POST", route, body, expected)

    def login(self, username, password):
        return self.post("/auth/login", {
            "username": username, "password": password, "durationMinutes": 15,
        }, 200)[1]


def mail_token(mailbox, address):
    for _ in range(80):
        for message in mailbox.glob("*.eml"):
            content = message.read_text(encoding="utf-8-sig")
            token = re.search(r"/verify\?token=([\w-]+)", content)
            if f"To: {address}\n" in content and token:
                return token.group(1)
        time.sleep(0.25)
    raise AssertionError("A development verification email did not arrive.")


def account(api, mailbox, name, password):
    email = f"{name}@example.test"
    api.post("/auth/register", {
        "fullName": f"Test {name}", "username": name, "email": email,
        "password": password, "consentAccepted": True,
    }, 202)
    api.post("/auth/verify", {"token": mail_token(mailbox, email)}, 200, 204)
    person = api.login(name, password)
    assert person["mode"] == "main" and person["status"] == "pending"
    return api.get("/users/me")["id"] if "id" in api.get("/users/me") else person["ownerId"]


def run(origin, mailbox):
    first, second, outsider = (Api(origin) for _ in range(3))
    suffix = secrets.token_hex(4)
    password = "Local-test!" + secrets.token_urlsafe(22)
    alice, ben = f"alice{suffix}", f"ben{suffix}"
    alice_id = account(first, mailbox, alice, password)
    ben_id = account(second, mailbox, ben, password)
    assert first.get("/users/search?" + urlencode({"q": ben}))[0]["id"] == ben_id
    request = first.post("/friends/requests", {"username": ben}, 201)[1]
    assert second.get("/friends")["received"][0]["user"]["id"] == alice_id
    second.request("PATCH", f"/friends/requests/{request['id']}", {"action": "accept"}, (204,))
    assert first.get("/friends")["friends"][0]["id"] == ben_id

    direct = first.post("/conversations/direct", {"userId": ben_id}, 201)[1]["id"]
    direct_path = f"/conversations/{direct}"
    message_path = direct_path + "/messages"
    initial_cursor = second.get("/conversations/events")["nextCursor"]
    operation = str(uuid4())
    payload = {"body": "Hello from the acceptance test", "clientOperationId": operation}

    headers = {"Cookie": "; ".join(f"{item.name}={item.value}" for item in first.cookies),
               "Origin": "http://localhost:4200", "Content-Type": "application/json"}

    def retry_send():
        request = Request(origin + "/api/v1" + message_path, json.dumps(payload).encode(), headers, method="POST")
        with build_opener().open(request, timeout=25) as response:
            return response.status, json.load(response)

    with ThreadPoolExecutor(max_workers=2) as pool:
        replies = list(pool.map(lambda _: retry_send(), range(2)))
    assert sorted(status for status, _ in replies) == [200, 201]
    committed = replies[0][1]["id"]
    assert replies[1][1]["id"] == committed

    message = second.get(message_path)["items"]
    assert len(message) == 1 and message[0]["body"] == payload["body"]
    event = second.get(f"/conversations/events?after={initial_cursor}")
    assert any(item["kind"] == "MessageCreated" and item["conversationId"] == direct for item in event["items"])
    assert second.get("/conversations")[0]["unreadCount"] == 1
    second.post(direct_path + "/read", {}, 204)
    assert first.get(message_path)["items"][0]["isRead"]
    first.request("PATCH", f"/messages/{committed}", {"body": "Edited acceptance message"}, (204,))
    second.post(f"/messages/{committed}/reactions", {"emoji": "👍"}, 204)
    item = first.get(message_path + "?q=Edited")["items"][0]
    assert item["editedAt"] and item["reactions"][0]["count"] == 1
    first.request("PUT", direct_path + "/preferences", {"pinned": True}, (204,))
    assert first.get("/conversations")[0]["isPinned"]
    first.request("DELETE", f"/messages/{committed}", expected=(204,))
    assert second.get(message_path)["items"][0]["deletedAt"]
    assert not second.get(message_path + "?q=Edited")["items"]

    group = first.post("/groups", {"title": "Acceptance group", "memberIds": [ben_id],
                                    "retentionHours": 1}, 201)[1]["id"]
    second.request("GET", f"/conversations/{group}/messages", expected=(404,))
    invite = next(i for i in second.get("/groups/invitations") if i["conversationId"] == group)
    first.post(f"/conversations/{group}/messages", {"body": "Before joining", "clientOperationId": str(uuid4())}, 201)
    second.post(f"/groups/invitations/{invite['id']}", {"accept": True}, 204)
    assert not second.get(f"/conversations/{group}/messages")["items"]
    first.post(f"/conversations/{group}/messages", {"body": "After joining", "clientOperationId": str(uuid4())}, 201)
    assert second.get(f"/conversations/{group}/messages")["items"][0]["body"] == "After joining"
    first.request("DELETE", f"/groups/{group}/members/{ben_id}", expected=(204,))
    second.request("GET", f"/conversations/{group}/messages", expected=(404,))

    demo = f"demo{suffix}"
    first.post("/auth/demo", {"username": demo, "password": password, "displayName": "Test Demo"}, 200, 201, 204)
    assert outsider.login(demo, password)["mode"] == "demo"
    outsider.request("GET", message_path, expected=(403,))
    outsider.request("GET", "/notifications", expected=(403,))
    outsider.request("GET", "/friends", expected=(403,))

    first.request("PUT", "/preferences", {
        "theme": "light", "tabTitle": "Friends", "tabIcon": "star",
        "compact": True, "notificationPreviews": False,
    }, (200,))
    first.post("/auth/logout", {}, 200, 204)
    first.request("GET", "/preferences", expected=(401,))
    first.login(alice, password)
    settings = first.get("/preferences")
    assert settings["theme"] == "light" and settings["tabIcon"] == "star"
    print("SOC-01–SOC-07 passed: friendship, concurrent retry, event sync, message actions, membership, Demo isolation, preferences.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--api", default="http://localhost:8080")
    parser.add_argument("--mail-dir", type=Path, required=True)
    args = parser.parse_args()
    if urlparse(args.api).hostname not in {"localhost", "127.0.0.1", "::1"}:
        parser.error("Use a loopback URL for a disposable test deployment.")
    run(args.api.rstrip("/"), args.mail_dir)
