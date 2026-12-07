"""Verify an encrypted V1 fixture restore and a repeatable upgrade on loopback."""

import argparse
import base64
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from datetime import datetime, timedelta, timezone
import hashlib
import hmac
import os
from pathlib import Path
import runpy
import secrets
import struct
import subprocess
import tempfile
import time
from urllib.error import URLError
from uuid import UUID, uuid4


@contextmanager
def api_process(dll, env, origin, log):
    with log.open("wb") as stream:
        with subprocess.Popen(["dotnet", str(dll)], cwd=dll.parent, env=env,
                              stdout=stream, stderr=subprocess.STDOUT) as process:
            try:
                from urllib.request import urlopen
                for _ in range(120):
                    try:
                        with urlopen(origin + "/api/v1/health/ready", timeout=1) as response:
                            if response.status == 200:
                                break
                    except (URLError, TimeoutError):
                        pass
                    if process.poll() is not None:
                        raise RuntimeError(f"Fixture API exited. See {log}")
                    time.sleep(0.25)
                else:
                    raise RuntimeError(f"Fixture API did not become ready. See {log}")
                yield
            finally:
                if process.poll() is None:
                    process.terminate()
                    try:
                        process.wait(timeout=8)
                    except subprocess.TimeoutExpired:
                        process.kill()


def pipe(producer, consumer, env, cwd):
    with subprocess.Popen(producer, env=env, cwd=cwd, stdout=subprocess.PIPE) as source:
        try:
            subprocess.run(consumer, env=env, cwd=cwd, stdin=source.stdout, check=True)
        finally:
            source.stdout.close()
        if source.wait() != 0:
            raise RuntimeError("Could not complete fixture backup or restore.")


def verify_manual_review(api, origin, legacy_pending, friend, admin, password, friend_id, sql):
    assert legacy_pending.get("/auth/session")["status"] == "pending"
    assert legacy_pending.get("/wallet")["balance"] == 0
    member = api(origin)
    username = "fixturereview"
    contact = {"email": f"{username}@example.test", "phone": "+1 202 555 0142"}
    registration = {"username": username, "fullName": "Manual review fixture", "password": password,
                    "consentAccepted": True, **contact}
    mail_before = sql("SELECT count(*) FROM identity_mail_outbox")
    for required in contact:
        member.post("/auth/register", {key: value for key, value in registration.items() if key != required}, 400)
    _, result = member.post("/auth/register", registration, 201)
    assert result["status"] == "pending" and not result["verificationRequired"] and result["delivery"] is None
    session = member.login(username, password)
    assert session["mode"] == "main" and session["status"] == "pending"
    state = member.get("/auth/account-status")
    assert not state["requiresVerifiedEmail"] and not state["emailVerified"] and not state["emailDeliveryAvailable"]
    assert member.get("/preferences")["theme"] == "dark"
    member.request("PUT", "/preferences", {"theme": "light", "tabTitle": "", "tabIcon": "default",
                                          "compact": False, "notificationPreviews": False})
    assert member.get("/preferences")["theme"] == "light"
    assert member.get("/wallet")["balance"] == 0
    assert member.get("/wallet/balance")["balance"] == 0
    member.get("/explore/posts")
    member.get("/planner/events")
    member.get("/studio/boards")
    member.get("/games")

    friend_request = member.post("/friends/requests", {"username": "fixturefriend"}, 201)[1]
    friend.request("PATCH", f"/friends/requests/{friend_request['id']}", {"action": "accept"}, (204,))
    thread = member.post("/conversations/direct", {"userId": friend_id}, 201)[1]
    path = f"/conversations/{thread['id']}/messages"
    message = member.post(path, {"body": "Pending member can chat", "clientOperationId": str(uuid4())}, 201)[1]
    assert friend.get(path)["items"][0]["id"] == message["id"]
    unread = f"/conversations/unread?messageId={message['id']}"
    assert friend.get(unread)["messageUnread"]
    assert not member.get(unread)["messageUnread"]
    friend.post(f"/conversations/{thread['id']}/read", {"throughMessageId": message["id"]}, 204)
    assert not friend.get(unread)["messageUnread"]
    activity = next(row for row in member.get("/activity") if row["kind"] == "chat-message-sent")
    assert activity["title"] == "Sent a message" and activity["accountName"] == "Manual review fixture"
    assert activity["contextName"] == friend.get("/users/me")["displayName"]
    assert member.get("/wallet")["freeMessages"] == 9
    assert member.post("/wallet/claim", {}, 200)[1]["balance"] == 10
    game = member.post("/rooms", {"gameId": "tic-tac-toe"}, 201)[1]
    room = f"/rooms/{game['id']}"
    invite = member.post(room + "/invitations", {"username": "fixturefriend"}, 200)[1]
    friend.post(f"/rooms/invitations/{invite['id']}/accept", {}, 200)
    for player in (member, friend):
        player.post(room + "/ready", {"ready": True}, 200)
    member.post(room + "/start", {}, 200)
    assert member.get("/wallet")["balance"] == 0

    user_id = UUID(session["id"])
    directory = admin.get(f"/admin/users?q={username}&status=pending")
    assert directory["items"][0]["id"] == session["id"]
    assert sql("SELECT count(*) FROM identity_mail_outbox") == mail_before
    decision = f"/admin/users/{user_id}"
    member.request("PATCH", decision, {"status": "approved"}, (403,))
    review = admin.get(decision + "/contact-review")
    assert review["email"] == contact["email"] and review["phone"] == contact["phone"]
    admin.request("PATCH", decision, {"status": "approved", "reviewVersion": review["reviewVersion"]})
    approved = member.get("/auth/session")
    assert approved["status"] == "approved" and approved["sessionId"] == session["sessionId"]
    assert not member.get("/auth/account-status")["emailVerified"]
    assert member.get("/wallet")["balance"] == 500
    assert member.get("/wallet/balance")["balance"] == 500
    assert int(sql(f'''SELECT count(*) FROM social.delivery_outbox
                      WHERE "UserId" = '{user_id}' AND "Kind" = 'WalletChanged' ''')) > 0

    for status in ("rejected", "suspended", "archived"):
        admin.request("PATCH", decision, {"status": status, "reason": "Isolated moderation fixture"})
        member.request("GET", "/auth/session", expected=(401,))
        member.post("/auth/login", {"username": username, "password": password, "durationMinutes": 15}, 403)
        next_status = "restore" if status == "archived" else "pending"
        admin.request("PATCH", decision, {"status": next_status, "reason": "Reopen the isolated fixture"})
        assert member.login(username, password)["status"] == "pending"

    review = admin.get(decision + "/contact-review")
    admin.request("PATCH", decision, {"status": "approved", "reviewVersion": review["reviewVersion"]})
    assert member.get("/wallet")["balance"] == 500
    assert sql(f'''SELECT count(*) FROM wallet.wallet_ledger
                   WHERE "AccountId" = '{user_id}' AND "Kind" = 'joining-bonus' ''') == "1"
    print("Manual review verified required contacts, enabled app use, no queued mail, moderation and one joining credit.", flush=True)


def verify_password_recovery(api, origin, admin, env, password, sql):
    recovery = "/auth/password-recovery"
    username = "fixturereview"
    member, requester, stranger = (api(origin) for _ in range(3))
    account_id = UUID(member.login(username, password)["id"])
    started = requester.post(recovery, {"username": username, "message": "I need help signing in."}, 200)[1]
    stranger.request("GET", recovery, expected=(404,))
    unknown = stranger.post(recovery, {"username": "fixtureunknownmember", "message": "I need help signing in."}, 200)[1]
    assert requester.get(recovery)["id"] == started["id"] and stranger.get(recovery)["id"] == unknown["id"]
    assert set(started) == set(unknown) and "accountId" not in started
    assert started["messages"][0]["body"] == unknown["messages"][0]["body"]

    staff = f"/admin/password-recovery/{started['id']}"
    path = staff + "/temporary-password"
    assert admin.get(staff)["account"]["id"] == str(account_id)
    requester.request("GET", staff, expected=(401,))
    admin.post(path, {"verifiedOwnership": True, "channel": "phone", "reviewVersion": str(uuid4())}, 403)
    admin.post(staff + "/messages", {"message": "I can help through your saved contact."}, 200)
    assert requester.get(recovery)["messages"][-1]["fromAdmin"]
    requester.post(recovery + "/messages", {"message": "I can take a call now."}, 200)
    assert admin.get(staff)["thread"]["messages"][-1]["body"] == "I can take a call now."

    operator = admin.get("/auth/session")
    secret = base64.b32decode(env["Identity__Bootstrap__SuperTotpSecret"])
    digest = hmac.new(secret, struct.pack(">Q", int(time.time()) // 30), hashlib.sha1).digest()
    offset = digest[-1] & 15
    code = f'{(int.from_bytes(digest[offset:offset + 4], "big") & 0x7fffffff) % 1_000_000:06d}'
    admin.post("/admin/elevate", {"username": env["Identity__Bootstrap__SuperUsername"],
        "password": env["Identity__Bootstrap__SuperPassword"], "code": code}, 200)
    changed = admin.request("PATCH", f"/super-admin/admins/{operator['id']}", {"mayRecoverPasswords": True})[1]
    assert changed["mayRecoverPasswords"]
    admin.post("/admin/login", {"username": env["Identity__Bootstrap__AdminUsername"],
        "password": env["Identity__Bootstrap__AdminPassword"], "durationMinutes": 15}, 200)
    review = admin.get(f"/admin/users/{account_id}/contact-review")
    assert review["phone"] == "+1 202 555 0142"
    issue = {"channel": "phone", "reviewVersion": review["reviewVersion"], "verifiedOwnership": True}
    admin.post(path, {**issue, "verifiedOwnership": False}, 400)
    admin.post(path, {**issue, "reviewVersion": str(uuid4())}, 409)
    issued = admin.post(path, issue, 200)[1]["temporaryPassword"]
    replacement = {"username": username, "temporaryPassword": issued, "newPassword": secrets.token_urlsafe(24)}
    assert "temporaryPassword" not in requester.get(recovery)
    assert all(issued not in row["body"] for row in admin.get(staff)["thread"]["messages"])
    assert member.get("/auth/session")["id"] == str(account_id)

    sql(f'''UPDATE identity_password_recovery_requests SET "TemporaryExpiresAt" = NOW() - INTERVAL '1 second'
            WHERE "Id" = '{UUID(started["id"])}' ''')
    requester.post(recovery + "/replace", replacement, 400)
    issued = admin.post(path, issue, 200)[1]["temporaryPassword"]
    replacement["temporaryPassword"] = issued
    stranger.post(recovery + "/replace", {**replacement, "username": "fixturefriend"}, 400)
    requester.post("/auth/login", {"username": username, "password": issued, "durationMinutes": 15}, 401)
    with ThreadPoolExecutor(max_workers=2) as workers:
        replies = workers.map(lambda client: client.post(recovery + "/replace", replacement, 204, 400)[0],
                              (requester, stranger))
        assert sorted(replies) == [204, 400]
    assert requester.get(recovery)["closed"]
    member.request("GET", "/auth/session", expected=(401,))
    member.post("/auth/login", {"username": username, "password": password, "durationMinutes": 15}, 401)
    member.login(username, replacement["newPassword"])
    next_password = secrets.token_urlsafe(24)
    member.post("/auth/password", {"currentPassword": password, "newPassword": next_password}, 400)
    member.post("/auth/password", {"currentPassword": replacement["newPassword"], "newPassword": next_password}, 204)
    member.request("GET", "/auth/session", expected=(401,))
    member.login(username, next_password)
    assert sql(f'''SELECT count(*) FROM security_events WHERE "AccountId" = '{account_id}'
                    AND "Kind" IN ('password.temporary-issued', 'password.temporary-used', 'password.changed')''') == "4"
    print("Password recovery verified private conversations, staff approval, expiration, concurrent single use, session revocation and member password changes.", flush=True)


def run(args, scratch):
    smoke = runpy.run_path(str(Path(__file__).with_name("smoke-social.py")))
    api, account = smoke["Api"], smoke["account"]
    origin = f"http://localhost:{args.api_port}"
    suffix = uuid4().hex[:10]
    old_db, restored_db = f"fcm_v1_upgrade_{suffix}", f"fcm_v2_restore_{suffix}"
    pg = Path(args.pg_bin).resolve()
    admin_password = secrets.token_urlsafe(28)
    key = lambda: base64.b64encode(secrets.token_bytes(32)).decode()
    env = dict(os.environ)
    for name in list(env):
        if name.startswith(("PG", "Identity__", "Social__", "Wallet__", "Media__", "Frontend__", "Database__", "Push__",
                            "ConnectionStrings__", "ASPNETCORE_")):
            del env[name]
    env.update(
        PGHOST="127.0.0.1", PGPORT=str(args.pg_port), PGUSER=args.pg_user,
        ASPNETCORE_ENVIRONMENT="Development", ASPNETCORE_URLS=origin,
        Logging__LogLevel__Default="Warning", Database__Migrate="true",
        Identity__PublicUrl="http://localhost:4200", Identity__Email__Mode="Pickup",
        Identity__Email__PickupPath=str(scratch / "mail"), Identity__DataKey=key(),
        Social__DataKey=key(), Identity__Bootstrap__AdminUsername="fixtureadmin",
        Identity__Bootstrap__AdminPassword=admin_password, Identity__Bootstrap__AdminMaySuspend="true",
        Identity__Bootstrap__SuperUsername="fixturesuper",
        Identity__Bootstrap__SuperPassword=secrets.token_urlsafe(28),
        Identity__Bootstrap__SuperTotpSecret=base64.b32encode(secrets.token_bytes(20)).decode(),
    )
    if args.browser_assets:
        env["Frontend__Origins__0"] = "http://localhost:4297"
    if args.test_media:
        env.update(Media__Enabled="true", Media__GlobalBytes="10000000", Media__AccountBytes="10000000",
                   Database__StorageBudgetBytes="160000000", Media__FfmpegPath=args.ffmpeg,
                   Media__FfprobePath=args.ffprobe)
    def postgres(tool):
        return str(pg / (tool + (".exe" if os.name == "nt" else "")))

    def connection(database):
        return f"Host=127.0.0.1;Port={args.pg_port};Username={args.pg_user};Database={database}"

    created = []
    try:
        for database in (old_db, restored_db):
            subprocess.run([postgres("createdb"), database], env=env, check=True)
            created.append(database)
        env["ConnectionStrings__Platform"] = connection(old_db)
        alice, friend, admin, legacy_pending = (api(origin) for _ in range(4))
        password = f"Fixture-{secrets.token_urlsafe(26)}"
        with api_process(args.baseline_api, env, origin, scratch / "v1.log"):
            alice_id = account(alice, "fixturealice", password)
            friend_id = account(friend, "fixturefriend", password)
            account(legacy_pending, "fixturelegacyreview", password)
            admin.post("/admin/login", {"username": "fixtureadmin", "password": admin_password, "durationMinutes": 15}, 200)
            for account_id in (alice_id, friend_id):
                route = f"/admin/users/{account_id}"
                review = admin.get(route + "/contact-review")
                admin.request("PATCH", route, {"status": "approved", "reason": "Isolated upgrade fixture",
                                               "reviewVersion": review["reviewVersion"]})
            alice.request("PATCH", "/users/me", {"displayName": "Fixture Alice", "fullName": "Fixture Alice Name",
                                                "discoverable": False, "requireTrustedHistory": False})
            contact = alice.post("/friends/requests", {"username": "fixturefriend"}, 201)[1]
            friend.request("PATCH", f"/friends/requests/{contact['id']}", {"action": "accept"}, (204,))
            direct = alice.post("/conversations/direct", {"userId": friend_id}, 201)[1]
            messages = f"/conversations/{direct['id']}/messages"
            body = "V1 encrypted message preserved by the V2 fixture"
            message = alice.post(messages, {"body": body, "clientOperationId": str(uuid4())}, 201)[1]
            room = alice.post("/rooms", {"gameId": "tic-tac-toe", "solo": True}, 201)[1]
            route = f"/rooms/{room['id']}"
            alice.post(route + "/ready", {"ready": True}, 200)
            room = alice.post(route + "/start", {}, 200)[1]
            move = alice.post(route + "/moves", {"action": "place", "index": 4, "moveId": str(uuid4()),
                                                "version": room["version"]}, 200)[1]
            assert move["state"]["board"][4] == 0

        gpg_home = scratch / "keys"
        gpg_home.mkdir(mode=0o700)
        gpg = [args.gpg, "--homedir", "./keys", "--batch"]
        recipient = "upgrade-fixture@example.test"
        subprocess.run([*gpg, "--pinentry-mode", "loopback", "--passphrase", "", "--quick-generate-key",
                        recipient, "rsa2048", "encr", "1d"], env=env, cwd=scratch, check=True)
        archive = "fixture.dump.gpg"
        pipe([postgres("pg_dump"), "--format=custom", "--no-owner", "--no-acl", old_db],
             [*gpg, "--yes", "--encrypt", "--recipient", recipient, "--output", archive], env, scratch)
        pipe([*gpg, "--decrypt", archive],
             [postgres("pg_restore"), "--dbname", restored_db, "--no-owner", "--no-acl",
              "--exit-on-error", "--single-transaction"], env, scratch)
        print("Encrypted V1 fixture backup restored into a separate database.", flush=True)

        env["ConnectionStrings__Platform"] = connection(restored_db)
        if args.strict_approval:
            env["Identity__RequireApproval"] = "true"
        else:
            env["Identity__Email__Mode"] = "Disabled"
        for _ in range(2):
            with (scratch / "migration.log").open("ab") as stream:
                subprocess.run(["dotnet", str(args.target_api), "--migrate"], cwd=args.target_api.parent,
                               env=env, stdout=stream, stderr=subprocess.STDOUT, check=True)
        env["Database__Migrate"] = "false"
        with api_process(args.target_api, env, origin, scratch / "v2.log"):
            assert alice.get("/auth/session")["status"] == "approved"
            assert friend.get("/auth/session")["status"] == "approved"
            profile = alice.get("/users/me")
            assert profile["id"] == alice_id and profile["displayName"] == "Fixture Alice" and not profile["discoverable"]
            assert friend.get("/friends")["friends"][0]["id"] == alice_id
            saved = friend.get(messages)["items"]
            assert any(item["id"] == message["id"] and item["body"] == body for item in saved)
            assert alice.get(route)["state"]["board"] == move["state"]["board"]
            assert alice.get("/wallet")["balance"] == friend.get("/wallet")["balance"] == 500
            def maintain():
                subprocess.run(["dotnet", str(args.target_api), "--maintenance"], cwd=args.target_api.parent,
                               env=env, check=True, capture_output=True)
            def sql(statement):
                return subprocess.run([postgres("psql"), "-XAt", "-v", "ON_ERROR_STOP=1", "-d", restored_db,
                                       "-c", statement], env=env, check=True, capture_output=True, text=True).stdout.strip()
            if not args.strict_approval:
                verify_manual_review(api, origin, legacy_pending, friend, admin, password, friend_id, sql)
            assert not alice.get("/notifications/push")["categories"]["planner"]
            assert not friend.get("/notifications/push")["categories"]["planner"]
            push_choices = {"friends": True, "groups": True, "messages": False}
            friend.request("PUT", "/notifications/push/categories", {**push_choices, "planner": True, "wallet": True,
                           "challenges": True, "gameInvites": True}, (204,))
            friend.request("PUT", "/notifications/push/categories", push_choices, (204,))
            categories = friend.get("/notifications/push")["categories"]
            assert categories["planner"] and categories["wallet"] and categories["challenges"] and categories["gameInvites"]
            lobby = alice.post("/rooms", {"gameId": "tic-tac-toe"}, 201)[1]
            invite_path = f"/rooms/{lobby['id']}/invitations"
            invitation = alice.post(invite_path, {"username": "fixturefriend"}, 200)[1]
            assert alice.post(invite_path, {"username": "fixturefriend"}, 200)[1]["id"] == invitation["id"]
            invite_id = UUID(invitation["id"])
            assert any(row["id"] == invitation["id"] for row in friend.get("/rooms/invitations"))
            assert len([row for row in friend.get("/notifications") if row["kind"] == "game-invitation"
                        and row["referenceId"] == invitation["id"]]) == 1
            inbox = next(row for row in friend.get("/notifications") if row["kind"] == "game-invitation"
                         and row["referenceId"] == invitation["id"])
            unread_before = friend.get("/notifications/unread")["count"]
            friend.post(f"/notifications/{inbox['id']}/read", {}, 204)
            assert friend.get("/notifications/unread")["count"] == unread_before - 1
            assert sql(f'''SELECT count(*) FROM social.push_outbox WHERE "Category" = 'game-invite'
                            AND "GameInvitationId" = '{invite_id}' AND "UserId" = '{UUID(friend_id)}' ''') == "1"
            assert sql(f'''SELECT count(*) FROM social.delivery_outbox WHERE "Kind" = 'GameInvitationReceived'
                            AND "ReferenceId" = '{invite_id}' ''') == "1"
            friend.request("POST", f"/rooms/invitations/{invite_id}/decline", {}, (204,))
            assert all(row["id"] != invitation["id"] for row in friend.get("/rooms/invitations"))
            reminder = alice.post("/planner/events", {"title": "Isolated reminder test", "category": "gaming",
                "startsAt": (datetime.now(timezone.utc) + timedelta(minutes=20)).isoformat(), "guests": [friend_id],
                "operationId": str(uuid4()), "reminderMinutes": 15}, 201)[1]
            friend.request("PUT", f"/planner/events/{reminder['id']}/rsvp", {"status": "going"}, (204,))
            event_key = UUID(reminder["id"])
            assert sql(f"""SELECT ("ReminderAt" > NOW() AND EXTRACT(EPOCH FROM ("StartsAt" - "ReminderAt")) = 900)
                          FROM community.planner_events WHERE "Id" = '{event_key}'""") == "t"
            sql(f"""UPDATE community.planner_events SET "ReminderAt" = NOW() - INTERVAL '1 second' WHERE "Id" = '{event_key}'""")
            maintain()
            maintain()
            for label, attendee in (("organizer", alice), ("guest", friend)):
                messages_for_plan = [item for item in attendee.get("/notifications")
                                     if item["kind"] == "planner-reminder" and item["referenceId"] == reminder["id"]]
                assert len(messages_for_plan) == 1, (label, len(messages_for_plan))
            assert sql(f'''SELECT count(*), count(*) FILTER (WHERE "UserId" = '{UUID(friend_id)}'
                              AND "Category" = 'plan-remind') FROM social.push_outbox
                              WHERE "PlannerEventId" = '{event_key}' ''') == "2|1"
            if args.test_media:
                media_test = runpy.run_path(str(Path(__file__).with_name("smoke-chat-media.py")))["run"]
                media_test(api(origin), alice, friend, admin, direct["id"], scratch, args.ffmpeg, sql, maintain)
            if not args.strict_approval:
                verify_password_recovery(api, origin, admin, env, password, sql)
        if args.browser_assets:
            # HTTP and browser checks share fixture accounts. Start a new host so both run at the real rate limits.
            with api_process(args.target_api, env, origin, scratch / "v2-browser.log"):
                browser_env = dict(os.environ, FCM_BROWSER_API=origin, FCM_BROWSER_MAIL=env["Identity__Email__PickupPath"],
                                   FCM_BROWSER_ADMIN_PASSWORD=admin_password, FCM_BROWSER_ASSETS=str(args.browser_assets),
                                   FCM_BROWSER_LEGACY_PASSWORD=password, FCM_BROWSER_LEGACY_CONVERSATION=direct["id"],
                                   FCM_BROWSER_STRICT_APPROVAL="true" if args.strict_approval else "false",
                                   FCM_BROWSER_TEST_MEDIA="true" if args.test_media else "false",
                                   FCM_BROWSER_TEST_PRESENCE="true" if args.test_presence else "false")
                subprocess.run(["node", str(Path(__file__).resolve().with_name("test-v2-browser.mjs"))],
                               env=browser_env, check=True)
        print("V2 preserved accounts, browser sessions, profile settings, friendship, encrypted message and game board.")
        print("Two migration passes produced one 500-coin joining credit per legacy approved account.")
        print("Repeated maintenance preserved one Planner reminder per eligible attendee and queued Web Push only for the opted-in guest.")
        print("A game invitation retry preserved one inbox item, realtime event and opt-in push job.")
    finally:
        for database in reversed(created):
            subprocess.run([postgres("dropdb"), "--force", database], env=env, check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline-api", type=lambda value: Path(value).resolve(), required=True)
    parser.add_argument("--target-api", type=lambda value: Path(value).resolve(), required=True)
    parser.add_argument("--pg-bin", default=".")
    parser.add_argument("--pg-user", default="fcm")
    parser.add_argument("--pg-port", type=int, required=True)
    parser.add_argument("--api-port", type=int, default=5189)
    parser.add_argument("--gpg", default="gpg")
    parser.add_argument("--browser-assets", type=lambda value: Path(value).resolve())
    parser.add_argument("--test-media", action="store_true")
    parser.add_argument("--test-presence", action="store_true")
    parser.add_argument("--strict-approval", action="store_true")
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--ffprobe", default="ffprobe")
    with tempfile.TemporaryDirectory(prefix="fcm-v2-upgrade-") as temporary:
        run(parser.parse_args(), Path(temporary))
