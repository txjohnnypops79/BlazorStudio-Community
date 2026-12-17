import assert from 'node:assert/strict';
import path from 'node:path';
import { readFile } from 'node:fs/promises';
import { expect } from '@playwright/test';

export async function checkNativeSelection(page, folder, evidenceDirectory) {
  const frame = page.frameLocator('iframe[title="Editable static Razor source"]');
  const toolbar = page.locator('.native-designer>header');
  const undo = () => toolbar.getByRole('button', { name: 'Undo', exact: true }).click();
  const selectedCount = count => page.waitForFunction(count => document.querySelector('.native-canvas iframe')?.contentDocument?.querySelectorAll('[data-native-selected]').length === count, count);
  const waitStyle = (id, name, value) => page.waitForFunction(({ id, name, value }) => document.querySelector('.native-canvas iframe')?.contentDocument?.getElementById(id)?.style.getPropertyValue(name) === value, { id, name, value });
  const image = frame.locator('#asset-image');

  // Use page.keyboard, so the test catches broken focus rather than repairing it.
  await image.click();
  await selectedCount(1);
  await page.keyboard.press('Delete');
  await image.waitFor({ state: 'detached' });
  await undo();
  await image.waitFor();

  await image.click();
  await frame.locator('#outside>p').click({ modifiers: ['Control'] });
  await selectedCount(2);
  await toolbar.getByRole('button', { name: 'Delete selected', exact: true }).click();
  await image.waitFor({ state: 'detached' });
  assert.equal(await frame.locator('#outside>p').count(), 0);
  await undo();
  await image.waitFor();
  await frame.locator('#outside>p').waitFor();

  // A selection that holds Razor code asks first. Cancel keeps everything.
  await frame.locator('#protected').dispatchEvent('click');
  await image.click({ modifiers: ['Control'] });
  await selectedCount(2);
  await page.keyboard.press('Delete');
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancel', exact: true }).click();
  await image.waitFor();
  await frame.getByText('Reload items', { exact: true }).waitFor();

  await image.click();
  const title = page.getByLabel('Source element properties').getByLabel('Title', { exact: true });
  await title.focus();
  await page.keyboard.press('Delete');
  assert.equal(await image.count(), 1);

  const positioned = frame.locator('#positioned');
  await positioned.click();
  await page.getByLabel('Snap grid', { exact: true }).selectOption('8');
  async function dragBy(element, dx, dy, alt = false) {
    await element.scrollIntoViewIfNeeded();
    const box = await element.boundingBox();
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
    if (alt) await page.keyboard.down('Alt');
    await page.mouse.down();
    await page.mouse.move(box.x + box.width / 2 + dx, box.y + box.height / 2 + dy, { steps: 10 });
    await page.mouse.up();
    if (alt) await page.keyboard.up('Alt');
  }
  await dragBy(positioned, -14, 11);
  await waitStyle('positioned', 'left', '40px');
  // Its center is 1px from the stage's center, so it lines up with that and not the grid.
  await waitStyle('positioned', 'top', '60px');
  await dragBy(positioned, 35, 11, true);
  await waitStyle('positioned', 'left', '75px');
  await waitStyle('positioned', 'top', '71px');
  await page.getByLabel('Snap grid', { exact: true }).selectOption('0');

  await positioned.click();
  await frame.locator('#layer-peer').click({ modifiers: ['Control'] });
  await selectedCount(2);
  await page.getByLabel('Arrange selection', { exact: true }).selectOption('left');
  await page.getByRole('button', { name: 'Arrange', exact: true }).click();
  await waitStyle('layer-peer', 'left', '75px');
  await selectedCount(2);
  await undo();
  await waitStyle('layer-peer', 'left', '160px');

  await positioned.click();
  await frame.locator('#layer-peer').click({ modifiers: ['Control'] });
  await selectedCount(2);
  await dragBy(positioned, 16, 8);
  await waitStyle('positioned', 'left', '91px');
  await waitStyle('layer-peer', 'left', '176px');
  await selectedCount(2);
  await page.screenshot({ path: path.join(evidenceDirectory, 'native-multiselect.png') });
  // The canvas shows a drop at once. Selecting one control waits until it is saved.
  await positioned.click();
  await expect(page.getByLabel('Source element properties').getByLabel('X · left', { exact: true })).toHaveValue('91px');
  await page.getByRole('button', { name: 'Save all', exact: true }).click();
  await page.waitForFunction(() => [...document.querySelectorAll('button')].some(b => b.textContent.trim() === 'Save all' && b.disabled));
  assert.ok((await readFile(path.join(folder, 'Products.razor'), 'utf8')).includes('void Refresh() {}'));
  await page.getByRole('button', { name: 'Close Products.razor' }).click();
  await page.locator('.ws-explorer').getByRole('button', { name: 'Products.razor', exact: true }).click();
  await waitStyle('positioned', 'left', '91px');
  await waitStyle('layer-peer', 'left', '176px');
}
