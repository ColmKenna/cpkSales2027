const path = require('node:path');
const { test, expect } = require('@playwright/test');

// The tablet app has no server to open it from, so this loads its script into a page with the same kind of markup.
const script = path.join(__dirname, '../../src/Sales.Tablet/wwwroot/keep-focus.js');

test.beforeEach(async ({ page }) => {
  await page.setContent(`
    <div id="app"><main>
      <h1>Take an Order</h1>
      <section>
        <h2>Products</h2>
        <ul><li id="plasters">Plasters <button>Add</button></li><li>Gauze <button>Add</button></li></ul>
        <button id="more">Show more products</button>
      </section>
      <div id="question"><button>Keep it</button></div>
      <button id="delete">Delete</button>
    </main></div>`);
  await page.addScriptTag({ path: script });
});

const remove = (page, selector) => page.locator(selector).evaluate(element => element.remove());

test('focus stays in the list item whose button went away', async ({ page }) => {
  await page.locator('#plasters button').focus();
  await remove(page, '#plasters button');
  await expect(page.locator('#plasters')).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: 'Add' })).toBeFocused();
});

test('focus goes to the heading of the section when its button or list item went away', async ({ page }) => {
  for (const [button, removed] of [['#more', '#more'], ['#plasters button', '#plasters']]) {
    await page.locator(button).focus();
    await remove(page, removed);
    await expect(page.getByRole('heading', { name: 'Products' })).toBeFocused();
  }
});

test('focus goes to the heading of the screen when there is no section', async ({ page }) => {
  await page.locator('#question button').focus();
  await remove(page, '#question');
  await expect(page.getByRole('heading', { name: 'Take an Order' })).toBeFocused();
});

test('focus stays where it is when something else went away', async ({ page }) => {
  await page.locator('#delete').focus();
  await remove(page, '#question');
  await expect(page.locator('#delete')).toBeFocused();
});
