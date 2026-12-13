import assert from 'node:assert/strict';
import path from 'node:path';
import { checkWorkspaceLayout } from './workspace-layout.mjs';
import { assetFixture, checkNativeAssets } from './native-assets.mjs';
import { checkNativeMoving } from './native-moving.mjs';
import { checkNativeSelection } from './native-selection.mjs';
import { checkNativeWorkspacePolish } from './native-workspace-polish.mjs';
import { mkdir, mkdtemp, readFile, rmdir, unlink, writeFile } from 'node:fs/promises';

// Exercise the same project picker, iframe, inspector, and disk save as the desktop IDE.
export async function checkNativeBranches(page, hostDirectory, evidenceDirectory) {
  const workspaces = path.join(hostDirectory, 'projects', 'workspaces');
  await mkdir(workspaces, { recursive: true });
  const folder = await mkdtemp(path.join(workspaces, 'guarded-page-'));
  const project = path.join(folder, 'Demo.csproj');
  const file = path.join(folder, 'Products.razor');
  const css = file + '.css';
  const source = `@page "/products"
<Gate><Header><Actions>@if (allowed) { <button @onclick="Refresh"><span>Refresh</span></button> }</Actions></Header></Gate>
<section id="outside"><p>Outside the guard</p><img id="asset-image" src="/images/test.png" alt="Test image" /><div id="move-target" style="min-height:64px;padding:12px;border:1px solid gray"></div><div id="position-stage" style="position:relative;height:180px"><button id="positioned" style="position:absolute;left:16px;top:20px;width:90px;height:40px">Move me</button><button id="layer-peer" style="position:absolute;left:160px;top:20px;z-index:4">Peer</button></div></section>
<div id="protected">@if (allowed) { <span>Protected branch</span> }</div>
@code { bool allowed; void Refresh() {} }`;
  try {
    await writeFile(project, '<Project Sdk="Microsoft.NET.Sdk.Razor"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>');
    await writeFile(file, source);
    for (const [relative, data] of assetFixture) {
      await mkdir(path.dirname(path.join(folder, relative)), { recursive: true });
      await writeFile(path.join(folder, relative), data);
    }
    // Existing admin apps often disable window scrolling and size panels to the viewport.
    await writeFile(css, 'html,body{height:100%;overflow:hidden}@media(max-height:600px){#outside{min-height:1000px}}');
    await page.getByRole('button', { name: 'Start', exact: true }).click();
    await page.getByRole('textbox', { name: 'Solution or project path' }).fill(project);
    await page.locator('.vs-server-open').getByRole('button', { name: 'Open', exact: true }).click();
    await page.locator('.ws-explorer').getByRole('button', { name: 'Products.razor', exact: true }).click();
    const frame = page.frameLocator('iframe[title="Editable static Razor source"]');
    const label = frame.locator('span[data-native-id]').filter({ hasText: /^Refresh$/ });
    await label.waitFor();
    await checkWorkspaceLayout(page);
    // Use the frame's own DataTransfer for both events, including in headless
    // browsers where a native drag can stall while crossing a sandbox boundary.
    const transfer = await label.evaluateHandle(() => new DataTransfer());
    try {
      await label.dispatchEvent('dragstart', { dataTransfer: transfer });
      await frame.locator('section#outside').dispatchEvent('drop', { dataTransfer: transfer });
    } finally {
      await transfer.dispose();
    }
    await page.locator('.native-designer footer').getByText(/A move cannot cross/).first().waitFor();
    assert.equal(await readFile(file, 'utf8'), source);
    await label.click();
    const text = page.getByLabel('Source element properties').getByLabel('Text', { exact: true });
    await text.fill('Reload items');
    await text.press('Tab');
    await frame.getByText('Reload items', { exact: true }).waitFor();
    await page.getByRole('button', { name: 'Save all', exact: true }).click();
    await page.waitForFunction(() => [...document.querySelectorAll('button')].some(b => b.textContent.trim() === 'Save all' && b.disabled));
    assert.equal(await readFile(file, 'utf8'), source.replace('<span>Refresh</span>', '<span>Reload items</span>'));
    const toolbox = page.getByRole('complementary', { name: 'Project toolbox' });
    const search = toolbox.getByRole('searchbox', { name: 'Search project toolbox' });
    // Select the container itself. A coordinate here can hit its paragraph when the page reflows.
    await frame.locator('section#outside').dispatchEvent('click');
    await page.getByLabel('Source element properties').getByText(/<section>/).waitFor();
    await search.fill('date');
    await toolbox.getByRole('button', { name: 'Date picker', exact: true }).click();
    await frame.locator('#outside input[type=date]').waitFor();
    await search.fill('data list');
    const grid = toolbox.getByRole('button', { name: 'Data list', exact: true });
    // The toolbox and canvas live in different documents. Use one transfer through both listeners.
    await grid.evaluate(tool => {
      const dataTransfer = new DataTransfer();
      tool.dispatchEvent(new DragEvent('dragstart', { bubbles: true, dataTransfer }));
      const doc = tool.closest('.native-designer').querySelector('iframe').contentDocument;
      doc.querySelector('#outside').dispatchEvent(new doc.defaultView.DragEvent('drop', { bubbles: true, dataTransfer }));
    });
    await frame.locator('#outside ul.list-group li').waitFor();
    await page.getByRole('button', { name: 'Save all', exact: true }).click();
    await page.waitForFunction(() => [...document.querySelectorAll('button')].some(b => b.textContent.trim() === 'Save all' && b.disabled));
    const saved = await readFile(file, 'utf8');
    assert.ok(saved.includes('type="date"') && saved.includes('<ul class="list-group">') && saved.includes('void Refresh() {}'));
    await page.getByRole('button', { name: 'Close Products.razor' }).click();
    await page.locator('.ws-explorer').getByRole('button', { name: 'Products.razor', exact: true }).click();
    await frame.locator('#outside ul.list-group li').waitFor();
    await frame.locator('#outside input[type=date]').waitFor();
    await search.fill('date');
    await toolbox.getByRole('button', { name: 'Date picker', exact: true }).waitFor();
    await page.screenshot({ path: path.join(evidenceDirectory, 'project-toolbox.png') });
    await search.fill('carousel');
    // Pro controls are listed locked. Activating one explains Pro and changes nothing.
    await toolbox.getByRole('button', { name: /Carousel, Pro control/ }).click();
    const pro = toolbox.getByRole('dialog', { name: 'Carousel is a Pro control' });
    await pro.getByRole('link', { name: 'Learn about Pro' }).waitFor();
    await pro.getByRole('button', { name: 'Close' }).click();
    await frame.locator('#outside ul.list-group li').dblclick();
    await page.locator('.ws-workbench-modes button.on').filter({ hasText: /^Code$/ }).waitFor();
    assert.equal(await readFile(file, 'utf8'), saved);
    await checkNativeAssets(page, folder, evidenceDirectory);
    await checkNativeMoving(page, folder, evidenceDirectory);
    await checkNativeSelection(page, folder, evidenceDirectory);
    await checkNativeWorkspacePolish(page, evidenceDirectory);
    assert.ok((await readFile(file, 'utf8')).includes('alt="Product photo"'));
  } finally {
    for (const name of [file, css, project]) await unlink(name).catch(error => { if (error.code !== 'ENOENT') throw error; });
    for (const [relative] of assetFixture) await unlink(path.join(folder, relative));
    for (const dir of ['wwwroot/images', 'wwwroot/css', 'wwwroot']) await rmdir(path.join(folder, dir));
    await rmdir(folder);
  }
}
