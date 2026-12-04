import assert from 'node:assert/strict';
import path from 'node:path';

export async function checkNativeWorkspacePolish(page, evidenceDirectory) {
  const designer = page.locator('.native-designer');
  const frame = page.frameLocator('iframe[title="Editable static Razor source"]');
  await designer.getByRole('button', { name: 'Elements', exact: true }).click();
  const outline = page.getByRole('navigation', { name: 'Page elements' });
  await outline.waitFor();
  assert.equal(await designer.getByRole('button', { name: 'Elements', exact: true }).getAttribute('aria-pressed'), 'true');
  await outline.getByRole('button', { name: 'Collapse section #outside', exact: true }).click();
  await outline.getByRole('button', { name: 'Select img #asset-image', exact: true }).waitFor({ state: 'hidden' });
  await outline.getByRole('searchbox', { name: 'Search page elements' }).fill('asset-image');
  await outline.getByRole('button', { name: 'Select img #asset-image', exact: true }).click();
  await page.getByLabel('Source element properties').getByText('Editable element', { exact: true }).waitFor();
  await frame.locator('#asset-image[data-native-selected]').waitFor();
  assert.equal(await outline.getByRole('button', { name: 'Select img #asset-image', exact: true }).getAttribute('aria-pressed'), 'true');
  const properties = page.getByLabel('Source element properties');
  await properties.getByRole('searchbox', { name: 'Search element properties' }).fill('Alternative');
  await properties.getByLabel('Alternative text (alt)', { exact: true }).waitFor();
  assert.equal(await properties.getByLabel('Class', { exact: true }).count(), 0);
  await properties.getByRole('searchbox', { name: 'Search element properties' }).fill('');
  const canvas = designer.locator('.native-canvas');
  const original = await canvas.boundingBox();
  await designer.getByRole('button', { name: 'Focus canvas', exact: true }).click();
  await properties.waitFor({ state: 'hidden' });
  assert.ok((await canvas.boundingBox()).width > original.width + 100);
  await designer.getByRole('button', { name: 'Focus canvas', exact: true }).click();
  await properties.waitFor();
  await page.getByRole('navigation', { name: 'Selection path' }).getByRole('button', { name: 'section #outside', exact: true }).click();
  await frame.locator('#outside[data-native-selected]').waitFor();
  await outline.getByRole('searchbox', { name: 'Search page elements' }).fill('');
  await page.screenshot({ path: path.join(evidenceDirectory, 'native-elements-workspace.png') });
  await designer.getByRole('button', { name: 'Toolbox', exact: true }).click();
}
