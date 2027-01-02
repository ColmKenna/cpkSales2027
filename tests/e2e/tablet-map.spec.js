const path = require('node:path');
const { test, expect } = require('@playwright/test');

// The tablet app has no server to open it from, so this loads its script and styles into a page with the same kind of markup.
const script = path.join(__dirname, '../../src/Sales.Tablet/wwwroot/map-zoom.js');
const styles = path.join(__dirname, '../../src/Sales.Web/wwwroot/css/staff.css');

test.beforeEach(async ({ page }) => {
  await page.setContent(`
    <div style="width: 400px">
      <div class="map-frame"><div class="map" style="width: 100%">
        <button class="day-mark pin" id="west" style="left: 20%; top: 30%">M</button>
        <button class="day-mark pin" id="east" style="left: 70%; top: 60%">Tu</button>
      </div></div>
    </div>`);
  await page.addStyleTag({ path: styles });
  await page.addScriptTag({ path: script });
});

const zoom = (page, percent) => page.locator('.map').evaluate((map, width) => { map.style.width = width; }, `${percent}%`);

// How far the middle of an element is from the middle of the frame, in pixels.
const distance = (page, selector) => page.locator(selector).evaluate(element => {
  const middle = box => ({ x: box.x + box.width / 2, y: box.y + box.height / 2 });
  const own = middle(element.getBoundingClientRect());
  const frame = middle(document.querySelector('.map-frame').getBoundingClientRect());
  return Math.round(Math.max(Math.abs(own.x - frame.x), Math.abs(own.y - frame.y)));
});

test('zooming keeps the chosen pin in the middle', async ({ page }) => {
  await page.locator('#east').evaluate(pin => pin.setAttribute('aria-current', 'true'));
  for (const percent of [400, 800, 400]) {
    await zoom(page, percent);
    expect(await distance(page, '#east')).toBeLessThanOrEqual(2);
  }
});

test('the focused pin is in front of the chosen one', async ({ page }) => {
  await page.locator('#east').evaluate(pin => {
    pin.setAttribute('aria-current', 'true');
    pin.style.left = '21%';
    pin.style.top = '31%';
  });
  const front = () => page.locator('#west').evaluate(pin => {
    const box = pin.getBoundingClientRect();
    return document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2).id;
  });
  expect(await front()).toBe('east');

  await page.keyboard.press('Tab');
  await expect(page.locator('#west')).toBeFocused();
  expect(await front()).toBe('west');
});

test('zooming keeps what is in the middle when no pin is chosen', async ({ page }) => {
  await zoom(page, 400);
  expect(await page.locator('.map-frame').evaluate(frame =>
    Math.round((frame.scrollLeft + frame.clientWidth / 2) / frame.scrollWidth * 100))).toBe(50);

  // The rep scrolls to a pin by hand.
  await page.locator('#west').evaluate(pin => {
    const frame = document.querySelector('.map-frame');
    frame.scrollTo(pin.offsetLeft - frame.clientWidth / 2, pin.offsetTop - frame.clientHeight / 2);
    return new Promise(resolve => frame.addEventListener('scrollend', resolve, { once: true }));
  });
  await zoom(page, 800);
  expect(await distance(page, '#west')).toBeLessThanOrEqual(4);
});
