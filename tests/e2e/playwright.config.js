const { defineConfig } = require('@playwright/test');

let testMatch = ['identity-only.spec.js', 'registration.spec.js'];
if (process.env.Samples__Enabled?.toLowerCase() !== 'false') testMatch = ['starter.spec.js', 'registration.spec.js', 'tablet-focus.spec.js', 'tablet-map.spec.js'];

module.exports = defineConfig({
  testDir: '.',
  testMatch,
  workers: 1,
  timeout: 60000,
  expect: { timeout: 15000 },
  use: {
    baseURL: 'https://localhost:7203',
    actionTimeout: 15000
  }
});
