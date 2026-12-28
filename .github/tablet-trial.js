// Temporary: signs in on the emulator, then opens the day without a connection.
const { execSync } = require('child_process');
const { _android, chromium } = require('playwright-core');
const adb = c => execSync(`adb ${c}`, { encoding: 'utf8', maxBuffer: 1e9 });
const shot = n => execSync(`adb exec-out screencap -p > shots/${n}.png`);
const launch = () => adb('shell am start -W -n $(adb shell cmd package resolve-activity --brief com.cpk.tablet | tail -1)');
const sleep = ms => new Promise(r => setTimeout(r, ms));
async function app(device) {
  const view = await device.webView({ pkg: 'com.cpk.tablet' }, { timeout: 120000 });
  return view.page();
}
(async () => {
  let [device] = await _android.devices();
  console.log(device.model(), launch());
  let page = await app(device);
  await page.waitForSelector('h1', { timeout: 60000 });
  console.log('1:', await page.innerText('body')); shot('1-start');
  console.log('css:', await page.evaluate(() => getComputedStyle(document.querySelector('.site-header')).backgroundColor));
  await page.click('button');
  await sleep(15000); shot('2-browser');
  adb('forward tcp:9333 localabstract:chrome_devtools_remote');
  const chrome = await chromium.connectOverCDP('http://127.0.0.1:9333');
  console.log('pages', chrome.contexts().flatMap(c => c.pages()).map(p => p.url()));
  const login = chrome.contexts().flatMap(c => c.pages()).find(p => p.url().includes('7201'));
  console.log('2:', login.url(), await login.innerText('body'));
  await login.fill('[name="Input.Username"]', 'testuser@example.com');
  await login.fill('[name="Input.Password"]', process.env.E2E_USER_PASSWORD);
  shot('3-sign-in');
  await login.click('button:has-text("Sign in")').catch(e => console.log(e.message));
  await sleep(20000); shot('4-home');
  console.log('4:', await page.innerText('body'));
  await device.close();
  adb('reverse --remove-all'); adb('shell cmd connectivity airplane-mode enable'); adb('shell am force-stop com.cpk.tablet');
  await sleep(2000); console.log(launch());
  [device] = await _android.devices();
  page = await app(device);
  await page.waitForSelector('#today', { timeout: 60000 });
  console.log('5:', await page.innerText('body')); shot('5-offline');
  await page.click('header button'); await sleep(8000); shot('6-sync-offline');
  console.log('6:', await page.innerText('body'));
  await page.click('text=Find a Location'); await sleep(2000); shot('7-locations');
  console.log('7:', await page.innerText('body'));
  process.exit(0);
})().catch(e => { console.error(e); try { shot('error'); console.log(adb('shell "uiautomator dump /sdcard/u.xml >/dev/null; cat /sdcard/u.xml"').match(/text="[^"]+"/g)); console.log(adb('shell cat /proc/net/unix').split('\n').filter(l => l.includes('devtools'))); } catch (x) { console.log(x.message); } process.exit(1); });
