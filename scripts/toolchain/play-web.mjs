import {chromium} from 'playwright';
import assert from 'node:assert/strict';
const url = new URL(process.argv[2]);
assert.ok(/^http:\/\/127\.0\.0\.1:\d{4,5}\/[0-9a-f]{36}\/index\.html$/.test(url.href));
assert.ok(Number(url.port) >= 1024);
const prefix = new URL('.', url).href;
const browser = await chromium.launch({channel:'chrome', chromiumSandbox:true, headless:true, args:[
    '--disable-background-networking','--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1'
]});
try {
    const context = await browser.newContext({serviceWorkers:'block', viewport:{width:960,height:540}});
    await context.route('**/*', route => route.request().url().startsWith(prefix) ? route.continue() : route.abort());
    const page = await context.newPage();
    let errors = 0;
    page.on('pageerror', () => errors++);
    page.on('console', entry => { if (/SCRIPT ERROR:|SELF_TEST_FAILED/.test(entry.text())) errors++; });
    const ready = page.waitForEvent('console',{predicate:msg => /GAME_READY|ORCHARD_READY/.test(msg.text()), timeout:45000});
    const [startup] = await Promise.all([ready,page.goto(url.href)]);
    const canvas = page.locator('canvas').first();
    const before = await canvas.screenshot();
    await canvas.click({position:{x:200,y:160}});
    await page.keyboard.press('Space');
    await page.keyboard.down('ArrowRight');
    await page.waitForTimeout(1000);
    await page.keyboard.up('ArrowRight');
    const after = await canvas.screenshot();
    assert.ok(!before.equals(after) && after.length > 2000);
    if (startup.text().includes('GAME_READY prototype ')) {
        // An animated idle screen can change pixels even if the game receives no input.
        // Confirm that the running Godot round itself handles two key presses.
        for (const state of ['WEB_ROUND_PAUSED', 'WEB_ROUND_RESUMED']) {
            const transition = page.waitForEvent('console', {
                predicate: entry => entry.text().includes(state), timeout:5000
            });
            await Promise.all([transition,page.keyboard.press('p')]);
        }
    }
    assert.equal(errors,0);
    console.log('WEB_INTERACTION_PASS');
} finally { await browser.close(); }
