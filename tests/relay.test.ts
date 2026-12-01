import { after, before, describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { encodeFrame as encodeFrameV, parseFrame } from '../src/lib/frameProtocol.js';
import { encodeAudioPacket, parseAudioPacket } from '../src/lib/audioProtocol.js';
import {
  TestSocket,
  decodeFrameMeta,
  encodeFrame,
  enrollHost,
  loginCookie,
  sleep,
  startTestRelay,
  type TestRelay,
} from './helpers.js';

describe('REST authentication', () => {
  let t: TestRelay;
  before(async () => {
    t = await startTestRelay();
  });
  after(() => t.stop());

  for (const [method, path] of [
    ['GET', '/api/hosts'],
    ['POST', '/api/agent/enroll-codes'],
    ['POST', '/api/ai/transcribe'],
    ['POST', '/api/hosts/pair-code'],
    ['PATCH', '/api/hosts/x'],
    ['DELETE', '/api/hosts/x'],
    ['GET', '/api/qr?data=x'],
  ] as const) {
    test(`anonymous ${method} ${path} is 401`, async () => {
      const res = await fetch(`${t.base}${path}`, { method, headers: { 'Content-Type': 'application/json' }, body: method === 'GET' ? undefined : '{}' });
      assert.equal(res.status, 401);
    });
  }

  test('anonymous health check reveals nothing beyond ok', async () => {
    const data = await (await fetch(`${t.base}/api/health`)).json();
    assert.deepEqual(data, { ok: true });
  });

  test('authenticated health check includes transcriptionReady and omits geminiReady', async () => {
    const cookie = await loginCookie(t.base);
    const data = await (await fetch(`${t.base}/api/health`, { headers: { cookie } })).json();
    assert.equal(data.ok, true);
    assert.equal(typeof data.transcriptionReady, 'boolean');
    assert.equal('geminiReady' in data, false);
  });

  test('wrong token is rejected, right token sets an HttpOnly cookie', async () => {
    const bad = await fetch(`${t.base}/api/auth/login`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ token: 'nope' }),
    });
    assert.equal(bad.status, 401);

    const good = await fetch(`${t.base}/api/auth/login`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ token: 'test-owner-token-0123456789' }),
    });
    assert.equal(good.status, 200);
    const setCookie = good.headers.get('set-cookie') || '';
    assert.match(setCookie, /^db_session=/);
    assert.match(setCookie, /HttpOnly/);
    assert.match(setCookie, /SameSite=Lax/);
  });

  test('forged session cookie is not accepted', async () => {
    const res = await fetch(`${t.base}/api/hosts`, { headers: { cookie: 'db_session=9999999999999.abc.forged' } });
    assert.equal(res.status, 401);
  });

  test('authenticated requests succeed and legacy agent download route is gone', async () => {
    const cookie = await loginCookie(t.base);
    assert.equal((await fetch(`${t.base}/api/hosts`, { headers: { cookie } })).status, 200);
    assert.equal((await fetch(`${t.base}/api/host-agent/download?format=ps1`, { headers: { cookie } })).status, 404);
  });
});

describe('WebSocket host and controller protocol', () => {
  let t: TestRelay;
  let cookie: string;
  const sockets: TestSocket[] = [];
  const open = async (opts?: Parameters<typeof TestSocket.open>[1]) => {
    const s = await TestSocket.open(t.wsUrl, opts);
    sockets.push(s);
    return s;
  };
  const openController = async () => {
    const c = await open({ headers: { cookie, origin: t.base } });
    c.send('client:subscribe_fleet');
    await c.until((s) => Boolean(s.event('fleet:update')), 2000, 'fleet:update');
    return c;
  };
  const registerEnrolledHost = async (name: string, extra: Record<string, unknown> = {}) => {
    const creds = await enrollHost(t.base, cookie, name);
    const h = await open();
    h.send('host:register', { hostId: creds.hostId, hostSecret: creds.hostSecret, name, ...extra });
    await h.until((s) => Boolean(s.event('host:registered') || s.event('host:auth_error')), 2000, 'registration');
    return { h, ...creds };
  };

  before(async () => {
    t = await startTestRelay();
    cookie = await loginCookie(t.base);
  });
  after(async () => {
    sockets.forEach((s) => s.close());
    await t.stop();
  });

  test('host without a secret is rejected with 4401', async () => {
    const h = await open();
    h.send('host:register', { hostId: 'no-secret' });
    await h.until((s) => s.closeCode !== null, 2000, 'close');
    assert.ok(h.event('host:auth_error'));
    assert.equal(h.closeCode, 4401);
  });

  test('re-registering a host id with the wrong secret is rejected without dropping the live host', async () => {
    const { h: legit, hostId } = await registerEnrolledHost('host-b');
    const hijack = await open();
    hijack.send('host:register', { hostId, hostSecret: 'wrong-secret', name: 'host-b' });
    await hijack.until((s) => s.closeCode !== null, 2000, 'close');
    assert.ok(hijack.event('host:auth_error'));
    assert.equal(hijack.closeCode, 4401);
    await sleep(50);
    assert.equal(legit.ws.readyState, legit.ws.OPEN);
  });

  test('host reconnects with its secret, replacing the old socket', async () => {
    const { h: first, hostId, hostSecret } = await registerEnrolledHost('host-c');
    const second = await open();
    second.send('host:register', { hostId, hostSecret, name: 'host-c' });
    await second.until((s) => Boolean(s.event('host:registered')), 2000, 'registered');
    const reg = second.event('host:registered');
    assert.ok(reg, 'registered');
    assert.equal(reg.payload.hostSecret, undefined, 'no new secret issued');
    await first.until((s) => s.closeCode !== null, 2000, 'old socket closed');
    assert.equal(first.closeCode, 4409);
  });

  test('anonymous controller events are rejected', async () => {
    const anon = await open();
    anon.send('client:subscribe_fleet');
    await anon.until((s) => s.closeCode !== null, 2000, 'close');
    assert.ok(anon.event('auth:required'));
    assert.equal(anon.event('fleet:update'), undefined);
    assert.equal(anon.closeCode, 4401);
  });

  test('a session cookie from a foreign origin is treated as anonymous', async () => {
    const { hostId } = await registerEnrolledHost('host-x');
    const xo = await open({ headers: { cookie, origin: 'https://evil.example' } });
    xo.send('client:pair', { hostId });
    await xo.until((s) => s.closeCode !== null, 2000, 'close');
    assert.equal(xo.closeCode, 4401);
    assert.equal(xo.event('client:paired'), undefined);
  });

  test('fleet updates never include host secrets', async () => {
    const { hostId, hostSecret } = await registerEnrolledHost('host-d');
    const c = await openController();
    const raw = JSON.stringify(c.messages);
    assert.ok(raw.includes(hostId));
    assert.ok(!raw.includes('secretHash'));
    assert.ok(!raw.includes('hostSecret'));
    assert.ok(!raw.includes(hostSecret));
  });

  test('frames and input flow between paired controller and host', async () => {
    const { h, hostId } = await registerEnrolledHost('host-e');
    const c = await openController();
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');

    h.ws.send(encodeFrame({ hostId, seq: 1 }, Buffer.from('jpeg-1')));
    await c.until((s) => s.binaries.length === 1, 2000, 'frame');
    assert.equal(decodeFrameMeta(c.binaries[0]).hostId, hostId);

    c.send('client:input', { hostId, input: { type: 'text', text: 'hello' } });
    await h.until((s) => s.messages.some((m) => m.event === 'client:input'), 2000, 'input');
    assert.equal(h.messages.find((m) => m.event === 'client:input')!.payload.text, 'hello');
  });

  test('a host cannot inject frames into another host stream', async () => {
    const { hostId: victimId } = await registerEnrolledHost('victim');
    const { h: attacker } = await registerEnrolledHost('attacker');
    const c = await openController();
    c.send('client:pair', { hostId: victimId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');

    attacker.ws.send(encodeFrame({ hostId: victimId, seq: 1 }, Buffer.from('fake')));
    attacker.send('host:frame', { hostId: victimId, frame: 'data:image/jpeg;base64,AAAA' });
    await sleep(200);
    assert.equal(c.binaries.length, 0);
    assert.equal(c.messages.filter((m) => m.event === 'host:frame').length, 0);
  });

  test('hosts report monitors; host:update is validated and broadcast', async () => {
    const { h, hostId } = await registerEnrolledHost('multi', {
      screenWidth: 2560,
      screenHeight: 1440,
      monitors: [
        { index: 0, name: 'DISPLAY1', width: 2560, height: 1440, primary: true },
        { index: 1, name: 'DISPLAY2', width: 1920, height: 1080, primary: false },
        { index: 2, name: 'bogus', width: -5, height: 'x' },
      ],
      activeMonitor: 0,
    });
    const c = await openController();
    const hostIn = (msgs: TestSocket['messages']) =>
      [...msgs].reverse().find((m) => m.event === 'fleet:update')?.payload as unknown as Array<Record<string, any>>;
    let multi = hostIn(c.messages).find((x) => x.hostId === hostId)!;
    assert.equal(multi.monitors.length, 2, 'malformed monitor dropped');
    assert.equal(multi.activeMonitor, 0);

    const before = c.messages.length;
    h.send('host:update', { screenWidth: 1920, screenHeight: 1080, activeMonitor: 1 });
    await c.until((s) => s.messages.length > before && s.messages.slice(before).some((m) => m.event === 'fleet:update'), 2000, 'fleet update');
    multi = hostIn(c.messages).find((x) => x.hostId === hostId)!;
    assert.equal(multi.activeMonitor, 1);
    assert.equal(multi.screenWidth, 1920);

    // Unknown monitor index and absurd sizes are rejected.
    const mark = c.messages.length;
    h.send('host:update', { screenWidth: 999999, activeMonitor: 7 });
    await c.until((s) => s.messages.slice(mark).some((m) => m.event === 'fleet:update'), 2000, 'fleet update');
    multi = hostIn(c.messages).find((x) => x.hostId === hostId)!;
    assert.equal(multi.screenWidth, 1920);
    assert.equal(multi.activeMonitor, undefined);
  });

  test('monitor switch input is forwarded to the host', async () => {
    const { h, hostId } = await registerEnrolledHost('multi-2');
    const c = await openController();
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');
    c.send('client:input', { hostId, input: { type: 'monitor', index: 1 } });
    await h.until((s) => s.messages.some((m) => m.event === 'client:input' && m.payload.type === 'monitor'), 2000, 'input');
  });

  const cursorShape = (id: string) => ({
    id,
    w: 2,
    h: 2,
    hotX: 1,
    hotY: 0,
    rgba: Buffer.alloc(16, 0xff).toString('base64'),
  });
  const fleetHost = (c: TestSocket, hostId: string) =>
    ([...c.messages].reverse().find((m) => m.event === 'fleet:update')?.payload as unknown as Array<Record<string, any>>).find(
      (x) => x.hostId === hostId,
    );

  test('the fleet shows a known native agent type and treats anything else as a browser host (P2)', async () => {
    const { hostId: macId } = await registerEnrolledHost('mac-agent', { agentType: 'macos-native' });
    const { hostId: oddId } = await registerEnrolledHost('odd-agent', { agentType: 'toaster' });
    const c = await openController();
    assert.equal(fleetHost(c, macId)!.agentType, 'macos-native');
    assert.equal(fleetHost(c, oddId)!.agentType, 'browser-host');
  });

  test('a host advertising client cursor support is acknowledged and flagged in the fleet', async () => {
    const { h: withCursor, hostId: cursorId } = await registerEnrolledHost('cursor-yes', { cursor: true });
    const { h: without, hostId: plainId } = await registerEnrolledHost('cursor-no');
    assert.equal(withCursor.event('host:registered')!.payload.clientCursor, true);
    assert.notEqual(without.event('host:registered')!.payload.clientCursor, true);

    const c = await openController();
    assert.equal(fleetHost(c, cursorId)!.clientCursor, true);
    assert.notEqual(fleetHost(c, plainId)!.clientCursor, true);

    // A pairing-code refresh re-sends host:registered; it must not turn frame cursors back on.
    withCursor.send('host:regenerate_code');
    await withCursor.until((s) => s.messages.filter((m) => m.event === 'host:registered').length === 2, 2000, 'second registered');
    assert.equal(withCursor.messages.filter((m) => m.event === 'host:registered')[1].payload.clientCursor, true);
  });

  test('cursor shape and position flow from the host to paired controllers; invalid ones are dropped', async () => {
    const { h, hostId } = await registerEnrolledHost('cursor-flow', { cursor: true });
    const c = await openController();
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');

    h.send('host:cursor_shape', { ...cursorShape('bad'), w: 500 });
    h.send('host:cursor', { x: 'nope', y: 0, visible: true, shape: 'arrow' });
    h.send('host:cursor_shape', cursorShape('arrow'));
    h.send('host:cursor', { x: 0.5, y: 0.25, visible: true, shape: 'arrow' });
    await c.until((s) => Boolean(s.event('host:cursor')), 2000, 'cursor position');

    const shapes = c.messages.filter((m) => m.event === 'host:cursor_shape');
    assert.equal(shapes.length, 1);
    assert.deepEqual(shapes[0].payload, { hostId, ...cursorShape('arrow') });
    const positions = c.messages.filter((m) => m.event === 'host:cursor');
    assert.equal(positions.length, 1);
    assert.deepEqual(positions[0].payload, { hostId, x: 0.5, y: 0.25, visible: true, shape: 'arrow' });
  });

  test('a controller pairing later gets the recent cursor shapes, then the position', async () => {
    const { h, hostId } = await registerEnrolledHost('cursor-replay', { cursor: true });
    h.send('host:cursor_shape', cursorShape('arrow'));
    h.send('host:cursor_shape', cursorShape('ibeam'));
    h.send('host:cursor', { x: 0.1, y: 0.2, visible: true, shape: 'ibeam' });
    await sleep(100);

    const c = await openController();
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('host:cursor')), 2000, 'replayed cursor');
    const events = c.messages.filter((m) => m.event.startsWith('host:cursor'));
    // Agents send each shape once per connection (animated cursors reuse them), so all recent ones are replayed.
    assert.deepEqual(
      events.map((m) => (m.event === 'host:cursor' ? 'pos' : m.payload.id)),
      ['arrow', 'ibeam', 'pos'],
    );
    assert.equal(c.event('host:cursor')!.payload.x, 0.1);
  });

  test('the relay keeps at most 32 cursor shapes per host, dropping the least recently sent', async () => {
    const { h, hostId } = await registerEnrolledHost('cursor-cache', { cursor: true });
    for (let i = 0; i < 33; i++) h.send('host:cursor_shape', cursorShape(`s${i}`));
    h.send('host:cursor_shape', cursorShape('s1')); // re-sent: becomes the most recent
    h.send('host:cursor', { x: 0.5, y: 0.5, visible: true, shape: 's1' });
    await sleep(150);

    const c = await openController();
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('host:cursor')), 2000, 'replayed cursor');
    const ids = c.messages.filter((m) => m.event === 'host:cursor_shape').map((m) => m.payload.id);
    assert.equal(ids.length, 32);
    assert.ok(!ids.includes('s0'), 'oldest evicted');
    assert.equal(ids[0], 's2', 's1 moved to the end when re-sent');
    assert.equal(ids[ids.length - 1], 's1');
  });

  test('a host cannot send cursor messages into another host stream', async () => {
    const { hostId: victimId } = await registerEnrolledHost('cursor-victim', { cursor: true });
    const { h: attacker } = await registerEnrolledHost('cursor-attacker', { cursor: true });
    const c = await openController();
    c.send('client:pair', { hostId: victimId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');

    attacker.send('host:cursor_shape', { hostId: victimId, ...cursorShape('evil') });
    attacker.send('host:cursor', { hostId: victimId, x: 0.5, y: 0.5, visible: true, shape: 'evil' });
    const anon = await open();
    anon.send('host:cursor', { hostId: victimId, x: 0.5, y: 0.5, visible: true, shape: null });
    await sleep(200);
    assert.equal(c.messages.filter((m) => m.event.startsWith('host:cursor')).length, 0);
  });

  test('oversized messages close the socket without crashing the relay', async () => {
    const big = await open();
    big.ws.send(Buffer.alloc(9 * 1024 * 1024));
    await big.until((s) => s.closeCode !== null, 3000, 'close');
    assert.equal(big.closeCode, 1009);
    const res = await fetch(`${t.base}/api/health`);
    assert.equal(res.status, 200);
  });
});

describe('heartbeat', () => {
  let t: TestRelay;
  before(async () => {
    t = await startTestRelay({ heartbeatMs: 100 });
  });
  after(() => t.stop());

  test('a host that stops answering pings is terminated and marked offline', async () => {
    const cookie = await loginCookie(t.base);
    const zombieCreds = await enrollHost(t.base, cookie, 'zombie');
    const healthyCreds = await enrollHost(t.base, cookie, 'healthy');
    // autoPong: false simulates a connection that died silently.
    const host = await TestSocket.open(t.wsUrl, { autoPong: false });
    host.send('host:register', zombieCreds);
    await host.until((s) => Boolean(s.event('host:registered')), 2000, 'registered');

    const healthy = await TestSocket.open(t.wsUrl);
    healthy.send('host:register', healthyCreds);
    await healthy.until((s) => Boolean(s.event('host:registered')), 2000, 'registered');

    await host.until((s) => s.closeCode !== null, 2000, 'zombie terminated');
    await sleep(350);
    assert.equal(healthy.ws.readyState, healthy.ws.OPEN, 'responsive host stays connected');

    const hosts = (await (await fetch(`${t.base}/api/hosts`, { headers: { cookie } })).json()).hosts as Array<{
      hostId: string;
      status: string;
    }>;
    assert.equal(hosts.find((h) => h.hostId === zombieCreds.hostId)?.status, 'offline');
    assert.equal(hosts.find((h) => h.hostId === healthyCreds.hostId)?.status, 'online');
    healthy.close();
  });
});

describe('AI routes', () => {
  let t: TestRelay;
  const savedKey = process.env.GEMINI_API_KEY;
  before(async () => {
    delete process.env.GEMINI_API_KEY;
    t = await startTestRelay({ aiRateLimitPerMin: 2 });
  });
  after(async () => {
    if (savedKey !== undefined) process.env.GEMINI_API_KEY = savedKey;
    await t.stop();
  });

  test('POST /api/ai/transcribe with missing audioBase64 returns 400', async () => {
    const cookie = await loginCookie(t.base);
    const res = await fetch(`${t.base}/api/ai/transcribe`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', cookie },
      body: JSON.stringify({ mimeType: 'audio/webm' }),
    });
    assert.equal(res.status, 400);
  });

  test('POST /api/ai/transcribe with audioBase64 larger than 5 MB returns 413', async () => {
    const cookie = await loginCookie(t.base);
    const res = await fetch(`${t.base}/api/ai/transcribe`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', cookie },
      body: JSON.stringify({ audioBase64: 'A'.repeat(5 * 1024 * 1024 + 1), mimeType: 'audio/webm' }),
    });
    assert.equal(res.status, 413);
  });

  test('missing Gemini key yields 503, and requests are rate limited per session', async () => {
    const cookie = await loginCookie(t.base);
    const call = () =>
      fetch(`${t.base}/api/ai/transcribe`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', cookie },
        body: JSON.stringify({ audioBase64: 'AAAA', mimeType: 'audio/webm' }),
      });
    const first = await call();
    assert.equal(first.status, 503);
    assert.match((await first.json()).error, /GEMINI_API_KEY/);
    assert.equal((await call()).status, 503);
    const limited = await call();
    assert.equal(limited.status, 429);
    assert.ok(Number(limited.headers.get('retry-after')) > 0);
  });
});

describe('tiled (v2) frames, keyframes and adaptive quality', () => {
  let t: TestRelay;
  let cookie: string;
  const sockets: TestSocket[] = [];
  const tile = (x: number, y: number, n = 1) => ({ x, y, w: 64, h: 64, data: new Uint8Array(n).fill(9) });
  const key = (seq: number, extra: Record<string, unknown> = {}) =>
    Buffer.from(encodeFrameV(2, { hostId: 'v2', seq, w: 128, h: 64, key: true, ...extra }, [{ x: 0, y: 0, w: 128, h: 64, data: new Uint8Array([1, 2]) }]));
  const delta = (seq: number, extra: Record<string, unknown> = {}) =>
    Buffer.from(encodeFrameV(2, { hostId: 'v2', seq, w: 128, h: 64, key: false, ...extra }, [tile(64, 0)]));

  async function setup(name: string) {
    const creds = await enrollHost(t.base, cookie, name);
    const h = await TestSocket.open(t.wsUrl);
    sockets.push(h);
    h.send('host:register', { ...creds, agentType: 'windows-native' });
    await h.until((s) => Boolean(s.event('host:registered')), 2000, 'registered');
    const c = await TestSocket.open(t.wsUrl, { headers: { cookie, origin: t.base } });
    sockets.push(c);
    c.send('client:pair', { hostId: creds.hostId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');
    return { h, c, hostId: creds.hostId };
  }

  before(async () => {
    t = await startTestRelay();
    cookie = await loginCookie(t.base);
  });
  after(async () => {
    sockets.forEach((s) => s.close());
    await t.stop();
  });

  test('pairing requests a keyframe and withholds deltas until it arrives', async () => {
    const { h, c, hostId } = await setup('v2-a');
    await h.until((s) => s.messages.some((m) => m.event === 'host:keyframe_request'), 2000, 'keyframe request');

    h.ws.send(delta(1));
    await h.until((s) => s.messages.some((m) => m.event === 'host:frame_ack' && m.payload.seq === 1), 2000, 'relay ack');
    assert.equal(c.binaries.length, 0, 'delta withheld before keyframe');
    assert.equal(h.messages.find((m) => m.event === 'host:frame_ack' && m.payload.seq === 1)!.payload.relay, true);

    h.ws.send(key(2));
    h.ws.send(delta(3));
    await c.until((s) => s.binaries.length === 2, 2000, 'keyframe + delta');
    const frames = c.binaries.map((b) => parseFrame(b)!);
    assert.deepEqual(frames.map((f) => [f.header.seq, f.isKey]), [[2, true], [3, false]]);
    assert.equal(frames[0].header.hostId, hostId, 'hostId rewritten to the registered host');
  });

  test('controller keyframe requests are forwarded (throttled)', async () => {
    const { h, c, hostId } = await setup('v2-b');
    await sleep(350);
    const before = h.messages.filter((m) => m.event === 'host:keyframe_request').length;
    c.send('client:keyframe_request', { hostId });
    c.send('client:keyframe_request', { hostId });
    await h.until((s) => s.messages.filter((m) => m.event === 'host:keyframe_request').length > before, 2000, 'forwarded');
    await sleep(100);
    assert.equal(h.messages.filter((m) => m.event === 'host:keyframe_request').length, before + 1, 'throttled');
  });

  test('a full-frame keyframe becomes the cached image for new controllers', async () => {
    const { h, hostId } = await setup('v2-c');
    h.ws.send(key(1));
    await sleep(100);
    const c2 = await TestSocket.open(t.wsUrl, { headers: { cookie, origin: t.base } });
    sockets.push(c2);
    c2.send('client:pair', { hostId });
    await c2.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');
    assert.equal(c2.event('client:paired')!.payload.latestFrame, 'data:image/jpeg;base64,AQI=');
  });

  test('quality steps down only when a keyframe reaches the controller too slowly', async () => {
    const { h, c, hostId } = await setup('v2-d');
    const qualityMsgs = () => h.messages.filter((m) => m.event === 'client:input' && m.payload.type === 'quality');
    // The agent paces its sends, so its queuing delay is no longer a quality signal.
    h.ws.send(key(1, { stats: { rtt: 600, brtt: 500 } }));
    h.ws.send(delta(2, { stats: { rtt: 1600, brtt: 500 } }));
    await c.until((s) => s.binaries.length === 2, 2000, 'frames forwarded');
    c.send('client:frame_ack', { hostId, seq: 2 });
    // 1.7 s to deliver, but 500 ms of it is the path's own round trip: 1.2 s is under the limit.
    await sleep(1700);
    c.send('client:frame_ack', { hostId, seq: 1 });
    await sleep(150);
    assert.equal(qualityMsgs().length, 0, 'long path and agent queuing keep quality');

    // A full screen that takes over 1.5 s above the baseline to reach the controller and be drawn.
    h.ws.send(key(3));
    await c.until((s) => s.binaries.length === 3, 2000, 'keyframe forwarded');
    await sleep(2100);
    c.send('client:frame_ack', { hostId, seq: 3 });
    await h.until((s) => s.messages.some((m) => m.event === 'client:input' && m.payload.type === 'quality'), 2000, 'quality down');
    const down = qualityMsgs().at(-1)!.payload;
    assert.ok(down.maxWidth < 1152, `stepped below default (${down.maxWidth})`);

    c.send('client:input', { hostId, input: { type: 'quality', maxWidth: 1600, jpegQuality: 78 } });
    await h.until(
      (s) => s.messages.some((m) => m.event === 'client:input' && m.payload.type === 'quality' && m.payload.maxWidth === 1600),
      2000,
      'preset applied',
    );
    const applied = h.messages.filter((m) => m.event === 'client:input' && m.payload.type === 'quality').at(-1)!.payload;
    assert.equal(applied.jpegQuality, 75, 'mapped onto the ladder');
  });

  test('malformed v2 frames are dropped', async () => {
    const { h, c } = await setup('v2-e');
    h.ws.send(key(1));
    await c.until((s) => s.binaries.length === 1, 2000, 'keyframe');
    const bad = Buffer.from(encodeFrameV(2, { seq: 2, w: 64, h: 64 }, [{ x: 32, y: 0, w: 64, h: 64, data: new Uint8Array([1]) }]));
    h.ws.send(bad);
    await sleep(150);
    assert.equal(c.binaries.length, 1);
  });
});

describe('Listen (audio)', () => {
  let t: TestRelay;
  let cookie: string;
  const sockets: TestSocket[] = [];
  const open = async (opts?: Parameters<typeof TestSocket.open>[1]) => {
    const s = await TestSocket.open(t.wsUrl, opts);
    sockets.push(s);
    return s;
  };
  const audio = (seq: number, hostId?: string) =>
    Buffer.from(encodeAudioPacket({ ...(hostId ? { hostId } : {}), seq, sr: 48000, ch: 2, dur: 20 }, new Uint8Array([0xfc, 0xff, 0xfe])));
  const listenMsgs = (h: TestSocket) => h.messages.filter((m) => m.event === 'host:listen').map((m) => m.payload.on);
  const register = async (name: string, extra: Record<string, unknown> = { audio: true }, creds?: { hostId: string; hostSecret: string }) => {
    const c = creds ?? (await enrollHost(t.base, cookie, name));
    const h = await open();
    h.send('host:register', { ...c, name, agentType: 'windows-native', ...extra });
    await h.until((s) => Boolean(s.event('host:registered')), 2000, 'registered');
    return { h, ...c };
  };
  const pairedController = async (hostId: string) => {
    const c = await open({ headers: { cookie, origin: t.base } });
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');
    return c;
  };
  /** Gives the relay time to handle what was just sent (and to send anything it would). */
  const settle = () => sleep(100);

  before(async () => {
    t = await startTestRelay();
    cookie = await loginCookie(t.base);
  });
  after(async () => {
    sockets.forEach((s) => s.close());
    await t.stop();
  });

  test('audio capability is stored on the host profile and shown to controllers', async () => {
    const { hostId } = await register('listen-cap');
    const { hostId: plainId } = await register('listen-cap-no', {});
    const c = await open({ headers: { cookie, origin: t.base } });
    c.send('client:subscribe_fleet');
    await c.until((s) => Boolean(s.event('fleet:update')), 2000, 'fleet');
    const fleet = c.event('fleet:update')!.payload as unknown as Array<Record<string, any>>;
    assert.equal(fleet.find((x) => x.hostId === hostId)!.audio, true);
    assert.notEqual(fleet.find((x) => x.hostId === plainId)!.audio, true);
    const paired = await pairedController(hostId);
    assert.equal(paired.event('client:paired')!.payload.host.audio, true);
  });

  test('host:listen is sent only when listeners go 0 -> 1 and 1 -> 0', async () => {
    const { h, hostId } = await register('listen-a');
    const a = await pairedController(hostId);
    const b = await pairedController(hostId);

    a.send('client:listen', { hostId, on: true });
    await h.until((s) => listenMsgs(s).length === 1, 2000, 'listen on');
    assert.deepEqual(listenMsgs(h), [true]);

    b.send('client:listen', { hostId, on: true });
    a.send('client:listen', { hostId, on: true }); // repeated: no change
    b.send('client:listen', { hostId, on: false });
    await sleep(100);
    assert.deepEqual(listenMsgs(h), [true], 'second listener and its leaving do not re-send');

    a.send('client:listen', { hostId, on: false });
    await h.until((s) => listenMsgs(s).length === 2, 2000, 'listen off');
    assert.deepEqual(listenMsgs(h), [true, false]);
  });

  test('unpairing or disconnecting the last listener turns capture off', async () => {
    const { h, hostId } = await register('listen-b');
    const a = await pairedController(hostId);
    const b = await pairedController(hostId);
    a.send('client:listen', { hostId, on: true });
    b.send('client:listen', { hostId, on: true });
    await h.until((s) => listenMsgs(s).length === 1, 2000, 'listen on');

    a.send('client:unpair', { hostId });
    await sleep(100);
    assert.deepEqual(listenMsgs(h), [true], 'one listener left');

    b.close();
    await h.until((s) => listenMsgs(s).length === 2, 2000, 'listen off on close');
    assert.deepEqual(listenMsgs(h), [true, false]);

    // Unpair alone also stops listening.
    const c = await pairedController(hostId);
    c.send('client:listen', { hostId, on: true });
    await h.until((s) => listenMsgs(s).length === 3, 2000, 'listen on again');
    c.send('client:unpair', { hostId });
    await h.until((s) => listenMsgs(s).length === 4, 2000, 'listen off on unpair');
    assert.deepEqual(listenMsgs(h), [true, false, true, false]);
  });

  test('an agent that re-registers while someone listens is told to listen again', async () => {
    const first = await register('listen-c');
    const c = await pairedController(first.hostId);
    c.send('client:listen', { hostId: first.hostId, on: true });
    await first.h.until((s) => listenMsgs(s).length === 1, 2000, 'listen on');

    const second = await register('listen-c', { audio: true }, { hostId: first.hostId, hostSecret: first.hostSecret });
    await second.h.until((s) => listenMsgs(s).length === 1, 2000, 'listen resent after re-register');
    assert.deepEqual(listenMsgs(second.h), [true]);

    // Listening carried over: packets from the new agent reach the controller.
    second.h.ws.send(audio(1));
    await c.until((s) => s.binaries.length === 1, 2000, 'audio');

    // A re-register without listeners sends nothing.
    c.send('client:listen', { hostId: first.hostId, on: false });
    await second.h.until((s) => listenMsgs(s).length === 2, 2000, 'listen off');
    const third = await register('listen-c', { audio: true }, { hostId: first.hostId, hostSecret: first.hostSecret });
    await settle();
    assert.deepEqual(listenMsgs(third.h), []);
  });

  test('audio packets reach listeners only, with the hostId rewritten and no ack', async () => {
    const { h, hostId } = await register('listen-d');
    const listener = await pairedController(hostId);
    const watcher = await pairedController(hostId);
    listener.send('client:listen', { hostId, on: true });
    await h.until((s) => listenMsgs(s).length === 1, 2000, 'listen on');

    const keyReqs = () => h.messages.filter((m) => m.event === 'host:keyframe_request').length;
    const keyReqsBefore = keyReqs();
    h.ws.send(audio(7, 'spoofed-host'));
    h.ws.send(audio(8));
    await listener.until((s) => s.binaries.length === 2, 2000, 'audio');
    const packets = listener.binaries.map((b) => parseAudioPacket(b)!);
    assert.deepEqual(packets.map((p) => p.header.seq), [7, 8]);
    assert.ok(packets.every((p) => p.header.hostId === hostId), 'hostId rewritten to the registered host');
    assert.deepEqual(Array.from(listener.binaries[0].subarray(packets[0].payloadOffset)), [0xfc, 0xff, 0xfe]);

    await sleep(100);
    assert.equal(watcher.binaries.filter((b) => b[1] === 0x03).length, 0, 'a controller that is not listening gets no audio');
    assert.equal(h.messages.filter((m) => m.event === 'host:frame_ack').length, 0, 'audio is never acked');
    assert.equal(keyReqs(), keyReqsBefore, 'audio does not touch keyframe logic');

    // Malformed packets are dropped.
    const bad = Buffer.from(audio(9));
    bad.set(Buffer.from('{"seq":-1,"sr":48000,"ch":2,"dur":20}'.padEnd(bad.readUInt16BE(2), ' ')), 4);
    h.ws.send(bad);
    h.ws.send(Buffer.from([0x44, 0x03, 0x00, 0x02, 0x7b, 0x7d]));
    await sleep(100);
    assert.equal(listener.binaries.length, 2);

    // After listening stops, nothing is forwarded.
    listener.send('client:listen', { hostId, on: false });
    await h.until((s) => listenMsgs(s).length === 2, 2000, 'listen off');
    h.ws.send(audio(10));
    await sleep(100);
    assert.equal(listener.binaries.length, 2);
  });

  test('a host cannot send audio into another host stream', async () => {
    const { h: victim, hostId: victimId } = await register('listen-victim');
    const { h: attacker } = await register('listen-attacker');
    const c = await pairedController(victimId);
    c.send('client:listen', { hostId: victimId, on: true });
    await victim.until((s) => listenMsgs(s).length === 1, 2000, 'listen on');
    attacker.ws.send(audio(1, victimId));
    const anon = await open();
    anon.ws.send(audio(2, victimId));
    await sleep(150);
    assert.equal(c.binaries.length, 0);
  });

  test('listen requests for a host without audio are ignored', async () => {
    const { h, hostId } = await register('listen-e', {});
    const c = await pairedController(hostId);
    c.send('client:listen', { hostId, on: true });
    await settle();
    h.ws.send(audio(1));
    await sleep(100);
    assert.deepEqual(listenMsgs(h), []);
    assert.equal(c.binaries.length, 0);
  });

  test('only an owner socket paired with the host may listen', async () => {
    const { h, hostId } = await register('listen-f');

    const unpaired = await open({ headers: { cookie, origin: t.base } });
    unpaired.send('client:listen', { hostId, on: true });
    await settle();
    assert.deepEqual(listenMsgs(h), [], 'owner socket that never paired');

    const anon = await open();
    anon.send('client:listen', { hostId, on: true });
    await anon.until((s) => s.closeCode !== null, 2000, 'close');
    assert.equal(anon.closeCode, 4401);

    // The host's own socket is not an owner either.
    h.send('client:listen', { hostId, on: true });
    await h.until((s) => s.closeCode !== null, 2000, 'host closed');
    assert.equal(h.closeCode, 4401);
    assert.deepEqual(listenMsgs(h), []);
  });
});

describe('Talk (controller microphone)', () => {
  let t: TestRelay;
  let cookie: string;
  const sockets: TestSocket[] = [];
  const open = async (opts?: Parameters<typeof TestSocket.open>[1]) => {
    const s = await TestSocket.open(t.wsUrl, opts);
    sockets.push(s);
    return s;
  };
  const voice = (seq: number, hostId: string) =>
    Buffer.from(encodeAudioPacket({ hostId, seq, sr: 48000, ch: 1, dur: 20 }, new Uint8Array([0x78, 0x01])));
  const talkMsgs = (h: TestSocket) => h.messages.filter((m) => m.event === 'host:talk').map((m) => m.payload.on);
  const states = (c: TestSocket) => c.messages.filter((m) => m.event === 'client:talk_state').map((m) => m.payload);
  const withCable = { audio: true, talk: true, talkDevice: true };
  const register = async (name: string, extra: Record<string, unknown> = withCable, creds?: { hostId: string; hostSecret: string }) => {
    const c = creds ?? (await enrollHost(t.base, cookie, name));
    const h = await open();
    h.send('host:register', { ...c, name, agentType: 'windows-native', ...extra });
    await h.until((s) => Boolean(s.event('host:registered')), 2000, 'registered');
    return { h, ...c };
  };
  const pairedController = async (hostId: string) => {
    const c = await open({ headers: { cookie, origin: t.base } });
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');
    return c;
  };
  const talk = async (c: TestSocket, hostId: string, on: boolean) => {
    const before = states(c).length;
    c.send('client:talk', { hostId, on });
    await c.until((s) => states(s).length > before, 2000, 'talk state');
    return states(c).at(-1)!;
  };

  before(async () => {
    t = await startTestRelay();
    cookie = await loginCookie(t.base);
  });
  after(async () => {
    sockets.forEach((s) => s.close());
    await t.stop();
  });

  test('talk capability and cable presence reach controllers', async () => {
    const { hostId } = await register('talk-cap');
    const { hostId: noCable } = await register('talk-nocable', { audio: true, talk: true, talkDevice: false });
    const { hostId: old } = await register('talk-old', { audio: true, talkDevice: true });
    const host = (await pairedController(hostId)).event('client:paired')!.payload.host;
    assert.equal(host.talk, true);
    assert.equal(host.talkDevice, true);
    const bare = (await pairedController(noCable)).event('client:paired')!.payload.host;
    assert.equal(bare.talk, true);
    assert.equal(bare.talkDevice, false);
    const legacy = (await pairedController(old)).event('client:paired')!.payload.host;
    assert.equal(legacy.talk, undefined);
    assert.equal(legacy.talkDevice, undefined, 'talkDevice is ignored without talk');
  });

  test('one talker at a time, and host:talk only on changes', async () => {
    const { h, hostId } = await register('talk-a');
    const a = await pairedController(hostId);
    const b = await pairedController(hostId);
    assert.deepEqual(await talk(a, hostId, true), { hostId, on: true });
    await h.until((s) => talkMsgs(s).length === 1, 2000, 'talk on');
    assert.deepEqual(await talk(a, hostId, true), { hostId, on: true }, 'repeated on is confirmed');
    assert.deepEqual(await talk(b, hostId, true), { hostId, on: false, reason: 'busy' });
    assert.deepEqual(await talk(b, hostId, false), { hostId, on: false }, 'off from a non-talker changes nothing');
    await sleep(100);
    assert.deepEqual(talkMsgs(h), [true]);

    assert.deepEqual(await talk(a, hostId, false), { hostId, on: false });
    await h.until((s) => talkMsgs(s).length === 2, 2000, 'talk off');
    assert.deepEqual(await talk(b, hostId, true), { hostId, on: true }, 'free again');
    await h.until((s) => talkMsgs(s).length === 3, 2000, 'talk on for b');
    assert.deepEqual(talkMsgs(h), [true, false, true]);
  });

  test('talk is refused without the cable, without support, or from an unpaired controller', async () => {
    const { h, hostId } = await register('talk-b', { audio: true, talk: true, talkDevice: false });
    const c = await pairedController(hostId);
    assert.deepEqual(await talk(c, hostId, true), { hostId, on: false, reason: 'unavailable' });
    const { hostId: plain } = await register('talk-b-plain', { audio: true });
    const d = await pairedController(plain);
    assert.deepEqual(await talk(d, plain, true), { hostId: plain, on: false, reason: 'unavailable' });

    const { h: other, hostId: otherId } = await register('talk-b-other');
    const stranger = await pairedController(hostId);
    stranger.send('client:talk', { hostId: otherId, on: true });
    await sleep(150);
    assert.deepEqual(states(stranger), [], 'not paired with that host: no answer');
    assert.deepEqual(talkMsgs(other), []);
    assert.deepEqual(talkMsgs(h), []);
  });

  test('voice packets go from the talker to the agent only', async () => {
    const { h, hostId } = await register('talk-c');
    const { h: other, hostId: otherId } = await register('talk-c-other');
    const talker = await pairedController(hostId);
    const watcher = await pairedController(hostId);
    // A controller paired with both hosts may not steer its packets into the host it does not talk to.
    talker.send('client:pair', { hostId: otherId });
    await talker.until((s) => s.messages.filter((m) => m.event === 'client:paired').length === 2, 2000, 'paired twice');

    talker.ws.send(voice(1, hostId));
    await sleep(100);
    assert.equal(h.binaries.length, 0, 'nothing before talk is on');

    await talk(talker, hostId, true);
    talker.ws.send(voice(2, hostId));
    talker.ws.send(voice(3, otherId));
    watcher.ws.send(voice(4, hostId));
    const anon = await open();
    anon.ws.send(voice(5, hostId));
    talker.ws.send(Buffer.from([0x44, 0x03, 0x00, 0x02, 0x7b, 0x7d]));
    talker.ws.send(voice(6, hostId));
    await h.until((s) => s.binaries.length === 2, 2000, 'voice');
    await sleep(100);
    assert.deepEqual(h.binaries.map((b) => parseAudioPacket(b)!.header.seq), [2, 6]);
    assert.equal(other.binaries.length, 0);
    assert.equal(watcher.binaries.filter((b) => b[1] === 0x03).length, 0, 'not echoed to controllers');

    await talk(talker, hostId, false);
    talker.ws.send(voice(7, hostId));
    await sleep(100);
    assert.equal(h.binaries.length, 2, 'nothing after talk is off');
  });

  test('a talker that unpairs or disconnects stops talking', async () => {
    const { h, hostId } = await register('talk-d');
    const a = await pairedController(hostId);
    await talk(a, hostId, true);
    a.send('client:unpair', { hostId });
    await h.until((s) => talkMsgs(s).length === 2, 2000, 'off on unpair');
    const b = await pairedController(hostId);
    await talk(b, hostId, true);
    b.close();
    await h.until((s) => talkMsgs(s).length === 4, 2000, 'off on close');
    assert.deepEqual(talkMsgs(h), [true, false, true, false]);
  });

  test('talk survives an agent reconnect, and ends when the cable goes away', async () => {
    const first = await register('talk-e');
    const c = await pairedController(first.hostId);
    await talk(c, first.hostId, true);
    await first.h.until((s) => talkMsgs(s).length === 1, 2000, 'talk on');

    const second = await register('talk-e', withCable, { hostId: first.hostId, hostSecret: first.hostSecret });
    await second.h.until((s) => talkMsgs(s).length === 1, 2000, 'talk resent after re-register');
    c.ws.send(voice(1, first.hostId));
    await second.h.until((s) => s.binaries.length === 1, 2000, 'voice to the new agent');

    second.h.send('host:update', { talkDevice: false });
    await c.until((s) => states(s).at(-1)?.on === false, 2000, 'ended');
    assert.deepEqual(states(c).at(-1), { hostId: first.hostId, on: false, reason: 'unavailable' });
    await second.h.until((s) => talkMsgs(s).length === 2, 2000, 'talk off');
    second.h.send('host:update', { talkDevice: true });
    await sleep(100);
    assert.deepEqual(await talk(c, first.hostId, true), { hostId: first.hostId, on: true }, 'cable back');

    const third = await register('talk-e', { audio: true, talk: true, talkDevice: false }, { hostId: first.hostId, hostSecret: first.hostSecret });
    await c.until((s) => states(s).at(-1)?.on === false, 2000, 'ended on re-register without cable');
    await sleep(100);
    assert.deepEqual(talkMsgs(third.h), []);
  });
});

describe('Zoom region (T12)', () => {
  let t: TestRelay;
  let cookie: string;
  const sockets: TestSocket[] = [];
  const open = async (opts?: Parameters<typeof TestSocket.open>[1]) => {
    const s = await TestSocket.open(t.wsUrl, opts);
    sockets.push(s);
    return s;
  };
  const regionMsgs = (h: TestSocket) => h.messages.filter((m) => m.event === 'host:region').map((m) => m.payload.rect);
  const register = async (name: string, extra: Record<string, unknown> = { region: true }, creds?: { hostId: string; hostSecret: string }) => {
    const c = creds ?? (await enrollHost(t.base, cookie, name));
    const h = await open();
    h.send('host:register', { ...c, name, agentType: 'windows-native', ...extra });
    await h.until((s) => Boolean(s.event('host:registered')), 2000, 'registered');
    return { h, ...c };
  };
  const pairedController = async (hostId: string) => {
    const c = await open({ headers: { cookie, origin: t.base } });
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');
    return c;
  };
  const settle = () => sleep(100);

  before(async () => {
    t = await startTestRelay();
    cookie = await loginCookie(t.base);
  });
  after(async () => {
    sockets.forEach((s) => s.close());
    await t.stop();
  });

  test('region capability is stored on the host profile and shown to controllers', async () => {
    const { hostId } = await register('region-cap');
    const { hostId: plainId } = await register('region-cap-no', {});
    const c = await open({ headers: { cookie, origin: t.base } });
    c.send('client:subscribe_fleet');
    await c.until((s) => Boolean(s.event('fleet:update')), 2000, 'fleet');
    const fleet = c.event('fleet:update')!.payload as unknown as Array<Record<string, any>>;
    assert.equal(fleet.find((x) => x.hostId === hostId)!.region, true);
    assert.notEqual(fleet.find((x) => x.hostId === plainId)!.region, true);
  });

  test('one controller steers the region; invalid and unpaired requests are ignored', async () => {
    const { h, hostId } = await register('region-a');
    const a = await pairedController(hostId);
    a.send('client:region', { hostId, rect: [0.25, 0.25, 0.5, 0.5] });
    await h.until((s) => regionMsgs(s).length === 1, 2000, 'region');
    assert.deepEqual(regionMsgs(h), [[0.25, 0.25, 0.5, 0.5]]);

    a.send('client:region', { hostId, rect: [0.25, 0.25, 0.5, 0.5] }); // unchanged: nothing sent
    a.send('client:region', { hostId, rect: [0.1, 0.2, 0, 0.3] }); // empty
    a.send('client:region', { hostId, rect: ['0.1', 0.2, 0.3, 0.3] });
    a.send('client:region', { hostId, rect: [0.1, 0.2, 0.3] });
    const stranger = await open({ headers: { cookie, origin: t.base } });
    stranger.send('client:region', { hostId, rect: [0, 0, 0.1, 0.1] });
    await settle();
    assert.equal(regionMsgs(h).length, 1);

    // Slightly outside the screen is clamped; null goes back to the whole screen.
    a.send('client:region', { hostId, rect: [0.9, -0.1, 0.2, 0.3] });
    await h.until((s) => regionMsgs(s).length === 2, 2000, 'clamped region');
    const clamped = regionMsgs(h)[1] as number[];
    assert.deepEqual(clamped.map((v) => Math.round(v * 1000) / 1000), [0.9, 0, 0.1, 0.2]);
    a.send('client:region', { hostId, rect: null });
    await h.until((s) => regionMsgs(s).length === 3, 2000, 'whole screen');
    assert.equal(regionMsgs(h)[2], null);
  });

  test('with two controllers the region is the whole screen until both ask, then their bounding box', async () => {
    const { h, hostId } = await register('region-b');
    const a = await pairedController(hostId);
    const b = await pairedController(hostId);
    a.send('client:region', { hostId, rect: [0.1, 0.1, 0.2, 0.2] });
    await settle();
    assert.deepEqual(regionMsgs(h), [], 'b still shows the whole screen');

    b.send('client:region', { hostId, rect: [0.5, 0.4, 0.2, 0.2] });
    await h.until((s) => regionMsgs(s).length === 1, 2000, 'combined');
    const box = (regionMsgs(h)[0] as number[]).map((v) => Math.round(v * 1000) / 1000);
    assert.deepEqual(box, [0.1, 0.1, 0.6, 0.5]);

    // b leaving makes a's region the effective one.
    b.send('client:unpair', { hostId });
    await h.until((s) => regionMsgs(s).length === 2, 2000, 'after unpair');
    assert.deepEqual(regionMsgs(h)[1], [0.1, 0.1, 0.2, 0.2]);

    // A newly paired controller starts unzoomed: back to the whole screen.
    const c = await pairedController(hostId);
    await h.until((s) => regionMsgs(s).length === 3, 2000, 'new controller');
    assert.equal(regionMsgs(h)[2], null);

    // c disconnecting brings a's region back.
    c.close();
    await h.until((s) => regionMsgs(s).length === 4, 2000, 'after close');
    assert.deepEqual(regionMsgs(h)[3], [0.1, 0.1, 0.2, 0.2]);
  });

  test('an agent without the capability is never sent a region', async () => {
    const { h, hostId } = await register('region-c', {});
    const a = await pairedController(hostId);
    a.send('client:region', { hostId, rect: [0.25, 0.25, 0.5, 0.5] });
    await settle();
    assert.deepEqual(regionMsgs(h), []);
  });

  test('an agent that re-registers is sent the current region again, and nothing when unzoomed', async () => {
    const first = await register('region-d');
    const a = await pairedController(first.hostId);
    a.send('client:region', { hostId: first.hostId, rect: [0.2, 0.2, 0.4, 0.4] });
    await first.h.until((s) => regionMsgs(s).length === 1, 2000, 'region');

    const second = await register('region-d', { region: true }, { hostId: first.hostId, hostSecret: first.hostSecret });
    await second.h.until((s) => regionMsgs(s).length === 1, 2000, 'region resent after re-register');
    assert.deepEqual(regionMsgs(second.h), [[0.2, 0.2, 0.4, 0.4]]);

    a.send('client:region', { hostId: first.hostId, rect: null });
    await second.h.until((s) => regionMsgs(s).length === 2, 2000, 'whole screen');
    const third = await register('region-d', { region: true }, { hostId: first.hostId, hostSecret: first.hostSecret });
    await settle();
    assert.deepEqual(regionMsgs(third.h), []);
  });

  test('a cropped keyframe is forwarded but never cached as the host picture', async () => {
    const { h, hostId } = await register('region-e');
    const a = await pairedController(hostId);
    await h.until((s) => s.messages.some((m) => m.event === 'host:keyframe_request'), 2000, 'keyframe request');
    const keyframe = (seq: number, region?: number[]) =>
      Buffer.from(
        encodeFrameV(2, { seq, w: 128, h: 64, key: true, ...(region ? { region } : {}) }, [
          { x: 0, y: 0, w: 128, h: 64, data: new Uint8Array([seq, seq]) },
        ]),
      );
    h.ws.send(keyframe(1));
    h.ws.send(keyframe(2, [640, 360, 1280, 720, 2560, 1440]));
    await a.until((s) => s.binaries.length === 2, 2000, 'both keyframes');
    assert.deepEqual(parseFrame(a.binaries[1])!.header.region, [640, 360, 1280, 720, 2560, 1440]);

    const b = await pairedController(hostId);
    assert.equal(b.event('client:paired')!.payload.latestFrame, 'data:image/jpeg;base64,AQE=', 'the full keyframe stays cached');
  });
});

describe('Direct connection signalling (T15)', () => {
  let t: TestRelay;
  let cookie: string;
  const ICE = [{ urls: 'stun:stun.example.test:3478' }];
  const sockets: TestSocket[] = [];
  const open = async (opts?: Parameters<typeof TestSocket.open>[1]) => {
    const s = await TestSocket.open(t.wsUrl, opts);
    sockets.push(s);
    return s;
  };
  const register = async (name: string, extra: Record<string, unknown> = { direct: true }) => {
    const c = await enrollHost(t.base, cookie, name);
    const h = await open();
    h.send('host:register', { ...c, name, agentType: 'windows-native', ...extra });
    await h.until((s) => Boolean(s.event('host:registered')), 2000, 'registered');
    return { h, ...c };
  };
  const pairedController = async (hostId: string) => {
    const c = await open({ headers: { cookie, origin: t.base } });
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');
    return c;
  };
  const rtc = (s: TestSocket, event: string) => s.messages.filter((m) => m.event === event).map((m) => m.payload);
  const settle = () => sleep(100);

  before(async () => {
    t = await startTestRelay({ iceServers: ICE });
    cookie = await loginCookie(t.base);
  });
  after(async () => {
    sockets.forEach((s) => s.close());
    await t.stop();
  });

  test('direct hosts get ICE servers on register and pair; others do not', async () => {
    const { h, hostId } = await register('direct-cap');
    assert.deepEqual(h.event('host:registered')!.payload.iceServers, ICE);
    const c = await pairedController(hostId);
    const paired = c.event('client:paired')!.payload as Record<string, any>;
    assert.equal(paired.host.direct, true);
    assert.deepEqual(paired.iceServers, ICE);

    const { h: plain, hostId: plainId } = await register('direct-cap-no', {});
    assert.equal('iceServers' in plain.event('host:registered')!.payload, false);
    const c2 = await pairedController(plainId);
    assert.equal('iceServers' in c2.event('client:paired')!.payload, false);
  });

  test('offer, answer and candidates pass between the host and its paired controller only', async () => {
    const { h, hostId } = await register('direct-a');
    const a = await pairedController(hostId);
    a.send('client:rtc', { hostId, id: 'att-1', kind: 'offer', sdp: 'v=0 offer' });
    await h.until((s) => rtc(s, 'host:rtc').length === 1, 2000, 'offer');
    const offer = rtc(h, 'host:rtc')[0] as Record<string, any>;
    assert.equal(offer.kind, 'offer');
    assert.equal(offer.sdp, 'v=0 offer');
    assert.equal(offer.id, 'att-1');
    assert.equal(typeof offer.from, 'string');
    assert.equal('hostId' in offer, false);

    const b = await pairedController(hostId);
    h.send('host:rtc', { to: offer.from, id: 'att-1', kind: 'answer', sdp: 'v=0 answer' });
    h.send('host:rtc', { to: offer.from, id: 'att-1', kind: 'candidate', candidate: 'candidate:1 1 udp 1 10.0.0.2 5000 typ host', mid: '0' });
    await a.until((s) => rtc(s, 'client:rtc').length === 2, 2000, 'answer');
    assert.deepEqual(rtc(a, 'client:rtc'), [
      { hostId, id: 'att-1', kind: 'answer', sdp: 'v=0 answer' },
      { hostId, id: 'att-1', kind: 'candidate', candidate: 'candidate:1 1 udp 1 10.0.0.2 5000 typ host', mid: '0' },
    ]);
    await settle();
    assert.equal(rtc(b, 'client:rtc').length, 0, 'the other controller sees nothing');
  });

  test('malformed, unpaired and wrong-direction signalling is dropped', async () => {
    const { h, hostId } = await register('direct-b');
    const a = await pairedController(hostId);
    a.send('client:rtc', { hostId, id: 'bad id!', kind: 'offer', sdp: 'x' });
    a.send('client:rtc', { hostId, id: 'ok', kind: 'answer', sdp: 'x' }); // controllers only offer
    a.send('client:rtc', { hostId, id: 'ok', kind: 'offer', sdp: 'x'.repeat(20_001) });
    a.send('client:rtc', { hostId, id: 'ok', kind: 'candidate', candidate: 7 });
    const stranger = await open({ headers: { cookie, origin: t.base } });
    stranger.send('client:rtc', { hostId, id: 'ok', kind: 'offer', sdp: 'x' });
    const anon = await open();
    anon.send('client:rtc', { hostId, id: 'ok', kind: 'offer', sdp: 'x' });
    h.send('host:rtc', { to: 'nobody', id: 'ok', kind: 'offer', sdp: 'x' }); // agents only answer
    await settle();
    assert.equal(rtc(h, 'host:rtc').length, 0);
    assert.equal(rtc(a, 'client:rtc').length, 0);
    assert.equal(anon.closeCode, 4401);

    const { hostId: plainId, h: plain } = await register('direct-b-no', {});
    const c = await pairedController(plainId);
    c.send('client:rtc', { hostId: plainId, id: 'ok', kind: 'offer', sdp: 'x' });
    await settle();
    assert.equal(rtc(plain, 'host:rtc').length, 0, 'no signalling to agents without direct');
  });

  test('host:direct resets quality to the cap and turning it off asks for a keyframe', async () => {
    const { h, hostId } = await register('direct-c');
    await pairedController(hostId);
    await settle();
    const qualityBefore = h.messages.filter((m) => m.event === 'client:input').length;
    const keysBefore = h.messages.filter((m) => m.event === 'host:keyframe_request').length;
    h.send('host:direct', { on: true });
    await h.until((s) => s.messages.filter((m) => m.event === 'client:input').length === qualityBefore + 1, 2000, 'quality');
    const level = h.messages.filter((m) => m.event === 'client:input').at(-1)!.payload;
    assert.equal(level.type, 'quality');
    assert.equal(level.maxWidth, 1152);
    h.send('host:direct', { on: true }); // no change: nothing sent
    await sleep(350); // past the keyframe request throttle
    h.send('host:direct', { on: false });
    await h.until((s) => s.messages.filter((m) => m.event === 'host:keyframe_request').length > keysBefore, 2000, 'keyframe');
    assert.equal(h.messages.filter((m) => m.event === 'client:input').length, qualityBefore + 1);
  });
});

describe('login rate limiting behind a proxy', () => {
  const tryLogin = (base: string, ip: string) =>
    fetch(`${base}/api/auth/login`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Forwarded-For': ip },
      body: JSON.stringify({ token: 'wrong' }),
    });

  test('with trustProxy, one client hitting the limit does not lock out others', async () => {
    const t = await startTestRelay({ trustProxy: true });
    try {
      for (let i = 0; i < 10; i++) await tryLogin(t.base, '203.0.113.7');
      assert.equal((await tryLogin(t.base, '203.0.113.7')).status, 429, 'attacker blocked');
      const other = await fetch(`${t.base}/api/auth/login`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Forwarded-For': '198.51.100.9' },
        body: JSON.stringify({ token: 'test-owner-token-0123456789' }),
      });
      assert.equal(other.status, 200, 'owner from another IP can still log in');
    } finally {
      await t.stop();
    }
  });

  test('without trustProxy, a spoofed X-Forwarded-For does not bypass the limit', async () => {
    const t = await startTestRelay();
    try {
      for (let i = 0; i < 10; i++) await tryLogin(t.base, `10.0.0.${i}`);
      assert.equal((await tryLogin(t.base, '10.0.0.99')).status, 429);
    } finally {
      await t.stop();
    }
  });
});

describe('H.264 video negotiation and frames (T13)', () => {
  let t: TestRelay;
  let cookie: string;
  const sockets: TestSocket[] = [];
  const open = async (opts?: Parameters<typeof TestSocket.open>[1]) => {
    const s = await TestSocket.open(t.wsUrl, opts);
    sockets.push(s);
    return s;
  };
  const videoMsgs = (h: TestSocket) => h.messages.filter((m) => m.event === 'host:video').map((m) => m.payload.h264);
  const register = async (name: string, extra: Record<string, unknown> = { h264: true }, creds?: { hostId: string; hostSecret: string }) => {
    const c = creds ?? (await enrollHost(t.base, cookie, name));
    const h = await open();
    h.send('host:register', { ...c, name, agentType: 'windows-native', ...extra });
    await h.until((s) => Boolean(s.event('host:registered')), 2000, 'registered');
    return { h, ...c };
  };
  const pairedController = async (hostId: string) => {
    const c = await open({ headers: { cookie, origin: t.base } });
    c.send('client:pair', { hostId });
    await c.until((s) => Boolean(s.event('client:paired')), 2000, 'paired');
    return c;
  };
  const settle = () => sleep(100);
  const idr = new Uint8Array([0, 0, 0, 1, 0x67, 0x42, 0xe0, 0x1f, 0, 0, 0, 1, 0x68, 0xce, 0, 0, 0, 1, 0x65, 0x88]);
  const video = (seq: number, key: boolean) =>
    Buffer.from(encodeFrameV(4, { seq, w: 128, h: 64, key, codec: 'avc1.42E01F' }, key ? idr : new Uint8Array([0, 0, 0, 1, 0x41, 0x9a])));

  before(async () => {
    t = await startTestRelay();
    cookie = await loginCookie(t.base);
  });
  after(async () => {
    sockets.forEach((s) => s.close());
    await t.stop();
  });

  test('the h264 capability is stored on the host profile', async () => {
    const { hostId } = await register('video-cap');
    const c = await pairedController(hostId);
    assert.equal(c.event('client:paired')!.payload.host.h264, true);
  });

  test('video is on only while every paired controller says it can decode it', async () => {
    const { h, hostId } = await register('video-a');
    const a = await pairedController(hostId);
    await settle();
    assert.deepEqual(videoMsgs(h), [], 'no answer yet: stays on JPEG, nothing to send');

    a.send('client:video', { hostId, h264: true });
    await h.until((s) => videoMsgs(s).length === 1, 2000, 'on');
    assert.deepEqual(videoMsgs(h), [true]);
    a.send('client:video', { hostId, h264: true }); // unchanged
    a.send('client:video', { hostId, h264: 'yes' }); // invalid
    const stranger = await open({ headers: { cookie, origin: t.base } });
    stranger.send('client:video', { hostId, h264: false }); // not paired
    await settle();
    assert.equal(videoMsgs(h).length, 1);

    // A newly paired controller counts as no until it answers.
    const b = await pairedController(hostId);
    await h.until((s) => videoMsgs(s).length === 2, 2000, 'off for the new controller');
    assert.equal(videoMsgs(h)[1], false);
    b.send('client:video', { hostId, h264: true });
    await h.until((s) => videoMsgs(s).length === 3, 2000, 'on again');
    assert.equal(videoMsgs(h)[2], true);

    // One controller turning it off turns it off for the host; leaving brings it back.
    b.send('client:video', { hostId, h264: false });
    await h.until((s) => videoMsgs(s).length === 4, 2000, 'off');
    b.close();
    await h.until((s) => videoMsgs(s).length === 5, 2000, 'on after b left');
    assert.deepEqual(videoMsgs(h), [true, false, true, false, true]);

    a.send('client:unpair', { hostId });
    await h.until((s) => videoMsgs(s).length === 6, 2000, 'off with nobody paired');
    assert.equal(videoMsgs(h)[5], false);
  });

  test('an agent without the capability is never sent host:video', async () => {
    const { h, hostId } = await register('video-b', {});
    const a = await pairedController(hostId);
    a.send('client:video', { hostId, h264: true });
    await settle();
    assert.deepEqual(videoMsgs(h), []);
  });

  test('an agent that re-registers is told again when video is on', async () => {
    const first = await register('video-c');
    const a = await pairedController(first.hostId);
    a.send('client:video', { hostId: first.hostId, h264: true });
    await first.h.until((s) => videoMsgs(s).length === 1, 2000, 'on');
    const second = await register('video-c', { h264: true }, { hostId: first.hostId, hostSecret: first.hostSecret });
    await second.h.until((s) => videoMsgs(s).length === 1, 2000, 'resent after re-register');
    assert.deepEqual(videoMsgs(second.h), [true]);

    a.send('client:video', { hostId: first.hostId, h264: false });
    await second.h.until((s) => videoMsgs(s).length === 2, 2000, 'off');
    const third = await register('video-c', { h264: true }, { hostId: first.hostId, hostSecret: first.hostSecret });
    await settle();
    assert.deepEqual(videoMsgs(third.h), [], 'nothing to resend while off');
  });

  test('video frames are forwarded in order, deltas wait for an IDR, and none is cached as the picture', async () => {
    const { h, hostId } = await register('video-d');
    const a = await pairedController(hostId);
    await h.until((s) => s.messages.some((m) => m.event === 'host:keyframe_request'), 2000, 'keyframe request');
    h.ws.send(video(1, false));
    await h.until((s) => s.messages.some((m) => m.event === 'host:frame_ack' && m.payload.seq === 1), 2000, 'relay ack');
    assert.equal(a.binaries.length, 0, 'a delta before any IDR is withheld');

    h.ws.send(video(2, true));
    h.ws.send(video(3, false));
    await a.until((s) => s.binaries.length === 2, 2000, 'IDR + delta');
    const frames = a.binaries.map((b) => parseFrame(b)!);
    assert.deepEqual(frames.map((f) => [f.version, f.header.seq, f.isKey, f.header.hostId]), [
      [4, 2, true, hostId],
      [4, 3, false, hostId],
    ]);
    assert.deepEqual(new Uint8Array(a.binaries[0].subarray(frames[0].payloadOffset)), idr);

    const b = await pairedController(hostId);
    assert.equal(b.event('client:paired')!.payload.latestFrame, null, 'a video IDR is not a JPEG picture');
  });
});
