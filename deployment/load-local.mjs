import assert from 'node:assert/strict';
import { createHash, randomBytes, randomUUID } from 'node:crypto';
import { execFile, spawn, spawnSync } from 'node:child_process';
import { once } from 'node:events';
import { access, readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { createServer } from 'node:net';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';

const run = promisify(execFile);
const require = createRequire(new URL('../frontend/package.json', import.meta.url));
const { HubConnectionBuilder, HttpTransportType, LogLevel } = require('@microsoft/signalr');
const population = 100;
const apiPort = 5190;
const apiOrigin = 'http://127.0.0.1:' + apiPort;
const browserOrigin = 'http://localhost:4200';
const databaseName = 'fcm_load_' + randomBytes(8).toString('hex');
const postgresPort = process.env.FCM_LOAD_PG_PORT || '55432';
const postgresUser = process.env.FCM_LOAD_PG_USER || 'fcm';
const psqlPath = process.env.FCM_LOAD_PSQL || 'psql';
const apiDll = fileURLToPath(new URL('../backend/FriendsPlatform.Api/bin/Release/net10.0/FriendsPlatform.Api.dll', import.meta.url));
assert.match(postgresPort, /^\d{1,5}$/);
assert.ok(Number(postgresPort) >= 1 && Number(postgresPort) <= 65535);
assert.match(postgresUser, /^[A-Za-z_][A-Za-z0-9_]{0,30}$/);

const users = Array.from({ length: population }, (_, index) => ({
  id: randomUUID(),
  index,
  sessionId: randomUUID(),
  session: randomBytes(32).toString('base64url'),
  channel: null,
  connected: false,
  reconnecting: false,
  reconnectedAt: null,
  closed: false,
  eventCount: 0,
}));
const extraClients = [];
const pairs = Array.from({ length: population / 2 }, (_, index) => ({
  first: users[index * 2],
  second: users[index * 2 + 1],
}));

const serviceEnvironment = {
  ...process.env,
  ASPNETCORE_ENVIRONMENT: 'Development',
  DOTNET_ENVIRONMENT: 'Development',
  ASPNETCORE_URLS: apiOrigin,
  Frontend__Origins__0: browserOrigin,
  ConnectionStrings__Platform: 'Host=127.0.0.1;Port=' + postgresPort + ';Database=' + databaseName
    + ';Username=' + postgresUser + ';SSL Mode=Disable',
  Identity__DataKey: randomBytes(32).toString('base64'),
  Social__DataKey: randomBytes(32).toString('base64'),
  Identity__Email__Mode: 'Disabled',
  Identity__Bootstrap__AdminUsername: '',
  Identity__Bootstrap__AdminPassword: '',
  Identity__Bootstrap__SuperUsername: '',
  Identity__Bootstrap__SuperPassword: '',
  Identity__Bootstrap__SuperTotpSecret: '',
  Push__Subject: '',
  Push__PublicKey: '',
  Push__PrivateKey: '',
  Logging__LogLevel__Default: 'Error',
};

const latencies = new Map();
const failures = new Map();
const expectedErrors = new Map();
const resources = [];
const backendCpu = new Map();
const healthStarts = [];
let created = false;
let backend;
let sampling = false;

function sql(db, input) {
  const result = spawnSync(psqlPath, ['-X', '-q', '-A', '-t', '-w', '-v', 'ON_ERROR_STOP=1', '-h',
    '127.0.0.1', '-p', postgresPort, '-U', postgresUser, '-d', db], { input, encoding: 'utf8', windowsHide: true });
  if (result.error) throw result.error;
  if (result.status !== 0) throw new Error('Local PostgreSQL command failed against ' + db
    + ' (psql exit ' + result.status + '). Check the local test role and schema.');
  return result.stdout.trim();
}

function seed() {
  const sqlText = [];
  const id = value => "'" + value + "'";
  for (const user of users) {
    const name = id('loadtester' + user.index);
    const hash = createHash('sha256').update(user.session).digest('hex').toUpperCase();
    sqlText.push(
      'INSERT INTO public.users ("Id","OwnerId","Username","NormalizedUsername","DisplayName","Mode","Status","Discoverable","RequireTrustedHistory","EmailVerifiedAt","CreatedAt","Version") VALUES ('
        + [id(user.id), id(user.id), name, 'upper(' + name + ')', name, "'main'", "'approved'", 'true', 'false', 'now()', 'now()', 'gen_random_uuid()'].join(',') + ');',
      'INSERT INTO public.sessions ("Id","AccountId","TokenHash","DeviceLabel","CreatedAt","LastSeenAt","ExpiresAt","Version") VALUES ('
        + [id(user.sessionId), id(user.id), id(hash), "'Local test'", 'now()', 'now()', "now() + interval '45 minutes'", 'gen_random_uuid()'].join(',') + ');',
    );
  }
  for (const { first, second } of pairs) {
    const [left, right] = [first.id, second.id].sort();
    sqlText.push('INSERT INTO social.friendships ("LeftId","RightId","CreatedAt") VALUES (' + id(left) + ',' + id(right) + ',now());');
  }
  sql(databaseName, 'BEGIN;\n' + sqlText.join('\n') + '\nCOMMIT;\n');
}

async function requireFreeApiPort() {
  const probe = createServer();
  probe.listen(apiPort, '127.0.0.1');
  await once(probe, 'listening');
  await new Promise((resolve, reject) => probe.close(error => error ? reject(error) : resolve()));
}

async function startBackend(migrate) {
  const start = performance.now();
  backend = spawn('dotnet', [apiDll], {
    env: { ...serviceEnvironment, Database__Migrate: String(migrate) },
    stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true,
  });
  let stderr = '';
  backend.stdout.resume();
  backend.stderr.on('data', data => { stderr = (stderr + data).slice(-3000); });
  for (let i = 0; i < 100; i++) {
    if (backend.exitCode !== null) throw new Error('Local API exited during startup. ' + stderr);
    try {
      const response = await fetch(apiOrigin + '/api/v1/health/ready', { signal: AbortSignal.timeout(1000), redirect: 'error' });
      if (response.ok) {
        await response.body.cancel();
        healthStarts.push(performance.now() - start);
        return;
      }
    } catch {
      // Readiness may be unavailable while Kestrel starts.
    }
    await delay(150);
  }
  throw new Error('Local API did not become ready. ' + stderr);
}

async function stopBackend() {
  if (!backend || backend.exitCode !== null) return;
  await sample();
  const stopped = once(backend, 'exit');
  backend.kill();
  await stopped;
}

async function sample() {
  if (sampling || !backend?.pid || backend.exitCode !== null) return;
  const pid = backend.pid;
  sampling = true;
  try {
    let bytes;
    let cpu;
    if (process.platform === 'win32') {
      const script = '$p=Get-Process -Id ' + pid + '; Write-Output "$($p.WorkingSet64),$([int]$p.TotalProcessorTime.TotalMilliseconds)"';
      const { stdout } = await run('powershell.exe', ['-NoLogo', '-NoProfile', '-NonInteractive', '-Command', script], {
        timeout: 2000, windowsHide: true,
      });
      [bytes, cpu] = stdout.trim().split(',').map(Number);
    } else if (process.platform === 'linux') {
      const [status, stat] = await Promise.all([readFile('/proc/' + pid + '/status', 'utf8'), readFile('/proc/' + pid + '/stat', 'utf8')]);
      bytes = Number(status.match(/^VmRSS:\s*(\d+)/m)?.[1]) * 1024;
      const values = stat.split(') ').at(-1).split(' ');
      const { stdout } = await run('getconf', ['CLK_TCK']);
      cpu = (Number(values[11]) + Number(values[12])) * 1000 / Number(stdout);
    }
    if (Number.isFinite(bytes) && Number.isFinite(cpu)) {
      resources.push(bytes);
      backendCpu.set(pid, Math.max(backendCpu.get(pid) ?? 0, cpu));
    }
  } catch {
    // Terminating a process can race with the final sample.
  } finally {
    sampling = false;
  }
}

function count(map, key) {
  map.set(key, (map.get(key) ?? 0) + 1);
}

function cookie(user) {
  const values = ['fcm.session=' + user.session];
  if (user.elevation) values.push('fcm.elevation=' + user.elevation);
  if (user.device) values.push('fcm.device=' + user.device);
  return values.join('; ');
}

async function http(user, method, path, phase, body, expected = 200) {
  const started = performance.now();
  const headers = { Cookie: cookie(user), Origin: browserOrigin };
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  const entries = latencies.get(phase) ?? [];
  latencies.set(phase, entries);
  try {
    const response = await fetch(apiOrigin + '/api/v1' + path, {
      method, headers, body: body === undefined ? undefined : JSON.stringify(body),
      signal: AbortSignal.timeout(15000), redirect: 'error',
    });
    if (response.status !== expected) {
      count(failures, phase + ':' + response.status);
      await response.body?.cancel();
      throw new Error(phase + ' returned HTTP ' + response.status + ', expected ' + expected);
    }
    if (response.status >= 400) count(expectedErrors, phase + ':' + response.status);
    if (response.status === 204 || response.status >= 400) {
      await response.body?.cancel();
      return null;
    }
    return await response.json();
  } catch (error) {
    if (!String(error.message).startsWith(phase + ' returned HTTP ')) count(failures, phase + ':transport');
    throw error;
  } finally {
    entries.push(performance.now() - started);
  }
}

function makeSocket(user, reconnect = true) {
  const builder = new HubConnectionBuilder()
    .withUrl(apiOrigin + '/hubs/realtime', {
      skipNegotiation: true, transport: HttpTransportType.WebSockets,
      headers: { Cookie: cookie(user), Origin: browserOrigin },
    })
    .configureLogging(LogLevel.None);
  if (reconnect) {
    builder.withAutomaticReconnect({
      nextRetryDelayInMilliseconds: ({ previousRetryCount, elapsedMilliseconds }) =>
        elapsedMilliseconds > 45000 ? null : Math.min(3000, 200 * (2 ** previousRetryCount)) + Math.floor(Math.random() * 300),
    });
  }
  const connection = builder.build();
  user.messageEvents = [];
  user.roomEvents = [];
  user.revocations = [];
  user.activityEvents = [];
  connection.on('GameStateChanged', event => {
    user.eventCount++;
    user.roomEvents.push(event);
  });
  connection.on('MessageCreated', event => user.messageEvents.push(event));
  connection.on('SessionRevoked', event => user.revocations.push(event.sessionId));
  connection.on('ActivityChanged', event => user.activityEvents.push(event));
  connection.onreconnecting(() => { user.reconnecting = true; });
  connection.onreconnected(() => { user.reconnectedAt = performance.now(); });
  connection.onclose(() => { user.closed = true; });
  user.channel = connection;
  return connection;
}

async function waitFor(condition, duration, name) {
  const end = performance.now() + duration;
  while (!condition() && performance.now() < end) await delay(100);
  assert.ok(condition(), name);
}

function latencySummary(data) {
  const values = [...data].sort((a, b) => a - b);
  const percentile = p => values[Math.max(0, Math.ceil(values.length * p) - 1)]?.toFixed(1);
  return { requests: values.length, p50Ms: Number(percentile(.50)), p95Ms: Number(percentile(.95)) };
}

function pairedJob(fn) {
  return Promise.all(pairs.map(fn));
}

async function scenario() {
  const healthyUsers = await Promise.all(users.map(user => http(user, 'GET', '/auth/session', 'session_100')));
  assert.equal(healthyUsers.length, population);
  const socketStart = performance.now();
  await Promise.all(users.map(async user => {
    await makeSocket(user).start();
    user.connected = true;
  }));
  const socketsReadyMs = performance.now() - socketStart;

  await pairedJob(async pair => {
    pair.room = await http(pair.first, 'POST', '/rooms', 'room_create', { gameId: 'tic-tac-toe', turnSeconds: 180 }, 201);
    pair.conversation = await http(pair.first, 'POST', '/conversations/direct', 'chat_open', { userId: pair.second.id }, 201);
  });
  await pairedJob(pair => http(pair.second, 'POST', '/rooms/join', 'room_join', { code: pair.room.code }));
  await pairedJob(async pair => {
    // Lobby readiness writes are intentionally ordered within a room because they share an optimistic version.
    await http(pair.first, 'POST', '/rooms/' + pair.room.id + '/ready', 'room_ready', { ready: true });
    await http(pair.second, 'POST', '/rooms/' + pair.room.id + '/ready', 'room_ready', { ready: true });
    pair.room = await http(pair.first, 'POST', '/rooms/' + pair.room.id + '/start', 'room_start', {});
  });

  await waitFor(() => users.every(user => user.eventCount > 0), 8000, 'Every player received a SignalR game update');
  const allPlayersFetch = () => Promise.all(pairs.flatMap(pair => [pair.first, pair.second]
    .map(user => http(user, 'GET', '/rooms/' + pair.room.id, 'room_snapshot_100'))));
  await allPlayersFetch();

  // Capture a recipient cursor before message writes, as if its UI went offline without applying live delivery.
  await pairedJob(async pair => {
    pair.cursor = (await http(pair.second, 'GET', '/conversations/events', 'chat_cursor_before')).nextCursor;
  });

  await Promise.all(pairs.flatMap(pair => [
    (async () => {
      pair.move = { action: 'place', index: 4, version: pair.room.version, moveId: randomUUID() };
      pair.room = await http(pair.first, 'POST', '/rooms/' + pair.room.id + '/moves', 'game_move', pair.move);
    })(),
    (async () => {
      pair.message = { body: 'Synthetic local delivery check', clientOperationId: randomUUID() };
      await http(pair.first, 'POST', '/conversations/' + pair.conversation.id + '/messages', 'chat_send', pair.message, 201);
    })(),
  ]));

  await sample();
  const restartStarted = performance.now();
  await stopBackend();
  await delay(750);
  await startBackend(false);
  await waitFor(() => users.every(user => user.reconnectedAt !== null), 50000, 'All WebSockets reconnected after process restart');
  const reconnectTimes = users.map(user => user.reconnectedAt - restartStarted);
  await pairedJob(async pair => {
    const [sync, room] = await Promise.all([
      http(pair.second, 'GET', '/conversations/events?after=' + pair.cursor, 'chat_sync'),
      http(pair.first, 'POST', '/rooms/' + pair.room.id + '/moves', 'game_idempotent_retry', pair.move),
    ]);
    assert.ok(sync.items.some(item => item.kind === 'MessageCreated' && item.conversationId === pair.conversation.id));
    assert.equal(room.version, pair.room.version);
    assert.equal(room.state.board[4], 0);
    await http(pair.first, 'POST', '/conversations/' + pair.conversation.id + '/messages', 'chat_idempotent_retry', pair.message);
    const history = await http(pair.second, 'GET', '/conversations/' + pair.conversation.id + '/messages', 'chat_history');
    assert.equal(history.items.filter(item => item.clientOperationId === pair.message.clientOperationId).length, 1);
  });
  const snapshots = await allPlayersFetch();
  assert.equal(snapshots.filter(snapshot => snapshot.state.board[4] === 0).length, population);
  await sample();

  return {
    simulatedUsers: population,
    websocketInitialConnections: users.filter(user => user.connected).length,
    websocketAllReadyMs: Number(socketsReadyMs.toFixed(1)),
    websocketReconnecting: users.filter(user => user.reconnecting).length,
    websocketReconnected: users.filter(user => user.reconnectedAt !== null).length,
    websocketUnexpectedCloses: users.filter(user => user.closed).length,
    websocketGameEvents: users.reduce((count, user) => count + user.eventCount, 0),
    websocketReconnectMsFromRestart: latencySummary(reconnectTimes),
    httpOverall: latencySummary([...latencies.values()].flat()),
    httpByPhase: Object.fromEntries([...latencies].map(([name, values]) => [name, latencySummary(values)])),
    unexpectedErrors: Object.fromEntries(failures),
    expectedErrors: Object.fromEntries(expectedErrors),
    backendReadinessMs: healthStarts.map(milliseconds => Number(milliseconds.toFixed(1))),
    backendPeakSampledRssMiB: resources.length ? Number((Math.max(...resources) / 2 ** 20).toFixed(1)) : null,
    backendSampledCpuSeconds: backendCpu.size ? Number(([...backendCpu.values()].reduce((sum, cpu) => sum + cpu, 0) / 1000).toFixed(2)) : null,
    fixtureDatabaseSizeMiB: Number((Number(sql(databaseName, 'SELECT pg_database_size(current_database());\n')) / 2 ** 20).toFixed(1)),
    verifiedMissedChatEvents: pairs.length,
    verifiedIdempotentChatRetries: pairs.length,
    verifiedIdempotentGameMoveRetries: pairs.length,
    verifiedRestoredGameSnapshots: snapshots.length,
  };
}

function fixtureSession(account, lifetimeSeconds, parentId = null) {
  const user = { id: account.id, sessionId: randomUUID(), session: randomBytes(32).toString('base64url'), eventCount: 0 };
  const sessionHash = createHash('sha256').update(user.session).digest('hex').toUpperCase();
  assert.match(String(lifetimeSeconds), /^\d+$/);
  sql(databaseName, 'INSERT INTO public.sessions ("Id","AccountId","TokenHash","DeviceLabel","CreatedAt","LastSeenAt","ExpiresAt","Version","ParentId")'
    + " VALUES ('" + user.sessionId + "','" + user.id + "','" + sessionHash + "','Local lifecycle fixture',now(),now(),"
    + "now() + interval '" + lifetimeSeconds + " seconds',gen_random_uuid()," + (parentId ? "'" + parentId + "'" : "NULL") + ");\n");
  extraClients.push(user);
  return user;
}

async function verifyOfflinePair(pair) {
  // Give the host the next turn before taking the guest's transport offline.
  const roomPath = '/rooms/' + pair.room.id;
  const before = await http(pair.second, 'POST', roomPath + '/moves', 'lifecycle_room_turn',
    { moveId: randomUUID(), version: pair.room.version, action: 'place', index: 0 });
  const cursor = (await http(pair.second, 'GET', '/conversations/events', 'lifecycle_cursor_before')).nextCursor;
  await pair.second.channel.stop();
  const chatPath = '/conversations/' + pair.conversation.id + '/messages';
  await http(pair.first, 'POST', chatPath, 'lifecycle_offline_chat',
    { body: 'Synthetic offline interval', clientOperationId: randomUUID() }, 201);
  const moved = await http(pair.first, 'POST', roomPath + '/moves', 'lifecycle_offline_move',
    { moveId: randomUUID(), version: before.version, action: 'place', index: 2 });

  await makeSocket(pair.second).start();
  await pair.second.channel.invoke('JoinRoom', pair.room.id);
  const [events, room] = await Promise.all([
    http(pair.second, 'GET', '/conversations/events?after=' + cursor, 'lifecycle_cursor_after'),
    http(pair.second, 'GET', roomPath, 'lifecycle_room_restore'),
  ]);
  assert.ok(events.items.some(event => event.kind === 'MessageCreated' && event.conversationId === pair.conversation.id));
  assert.equal(room.version, moved.version);
  assert.equal(room.state.board[2], 0);
}

async function verifyStaleGroup(pair) {
  const reopened = await http(pair.first, 'POST', '/groups', 'lifecycle_group_create',
    { title: 'Synthetic lifecycle group', memberIds: [pair.second.id] }, 201);
  const groupId = reopened.id;
  const invites = await http(pair.second, 'GET', '/groups/invitations', 'lifecycle_group_invites');
  const invite = invites.find(row => row.conversationId === groupId);
  assert.ok(invite);
  await http(pair.second, 'POST', '/groups/invitations/' + invite.id, 'lifecycle_group_accept', { accept: true }, 204);
  await pair.second.channel.invoke('JoinConversation', groupId);

  const messagesPath = '/conversations/' + groupId + '/messages';
  await http(pair.first, 'POST', messagesPath, 'lifecycle_group_send_active',
    { body: 'Synthetic member message', clientOperationId: randomUUID() }, 201);
  await waitFor(() => pair.second.messageEvents.some(event => event.conversationId === groupId),
    8000, 'Current group member receives a chat invalidation');
  const oldCount = pair.second.messageEvents.length;

  await http(pair.first, 'DELETE', '/groups/' + groupId + '/members/' + pair.second.id, 'lifecycle_group_remove', undefined, 204);
  await assert.rejects(pair.second.channel.invoke('JoinConversation', groupId), /Conversation unavailable/);
  await assert.rejects(pair.second.channel.invoke('SetTyping', groupId, true), /Conversation unavailable/);
  await http(pair.second, 'GET', messagesPath, 'lifecycle_group_history_denied', undefined, 404);

  // Simulate a durable delivery queued before membership was revoked, but dispatched afterward.
  const queued = Number(sql(databaseName,
    'INSERT INTO social.delivery_outbox ("UserId","ConversationId","Kind","CreatedAt","NextAttemptAt","Attempts")'
    + " VALUES ('" + pair.second.id + "','" + groupId + "','MessageCreated',now(),now(),0) RETURNING \"Sequence\";\n"));
  assert.ok(Number.isSafeInteger(queued) && queued > 0);
  await http(pair.first, 'POST', messagesPath, 'lifecycle_group_send_after_removal',
    { body: 'Synthetic post-removal message', clientOperationId: randomUUID() }, 201);
  await waitFor(() => pair.first.messageEvents.some(event => event.conversationId === groupId && event.sequence > queued),
    8000, 'Authorized group recipient received the next delivery after the stale row');
  assert.ok(!pair.second.messageEvents.slice(oldCount).some(event => event.conversationId === groupId));
  const after = await http(pair.second, 'GET', '/conversations/events?after=' + (queued - 1), 'lifecycle_stale_cursor');
  assert.ok(!after.items.some(event => event.conversationId === groupId));
}

async function verifyStaleRoom(pair) {
  const before = pair.second.roomEvents.length;
  await pair.second.channel.invoke('JoinRoom', pair.room.id);
  await http(pair.second, 'POST', '/rooms/' + pair.room.id + '/leave', 'lifecycle_room_leave', {});
  await assert.rejects(pair.second.channel.invoke('JoinRoom', pair.room.id), /Room unavailable/);
  await waitFor(() => pair.first.roomEvents.some(event => event.roomId === pair.room.id && event.version > pair.room.version),
    8000, 'Remaining game member receives the leave transition');
  assert.ok(!pair.second.roomEvents.slice(before).some(event => event.roomId === pair.room.id && event.version > pair.room.version));
}

async function verifyRevokedConnections(pair) {
  const victim = pair.second;
  const sameSession = { id: victim.id, session: victim.session, sessionId: victim.sessionId, eventCount: 0 };
  const otherSession = fixtureSession(victim, 900);
  extraClients.push(sameSession);
  await Promise.all([makeSocket(sameSession, false).start(), makeSocket(otherSession, false).start()]);

  const chatPath = '/conversations/' + pair.conversation.id + '/messages';
  const before = sameSession.messageEvents.length;
  await http(pair.first, 'POST', chatPath, 'lifecycle_multi_socket_delivery',
    { body: 'Synthetic multi-connection message', clientOperationId: randomUUID() }, 201);
  await waitFor(() => sameSession.messageEvents.length > before && otherSession.messageEvents.length > 0,
    8000, 'Both additional valid transports receive the selected chat invalidation');

  // Revoke a specific device session from another session for the same test account.
  await http(otherSession, 'DELETE', '/sessions/' + victim.sessionId, 'lifecycle_revoke', undefined, 204);
  await waitFor(() => sameSession.closed && victim.revocations.includes(victim.sessionId),
    6000, 'Both transports of the revoked session receive closure');
  assert.ok(sameSession.revocations.includes(victim.sessionId));
  assert.ok(!otherSession.closed);

  const refused = { id: victim.id, session: victim.session, sessionId: victim.sessionId };
  extraClients.push(refused);
  await assert.rejects(makeSocket(refused, false).start());
  await http(victim, 'POST', '/auth/extend', 'lifecycle_revoked_extend', { durationMinutes: 15 }, 401);
  await http(otherSession, 'GET', '/auth/session', 'lifecycle_other_session');
  const authorized = otherSession.messageEvents.length;
  const oldCount = victim.messageEvents.length;
  await http(pair.first, 'POST', chatPath, 'lifecycle_after_revoke',
    { body: 'Synthetic valid-session-only message', clientOperationId: randomUUID() }, 201);
  await waitFor(() => otherSession.messageEvents.length > authorized, 8000, 'The independent session still receives delivery');
  assert.equal(victim.messageEvents.length, oldCount);
}

async function verifyExpiry(account) {
  const user = fixtureSession(account, 3);
  const observedAt = performance.now();
  const session = await http(user, 'GET', '/auth/session', 'lifecycle_before_expiry');
  const deadline = observedAt + Date.parse(session.expiresAt) - Date.parse(session.serverTime);
  await makeSocket(user, false).start();
  await waitFor(() => user.closed, 10000, 'Server closes a previously authenticated WebSocket at expiration');
  await delay(Math.max(0, deadline - performance.now()) + 150);
  await http(user, 'GET', '/auth/session', 'lifecycle_expired_session', undefined, 401);
  const refused = { id: user.id, session: user.session, sessionId: user.sessionId };
  extraClients.push(refused);
  await assert.rejects(makeSocket(refused, false).start());
  await http(user, 'POST', '/auth/extend', 'lifecycle_expired_extend', { durationMinutes: 15 }, 401);
}

function fixtureAdminAccount(mode, role) {
  assert.ok(mode === 'admin' || mode === 'super');
  const id = randomUUID();
  const name = 'synthetic-' + mode;
  sql(databaseName, 'INSERT INTO public.users ("Id","OwnerId","Username","NormalizedUsername","DisplayName","Mode","Status","Discoverable","RequireTrustedHistory","CreatedAt","Version")'
    + " VALUES ('" + id + "','" + id + "','" + name + "',upper('" + name + "'),'" + name + "','" + mode + "','approved',false,false,now(),gen_random_uuid());\n"
    + 'INSERT INTO public.role_grants ("AccountId","RoleName")'
    + " VALUES ('" + id + "','" + role + "');\n");
  return { id };
}

async function verifyInvestigation(pair) {
  const normal = fixtureSession(fixtureAdminAccount('admin', 'normal-admin'), 240);
  const superAccount = fixtureAdminAccount('super', 'super-admin');
  const stepUp = fixtureSession(superAccount, 180, normal.sessionId);
  const elevated = { id: stepUp.id, session: normal.session, elevation: stepUp.session, sessionId: stepUp.sessionId };
  extraClients.push(elevated);
  await Promise.all([makeSocket(normal, false).start(), makeSocket(elevated, false).start()]);
  await assert.rejects(normal.channel.invoke('JoinInvestigation', pair.first.id), /Investigation unavailable/);
  await assert.rejects(pair.second.channel.invoke('JoinInvestigation', pair.first.id), /Investigation unavailable/);
  await elevated.channel.invoke('JoinInvestigation', pair.first.id);

  const audited = Number(sql(databaseName, 'SELECT count(*) FROM public.security_events WHERE "AccountId" = '
    + "'" + pair.first.id + "' AND \"ActorId\" = '" + superAccount.id + "' AND \"Kind\" = 'investigation.live-subscribe';\n"));
  assert.equal(audited, 1);
  await http(pair.second, 'POST', '/groups', 'lifecycle_unrelated_activity', { title: 'Synthetic unrelated activity' }, 201);
  await http(pair.first, 'POST', '/groups', 'lifecycle_observed_activity', { title: 'Synthetic observed activity' }, 201);
  await waitFor(() => elevated.activityEvents.length > 0, 8000, 'Authorized Super Admin receives scoped activity invalidation');
  assert.deepEqual(elevated.activityEvents, [{ userId: pair.first.id, version: 1 }]);
  assert.equal(normal.activityEvents.length, 0);

  // A long-lived elevated socket must lose eligibility when its live permission changes.
  sql(databaseName, "DELETE FROM public.role_grants WHERE \"AccountId\" = '" + superAccount.id + "';\n");
  await http(pair.first, 'POST', '/groups', 'lifecycle_activity_after_permission_removed',
    { title: 'Synthetic denied activity' }, 201);
  await assert.rejects(elevated.channel.invoke('JoinInvestigation', pair.first.id), /Investigation unavailable/);
  assert.equal(elevated.activityEvents.length, 1);
}

async function verifyTrustedHistory(pair) {
  const guest = pair.second;
  const deviceId = randomUUID();
  const device = randomBytes(32).toString('base64url');
  const deviceHash = createHash('sha256').update(device).digest('hex').toUpperCase();
  sql(databaseName, 'INSERT INTO public.trusted_devices ("Id","AccountId","TokenHash","Label","CreatedAt")'
    + " VALUES ('" + deviceId + "','" + guest.id + "','" + deviceHash + "','Synthetic trusted device',now());\n"
    + 'UPDATE public.sessions SET "DeviceId" = ' + "'" + deviceId + "' WHERE \"Id\" = '" + guest.sessionId + "';\n"
    + 'UPDATE public.users SET "RequireTrustedHistory" = true WHERE "Id" = ' + "'" + guest.id + "';\n");

  const trusted = { id: guest.id, sessionId: guest.sessionId, session: guest.session, device, eventCount: 0 };
  extraClients.push(trusted);
  await makeSocket(trusted, false).start();
  await assert.rejects(guest.channel.invoke('JoinConversation', pair.conversation.id), /Conversation unavailable/);
  await trusted.channel.invoke('JoinConversation', pair.conversation.id);
  await http(guest, 'GET', '/conversations/events', 'lifecycle_missing_device_denied', undefined, 403);
  await http(trusted, 'GET', '/conversations/events', 'lifecycle_trusted_history');

  const before = guest.messageEvents.length;
  await http(pair.first, 'POST', '/conversations/' + pair.conversation.id + '/messages', 'lifecycle_trusted_live_chat',
    { body: 'Synthetic trusted history check', clientOperationId: randomUUID() }, 201);
  await waitFor(() => trusted.messageEvents.some(event => event.conversationId === pair.conversation.id),
    8000, 'The transport with a trusted device proof receives the live chat invalidation');
  assert.equal(guest.messageEvents.length, before);
}

async function verifyLifecycle() {
  await verifyOfflinePair(pairs[1]);
  await verifyStaleGroup(pairs[2]);
  await verifyStaleRoom(pairs[3]);
  await verifyRevokedConnections(pairs[4]);
  await verifyExpiry(pairs[5].first);
  await verifyInvestigation(pairs[6]);
  await verifyTrustedHistory(pairs[7]);
  return {
    offlineChatAndGameRestored: true,
    staleGroupHubAndCursorDenied: true,
    staleQueuedGroupInvalidationSuppressed: true,
    forfeitedRoomHubAndInvalidationDenied: true,
    revokedSocketsClosed: 2,
    independentSessionRemainedAuthorized: true,
    revokedAndExpiredReconnectAndExtensionDenied: true,
    liveInvestigationScopedAuditedAndRevalidated: true,
    trustedDeviceProofScopedToTheSocket: true,
    expectedHttpDenials: Object.fromEntries(expectedErrors),
  };
}

let sampler;
try {
  await access(apiDll);
  await requireFreeApiPort();
  sql('postgres', 'CREATE DATABASE ' + databaseName + ';\n');
  created = true;
  await startBackend(true);
  seed();
  sampler = setInterval(() => { void sample(); }, 850);
  const summary = await scenario();
  summary.lifecycle = await verifyLifecycle();
  console.log(JSON.stringify(summary, null, 2));
} catch (error) {
  console.error(error.stack ?? error.message);
  console.error(JSON.stringify({
    websocketInitialConnections: users.filter(user => user.connected).length,
    websocketReconnected: users.filter(user => user.reconnectedAt !== null).length,
    unexpectedErrors: Object.fromEntries(failures),
    httpOverall: latencySummary([...latencies.values()].flat()),
  }));
  process.exitCode = 1;
} finally {
  clearInterval(sampler);
  await Promise.allSettled([...users, ...extraClients].filter(user => user.channel).map(user => user.channel.stop()));
  await stopBackend();
  if (created) sql('postgres', 'DROP DATABASE ' + databaseName + ' WITH (FORCE);\n');
}
