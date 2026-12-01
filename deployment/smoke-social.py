"""Run the FCM social scenarios against a disposable local API."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import http.cookiejar
import json
import secrets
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


def account(api, name, password):
    email, phone = f"{name}@example.test", "+1 202 555 0140"
    _, registration = api.post("/auth/register", {
        "fullName": f"Test {name}", "username": name,
        "email": email, "phone": phone,
        "password": password, "consentAccepted": True,
    }, 201)
    assert registration["status"] == "pending"
    person = api.login(name, password)
    assert person["mode"] == "main" and person["status"] == "pending"
    profile = api.get("/users/me")
    assert profile["contactEmail"] == email and profile["contactPhone"] == phone
    return profile["id"]


def run(origin):
    first, second, outsider = (Api(origin) for _ in range(3))
    suffix = secrets.token_hex(4)
    password = "Local-test!" + secrets.token_urlsafe(22)
    alice, ben = f"alice{suffix}", f"ben{suffix}"
    alice_id = account(first, alice, password)
    ben_id = account(second, ben, password)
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
    assert message[0]["isUnread"] and not first.get(message_path)["items"][0]["isUnread"]
    event = second.get(f"/conversations/events?after={initial_cursor}")
    assert any(item["kind"] == "MessageCreated" and item["conversationId"] == direct for item in event["items"])
    assert second.get("/conversations")[0]["unreadCount"] == 1
    assert second.get("/conversations/unread") == {"total": 1, "direct": 1, "group": 0}
    assert second.get(f"/conversations/unread?conversationId={direct}")["conversationUnread"] == 1
    assert second.get(f"/conversations/unread?conversationId={uuid4()}")["conversationUnread"] == 0
    next_message = first.post(message_path, {"body": "Arrived after the first message was shown", "clientOperationId": str(uuid4())}, 201)[1]
    read_path = direct_path + "/read"
    second.post(read_path, {"throughMessageId": str(uuid4())}, 404)
    second.post(read_path, {"throughMessageId": committed}, 204)
    assert second.get("/conversations/unread") == {"total": 1, "direct": 1, "group": 0}
    remaining = {item["id"]: item for item in second.get(message_path)["items"]}
    assert remaining[next_message["id"]]["isUnread"] and not remaining[committed]["isUnread"]
    assert next(item for item in first.get(message_path)["items"] if item["id"] == committed)["isRead"]
    second.request("POST", read_path, expected=(204,))
    assert second.get("/conversations/unread") == {"total": 0, "direct": 0, "group": 0}
    first.request("PATCH", f"/messages/{committed}", {"body": "Edited acceptance message"}, (204,))
    second.post(f"/messages/{committed}/reactions", {"emoji": "👍"}, 204)
    item = first.get(message_path + "?q=Edited")["items"][0]
    assert item["editedAt"] and item["reactions"][0]["count"] == 1
    first.request("PUT", direct_path + "/preferences", {"pinned": True}, (204,))
    assert first.get("/conversations")[0]["isPinned"]
    first.request("DELETE", f"/messages/{committed}", expected=(204,))
    assert next(item for item in second.get(message_path)["items"] if item["id"] == committed)["deletedAt"]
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
    assert second.get("/conversations/unread") == {"total": 1, "direct": 0, "group": 1}
    first.request("DELETE", f"/groups/{group}/members/{ben_id}", expected=(204,))
    second.request("GET", f"/conversations/{group}/messages", expected=(404,))
    assert second.get("/conversations/unread") == {"total": 0, "direct": 0, "group": 0}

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
    args = parser.parse_args()
    if urlparse(args.api).hostname not in {"localhost", "127.0.0.1", "::1"}:
        parser.error("Use a loopback URL for a disposable test deployment.")
    run(args.api.rstrip("/"))
