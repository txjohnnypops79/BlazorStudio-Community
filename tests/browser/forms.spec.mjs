import { test, expect } from '@playwright/test';

test('keyboard-only add/select/reorder, isolated instances and accessible drawers', async ({ page }) => {
  await page.goto('/');
  const first = page.locator('.emb-designer').first();
  await first.getByLabel('Search components').fill('Button');
  await expect(first.locator('[data-tool="Button"]')).toHaveAttribute('aria-disabled', 'false');
  await first.locator('[data-tool="Button"]').press('Enter');
  await expect(first.locator('.dc-responsive')).toHaveCount(4);
  await first.getByLabel('Selected element', { exact: true }).selectOption({ label: 'Button1 (Button)' });
  await expect(first.getByRole('heading', { name: 'Button1', exact: true })).toBeVisible();
  await first.getByRole('button', { name: 'Move earlier', exact: true }).click();
  await first.locator('[data-property="text"]').fill('Keyboard added');
  await expect(first.locator('[data-designer-surface]')).toContainText('Keyboard added');
  await expect(first.locator('.dc-responsive').nth(2)).toContainText('Keyboard added');
  await page.getByRole('button', { name: 'Two instances', exact: true }).click();
  await expect(page.locator('.emb-designer')).toHaveCount(2);
  const second = page.locator('.emb-designer').nth(1);
  await expect(second.locator('.dc-responsive')).toHaveCount(3);
  await second.getByRole('button', { name: 'Toolbox', exact: true }).click();
  await expect(second.getByRole('button', { name: 'Toolbox', exact: true })).toHaveAttribute('aria-expanded', 'true');
  await second.getByLabel('Search components').fill('Label');
  await expect(second.locator('[data-tool="Label"]')).toHaveAttribute('aria-disabled', 'false');
  await second.locator('[data-tool="Label"]').press('Space');
  await expect(second.locator('.dc-responsive')).toHaveCount(4);
  await page.getByRole('button', { name: 'Unmount first', exact: true }).click();
  await expect(page.locator('.emb-designer')).toHaveCount(1);
  await page.locator('.emb-designer').getByRole('button', { name: 'Undo', exact: true }).click();
  await expect(page.locator('.emb-designer .dc-responsive')).toHaveCount(3);
  expect(await page.evaluate(() => document.documentElement.scrollHeight)).toBe(720);
});

test('native drag/drop owns its document, read-only blocks edits, and forced colors retains selection', async ({ page }) => {
  await page.goto('/');
  const designer = page.locator('.emb-designer');
  await designer.getByLabel('Search components').fill('Button');
  // Tools become draggable once the designer is ready; its drop listener attaches just after that render.
  await expect(designer.locator('[data-tool="Button"]')).toHaveAttribute('aria-disabled', 'false');
  await expect(async () => {
    if (await designer.locator('.dc-responsive').count() < 4)
      await designer.locator('[data-tool="Button"]').dragTo(designer.locator('[data-designer-surface]'));
    await expect(designer.locator('.dc-responsive')).toHaveCount(4, { timeout: 1000 });
  }).toPass();
  await page.getByLabel('Read only', { exact: true }).check();
  await expect(designer.getByRole('button', { name: 'Save', exact: true })).toBeDisabled();
  await designer.locator('.dc-responsive').last().click();
  await designer.press('Delete');
  await expect(designer.locator('.dc-responsive')).toHaveCount(4);
  await page.emulateMedia({ forcedColors: 'active' });
  await expect(designer.locator('.dc-responsive.sel')).toBeVisible();
  expect(await designer.locator('.dc-responsive.sel').evaluate(el => getComputedStyle(el).outlineStyle)).toBe('solid');
  await page.emulateMedia({ forcedColors: 'none' });
});

test('create, draft, publish, validate, reload response and change published layout without compilation', async ({ page }) => {
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.goto('/forms/designer');
  await page.getByRole('button', { name: 'Save Draft', exact: true }).click();
  await expect(page).toHaveURL(/\/forms\/designer\/[a-f0-9-]+$/);
  const designerUrl = page.url();
  await page.getByRole('button', { name: 'Publish', exact: true }).click();
  await page.getByRole('link', { name: 'Open runtime', exact: true }).click();
  await page.getByRole('button', { name: 'Submit', exact: true }).click();
  await expect(page.getByText('Enter Item name.', { exact: true })).toBeVisible();
  await expect(page.getByRole('textbox', { name: 'Item name', exact: true })).toHaveAttribute('aria-invalid', 'true');
  await page.getByRole('textbox', { name: 'Item name', exact: true }).fill('Browser checked');
  await page.getByRole('spinbutton', { name: 'Quantity', exact: true }).fill('2');
  await page.locator('input[type=date]').fill('2026-11-13');
  await page.getByRole('combobox', { name: 'Location', exact: true }).selectOption('main');
  await page.getByRole('button', { name: 'Save my draft', exact: true }).click();
  await page.getByRole('link', { name: 'Reopen my saved response', exact: true }).click();
  await expect(page.getByRole('textbox', { name: 'Item name', exact: true })).toHaveValue('Browser checked');
  await page.getByRole('button', { name: 'Submit', exact: true }).click();
  await expect(page.getByText('Submitted successfully.', { exact: true })).toBeVisible();
  await expect(page.getByRole('textbox', { name: 'Item name', exact: true })).toBeDisabled();
  await page.goto(designerUrl);
  await page.locator('[data-designer-surface] .fs-heading').click();
  await page.locator('[data-property=text]').fill('Changed without compilation');
  await page.getByRole('button', { name: 'Save Draft', exact: true }).click();
  await page.getByRole('button', { name: 'Publish', exact: true }).click();
  await page.getByRole('link', { name: 'Open runtime', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Changed without compilation', exact: true })).toBeVisible();
  await expect(page.getByText('Published revision 4', { exact: false })).toBeVisible();
  await page.screenshot({ path: '../../artifacts/phase6-tests/package-consumer.png' });
  expect(errors).toEqual([]);
});

test('narrow host uses contained drawers and labels without page scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 800, height: 720 });
  await page.goto('/');
  const designer = page.locator('.emb-designer');
  await designer.getByRole('button', { name: 'Properties', exact: true }).click();
  await expect(designer.getByLabel('Selected element', { exact: true })).toBeVisible();
  await designer.getByLabel('Selected element', { exact: true }).selectOption({ label: 'Title1 (Heading)' });
  await expect(designer.locator('[data-property=text]')).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollHeight)).toBe(720);
});
