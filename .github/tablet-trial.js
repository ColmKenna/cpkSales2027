// Temporary: records a Call on the emulator without a connection, and sends it later.
const { execSync, execFileSync } = require('child_process');
const { _android, chromium } = require('playwright-core');
const adb = c => execSync(`adb ${c}`, { encoding: 'utf8', maxBuffer: 1e9 });
const shot = n => execSync(`adb exec-out screencap -p > shots/${n}.png`);
const launch = () => adb('shell am start -W -n $(adb shell cmd package resolve-activity --brief com.cpk.tablet | tail -1)');
const sleep = ms => new Promise(r => setTimeout(r, ms));
const calls = () => execFileSync('/tmp/query', ['SELECT c.Id,c.Channel,c.PitchNotes,c.CapturedAtUtc,c.SnapshotId,(SELECT COUNT(*) FROM CallStockLines l WHERE l.CallId=c.Id) Lines FROM Calls c'], { encoding: 'utf8' });
let device;
async function open() {
  [device] = await _android.devices();
  const view = await device.webView({ pkg: 'com.cpk.tablet' }, { timeout: 120000 });
  return view.page();
}
const text = async (n, page) => { shot(n); console.log(n + ':', (await page.innerText('main')).replace(/\n+/g, ' | ')); };
async function offline(on) {
  if (on) adb('reverse --remove-all'); else for (const p of [7201, 7202, 7203]) adb(`reverse tcp:${p} tcp:${p}`);
  adb(`shell cmd connectivity airplane-mode ${on ? 'enable' : 'disable'}`); await sleep(on ? 3000 : 12000);
}
(async () => {
  console.log(launch());
  let page = await open();
  await page.waitForSelector('h1', { timeout: 60000 });
  await page.click('button'); await sleep(15000);
  adb('forward tcp:9333 localabstract:chrome_devtools_remote');
  const chrome = await chromium.connectOverCDP('http://127.0.0.1:9333');
  const login = chrome.contexts().flatMap(c => c.pages()).find(p => p.url().includes('7201'));
  await login.fill('[name="Input.Username"]', 'testuser@example.com');
  await login.fill('[name="Input.Password"]', process.env.E2E_USER_PASSWORD);
  await login.click('button:has-text("Sign in")').catch(e => console.log(e.message));
  await page.waitForSelector('#today', { timeout: 60000 }); await text('1-home', page);
  await offline(true);
  await page.click('text=Find a Location'); await page.click('.found a');
  await page.click('button:has-text("Record a Call")');
  await page.check('#channel-in-person');
  // Typed with the keyboard, as each letter goes through the app and is saved.
  await page.click('#pitch-notes'); adb('shell input text "Wants%smore%splasters%sfor%sspring"'); await sleep(2000);
  await page.selectOption('#product-category', '').catch(() => { });
  await page.fill('#product-search', 'a'); await page.click('.stock button:has-text("Add count")'); await sleep(1000);
  console.log('focus', await page.evaluate(() => document.activeElement.id));
  adb('shell input text 12'); await sleep(1500);
  await text('2-recording', page);
  await device.close(); adb('shell am force-stop com.cpk.tablet'); await sleep(2000); launch();
  page = await open(); await page.waitForSelector('#unsent', { timeout: 60000 }); await text('3-reopened', page);
  await page.click('#unsent a'); await page.click('.found a');
  console.log('kept', await page.inputValue('#pitch-notes'), await page.inputValue('.stock-line [type=text]'));
  await page.click('button:has-text("Save Call")'); await sleep(1000); await text('4-check', page);
  await page.click('button:has-text("Save Call")'); await sleep(1000);
  await page.click('header button'); await sleep(10000); await text('5-no-connection', page);
  console.log('server', calls());
  await offline(false);
  await page.click('header button'); await sleep(12000); await text('6-sent', page);
  console.log('server', calls());
  await page.click('header button'); await sleep(8000); console.log('server', calls());
  await page.click('button:has-text("Open on website")'); await sleep(15000); shot('7-website');
  console.log('opened', chrome.contexts().flatMap(c => c.pages()).map(p => p.url()));
  process.exit(0);
})().catch(e => { console.error(e); try { shot('error'); } catch (x) { console.log(x.message); } process.exit(1); });
