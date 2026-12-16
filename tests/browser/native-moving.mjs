import assert from 'node:assert/strict';
import path from 'node:path';
import { readFile } from 'node:fs/promises';

// Use real browser pointer dragging here, not dispatched drag/drop messages.
export async function checkNativeMoving(page, folder, evidenceDirectory) {
  const frame = page.frameLocator('iframe[title="Editable static Razor source"]');
  const image = frame.locator('#asset-image');
  const paragraph = frame.locator('#outside>p');
  async function drag(from, to) {
    await from.scrollIntoViewIfNeeded();
    const source = await from.boundingBox(), target = await to.boundingBox();
    await page.mouse.move(source.x + source.width / 2, source.y + source.height / 2);
    await page.mouse.down();
    // Shift reorders or nests. A plain drag moves the control freely.
    await page.keyboard.down('Shift');
    await page.mouse.move(target.x + target.width / 2, target.y + target.height / 2, { steps: 12 });
    await page.mouse.up();
    await page.keyboard.up('Shift');
  }
  await drag(image, paragraph);
  await frame.locator('#outside>img:first-child').waitFor();
  await drag(image, frame.locator('#move-target'));
  await frame.locator('#move-target>#asset-image').waitFor();
  await page.locator('.native-designer>header').getByRole('button', { name: 'Undo', exact: true }).click();
  await frame.locator('#outside>img:first-child').waitFor();
  await page.getByRole('button', { name: 'Save all', exact: true }).click();
  await page.waitForFunction(() => [...document.querySelectorAll('button')].some(b => b.textContent.trim() === 'Save all' && b.disabled));
  const saved = await readFile(path.join(folder, 'Products.razor'), 'utf8');
  assert.ok(saved.indexOf('id="asset-image"') < saved.indexOf('<p>Outside the guard</p>'));
  assert.ok(saved.includes('void Refresh() {}'));
  await page.getByRole('button', { name: 'Close Products.razor' }).click();
  await page.locator('.ws-explorer').getByRole('button', { name: 'Products.razor', exact: true }).click();
  await frame.locator('#outside>img:first-child').waitFor();
  const positioned = frame.locator('#positioned');
  async function dragBy(element, dx, dy) {
    const box = await element.boundingBox();
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
    await page.mouse.down();
    await page.mouse.move(box.x + box.width / 2 + dx, box.y + box.height / 2 + dy, { steps: 10 });
    await page.mouse.up();
  }
  const waitStyle = (name, value) => page.waitForFunction(({ name, value }) => {
    const element = document.querySelector('.native-canvas iframe')?.contentDocument?.querySelector('#positioned');
    return element?.style.getPropertyValue(name) === value;
  }, { name, value });
  await positioned.scrollIntoViewIfNeeded();
  await positioned.evaluate(el => el.scrollIntoView({ block: 'center' }));
  await dragBy(positioned, 40, 30);
  await waitStyle('left', '56px');
  await waitStyle('top', '50px');
  await positioned.click();
  await positioned.evaluate(el => el.scrollIntoView({ block: 'center' }));
  const handle = frame.locator('[data-native-resize=se]');
  await handle.waitFor();
  await dragBy(handle, 35, 20);
  await waitStyle('width', '125px');
  await waitStyle('height', '60px');
  const props = page.getByLabel('Source element properties');
  await props.getByRole('button', { name: 'Bring to front', exact: true }).click();
  await waitStyle('z-index', '5');
  await props.getByRole('button', { name: 'Send to back', exact: true }).click();
  await waitStyle('z-index', '-1');
  await props.getByLabel('Layer · z-index', { exact: true }).fill('7');
  await props.getByLabel('Layer · z-index', { exact: true }).press('Tab');
  await waitStyle('z-index', '7');
  const toolbar = page.locator('.native-designer>header');
  await toolbar.getByRole('button', { name: 'Undo', exact: true }).click();
  await waitStyle('z-index', '-1');
  await toolbar.getByRole('button', { name: 'Redo', exact: true }).click();
  await waitStyle('z-index', '7');
  await page.getByRole('button', { name: 'Save all', exact: true }).click();
  await page.waitForFunction(() => [...document.querySelectorAll('button')].some(b => b.textContent.trim() === 'Save all' && b.disabled));
  await page.getByRole('button', { name: 'Close Products.razor' }).click();
  await page.locator('.ws-explorer').getByRole('button', { name: 'Products.razor', exact: true }).click();
  await waitStyle('z-index', '7');
  await waitStyle('left', '56px');
  await waitStyle('width', '125px');
  await positioned.click();
  await props.getByLabel('Layer · z-index', { exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(evidenceDirectory, 'native-position-size-layers.png') });
  await image.click();
  // Selection travels through the server. Wait for the inspector before editing its fields.
  await props.getByText(/^<img>/).waitFor();
  await props.getByLabel('Layer · z-index', { exact: true }).fill('8');
  await props.getByLabel('Layer · z-index', { exact: true }).press('Tab');
  await page.waitForFunction(() => document.querySelector('.native-canvas iframe')?.contentDocument?.querySelector('#asset-image')?.style.position === 'relative');
  await props.getByLabel('CSS width', { exact: true }).fill('100');
  await props.getByLabel('CSS width', { exact: true }).press('Tab');
  await page.waitForFunction(() => document.querySelector('.native-canvas iframe')?.contentDocument?.querySelector('#asset-image')?.style.width === '100px');
}
