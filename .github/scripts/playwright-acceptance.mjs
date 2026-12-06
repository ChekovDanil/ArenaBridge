import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { createServer } from 'node:http';
import { createInterface } from 'node:readline';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { readFileSync } from 'node:fs';

const pkg = new URL('./node_modules/@playwright/mcp/', import.meta.url);
const cli = fileURLToPath(new URL('cli.js', pkg));
const version = JSON.parse(readFileSync(new URL('package.json', pkg))).version;
const browser = ['--browser', 'chromium'];
const received = [];
const html = `<!doctype html><meta charset="utf-8"><title>Arena Bridge browser test</title>
<h1>Тестовая биржа</h1>
<ul><li>Первый заказ</li><li>Второй заказ</li></ul>
<form action="/apply" method="post">
<label for="draft">Отклик</label><textarea id="draft" name="draft" required></textarea>
<button type="submit">Отправить тестовый отклик</button>
</form>`;
const fixture = createServer(async (req, res) => {
    res.setHeader('content-type', 'text/html; charset=utf-8');
    if (req.method === 'POST' && req.url === '/apply') {
        let body = '';
        for await (const chunk of req) body += chunk;
        received.push(new URLSearchParams(body).get('draft'));
        res.end('<!doctype html><h1>Тестовый отклик принят</h1>');
    } else {
        res.end(html);
    }
});
fixture.listen(0, '127.0.0.1');
await once(fixture, 'listening');
const url = 'http://127.0.0.1:' + fixture.address().port;
const protocol = '2025-11-25';
let id = 0;
const message = (method, params, notify) => ({ jsonrpc: '2.0', ...(notify ? {} : { id: ++id }), method, params });
const start = args => spawn(process.execPath, [cli, '--headless', '--isolated', ...browser, ...args],
    { windowsHide: true });

async function close(child) {
    child.stdin.end();
    if (child.exitCode === null) await Promise.race([once(child, 'exit'), delay(1600)]);
    if (child.exitCode === null) child.kill();
}

function data(result) {
    assert.ok(!result.error, JSON.stringify(result.error));
    assert.ok(!result.result?.isError, JSON.stringify(result.result));
    return result.result;
}

async function stdio(exercise) {
    const child = start([]);
    const reader = createInterface({ input: child.stdout });
    const pending = new Map();
    let errors = '';
    child.stderr.on('data', chunk => { errors = (errors + chunk).slice(-2000); });
    reader.on('line', line => {
        const reply = JSON.parse(line);
        pending.get(reply.id)?.(reply);
    });
    try {
        await exercise((method, params, notify) => {
            const request = message(method, params, notify);
            if (notify) { child.stdin.write(JSON.stringify(request) + '\n'); return; }
            return new Promise((resolve, reject) => {
                const timer = setTimeout(() => reject(new Error(method + ' timeout: ' + errors)), 18000);
                pending.set(request.id, reply => {
                    clearTimeout(timer);
                    pending.delete(request.id);
                    try { resolve(data(reply)); } catch (error) { reject(error); }
                });
                child.stdin.write(JSON.stringify(request) + '\n');
            });
        });
    } finally { reader.close(); await close(child); }
}

async function http(exercise) {
    const reservation = createServer();
    reservation.listen(0, '127.0.0.1');
    await once(reservation, 'listening');
    const port = reservation.address().port;
    await new Promise(resolve => reservation.close(resolve));
    const child = start(['--host', '127.0.0.1', '--port', String(port)]);
    const endpoint = 'http://127.0.0.1:' + port + '/mcp';
    let session;
    try {
        let ready = false;
        for (let attempt = 0; attempt < 30 && !ready; attempt++) {
            try { await fetch(endpoint, { method: 'OPTIONS', signal: AbortSignal.timeout(600) }); ready = true; }
            catch { await delay(100); }
        }
        assert.ok(ready, 'HTTP server did not start');
        await exercise(async (method, params, notify) => {
            const headers = { 'content-type': 'application/json', accept: 'application/json, text/event-stream' };
            if (session) Object.assign(headers, { 'mcp-session-id': session, 'mcp-protocol-version': protocol });
            const reply = await fetch(endpoint, { method: 'POST', headers,
                body: JSON.stringify(message(method, params, notify)), signal: AbortSignal.timeout(17000) });
            session = reply.headers.get('mcp-session-id') ?? session;
            assert.ok(reply.ok, method + ' HTTP ' + reply.status + ' ' + (reply.ok ? '' : await reply.text()));
            if (notify) return;
            if (reply.headers.get('content-type')?.includes('text/event-stream')) {
                const reader = reply.body.getReader();
                const decoder = new TextDecoder();
                let buffer = '';
                try {
                    for (;;) {
                        const frame = await reader.read();
                        assert.ok(!frame.done, 'No JSON-RPC response');
                        buffer += decoder.decode(frame.value, { stream: true });
                        const event = buffer.match(/^data: ([^\r\n]+)\r?\n\r?\n/m);
                        if (event) return data(JSON.parse(event[1]));
                    }
                } finally { await reader.cancel(); }
            }
            return data(await reply.json());
        });
    } finally { child.kill(); await close(child); }
}

async function exercise(call, label) {
    const initialized = await call('initialize', { protocolVersion: protocol, capabilities: {},
        clientInfo: { name: 'arena-bridge-browser-acceptance', version: '1' } });
    assert.equal(initialized.protocolVersion, protocol);
    await call('notifications/initialized', {}, true);
    const { tools } = await call('tools/list', {});
    const names = tools.map(tool => tool.name);
    const run = (name, args = {}) => call('tools/call', { name, arguments: args });
    const snap = result => result.content.filter(item => item.type === 'text').map(item => item.text).join('\n');
    const ref = (text, label) => {
        const line = text.split('\n').find(line => line.includes(label) && /\[ref=e\d+\]/.test(line));
        assert.ok(line, 'Reference for ' + label + ' missing in ' + text);
        return line.match(/\[ref=(e\d+)\]/)[1];
    };
    const browserArgs = (name, id, label) => {
        const properties = tools.find(tool => tool.name === name).inputSchema.properties;
        return { ...(properties.ref ? { ref: id } : { target: id }), ...(properties.element ? { element: label } : {}) };
    };
    await run('browser_navigate', { url });
    const initial = snap(await run('browser_snapshot'));
    assert.match(initial, /Первый заказ/);
    assert.match(initial, /Второй заказ/);
    const draft = 'Готов выполнить тестовую задачу · ' + label;
    await run('browser_type', { ...browserArgs('browser_type', ref(initial, 'textbox "Отклик"'), 'Отклик'), text: draft });
    assert.ok(!received.includes(draft), 'Filling the form must not submit it');
    const filled = snap(await run('browser_snapshot'));
    assert.ok(filled.includes(draft), filled);
    await run('browser_click', browserArgs('browser_click', ref(filled, 'button "Отправить тестовый отклик"'), 'Тестовая отправка'));
    assert.match(snap(await run('browser_snapshot')), /Тестовый отклик принят/);
    assert.ok(received.includes(draft));
    if (names.includes('browser_take_screenshot')) {
        const capture = await run('browser_take_screenshot');
        assert.ok(capture.content.some(item => item.type === 'image' || /Screenshot/.test(item.text ?? '')));
    }
    await run('browser_close');
    console.log(`PASS ${label}: Playwright MCP ${version}, ${tools.length} tools, job list, draft, click, submit, screenshot, close`);
}

try {
    await stdio(call => exercise(call, 'stdio'));
    await http(call => exercise(call, 'Streamable HTTP'));
    assert.equal(received.length, 2);
} finally {
    fixture.close();
}
