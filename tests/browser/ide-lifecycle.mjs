import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdir, writeFile, access } from 'node:fs/promises';
import { createServer } from 'node:net';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from '@playwright/test';
import { checkNativeBranches } from './native-branches.mjs';

// A repeatable real-browser check, separate from the embedded-host browser suite.
// It starts and stops only its own Web IDE process and never opens a customer solution.
const repo = fileURLToPath(new URL('../../', import.meta.url));
const output = path.resolve(process.argv[2] || path.join(repo, 'artifacts/ide-lifecycle'));
const configuration = process.env.BLAZORSTUDIO_TEST_CONFIGURATION || 'Debug';
assert.ok(['Debug', 'Release'].includes(configuration), 'Use a Debug or Release build.');
const dll = process.env.BLAZORSTUDIO_TEST_HOST || path.join(repo, `src/BlazorStudio.Web/bin/${configuration}/net10.0/BlazorStudio.Web.dll`);
await access(dll);
await mkdir(output, { recursive: true });
const reservation = createServer();
reservation.listen(0, '127.0.0.1'); await once(reservation, 'listening');
const port = reservation.address().port;
await new Promise((resolve, reject) => reservation.close(error => error ? reject(error) : resolve()));
const url = `http://127.0.0.1:${port}`;
const host = spawn('dotnet', [dll, '--urls', url, '--contentRoot', path.join(repo, 'src/BlazorStudio.Web')], {
  cwd: repo, windowsHide: true,
  env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development' },
  stdio: ['ignore', 'pipe', 'pipe']
});
const exited = once(host, 'exit');
let hostLog = '', browser, page;
host.stdout.on('data', chunk => { hostLog = (hostLog + chunk).slice(-50000); });
host.stderr.on('data', chunk => { hostLog = (hostLog + chunk).slice(-50000); });
try {
  let ready = false;
  for (let attempt = 0; attempt < 100; attempt++) {
    if (host.exitCode !== null) throw new Error('The test Web IDE exited before becoming ready.');
    try { ready = (await fetch(url, { signal: AbortSignal.timeout(1000) })).ok; } catch { /* Still starting. */ }
    if (ready) break;
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  assert.ok(ready, 'The test Web IDE must become ready.');
  browser = await chromium.launch({ headless: true });
  page = await browser.newPage();
  await page.goto(url);
  // Monaco is initialized after Blazor becomes interactive; do not click prerendered buttons before that.
  await page.waitForFunction(() => window.monaco?.editor?.getModels && window.fsEditor);
  // Opening Code also loads the bundled Monaco editor if the initial Design view has no editor yet.
  await page.waitForSelector('.st-root');
  const continueButton = page.getByRole('button', { name: 'Continue without a solution', exact: true });
  if (await continueButton.count()) {
    await continueButton.first().click();
    await page.locator('.ws-welcome').waitFor({ state: 'hidden' });
  }
  // The same lifecycle run accepts a trusted local extension test in the Pro checkout.
  if (process.env.BLAZORSTUDIO_TEST_BROWSER_EXTENSION) {
    const { verifyProPanel } = await import(process.env.BLAZORSTUDIO_TEST_BROWSER_EXTENSION);
    await verifyProPanel(page);
  }
  const codeTab = page.getByRole('button', { name: 'Home.cs', exact: true });
  if (await codeTab.count()) await codeTab.click();
  await page.waitForFunction(() => window.monaco?.editor?.getModels && window.fsEditor);
  const run = page.locator('.st-run');
  assert.equal(await run.isDisabled(), true, 'The Web IDE must not enable arbitrary C# Run.');
  const result = await page.evaluate(async () => {
    const initialModels = window.monaco.editor.getModels().length;
    const element = document.createElement('div');
    element.id = 'lifecycle-probe'; element.style.cssText = 'width:400px;height:180px';
    document.body.appendChild(element);
    const reference = { invokeMethodAsync: async () => {} };
    for (let cycle = 0; cycle < 50; cycle++) {
      await window.fsEditor.create(element.id, 'csharp', 'class Test {}', false, reference);
      if (window.monaco.editor.getModels().length !== initialModels + 1) throw new Error('Expected one owned editor model.');
      window.fsEditor.dispose(element.id);
      if (window.monaco.editor.getModels().length !== initialModels) throw new Error('An editor model was retained after disposal.');
    }
    for (let cycle = 0; cycle < 50; cycle++) {
      const creating = window.fsEditor.create(element.id, 'csharp', '', false, reference);
      window.fsEditor.dispose(element.id);
      await creating;
      if (window.monaco.editor.getModels().length !== initialModels) throw new Error('A closed editor was created late.');
    }
    element.remove();
    return { completedEditorCycles: 50, cancelledEditorCycles: 50, initialModels, finalModels: window.monaco.editor.getModels().length };
  });
  assert.equal(result.initialModels, result.finalModels);
  result.webIdeRunDisabled = true;
  await checkNativeBranches(page, path.dirname(dll), output);
  result.projectToolboxSavedAndReopened = true;
  result.imageSourcesAndLocalCssVerified = true;
  result.pointerMoveResizeLayersSavedAndReopened = true;
  result.canvasDeleteMultiselectSnapAlignmentAndGroupMove = true;
  result.additionalCssRememberedOnReopen = true;
  result.elementNavigatorPropertySearchBreadcrumbsAndFocus = true;
  result.guardedTemplateEditSaved = true;
  await writeFile(path.join(output, 'ide-lifecycle.json'), JSON.stringify(result, null, 2) + '\n');
  console.log(JSON.stringify(result));
} catch (error) {
  // Keep the failed screen so a layout regression can be diagnosed without guessing.
  if (page) {
    await page.screenshot({ path: path.join(output, 'failed-workspace.png') }).catch(() => {});
    await writeFile(path.join(output, 'failed-workspace.html'), await page.content()).catch(() => {});
  }
  throw error;
} finally {
  try { await browser?.close(); }
  finally {
    if (host.exitCode === null) host.kill();
    await exited;
    await writeFile(path.join(output, 'ide-host.log'), hostLog);
  }
}
