import {chromium} from 'playwright';
import assert from 'node:assert/strict';

const port = process.env.DESAV_PORT ?? '5067';
assert.ok(/^\d{4,5}$/.test(port) && Number(port) < 65536 && Number(port) >= 1024);
const origin = 'http://127.0.0.1:' + port;
const version = 'studio-signal-below-v1';
const browser = await chromium.launch({channel: 'chrome', headless: true, chromiumSandbox:true, args: [
    '--disable-background-networking','--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1'
]});
try {
    const context = await browser.newContext({serviceWorkers:'block', viewport:{width:1366,height:900}});
    await context.route('**/*', route => new URL(route.request().url()).origin === origin ? route.continue() : route.abort());
    const page = await context.newPage();
    page.setDefaultTimeout(15000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.name));
    await page.goto(origin+'/tools');
    await page.locator('#filter-tools').waitFor();
    await page.locator('#filter-tools').fill('Blender');
    await page.waitForFunction(() => document.querySelectorAll('tbody tr').length === 1);
    assert.ok((await page.locator('tbody').textContent()).includes('Probe passed'));
    console.log('REGISTRY_UI_PASS Blender probe');
    for (const suffix of ['', '?upgrade=' + version]) {
        await page.goto(origin+'/codex-production'+suffix, {waitUntil:'networkidle'});
        await page.locator('#codex-graphics').waitFor();
        const choices = page.locator('.development-area input[type=checkbox]');
        assert.equal(await choices.count(), suffix ? 12 : 13); // No adversary in this reef.
        assert.equal(await page.locator('.development-area input:checked').count(),0);
        await page.locator('#codex-graphics').check();
        await page.locator('#codex-graphics-minutes').fill('60');
        await page.locator('#codex-music').check();
        await page.locator('#codex-music-minutes').fill('120');
        await page.locator('#codex-music-brief').fill('Deeper, clearer effects');
        await page.getByText('180 minutes of development', {exact:false}).first().waitFor();
        await page.locator('#codex-graphics').uncheck();
        await page.getByText('120 minutes of development', {exact:false}).first().waitFor();
        assert.equal(await page.locator('#codex-graphics-brief').count(),0);
        assert.equal(await page.locator('#codex-music-brief').inputValue(),'Deeper, clearer effects');
        console.log(suffix ? 'UPGRADE_BUDGETS_PASS' : 'CREATE_BUDGETS_PASS');
    }
    await page.goto(origin+'/production-report/'+version);
    await page.getByText('Commercial approval blocked',{exact:false}).waitFor();
    await page.waitForFunction(() => {
        const frames = Array.from(document.querySelectorAll('.review-stills img'));
        return frames.length === 3 && frames.every(frame => frame.naturalWidth === 960);
    });
    await page.locator('details > summary').first().click();
    await page.locator('video').evaluate(video => {video.muted = true; return video.play();});
    await page.waitForFunction(() => document.querySelector('video').currentTime > 0.1);
    const activity = await page.locator('tbody').textContent();
    for (const tool of ['Godot','Blender','meshoptimizer','FFmpeg','ImageMagick','Python']) assert.ok(activity.includes(tool), tool);
    assert.equal((await context.request.get(origin+'/review-media/'+version+'/4')).status(),404);
    assert.equal((await context.request.get(origin+'/review-media/nonexistent/0')).status(),404);
    assert.deepEqual(errors,[]);
    console.log('PRODUCTION_REPORT_PASS stills=3 clip_playback=true release_blocked=true');
} finally { await browser.close(); }
