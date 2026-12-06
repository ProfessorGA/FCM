"""Exercise private attachment uploads against the disposable upgrade fixture."""

from subprocess import run as process
from urllib.error import HTTPError
from urllib.request import Request
from uuid import UUID, uuid4


def raw(api, route, method="GET", content=None, headers=None):
    request = Request(api.origin + "/api/v1" + route, data=content, method=method, headers={
        "Origin": "http://localhost:4200", **(headers or {}),
    })
    try:
        response = api.opener.open(request, timeout=32)
    except HTTPError as error:
        response = error
    with response:
        return response.status, response.headers, response.read()


def run(anonymous, alice, friend, staff, conversation, scratch, ffmpeg, sql, maintain):
    assert alice.get("/chat/attachments")["enabled"]
    path = f"/conversations/{conversation}/attachments"

    def reserve(kind, size, operation=None):
        _, quote = alice.post("/wallet/quote", {"feature": kind}, 200)
        return alice.post(path, {"kind": kind, "bytes": size, "operationId": operation or str(uuid4()),
                                 "quoteVersion": quote["version"], "caption": "An isolated attachment"}, 200)[1]

    large = reserve("video", 10_000_000)
    quote = alice.post("/wallet/quote", {"feature": "photo"}, 200)[1]
    alice.post(path, {"kind": "photo", "bytes": 80, "operationId": str(uuid4()),
                      "quoteVersion": quote["version"]}, 409)
    alice.post("/explore/photo-uploads", {"bytes": 80, "operationId": str(uuid4()), "quoteVersion": quote["version"],
                      "caption": "Cross-feature quota fixture", "audience": "friends"}, 409)
    alice.request("DELETE", f"{path}/{large['uploadId']}", expected=(204,))

    malformed = b"\xff\xd8\xff" + b"broken JPEG"
    invalid = reserve("photo", len(malformed))
    spoofed_route = f"{path}/{invalid['uploadId']}"
    assert raw(alice, spoofed_route, "PUT", malformed, {"Content-Type": "image/jpeg"})[0] == 400
    assert alice.get("/wallet")["balance"] == 500
    alice.request("DELETE", spoofed_route, expected=(204,))

    fixtures = {
        "photo": (["-f", "lavfi", "-i", "color=red:s=96x64", "-frames:v", "1", "-threads", "1"], "test.jpg", "image/jpeg"),
        "audio": (["-f", "lavfi", "-i", "sine=frequency=440:duration=1", "-c:a", "libopus"], "test.webm", "audio/webm"),
        "video": (["-f", "lavfi", "-i", "color=blue:s=96x64:r=12:d=1", "-c:v", "libvpx", "-threads", "1"], "test-video.webm", "video/webm"),
    }
    total = 500
    identifiers = []
    for kind, price in [("photo", 10), ("audio", 50), ("video", 100)]:
        flags, filename, content_type = fixtures[kind]
        target = scratch / filename
        process([ffmpeg, "-nostdin", "-v", "error", "-y", *flags, str(target)], check=True)
        data = target.read_bytes()
        marker = b"FCM_Synthetic_Metadata"
        if kind == "photo":
            data = data[:2] + b"\xff\xef" + (len(marker) + 2).to_bytes(2, "big") + marker + data[2:]
        operation = str(uuid4())
        upload = reserve(kind, len(data), operation)
        upload_id = upload["uploadId"]
        upload_route = f"{path}/{upload_id}"
        asset_route = f"/chat/attachments/{upload_id}/content"
        assert raw(friend, upload_route, "PUT", data)[0] == 404
        status, _, body = raw(alice, upload_route, "PUT", data)
        assert status == 200, (kind, status, body.decode(errors="replace"))
        assert raw(alice, upload_route, "PUT", data)[0] == 200
        assert reserve(kind, len(data), operation) == {"uploadId": upload_id, "committed": True}
        total -= price
        assert alice.get("/wallet")["balance"] == total
        status, headers, rendered = raw(friend, asset_route, headers={"Range": "bytes=0-7"})
        assert status == 206 and len(rendered) == 8 and headers["Content-Type"] == content_type
        assert headers["Cache-Control"] == "no-store"
        if kind == "photo":
            assert marker not in raw(friend, asset_route)[2]
        assert raw(anonymous, asset_route)[0] == 401
        assert raw(staff, asset_route)[0] == 403
        identifiers.append(upload_id)

    recent = friend.get(f"/conversations/{conversation}/messages")["items"]
    assert {m["attachmentKind"] for m in recent if m["id"] in identifiers} == set(fixtures)
    assert all(m["body"] == "An isolated attachment" and m["attachmentExpiresAt"]
               for m in recent if m["id"] in identifiers)
    alice.request("DELETE", f"/messages/{identifiers[-1]}", expected=(204,))
    assert raw(friend, f"/chat/attachments/{identifiers[-1]}/content")[0] == 404
    expired = UUID(identifiers[0])
    sql(f"""UPDATE social.chat_attachments SET "ExpiresAt" = NOW() - INTERVAL '1 minute' WHERE "MessageId" = '{expired}';
          UPDATE social.messages SET "AttachmentExpiresAt" = NOW() - INTERVAL '1 minute' WHERE "Id" = '{expired}';""")
    assert raw(friend, f"/chat/attachments/{expired}/content")[0] == 404
    maintain()
    assert sql(f"""SELECT count(*) FROM social.chat_attachments WHERE "MessageId" = '{expired}'""") == "0"
    captions = [m["body"] for m in friend.get(f"/conversations/{conversation}/messages")["items"] if m["id"] == str(expired)]
    assert captions == ["An isolated attachment"]
    print("Media smoke verified quotas, forged input rejection, atomic charges, retries, private byte ranges, expiry and deletion.")

    data = (scratch / "test.jpg").read_bytes()
    operation = {"bytes": len(data), "operationId": str(uuid4()), "quoteVersion": quote["version"],
                 "caption": "An isolated Explore photo", "audience": "friends"}
    upload = alice.post("/explore/photo-uploads", operation, 200)[1]
    identifier = UUID(upload["uploadId"])
    upload_route = f"/explore/photo-uploads/{identifier}"
    post = f"/explore/posts/{identifier}"
    content = f"{post}/photo"
    assert raw(friend, upload_route, "PUT", data)[0] == 404
    assert raw(alice, upload_route, "PUT", b"X" * len(data))[0] == 400
    assert alice.get("/wallet")["balance"] == total
    status, _, response = raw(alice, upload_route, "PUT", data)
    assert status == 200, response.decode(errors="replace")
    assert raw(alice, upload_route, "PUT", data)[0] == 200
    assert alice.post("/explore/photo-uploads", operation, 200)[1]["committed"]
    assert alice.get("/wallet")["balance"] == total - quote["coins"]
    assert raw(friend, content)[0] == 200
    assert "no-store" in raw(friend, content)[1]["Cache-Control"]
    assert raw(anonymous, content)[0] == 401
    assert raw(staff, content)[0] == 403
    alice.request("PATCH", f"{post}/audience", {"audience": "private"}, (204,))
    assert raw(friend, content)[0] == 404
    assert raw(alice, content)[0] == 200
    sql(f"""UPDATE community.explore_photos SET "ExpiresAt" = NOW() - INTERVAL '1 minute' WHERE "PostId" = '{identifier}';
            UPDATE community.posts SET "PhotoExpiresAt" = NOW() - INTERVAL '1 minute' WHERE "Id" = '{identifier}';""")
    assert raw(alice, content)[0] == 404
    maintain()
    assert sql(f"""SELECT count(*) FROM community.explore_photos WHERE "PostId" = '{identifier}'""") == "0"
    assert any(item["id"] == str(identifier) and item["body"] == operation["caption"] for item in alice.get("/explore/posts")["items"])
    alice.request("DELETE", post, expected=(204,))
    alice.post("/explore/photo-uploads", operation, 409)
    assert alice.get("/wallet")["balance"] == total - quote["coins"]
    print("Explore photo smoke verified shared quotas, one debit, audience changes, expiry and replay after deletion.")
