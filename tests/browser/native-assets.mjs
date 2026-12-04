import assert from 'node:assert/strict';
import path from 'node:path';

const pixel = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aT1UAAAAASUVORK5CYII=', 'base64');
export const assetFixture = [
  ['wwwroot/images/test.png', pixel],
  ['App.razor', '<link rel="stylesheet" href="css/theme.css" />'],
  ['wwwroot/css/theme.css', '@import "palette.css"; #asset-image{width:36px;height:24px}'],
  ['wwwroot/css/palette.css', '#asset-image{border:3px solid rgb(12, 34, 56)}'],
  ['wwwroot/css/extra.css', '#asset-image{border-color:rgb(80, 90, 100);background-image:url(../images/test.png)}']
];

export async function checkNativeAssets(page, folder, evidenceDirectory) {
  await page.locator('.ws-workbench-modes').getByRole('button', { name: 'Design', exact: true }).click();
  const frame = page.frameLocator('iframe[title="Editable static Razor source"]');
  const img = frame.locator('#asset-image');
  await img.waitFor();
  await page.waitForFunction(() => document.querySelector('.native-canvas iframe').contentDocument?.querySelector('#asset-image')?.naturalWidth > 0);
  assert.equal(await img.evaluate(el => getComputedStyle(el).borderColor), 'rgb(12, 34, 56)');
  await img.click();
  const props = page.getByLabel('Source element properties');
  assert.equal(await props.getByLabel('Placeholder', { exact: true }).count(), 0);
  assert.equal(await props.getByLabel('Link (href)', { exact: true }).count(), 0);
  await props.getByLabel('Alternative text (alt)', { exact: true }).fill('Product photo');
  await props.getByLabel('Alternative text (alt)', { exact: true }).press('Tab');
  await frame.getByAltText('Product photo', { exact: true }).waitFor();
  await page.route('https://studio-assets.example.test/picture.png', route => route.fulfill({ contentType: 'image/png', body: pixel }));
  await props.getByLabel('Source (src)', { exact: true }).fill('https://studio-assets.example.test/picture.png');
  await props.getByLabel('Source (src)', { exact: true }).press('Tab');
  await page.waitForFunction(() => {
    const image = document.querySelector('.native-canvas iframe').contentDocument.querySelector('#asset-image');
    return image?.src === 'https://studio-assets.example.test/picture.png' && image.naturalWidth > 0;
  });
  await page.getByRole('button', { name: 'Styles…', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: 'Design styles' });
  await dialog.getByLabel('Project stylesheet', { exact: true }).selectOption(path.join(folder, 'wwwroot/css/extra.css'));
  await dialog.getByRole('button', { name: 'Apply CSS', exact: true }).click();
  await page.waitForFunction(() => {
    const image = document.querySelector('.native-canvas iframe').contentDocument?.querySelector('#asset-image');
    return image && getComputedStyle(image).borderColor === 'rgb(80, 90, 100)';
  });
  assert.ok((await img.evaluate(el => getComputedStyle(el).backgroundImage)).includes('data:image/png;base64,'));
  await page.screenshot({ path: path.join(evidenceDirectory, 'styles-panel.png') });
  // Selecting a stylesheet already imported by the theme should apply it last.
  await dialog.getByLabel('Project stylesheet', { exact: true }).selectOption(path.join(folder, 'wwwroot/css/palette.css'));
  await dialog.getByRole('button', { name: 'Apply CSS', exact: true }).click();
  await page.waitForFunction(() => {
    const image = document.querySelector('.native-canvas iframe').contentDocument?.querySelector('#asset-image');
    return image && getComputedStyle(image).borderColor === 'rgb(12, 34, 56)';
  });
  await dialog.getByLabel('Project stylesheet', { exact: true }).selectOption(path.join(folder, 'wwwroot/css/extra.css'));
  await dialog.getByRole('button', { name: 'Apply CSS', exact: true }).click();
  await page.waitForFunction(() => {
    const image = document.querySelector('.native-canvas iframe').contentDocument?.querySelector('#asset-image');
    return image && getComputedStyle(image).borderColor === 'rgb(80, 90, 100)';
  });
  await dialog.getByRole('button', { name: 'Close', exact: true }).click();
  await dialog.waitFor({ state: 'hidden' });
  await page.screenshot({ path: path.join(evidenceDirectory, 'image-properties-and-css.png') });
  await props.getByLabel('Source (src)', { exact: true }).fill('/images/test.png');
  await props.getByLabel('Source (src)', { exact: true }).press('Tab');
  await page.waitForFunction(() => {
    const image = document.querySelector('.native-canvas iframe').contentDocument.querySelector('#asset-image');
    return image?.src.startsWith('data:image/png') && image.naturalWidth > 0;
  });
  await page.getByRole('button', { name: 'Save all', exact: true }).click();
  await page.waitForFunction(() => [...document.querySelectorAll('button')].some(b => b.textContent.trim() === 'Save all' && b.disabled));
  await page.getByRole('button', { name: 'Close Products.razor' }).click();
  await page.locator('.ws-explorer').getByRole('button', { name: 'Products.razor', exact: true }).click();
  await page.waitForFunction(() => {
    const image = document.querySelector('.native-canvas iframe')?.contentDocument?.querySelector('#asset-image');
    return image && getComputedStyle(image).borderColor === 'rgb(80, 90, 100)';
  });
}
