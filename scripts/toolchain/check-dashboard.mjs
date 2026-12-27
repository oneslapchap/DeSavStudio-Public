#!/usr/bin/env node
// Read-only accessibility smoke check. No agent, model, form submissions or browser profile reuse.
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createInterface } from 'node:readline';
import { setTimeout as sleep } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';

const port = process.env.DESAV_PORT ?? '5067';
const origin = `http://127.0.0.1:${port}`;
const pages = [['/', 'Game library'], ['/tools', 'Tool registry'], ['/codex-production', 'Codex production']];
const serverDir = fileURLToPath(new URL('./node_modules/@playwright/mcp/', import.meta.url));
let stage = 'DESAV_PORT must be a number from 1024 through 65535';

async function verify() {
  if (!/^[1-9]\d{3,4}$/.test(port) || Number(port) < 1024 || Number(port) > 65535 || process.argv.length !== 2)
    throw new Error();
  stage = 'local @playwright/mcp 0.0.88 dependency';
  const manifest = JSON.parse(await readFile(join(serverDir, 'package.json'), 'utf8'));
  if (manifest.version !== '0.0.88' || manifest.name !== '@playwright/mcp') throw new Error();

  stage = 'isolated Chrome setup';
  const temp = await mkdtemp(join(tmpdir(), 'desav-dashboard-'));
  // An origin allowlist alone cannot stop cross-origin redirects. Add a rejecting proxy.
  const deny = createServer(socket => socket.destroy());
  let child;
  try {
    deny.listen(0, '127.0.0.1');
    await once(deny, 'listening');
    const config = join(temp, 'config.json');
    await writeFile(config, JSON.stringify({
      browser: { launchOptions: { args: [
        `--proxy-server=http://127.0.0.1:${deny.address().port}`,
        `--proxy-bypass-list=<-loopback>;127.0.0.1:${port}`,
        '--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1',
        '--disable-background-networking', '--disable-quic', '--force-webrtc-ip-handling-policy=disable_non_proxied_udp'
      ] } }
    }));
    child = spawn(process.execPath, [
      join(serverDir, 'cli.js'), '--config', config, '--browser', 'chrome', '--sandbox', '--headless',
      '--isolated', '--ignore-roots', '--no-webmcp', '--block-service-workers', '--allowed-origins', origin,
      '--image-responses', 'omit', '--snapshot-mode', 'none', '--codegen', 'none', '--output-dir', temp,
      '--timeout-action', '4000', '--timeout-navigation', '10000'
    ], {
      cwd: temp, stdio: ['pipe', 'pipe', 'ignore'], timeout: 45000, killSignal: 'SIGKILL',
      env: { HOME: temp, TMPDIR: temp, PATH: '/usr/bin:/bin', LANG: 'en_US.UTF-8' }
    });
    child.stdin.on('error', () => child.kill());
    await once(child, 'spawn');
    const lines = createInterface({ input: child.stdout })[Symbol.asyncIterator]();
    let id = 0;
    async function request(method, params) {
      child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: ++id, method, params }) + '\n');
      while (true) {
        const { value, done } = await lines.next();
        if (done) throw new Error();
        const message = JSON.parse(value);
        if (message.id !== id) continue;
        if (message.error || message.result?.isError) throw new Error();
        return message.result;
      }
    }
    await request('initialize', {
      protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'desav-dashboard-check', version: '1' }
    });
    child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');

    for (const [path, heading] of pages) {
      stage = `opening ${path} with installed Chrome`;
      const url = origin + path;
      await request('tools/call', { name: 'browser_navigate', arguments: { url } });
      stage = `checking ${path} for the ${heading} heading`;
      const snapshot = await request('tools/call', { name: 'browser_snapshot', arguments: { target: 'h1' } });
      const text = snapshot.content.map(item => item.text ?? '').join('\n');
      if (!text.split('\n').includes(`- Page URL: ${url}`) || !text.includes(`heading "${heading}" [level=1]`))
        throw new Error();
      console.log(`PASS ${path} · ${heading}`);
    }
    stage = 'closing isolated Chrome';
    await request('tools/call', { name: 'browser_close', arguments: {} });
  } finally {
    if (child?.pid && child.exitCode === null && child.signalCode === null) {
      const closed = once(child, 'close');
      child.stdin.end();
      await Promise.race([closed, sleep(2000, undefined, { ref: false })]);
      if (child.exitCode === null && child.signalCode === null) {
        child.kill('SIGKILL');
        await closed;
      }
    }
    deny.close();
    await rm(temp, { recursive: true, force: true, maxRetries: 3 });
  }
}

try {
  await verify();
  console.log('DASHBOARD_MCP_PASS');
} catch {
  // Protocol errors and page snapshots may contain private game data.
  console.error(`Dashboard check failed while ${stage}.`);
  process.exitCode = 1;
}
