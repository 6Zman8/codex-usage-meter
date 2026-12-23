const {readFileSync} = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const source = readFileSync(__dirname + '/codex-meter-subscription.user.js', 'utf8');
// ChromeSubscriptionTests.cs carries the same fixture's payload on through the meter to the card texts.
const fixture = JSON.parse(readFileSync(__dirname + '/claude-resets.fixture.json', 'utf8'));
const key = 'a'.repeat(64), org = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', other = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const minute = 60000, usagePath = id => '/api/organizations/' + id + '/usage?cedar_ember=1', detailsPath = id => '/api/organizations/' + id + '/subscription_details';
const copy = value => JSON.parse(JSON.stringify(value));
const settle = async () => { for (let turn = 0; turn < 12; turn++) await new Promise(resolve => setImmediate(resolve)); };

function harness({path = '/settings/usage', storage = {}, meter = () => 200, start = Date.parse(fixture.observedAt)} = {}) {
    const clock = {now: start}, requests = [], every = [], sent = [], timers = [], notices = [];
    // body: a value for 200, a number for that status, or a function returning either (possibly a promise).
    const site = {'/api/account': fixture.account, [detailsPath(org)]: fixture.subscription, [usagePath(org)]: fixture.usage};
    class FixedDate extends Date {
        constructor(...args) { super(...(args.length ? args : [clock.now])); }
        static now() { return clock.now; }
    }
    const reply = body => {
        const response = {status: typeof body === 'number' ? body : 200, text: async () => JSON.stringify(typeof body === 'number' ? {} : body)};
        return Object.assign(response, {clone: () => ({text: response.text})});
    };
    class XHR {
        addEventListener(name, fn) { this[name] = fn; }
        open() {}
    }
    const page = {XMLHttpRequest: XHR, async fetch(url, init = {}) {
        const target = String(url.url || url).replace('https://claude.ai', '');
        for (const list of [requests, every]) list.push({path: target, method: init.method || url.method || 'GET', headers: init.headers});
        const body = site[target];
        return page.last = reply(body === undefined ? 404 : typeof body === 'function' ? await body() : body);
    }};
    const location = {origin: 'https://claude.ai', hostname: 'claude.ai', pathname: path, search: '', hash: ''};
    const stored = {meterConnectionKey: key, ...storage};
    vm.runInNewContext(source, {URL, URLSearchParams, Date: FixedDate, WeakMap, unsafeWindow: page, location,
        history: {state: {}, replaceState() {}},
        document: {body: {appendChild() {}}, createElement: () => ({style: {}, setAttribute() {}, addEventListener() {}, appendChild() {}, remove() {},
            set textContent(text) { if (text !== '×') notices.push(text); }})},
        setInterval(fn) { timers.push(fn); }, setTimeout() { return 1; }, clearTimeout() {},
        GM_getValue: (name, fallback) => stored[name] ?? fallback, GM_setValue: (name, value) => { stored[name] = copy(value); },
        GM_xmlhttpRequest(request) {
            const status = meter(JSON.parse(request.data));
            sent.push(JSON.parse(request.data));
            if (status) request.onload({status}); else request.onerror();
        }});
    return {clock, every, sent, stored, site, location, notices, page,
        // The page's own request; the script's requests go to the unwrapped fetch and are all in "requests" too.
        async pageFetch(url, body, init) {
            const target = String(url.url || url).replace('https://claude.ai', ''), before = site[target];
            site[target] = body;
            const response = await page.fetch(url, init);
            assert.equal(response, page.last, 'the page did not get its own response');
            requests.pop(); every.pop(); if (before === undefined) delete site[target]; else site[target] = before;
            await settle();
        },
        async tick(ms = 1500) { clock.now += ms; for (const fn of timers) fn(); await settle(); },
        take() { return requests.splice(0).map(request => request.path); }};
}
const withLeft = left => { const usage = copy(fixture.usage); usage.cedar_ember.grants[1].resets_left = left; return usage; };

(async () => {
    const header = source.slice(0, source.indexOf('==/UserScript=='));
    const values = name => [...header.matchAll(new RegExp('^// @' + name + ' +(.+)$', 'gm'))].map(match => match[1]);
    assert.deepEqual([values('version'), values('name'), values('namespace'), values('grant'), values('connect'), values('match')],
        [['1.5.0'], ['Codex 미터기 · ChatGPT 구독 연결'], ['https://github.com/6Zman8/codex-usage-meter'],
            ['unsafeWindow', 'GM_getValue', 'GM_setValue', 'GM_xmlhttpRequest'], ['127.0.0.1'], ['https://chatgpt.com/*', 'https://claude.ai/*']]);
    const url = 'https://raw.githubusercontent.com/6Zman8/codex-usage-meter/main/browser/codex-meter-subscription.user.js';
    assert.deepEqual([values('updateURL'), values('downloadURL')], [[url], [url]]);
    assert.ok(!source.includes('reset_rate_limits') && source.match(/method: 'POST'/g).length === 1);
    console.log('PASS userscript header updates with one click; the only POST goes to the meter');

    // The usage page's own answer (first request of the page) covers the resets: no second usage request, one delivery.
    const a = harness();
    a.site[usagePath(org)] = () => assert.fail('usage was requested although the page had just read it');
    await a.pageFetch('https://claude.ai' + usagePath(org), fixture.usage);
    await a.tick(0);
    assert.deepEqual(a.take(), ['/api/account', detailsPath(org)]);
    assert.deepEqual(a.sent, [fixture.payload]);
    assert.ok(!JSON.stringify(a.sent).includes('PRIVATE') && !JSON.stringify(a.sent).includes('percent') && !JSON.stringify(a.stored).includes('PRIVATE'));
    assert.deepEqual(a.notices, ['Codex 미터기: 구독 정보를 반영했습니다.']);
    console.log('PASS page usage response to the exact whitelisted payload, with the subscription, in one delivery');

    // Polling with unchanged grants: usage values move, nothing is read or sent until the 30-minute reading.
    a.site[usagePath(org)] = fixture.usage;
    for (let poll = 1; poll <= 28; poll++) {
        const usage = copy(fixture.usage); usage.five_hour.utilization = poll; usage.cedar_ember.grants[0].percent_used.five_hour = poll;
        await a.tick(minute); await a.pageFetch(usagePath(org), usage); await a.tick();
    }
    assert.deepEqual(a.take(), []); assert.equal(a.sent.length, 1);
    await a.tick(3 * minute);
    assert.deepEqual(a.take(), ['/api/account', detailsPath(org), usagePath(org)]); assert.equal(a.sent.length, 2);
    assert.ok(Date.parse(a.sent[1].resets[0].observedAt) > Date.parse(a.sent[0].resets[0].observedAt) + 30 * minute);
    // A reset used on the page: its next answer goes out at once, without another subscription or usage request.
    await a.pageFetch(usagePath(org), withLeft(0)); await a.tick();
    assert.deepEqual(a.take(), ['/api/account']); assert.equal(a.sent.length, 3);
    assert.deepEqual([a.sent[2].organizations, a.sent[2].email, a.sent[2].resets.length, a.sent[2].resets[0].grants.map(grant => grant.resets_left)], [[], 'a@example.test', 1, [1, 0]]);
    assert.equal(a.notices.at(-1), 'Codex 미터기: 초기화권 정보를 반영했습니다.');
    await a.pageFetch(usagePath(org), withLeft(0)); await a.tick(); await a.tick(minute);
    assert.deepEqual(a.take(), []); assert.equal(a.sent.length, 3);
    // Another tab or a reload sees the same list: the meter already has it.
    const b = harness({path: '/new', storage: a.stored, start: a.clock.now});
    await b.pageFetch(usagePath(org), withLeft(0)); await b.tick();
    assert.deepEqual(b.take(), []); assert.equal(b.sent.length, 0);
    console.log('PASS unchanged polling and reloads stay silent; a used reset is delivered at once with one account read');

    // Without a page answer the script asks once itself; an answer without the list is no answer.
    const c = harness({path: '/new'});
    await c.pageFetch('/api/organizations/' + org + '/usage', {...copy(fixture.usage), cedar_ember: null});
    await c.tick(); await c.tick();
    assert.deepEqual(c.take(), ['/api/account', detailsPath(org), usagePath(org)]);
    assert.equal(c.sent.length, 1); assert.equal(c.sent[0].resets.length, 1); assert.deepEqual(c.notices, []);
    await c.tick(minute); c.location.pathname = '/settings/billing'; await c.tick(); await c.tick();
    assert.deepEqual(c.take(), ['/api/account', detailsPath(org), usagePath(org)]); assert.equal(c.sent.length, 2);
    assert.ok([...a.every, ...c.every].length > 10 && [...a.every, ...c.every].every(request => request.method === 'GET' && Object.keys(request.headers).join() === 'accept'));
    // XHR and Request objects are observed as well; POST, other paths, hosts and foreign organizations are not.
    const d = harness({path: '/new', storage: {claudeDeliveredAt: Date.parse(fixture.observedAt), claudeResetsDelivered: {at: Date.parse(fixture.observedAt), lists: {}}}});
    await d.pageFetch('/api/organizations/' + org + '/reset_rate_limits', fixture.usage, {method: 'POST'});
    await d.pageFetch(usagePath(org), fixture.usage, {method: 'POST'});
    await d.pageFetch('/api/organizations/not-a-uuid/usage', fixture.usage);
    await d.pageFetch('https://evil.invalid' + usagePath(org), fixture.usage);
    await d.tick();
    assert.deepEqual(d.take(), []); assert.equal(d.sent.length, 0);
    await d.pageFetch(usagePath(other), fixture.usage); await d.tick(); await d.tick();
    assert.deepEqual(d.take(), ['/api/account']); assert.equal(d.sent.length, 0);
    const xhr = new d.page.XMLHttpRequest(); xhr.open('GET', usagePath(org)); xhr.status = 200; xhr.responseType = 'json'; xhr.response = fixture.usage; xhr.load();
    await d.tick(); assert.equal(d.sent.length, 1);
    await d.pageFetch({url: 'https://claude.ai' + usagePath(org), method: 'GET'}, withLeft(0)); await d.tick(); assert.equal(d.sent.length, 2);
    console.log('PASS one own usage read per reading, exact same-origin GET observation, foreign organizations dropped');

    // The parts are independent.
    const e = harness(); e.site[detailsPath(org)] = 500; await e.tick();
    assert.equal(e.sent.length, 1); assert.deepEqual(e.sent[0].organizations, []); assert.equal(e.sent[0].resets.length, 1);
    assert.equal(e.stored.claudeDeliveredAt, undefined);
    for (const failure of [500, {}, {cedar_ember: null}, {cedar_ember: {eligible: true}}, {cedar_ember: {grants: 'x'}}, {cedar_ember: {grants: Array(51).fill({resets_left: 1})}},
        () => { throw new Error('offline'); }]) {
        const f = harness(); f.site[usagePath(org)] = failure; await f.tick();
        assert.deepEqual(f.sent, [{...fixture.payload, observedAt: f.sent[0].observedAt, resets: undefined}].map(copy));
        assert.deepEqual(f.stored.claudeResetsDelivered, {at: 0, lists: {}});
    }
    // Updated from 1.4.1 right after its delivery: the first claude.ai page reads the resets at once, whether or not a list
    // comes back, and the next page waits like before.
    for (const usage of [fixture.usage, {cedar_ember: null}]) {
        const first = harness({path: '/new', storage: {claudeDeliveredAt: Date.parse(fixture.observedAt) - minute}});
        first.site[usagePath(org)] = usage; await first.tick();
        assert.deepEqual(first.take(), ['/api/account', detailsPath(org), usagePath(org)]); assert.equal(first.sent.length, 1);
        const next = harness({path: '/new', storage: first.stored, start: first.clock.now}); await next.tick(minute);
        assert.deepEqual([next.take(), next.sent.length], [[], 0]);
    }
    const hanging = harness(); hanging.site[usagePath(org)] = () => new Promise(() => {}); await hanging.tick(); await hanging.tick();
    assert.equal(hanging.sent.length, 1); assert.equal(hanging.sent[0].organizations.length, 1);
    const g = harness({path: '/new'}); g.site['/api/account'] = 403; await g.tick(); await g.tick();
    assert.deepEqual([g.take(), g.sent.length], [['/api/account'], 0]);
    await g.pageFetch(usagePath(org), fixture.usage); await g.tick(); await g.pageFetch(usagePath(org), fixture.usage); await g.tick();
    assert.deepEqual([g.take(), g.sent.length], [['/api/account'], 0]);
    console.log('PASS a failed, hanging or unreadable part neither blocks nor empties the other, and failures are not repeated');

    // An own answer that was asked for before the page's newer one does not replace it.
    const slow = harness(); let release;
    slow.site[usagePath(org)] = () => new Promise(resolve => { release = () => resolve(fixture.usage); });
    await slow.tick(); await slow.tick(1000); await slow.pageFetch(usagePath(org), withLeft(0)); release(); await settle(); await slow.tick();
    assert.deepEqual(slow.sent.at(-1).resets[0].grants.map(grant => grant.resets_left), [1, 0]);
    assert.ok(slow.sent.every(value => !value.resets || value.resets[0].grants[1].resets_left === 0));

    // Unreadable grants stay visible as null; unknown windows are marked and texts are bounded.
    const h = harness();
    h.site[usagePath(org)] = {cedar_ember: {eligible: 'yes', ineligible_reason: 7, grants: ['x', null, {resets_left: '1'}, {resets_left: 1, ends_at: 5}, {resets_left: 1, paused: 'no'},
        {resets_left: 2, clears: ['five_hour', 'new_window', {}], label: 'L'.repeat(500), token: 'PRIVATE'}]}};
    await h.tick();
    assert.deepEqual(h.sent[0].resets[0], {uuid: org, observedAt: h.sent[0].resets[0].observedAt, eligible: null, ineligible_reason: null,
        grants: [null, null, null, null, null, {resets_left: 2, starts_at: null, ends_at: null, paused: null, clears: ['five_hour', 'other'], label: 'L'.repeat(120)}]});
    const many = harness();
    many.site['/api/account'] = {email_address: 'a@example.test', memberships: [org, other].map(uuid => ({organization: {uuid}}))};
    many.site[usagePath(org)] = many.site[usagePath(other)] = {cedar_ember: {eligible: true, grants: Array(50).fill({resets_left: 1, label: '가'.repeat(400), clears: ['five_hour'], ends_at: '2027-03-09T07:59:00+00:00'})}};
    await many.tick(); assert.equal(many.sent.length, 1); assert.equal(many.sent[0].organizations.length, 1); assert.ok(!('resets' in many.sent[0]));

    // A closed meter gets the data once it answers again; a refused reset list names the possible reasons.
    let open = false;
    const closed = harness({meter: () => open ? 200 : 0});
    await closed.tick(); assert.equal(closed.sent.length, 1); assert.equal(closed.stored.claudeResetsDelivered, undefined);
    open = true; await closed.tick(minute); assert.equal(closed.sent.length, 1);
    await closed.tick(5 * minute); assert.equal(closed.sent.length, 2); assert.deepEqual(closed.sent[1], closed.sent[0]);
    assert.deepEqual(closed.notices, ['Codex 미터기를 실행해 주세요. 실행 후 자동으로 다시 연결합니다.', 'Codex 미터기: 구독 정보를 반영했습니다.']);
    const old = harness({meter: value => value.organizations.length ? 200 : 409});
    await old.tick(); await old.pageFetch(usagePath(org), withLeft(0)); await old.tick(); await old.pageFetch(usagePath(org), withLeft(0)); await old.tick();
    assert.equal(old.sent.length, 2); assert.ok(old.notices.at(-1).includes('초기화권 정보를 반영하지 못했습니다') && old.notices.at(-1).includes('업데이트'));
    console.log('PASS late answers, malformed and oversized lists, closed and older meters');
})().catch(error => { console.error(error); process.exitCode = 1; });
