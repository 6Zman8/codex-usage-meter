// ==UserScript==
// @name         Codex 미터기 · ChatGPT 구독 연결
// @namespace    https://github.com/6Zman8/codex-usage-meter
// @version      1.5.0
// @description  평소 쓰는 Chrome에서 ChatGPT 구독 페이지나 claude.ai를 열면 Codex 미터기에 구독 날짜와 Claude 초기화권을 전달합니다.
// @match        https://chatgpt.com/*
// @match        https://claude.ai/*
// @run-at       document-start
// @grant        unsafeWindow
// @grant        GM_getValue
// @grant        GM_setValue
// @grant        GM_xmlhttpRequest
// @connect      127.0.0.1
// @updateURL    https://raw.githubusercontent.com/6Zman8/codex-usage-meter/main/browser/codex-meter-subscription.user.js
// @downloadURL  https://raw.githubusercontent.com/6Zman8/codex-usage-meter/main/browser/codex-meter-subscription.user.js
// ==/UserScript==

(() => {
    'use strict';
    const endpoint = '/backend-api/accounts/check/v4-2023-04-27';
    const bridge = 'http://127.0.0.1:43129/subscription';
    const page = unsafeWindow;
    const claude = location.hostname === 'claude.ai';
    // The meter refuses data observed more than ten minutes ago.
    const freshFor = 9 * 60 * 1000;
    let latest = null, sending = false, sent = '', retryAt = 0, notice = null, message = null, closeMark = null, fadeTimer = 0;
    let key = GM_getValue('meterConnectionKey', '');
    const hash = new URLSearchParams(location.hash.slice(1));
    const incomingKey = hash.get('codex-meter-connect');
    if (incomingKey && /^[a-f0-9]{64}$/.test(incomingKey)) {
        key = incomingKey;
        GM_setValue('meterConnectionKey', key);
        hash.delete('codex-meter-connect');
        history.replaceState(history.state, '', location.pathname + location.search + (hash.size ? '#' + hash.toString() : ''));
    }

    function billingPage() {
        if (claude) return /^\/settings\/(billing|usage)(\/|$)/.test(location.pathname);
        return location.pathname === '/settings/billing' || location.pathname.startsWith('/settings/billing/');
    }
    function dismiss() {
        clearTimeout(fadeTimer);
        if (notice) notice.remove();
        notice = message = closeMark = null;
    }
    // success: the meter accepted the data (200 OK); the notice turns green, shows × and fades out after 4 seconds.
    function show(text, success = false) {
        if (!billingPage() || !document.body) return;
        if (!notice) {
            notice = document.createElement('div');
            notice.setAttribute('role', 'status');
            Object.assign(notice.style, { position: 'fixed', right: '20px', bottom: '20px', zIndex: '2147483647',
                padding: '12px 16px', maxWidth: '360px', borderRadius: '12px', background: '#202026', color: '#f4f4f5',
                border: '1px solid #57515f', font: '13px/1.6 system-ui', boxShadow: '0 4px 20px #0005',
                opacity: '1', transition: 'opacity 400ms ease' });
            notice.title = '클릭하면 안내를 닫습니다.';
            notice.addEventListener('click', dismiss);
            message = document.createElement('span');
            closeMark = document.createElement('span');
            closeMark.setAttribute('aria-hidden', 'true');
            closeMark.textContent = '×';
            Object.assign(closeMark.style, { position: 'absolute', top: '4px', right: '9px', font: '15px/1 system-ui', color: '#a1a1aa', display: 'none' });
            notice.appendChild(message);
            notice.appendChild(closeMark);
            document.body.appendChild(notice);
        }
        clearTimeout(fadeTimer);
        message.textContent = text;
        notice.style.opacity = '1';
        notice.style.border = success ? '1px solid #2F9E7E' : '1px solid #57515f';
        notice.style.paddingRight = success ? '30px' : '16px';
        closeMark.style.display = success ? 'block' : 'none';
        if (success) fadeTimer = setTimeout(() => {
            if (!notice) return;
            notice.style.opacity = '0';
            fadeTimer = setTimeout(dismiss, 400);
        }, 4000);
    }
    function accountResponse(url) {
        try { const parsed = new URL(String(url), location.origin); return parsed.origin === 'https://chatgpt.com' && parsed.pathname === endpoint; }
        catch { return false; }
    }
    function safeString(value, maximum = 80) { return typeof value === 'string' && value.length <= maximum ? value : null; }
    function compact(raw) {
        if (!raw || !raw.accounts || typeof raw.accounts !== 'object' || Array.isArray(raw.accounts)) return null;
        const accounts = Object.create(null);
        for (const [id, details] of Object.entries(raw.accounts).slice(0, 32)) {
            if (!details || !details.account || details.account.account_id !== id || !safeString(id, 128)) continue;
            const account = details.account, entitlement = details.entitlement || {}, subscription = details.last_active_subscription || {};
            const change = entitlement.scheduled_plan_change || {};
            accounts[id] = {
                account: { account_id: id, plan_type: safeString(account.plan_type) },
                entitlement: {
                    is_delinquent: typeof entitlement.is_delinquent === 'boolean' ? entitlement.is_delinquent : null,
                    renews_at: safeString(entitlement.renews_at), cancels_at: safeString(entitlement.cancels_at), expires_at: safeString(entitlement.expires_at),
                    scheduled_plan_change: { changes_at: safeString(change.changes_at), plan_type: safeString(change.plan_type) }
                },
                last_active_subscription: { will_renew: typeof subscription.will_renew === 'boolean' ? subscription.will_renew : null,
                    active_until: safeString(subscription.active_until) }
            };
        }
        return Object.keys(accounts).length ? { version: 1, observedAt: new Date().toISOString(), accounts } : null;
    }
    function observed(raw) {
        try { const value = compact(raw); if (value) { latest = value; sent = ''; retryAt = 0; flush(); } } catch { /* Do not affect ChatGPT. */ }
    }
    function flush() {
        if (claude) latest = claudePayload();
        if ((!claude && !billingPage()) || !latest || !/^[a-f0-9]{64}$/.test(key) || sending || Date.now() < retryAt) return;
        if (!claude && Date.now() - Date.parse(latest.observedAt) > freshFor) {
            // ChatGPT data only arrives with the page's own request; claude.ai is read again by this script.
            show('Codex 미터기: 최신 구독 정보를 받으려면 이 페이지를 새로고침해 주세요.'); return;
        }
        const value = latest, payload = JSON.stringify(value);
        if (payload === sent || payload.length > 65536) return;
        const resetsOnly = claude && !value.organizations.length;
        sending = true;
        // claude.ai is read on every claude.ai page, so a closed meter is retried less often there. What the meter accepted is
        // not sent again, so a list that changes right afterwards goes out at once.
        const done = failed => { sending = false; retryAt = Date.now() + (!claude ? 30000 : failed ? 300000 : 0); };
        try { GM_xmlhttpRequest({ method: 'POST', url: bridge, timeout: 5000, anonymous: true,
            headers: { 'Content-Type': 'application/json', 'X-Codex-Meter-Key': key }, data: payload,
            onload: response => {
                done(response.status !== 200);
                if (response.status === 200) {
                    sent = payload; show(resetsOnly ? 'Codex 미터기: 초기화권 정보를 반영했습니다.' : 'Codex 미터기: 구독 정보를 반영했습니다.', true);
                    if (claude) claudeDelivered(value);
                }
                else if (response.status === 403) show('Codex 미터기: 미터기의 구독 날짜를 눌러 크롬을 다시 연결해 주세요.');
                // A meter from before the reset list answers a payload without subscription data like a wrong account.
                else if (response.status === 409) show(resetsOnly ? 'Codex 미터기: 초기화권 정보를 반영하지 못했습니다. 미터기를 최신 버전으로 업데이트하고, claude.ai 계정·조직이 미터기의 Claude 연결 계정과 일치하는지 확인해 주세요.'
                    : claude ? 'Codex 미터기: claude.ai 계정·조직이 미터기의 Claude 연결 계정과 일치하는지 확인해 주세요.'
                    : 'Codex 미터기: 웹 계정과 미터기의 연결 계정·플랜이 일치하는지 확인해 주세요.');
                else show('Codex 미터기: 연결을 확인하지 못했습니다. 잠시 후 다시 시도합니다.');
            },
            onerror: () => { done(true); show('Codex 미터기를 실행해 주세요. 실행 후 자동으로 다시 연결합니다.'); },
            ontimeout: () => { done(true); show('Codex 미터기 연결이 지연되고 있습니다. 잠시 후 다시 시도합니다.'); }
        }); } catch { done(true); show('Codex 미터기: 탬퍼몽키의 로컬 연결 권한을 확인해 주세요.'); }
    }

    // Observe only the response body of the page's own requests that match, never request headers or cookies.
    // The page gets its own response unchanged. receive(raw, what match(url, method) returned, when the request started).
    function watch(match, receive) {
        const originalFetch = page.fetch;
        page.fetch = function (...args) {
            const started = Date.now(), result = originalFetch.apply(this, args), target = args[0];
            const matched = match(target && typeof target.url === 'string' ? target.url : target, (args[1] && args[1].method) || (target && target.method));
            if (matched) result.then(response => {
                if (response.status === 200) response.clone().text().then(text => {
                    if (text.length <= 524288) { try { receive(JSON.parse(text), matched, started); } catch { /* Non-JSON response. */ } }
                }).catch(() => {});
            }).catch(() => {});
            return result;
        };
        const originalOpen = page.XMLHttpRequest.prototype.open;
        const requests = new WeakMap();
        page.XMLHttpRequest.prototype.open = function (method, url, ...rest) {
            if (!requests.has(this)) this.addEventListener('load', () => {
                const { matched, started } = requests.get(this);
                if (!matched || this.status !== 200) return;
                try {
                    if (this.responseType === 'json') receive(this.response, matched, started);
                    else if ((!this.responseType || this.responseType === 'text') && this.responseText.length <= 524288) receive(JSON.parse(this.responseText), matched, started);
                } catch { /* An unsupported response type is unrelated to the meter. */ }
            });
            requests.set(this, { matched: match(url, method), started: Date.now() });
            return originalOpen.call(this, method, url, ...rest);
        };
    }

    // claude.ai: the page's own same-origin session reads the account, each organization's billing details and its limit
    // resets. Only email, organization uuid, status, billing dates and the listed resets leave the page; cookies, tokens,
    // names and usage never do. Everything here is a read; a reset is never used.
    const pageFetch = page.fetch;
    const limitWindows = ['five_hour', 'seven_day', 'seven_day_overage_included'];
    let claudeReading = false, claudeReadAt = 0, claudePath = '', claudeEmail = '', claudeQuietUntil = 0;
    // Parts waiting for the meter, each with its own observation time: neither the subscription nor a reset list waits
    // for the other or replaces it.
    let subscription = null;
    const resets = new Map();
    // Newest reset list per organization on this page, and the organizations whose list the page changed since.
    const resetsRead = new Map(), changed = new Set();
    function uuid(value) { return typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value) ? value.toLowerCase() : null; }
    async function readJson(path) {
        const response = await pageFetch.call(page, path, { credentials: 'same-origin', headers: { accept: 'application/json' } });
        if (response.status !== 200) return null;
        const text = await response.text();
        return text.length <= 524288 ? JSON.parse(text) : null;
    }
    async function readPart(path) { try { return await readJson(path); } catch { return null; } }
    function usageOrganization(url, method) {
        try {
            const parsed = new URL(String(url), location.origin);
            if (parsed.origin !== 'https://claude.ai' || (method && String(method).toUpperCase() !== 'GET')) return null;
            const match = /^\/api\/organizations\/([^/]+)\/usage$/.exec(parsed.pathname);
            return match && uuid(match[1]);
        } catch { return null; }
    }
    // Whitelisted reset fields. A field of an unexpected type makes its grant null, so the meter counts it as unreadable
    // instead of as absent. Null without a list: the page also asks without cedar_ember=1.
    function resetList(raw) {
        const block = raw && raw.cedar_ember;
        if (!block || !Array.isArray(block.grants) || block.grants.length > 50) return null;
        const text = value => value == null || safeString(value) !== null, flag = value => value == null || typeof value === 'boolean';
        return {
            eligible: typeof block.eligible === 'boolean' ? block.eligible : null, ineligible_reason: safeString(block.ineligible_reason),
            grants: block.grants.map(grant => {
                if (!grant || !Number.isInteger(grant.resets_left) || !text(grant.starts_at) || !text(grant.ends_at) || !flag(grant.paused)) return null;
                const names = Array.isArray(grant.clears) ? grant.clears : [], clears = limitWindows.filter(name => names.includes(name));
                if (names.some(name => !limitWindows.includes(name))) clears.push('other');
                return { resets_left: grant.resets_left, starts_at: grant.starts_at ?? null, ends_at: grant.ends_at ?? null, paused: grant.paused ?? null,
                    clears, label: typeof grant.label === 'string' ? grant.label.slice(0, 120) : null };
            })
        };
    }
    // Remembers a list by the time its request started, so a slow answer never replaces a newer one; true when it differs
    // from the last one of this page.
    function rememberResets(id, raw, started) {
        const list = resetList(raw), before = resetsRead.get(id);
        if (!list || (before && Date.parse(before.observedAt) > started)) return false;
        const signature = JSON.stringify(list);
        resetsRead.set(id, { observedAt: new Date(started).toISOString(), list, signature });
        return !before || before.signature !== signature;
    }
    // { at, lists: { organization: list } } the meter last accepted, shared by all tabs.
    function deliveredResets() {
        const value = GM_getValue('claudeResetsDelivered', null);
        return value && typeof value === 'object' && value.lists ? value : { at: 0, lists: {} };
    }
    // The usage page polls: only a list the meter does not have yet asks for a delivery.
    function pageUsage(raw, id, started) {
        if (!rememberResets(id, raw, started)) return;
        resets.delete(id);
        if (deliveredResets().lists[id] === resetsRead.get(id).signature) changed.delete(id); else changed.add(id);
    }
    // full: the subscription as well; otherwise only the account, whose email a list changed by the page is sent with.
    async function readClaude(full, withResets) {
        const account = await readPart('/api/account');
        const email = account && safeString(account.email_address || account.email, 320);
        if (!email || !Array.isArray(account.memberships)) { changed.clear(); return false; }
        if (email !== claudeEmail) { subscription = null; resets.clear(); claudeEmail = email; }
        const ids = [...new Set(account.memberships.slice(0, 16).map(membership => uuid(membership && membership.organization && membership.organization.uuid)).filter(Boolean))];
        if (full) {
            const organizations = [];
            for (const id of ids) {
                const details = await readPart('/api/organizations/' + id + '/subscription_details');
                if (!details || typeof details !== 'object' || Array.isArray(details)) continue;
                organizations.push({ uuid: id, status: safeString(details.status),
                    next_charge_at: safeString(details.next_charge_at), next_charge_date: safeString(details.next_charge_date),
                    plan_ending_at: safeString(details.plan_ending_at), plan_ending_before: safeString(details.plan_ending_before) });
            }
            if (organizations.length) subscription = { observedAt: new Date().toISOString(), organizations };
        }
        if (withResets) for (const id of ids) {
            const started = Date.now(), recent = () => resetsRead.has(id) && Date.parse(resetsRead.get(id).observedAt) >= started - 60000;
            // The page's own answer from the last minute saves the request.
            if (!recent()) rememberResets(id, await readPart('/api/organizations/' + id + '/usage?cedar_ember=1'), started);
            if (recent()) resets.set(id, resetsRead.get(id));
        }
        for (const id of changed) if (ids.includes(id)) resets.set(id, resetsRead.get(id));
        changed.clear();
        return Boolean(subscription || resets.size);
    }
    function claudePayload() {
        const old = part => Date.now() - Date.parse(part.observedAt) > freshFor;
        if (subscription && old(subscription)) subscription = null;
        for (const [id, read] of resets) if (old(read)) resets.delete(id);
        const lists = [...resets].map(([id, read]) => ({ uuid: id, observedAt: read.observedAt, ...read.list }));
        // The lists never crowd the subscription date out of the meter's size limit.
        const listed = lists.length > 0 && JSON.stringify(lists).length <= 16384;
        if (!subscription && !listed) return null;
        const value = { version: 1, kind: 'claude', observedAt: subscription ? subscription.observedAt : lists[0].observedAt,
            email: claudeEmail, organizations: subscription ? subscription.organizations : [] };
        if (listed) value.resets = lists;
        return value;
    }
    function claudeDelivered(value) {
        claudeQuietUntil = Date.now() + 30000;
        if (value.organizations.length) {
            GM_setValue('claudeDeliveredAt', Date.now());
            if (subscription && subscription.observedAt === value.observedAt) subscription = null;
        }
        if (!value.resets) {
            if (!GM_getValue('claudeResetsDelivered', null)) GM_setValue('claudeResetsDelivered', { at: 0, lists: {} });
            return;
        }
        const delivered = { at: Date.now(), lists: { ...deliveredResets().lists } };
        for (const { uuid: id, observedAt, ...list } of value.resets) {
            delivered.lists[id] = JSON.stringify(list);
            if (resets.has(id) && resets.get(id).observedAt === observedAt) resets.delete(id);
        }
        GM_setValue('claudeResetsDelivered', delivered);
    }
    function claudeTick() {
        const entered = billingPage() && location.pathname !== claudePath;
        claudePath = location.pathname;
        if (!/^[a-f0-9]{64}$/.test(key) || claudeReading || Date.now() < retryAt) return;
        // Every open tab shares one reading per 30 minutes; opening the billing/usage page or connecting reads at once.
        // A script updated from before the reset list does not wait out the older version's last delivery.
        const now = Date.now(), due = since => now - since >= 30 * 60 * 1000, asked = entered || Boolean(incomingKey && !claudeReadAt);
        const full = now >= claudeQuietUntil && (asked || (due(claudeReadAt) &&
            (due(Number(GM_getValue('claudeDeliveredAt', 0)) || 0) || !GM_getValue('claudeResetsDelivered', null))));
        if (!full && !changed.size) return;
        claudeReading = true;
        if (full) claudeReadAt = now;
        readClaude(full, full && (asked || due(deliveredResets().at))).then(read => {
            if (read) flush();
            else if (full) show('Codex 미터기: claude.ai 로그인 상태를 확인해 주세요. 로그인 후 이 페이지를 새로고침하면 다시 확인합니다.');
        }).catch(() => { /* Do not affect claude.ai. */ }).finally(() => { claudeReading = false; });
    }
    if (claude) {
        watch(usageOrganization, pageUsage);
        setInterval(() => {
            if (!billingPage() && notice) dismiss();
            if (!key) { show('Codex 미터기에서 구독 날짜 → 크롬 열기를 한 번 눌러 연결해 주세요.'); return; }
            claudeTick(); flush();
        }, 1500);
        return;
    }

    watch(accountResponse, observed);

    setInterval(() => {
        if (!billingPage()) { if (notice) dismiss(); return; }
        if (!key) show('Codex 미터기에서 구독 날짜 → 크롬 열기를 한 번 눌러 연결해 주세요.');
        else if (!latest) show('Codex 미터기: 구독 정보를 기다리고 있습니다. 계속 표시되면 이 페이지를 새로고침해 주세요.');
        flush();
    }, 1500);
})();
