import assert from 'node:assert/strict';

export async function checkWorkspaceLayout(page) {
  const canvas = page.getByLabel('Design canvas', { exact: true });
  const frame = canvas.locator('iframe');
  const output = page.locator('.ws-build-output');
  const explorer = page.locator('.st-toolbox:visible');
  const divider = name => page.getByRole('separator', { name });
  assert.equal(await output.getByRole('button', { name: /Build \/ application output/i }).getAttribute('aria-expanded'), 'false');
  assert.ok((await canvas.boundingBox()).height > 300, 'The initial workspace must leave useful vertical space for the page.');
  const settings = page.locator('.ws-build-settings');
  await settings.locator('summary').press('Enter');
  await settings.getByLabel(/^Configuration/).waitFor();
  await settings.getByLabel(/^Configuration/).selectOption('Release');
  await settings.getByLabel(/^Configuration/).selectOption('Debug');
  await settings.locator('summary').press('Enter');
  await settings.getByLabel(/^Configuration/).waitFor({ state: 'hidden' });
  const drag = async (handle, dx, dy) => {
    const box = await handle.boundingBox();
    const x = box.x + box.width / 2, y = box.y + box.height / 2;
    await page.mouse.move(x, y);
    await page.mouse.down();
    await page.mouse.move(x + dx, y + dy, { steps: 8 });
    await page.mouse.up();
  };
  const original = await explorer.boundingBox();
  await drag(divider('Resize Solution Explorer'), 36, 0);
  assert.ok((await explorer.boundingBox()).width >= original.width + 34);
  await page.getByRole('button', { name: 'Dock Explorer right' }).click();
  await page.getByRole('button', { name: 'Dock Explorer left' }).waitFor();
  assert.ok((await explorer.boundingBox()).x > (await canvas.boundingBox()).x);
  await divider('Resize Solution Explorer').press('ArrowRight');
  assert.ok((await explorer.boundingBox()).width < original.width + 30);
  await divider('Resize Solution Explorer').press('Home');
  await page.getByRole('button', { name: 'Dock Explorer left' }).click();
  await page.getByRole('button', { name: 'Dock Explorer right' }).waitFor();

  if (await output.getByRole('button', { name: /Build \/ application output/i }).getAttribute('aria-expanded') === 'false') {
    await output.getByRole('button', { name: /Build \/ application output/i }).click();
  }
  const oldHeight = (await output.boundingBox()).height;
  await drag(divider('Resize build output'), 0, -40);
  assert.ok((await output.boundingBox()).height >= oldHeight + 38);
  await output.getByRole('button', { name: 'Dock above' }).click();
  await output.getByRole('button', { name: 'Dock below' }).waitFor();
  assert.ok((await output.boundingBox()).y < (await canvas.boundingBox()).y);
  await output.getByRole('button', { name: /Build \/ application output/i }).click();
  await divider('Resize build output').waitFor({ state: 'hidden' });
  await output.getByRole('button', { name: /Build \/ application output/i }).click();
  await output.getByRole('button', { name: 'Dock below' }).click();
  await output.getByRole('button', { name: 'Dock above' }).waitFor();
  await divider('Resize build output').press('Home');
  await output.getByRole('button', { name: /Build \/ application output/i }).click();

  const toolbox = page.getByLabel('Project toolbox', { exact: true });
  const oldWidth = (await toolbox.boundingBox()).width;
  await divider('Resize project toolbox').press('ArrowRight');
  assert.ok((await toolbox.boundingBox()).width > oldWidth);
  await divider('Resize project toolbox').press('Home');
  const props = page.getByLabel('Source element properties');
  const propsWidth = (await props.boundingBox()).width;
  await divider('Resize element properties').press('ArrowLeft');
  assert.ok((await props.boundingBox()).width > propsWidth);
  await divider('Resize element properties').press('Home');
  const notices = page.locator('.native-designer footer');
  await notices.locator('summary').click();
  const noticesHeight = (await notices.boundingBox()).height;
  await divider('Resize design notices').press('ArrowUp');
  assert.ok((await notices.boundingBox()).height > noticesHeight);
  await notices.locator('summary').click();

  const viewport = page.getByLabel('Design viewport');
  await viewport.selectOption('custom');
  await page.getByLabel('Canvas width in pixels').fill('1400');
  await page.getByLabel('Canvas width in pixels').press('Tab');
  await page.getByLabel('Canvas height in pixels').fill('920');
  await page.getByLabel('Canvas height in pixels').press('Tab');
  await page.waitForFunction(() => document.querySelector('.native-canvas iframe').clientHeight === 920);
  assert.equal((await frame.boundingBox()).width, 1400);
  const view = await canvas.boundingBox();
  const x = view.x + view.width / 2, y = view.y + view.height / 2;
  await page.mouse.move(x, y);
  await page.mouse.wheel(0, 160);
  await page.waitForFunction(() => document.querySelector('.native-canvas').scrollTop > 0);
  await page.getByRole('button', { name: 'Pan', exact: true }).click();
  await page.locator('.native-canvas[data-pan=true]').waitFor();
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x - 80, y - 40, { steps: 6 });
  await page.mouse.up();
  assert.ok(await canvas.evaluate(el => el.scrollLeft > 40));
  assert.equal(await page.evaluate(() => window.scrollY), 0);
  await page.getByRole('button', { name: 'Pan', exact: true }).click();
  await viewport.selectOption('fit');
  await page.locator('.native-canvas[data-viewport=fit]').waitFor();
  const availableHeight = await canvas.evaluate(el => {
    const style = getComputedStyle(el);
    return el.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom);
  });
  assert.equal(Math.round((await frame.boundingBox()).height), Math.round(availableHeight));
  await page.mouse.move(x, y);
  await page.mouse.wheel(0, 180);
  await page.waitForFunction(() => document.querySelector('.native-canvas iframe').contentWindow.scrollY > 0);
  assert.equal(await page.evaluate(() => window.scrollY), 0);
}
