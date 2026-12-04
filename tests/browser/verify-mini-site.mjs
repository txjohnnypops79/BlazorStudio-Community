// Run against the local sample, after building it and starting its host.
import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import { chromium } from '@playwright/test';

const base = process.argv[2] || 'http://127.0.0.1:5188';
const address = new URL(base);
assert.ok(['127.0.0.1', 'localhost'].includes(address.hostname), 'Use a local sample host.');
const output = fileURLToPath(new URL('../../artifacts/northstar-workshop/', import.meta.url));
await mkdir(output, { recursive: true });
const browser = await chromium.launch({ headless: true });
try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(base);
  await page.getByRole('heading', { name: 'Good spaces. Thoughtfully made.', exact: true }).waitFor();
  assert.equal(await page.locator('#work-cards article').count(), 3);
  assert.equal(await page.locator('.site-sidebar').evaluate(el => getComputedStyle(el).backgroundColor), 'rgb(255, 255, 255)');
  await page.screenshot({ path: output + 'website-desktop.png', fullPage: true });
  await page.getByRole('link', { name: 'Explore our services →', exact: true }).click();
  await page.waitForURL('**/services');
  await page.locator('#process summary').first().click();
  assert.equal(await page.locator('#process details').first().getAttribute('open'), '');
  await page.locator('#process details').first().locator('p').waitFor({ state: 'visible' });
  await page.screenshot({ path: output + 'website-services.png', fullPage: true });
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: /Get in touch/ }).click();
  await page.waitForURL('**/contact');
  assert.equal(await page.getByRole('link', { name: 'Open an email draft ↗', exact: true }).getAttribute('href'), 'mailto:hello@example.com?subject=Northstar%20project%20enquiry');
  await page.screenshot({ path: output + 'website-contact.png', fullPage: true });
  for (const width of [768, 390]) {
    await page.setViewportSize({ width, height: 844 });
    await page.goto(base);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'No horizontal page overflow.');
    assert.equal(await page.evaluate(() => document.documentElement.scrollHeight <= window.innerHeight), true, 'The page shell must stay within the viewport.');
    const content = page.locator('.site-content');
    await content.evaluate(el => { el.scrollTop = el.scrollHeight; });
    assert.ok(await content.evaluate(el => el.scrollTop > 0), 'The inner panel must scroll.');
    await content.evaluate(el => { el.scrollTop = 0; });
    await page.screenshot({ path: output + `website-${width}.png` });
  }
  assert.deepEqual(errors, []);
  await writeFile(output + 'website-verification.json', JSON.stringify({ routes: ['/', '/services', '/contact'], navigation: 'passed', accordion: 'passed', contactLink: 'passed', viewportWidths: [1440, 768, 390], containedScrolling: 'passed', pageErrors: errors }, null, 2));
  console.log('Three routes, navigation, accordion, contact link, and contained layouts passed.');
} finally { await browser.close(); }
