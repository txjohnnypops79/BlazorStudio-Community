// A reproducible designer walkthrough. Writes only the named sample's three pages.
// Run explicitly: node tests/browser/create-mini-site.mjs --write-sample
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { cp, mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from '@playwright/test';

assert.ok(process.argv.includes('--write-sample'), 'Pass --write-sample to explicitly regenerate the demonstration pages.');
const repo = fileURLToPath(new URL('../../', import.meta.url));
const sample = path.join(repo, 'samples/NorthstarWorkshop');
const output = path.join(repo, 'artifacts/northstar-workshop');
const dll = path.join(repo, 'src/BlazorStudio.Web/bin/Debug/net10.0/BlazorStudio.Web.dll');
const workspaces = path.join(path.dirname(dll), 'projects/workspaces');
await mkdir(workspaces, { recursive: true });
await mkdir(output, { recursive: true });
const folder = await mkdtemp(path.join(workspaces, 'northstar-designer-'));
assert.ok(folder.startsWith(workspaces + path.sep));
await cp(sample, folder, { recursive: true, filter: file => !['bin', 'obj'].includes(path.basename(file)) });
const pages = {
  Home: { route: '/', className: 'overview-page', sections: { intro: 'page-intro', highlights: 'highlights', 'work-heading': 'section-heading', 'work-cards': 'card-grid', 'next-step': 'next-step' } },
  Services: { route: '/services', className: 'services-page', sections: { intro: 'page-intro', services: 'card-grid', 'process-heading': 'section-heading', process: 'faq-list' } },
  Contact: { route: '/contact', className: 'contact-page', sections: { intro: 'page-intro', 'contact-cards': 'card-grid', 'contact-action': 'next-step', questions: 'faq-list' } }
};
for (const [name, definition] of Object.entries(pages)) {
  const sections = Object.entries(definition.sections).map(([id, cls]) => `    <div id="${id}" class="${cls}"></div>`).join('\n');
  await writeFile(path.join(folder, 'Components/Pages', name + '.razor'), `@page "${definition.route}"\n<PageTitle>Northstar Workshop | ${name === 'Home' ? 'Overview' : name}</PageTitle>\n<section class="${definition.className}">\n${sections}\n</section>\n`);
}
const socket = createServer();
socket.listen(0, '127.0.0.1'); await once(socket, 'listening');
const port = socket.address().port;
await new Promise(resolve => socket.close(resolve));
const url = `http://127.0.0.1:${port}`;
const host = spawn('dotnet', [dll, '--urls', url, '--contentRoot', path.join(repo, 'src/BlazorStudio.Web')], { cwd: repo, windowsHide: true, env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development' }, stdio: ['ignore', 'pipe', 'pipe'] });
const exited = once(host, 'exit');
let browser, hostLog = '';
host.stdout.on('data', chunk => { hostLog = (hostLog + chunk).slice(-50000); });
host.stderr.on('data', chunk => { hostLog = (hostLog + chunk).slice(-50000); });
try {
  for (let attempt = 0; attempt < 100; attempt++) {
    let ready = false;
    try { ready = (await fetch(url, { signal: AbortSignal.timeout(1000) })).ok; } catch { /* Host is still starting. */ }
    if (ready) break;
    assert.equal(host.exitCode, null);
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  browser = await chromium.launch({ headless: true });
  const page = await browser.newPage({ viewport: { width: 1700, height: 1050 } });
  await page.goto(url);
  await page.waitForFunction(() => window.monaco?.editor?.getModels && window.fsEditor);
  await page.getByRole('textbox', { name: 'Solution or project path' }).fill(path.join(folder, 'NorthstarWorkshop.csproj'));
  await page.locator('.vs-server-open').getByRole('button', { name: 'Open', exact: true }).click();
  await page.locator('.ws-explorer .ws-tree-directory').filter({ hasText: 'Components' }).click();
  await page.locator('.ws-explorer .ws-tree-directory').filter({ hasText: 'Pages' }).click();
  const frame = page.frameLocator('iframe[title="Editable static Razor source"]');
  const toolbox = page.getByRole('complementary', { name: 'Project toolbox' });
  const props = page.getByLabel('Source element properties');
  let controlsAdded = 0, propertyChanges = 0;
  async function select(selector) {
    const element = frame.locator(selector);
    await element.dispatchEvent('click');
    const id = await element.getAttribute('data-native-id');
    await props.locator('strong').filter({ hasText: new RegExp(`· ${id}$`) }).waitFor();
  }
  async function property(selector, label, value) {
    await select(selector);
    const input = props.getByLabel(label, { exact: true });
    await input.fill(value);
    // Blazor processes the property edit asynchronously. Observe the complete
    // busy cycle before targeting another source span in the reloaded iframe.
    await page.evaluate(() => {
      window.sampleEditDone = false;
      const save = [...document.querySelectorAll('.native-designer>header button')].find(b => b.textContent === 'Save');
      let started = false;
      const observer = new MutationObserver(() => {
        started ||= save.disabled;
        if (started && !save.disabled) { window.sampleEditDone = true; observer.disconnect(); }
      });
      observer.observe(save, { attributes: true, attributeFilter: ['disabled'] });
    });
    await input.press('Tab');
    await page.waitForFunction(() => window.sampleEditDone);
    await page.waitForFunction(() => {
      const frame = document.querySelector('.native-canvas iframe');
      const expected = new DOMParser().parseFromString(frame.srcdoc, 'text/html');
      const ids = doc => [...doc.querySelectorAll('[data-native-id]')].map(el => el.dataset.nativeId).join(',');
      return ids(expected) === ids(frame.contentDocument);
    });
    const attribute = { 'Class': 'class', 'Link (href)': 'href', 'Accessible label': 'aria-label' }[label];
    // Links intentionally have no live href in the editing frame. Wait for the
    // editor's Save button to re-enable after the asynchronous source edit.
    if (label === 'Text') await frame.locator(selector).filter({ hasText: value }).waitFor({ state: 'attached' });
    else if (attribute && attribute !== 'href') await page.waitForFunction(({ selector, attribute, value }) => document.querySelector('.native-canvas iframe').contentDocument.querySelector(selector)?.getAttribute(attribute) === value, { selector, attribute, value });
    await page.locator('.native-designer>header').getByRole('button', { name: 'Save', exact: true }).waitFor();
    await page.waitForFunction(() => ![...document.querySelectorAll('.native-designer>header button')].find(b => b.textContent === 'Save').disabled);
    propertyChanges++;
  }
  async function add(parent, tool, selector, drag = false) {
    const count = await frame.locator(selector).count();
    await select(parent);
    await toolbox.getByRole('searchbox', { name: 'Search project toolbox' }).fill(tool);
    const button = toolbox.getByRole('button', { name: tool, exact: true });
    if (drag) await button.evaluate((element, target) => {
      const dataTransfer = new DataTransfer();
      element.dispatchEvent(new DragEvent('dragstart', { bubbles: true, dataTransfer }));
      const doc = element.closest('.native-designer').querySelector('iframe').contentDocument;
      doc.querySelector(target).dispatchEvent(new doc.defaultView.DragEvent('drop', { bubbles: true, dataTransfer }));
    }, parent);
    else await button.click();
    await frame.locator(selector).nth(count).waitFor({ state: 'attached' });
    controlsAdded++;
  }
  async function text(parent, tool, tag, value) {
    await add(parent, tool, `${parent}>${tag}`);
    await property(`${parent}>${tag}:last-child`, 'Text', value);
  }
  async function link(parent, title, href) {
    await text(parent, 'Page link', 'a', title);
    await property(`${parent}>a:last-child`, 'Link (href)', href);
  }
  async function intro(badge, title, copy) {
    await text('#intro', 'Badge', 'span', badge);
    await text('#intro', 'Heading', 'h2', title);
    await text('#intro', 'Paragraph', 'p', copy);
  }
  async function card(parent, title, copy, tool = 'Card', drag = false) {
    await add(parent, tool, `${parent}>article`, drag);
    await property(`${parent}>article:last-child h3`, 'Text', title);
    await property(`${parent}>article:last-child p`, 'Text', copy);
  }
  async function faq(parent, question, answer) {
    await add(parent, 'Accordion item', `${parent}>details`);
    await property(`${parent}>details:last-child summary`, 'Text', question);
    await property(`${parent}>details:last-child p`, 'Text', answer);
  }
  async function open(name) {
    await page.locator('.ws-explorer').getByRole('button', { name: name + '.razor', exact: true }).click();
    await page.locator('.ws-document-path').filter({ hasText: name + '.razor' }).waitFor();
    await frame.locator('.' + pages[name].className).waitFor();
    await frame.locator('#intro').waitFor();
    await page.getByLabel('Design viewport', { exact: true }).selectOption('fit');
  }
  async function save(name, expected) {
    await toolbox.getByRole('searchbox', { name: 'Search project toolbox' }).fill('');
    await page.getByRole('button', { name: 'Save all', exact: true }).click();
    await page.waitForFunction(() => [...document.querySelectorAll('button')].some(b => b.textContent.trim() === 'Save all' && b.disabled));
    const file = path.join(folder, 'Components/Pages', name + '.razor');
    const saved = await readFile(file, 'utf8');
    assert.ok(saved.includes(expected));
    await page.getByRole('button', { name: `Close ${name}.razor` }).click();
    await open(name);
    await frame.getByText(expected, { exact: true }).waitFor();
    await page.screenshot({ path: path.join(output, name.toLowerCase() + '-in-designer.png') });
    await writeFile(path.join(sample, 'Components/Pages', name + '.razor'), saved);
    console.log(`Saved and reopened ${name}.razor`);
  }
  await open('Home');
  await intro('SMALL TEAM. CONSIDERED WORK.', 'Good spaces. Thoughtfully made.', 'We help independent businesses turn everyday spaces into places people love to spend time. Practical design, careful craft, and a clear plan from day one.');
  await link('#intro', 'Explore our services →', '/services');
  await card('#highlights', 'Our approach', 'Built around you', 'Statistic card');
  await card('#highlights', 'Our focus', 'Useful by nature', 'Statistic card');
  await card('#highlights', 'Our promise', 'Details matter', 'Statistic card');
  await text('#work-heading', 'Heading', 'h2', 'A little of what we do');
  await text('#work-heading', 'Paragraph', 'p', 'From first sketch to finishing touch');
  await card('#work-cards', 'Spaces that work', 'Welcoming shops, focused studios, and shared spaces designed around the people who use them.', 'Card', true);
  await card('#work-cards', 'Objects with purpose', 'Custom shelving, practical furniture, and small details that make a space feel complete.');
  await card('#work-cards', 'A fresh perspective', 'A focused review of your space, with clear priorities and ideas you can put into practice.');
  await text('#next-step', 'Paragraph', 'p', 'Have a space in mind? Tell us what you would like to change.');
  await link('#next-step', 'Start a conversation →', '/contact');
  await save('Home', 'Good spaces. Thoughtfully made.');
  await open('Services');
  await intro('A CLEAR PATH FROM IDEA TO REALITY', 'A practical partner for your next project.', 'Choose a focused consultation or a complete design journey. We keep the process clear, collaborative, and grounded in what you actually need.');
  await card('#services', '01 / Space planning', 'Layout options, circulation, and storage planning. Leave with a practical direction for your shop, office, or studio.');
  await card('#services', '02 / Bespoke pieces', 'Furniture and fixtures designed for your space. We consider materials, maintenance, and the small details you touch every day.');
  await card('#services', '03 / Design review', 'A fresh pair of eyes on an existing plan. We identify what works, what needs attention, and where to focus your budget.');
  await text('#process-heading', 'Heading', 'h2', 'How we work together');
  await text('#process-heading', 'Paragraph', 'p', 'Open a step to learn more');
  await faq('#process', '01 — Listen and understand', 'We start with your goals, the space, the people using it, and a realistic budget. You do not need a polished brief.');
  await faq('#process', '02 — Explore and agree', 'We share a clear direction, discuss the options together, and agree the scope before moving into the details.');
  await faq('#process', '03 — Make and refine', 'With the plan agreed, we coordinate the details and review progress with you. Questions are welcome at every step.');
  await save('Services', 'A practical partner for your next project.');
  await open('Contact');
  await intro('LET’S MAKE SOMETHING USEFUL', 'Every good project starts with a hello.', 'Tell us a little about your space, your plans, and what a successful outcome would look like. A rough idea is a perfectly good starting point.');
  await card('#contact-cards', 'Bring your ideas', 'A few photos, a sketch, or a short description are enough to get the conversation started.');
  await card('#contact-cards', 'Keep it practical', 'Share your preferred timing and a comfortable budget range so we can suggest an appropriate next step.');
  await card('#contact-cards', 'No pressure', 'The first conversation is about understanding the project and seeing whether we are the right fit.');
  await text('#contact-action', 'Paragraph', 'p', 'Sample contact link · this fictional business does not receive messages.');
  await link('#contact-action', 'Open an email draft ↗', 'mailto:hello@example.com?subject=Northstar%20project%20enquiry');
  await faq('#questions', 'Is this a real business website?', 'This is an editable Blazor Studio sample. The company and service descriptions are fictional. No messages or personal information are stored.');
  await faq('#questions', 'Can I edit this website in Studio?', 'Yes. Open NorthstarWorkshop.csproj, then open a page under Components / Pages. Use Design to select text and cards, edit their properties, or add more tools.');
  await save('Contact', 'Every good project starts with a hello.');
  await writeFile(path.join(output, 'designer-build.json'), JSON.stringify({ controlsAdded, propertyChanges, pagesSavedAndReopened: Object.keys(pages), generatedThrough: 'Studio project toolbox, drag/drop, property inspector, Save all' }, null, 2));
  console.log(`Saved ${controlsAdded} designer controls and ${propertyChanges} property edits to ${sample}`);
} catch (error) {
  const page = browser?.contexts()[0]?.pages()[0];
  if (page) await page.screenshot({ path: path.join(output, 'walkthrough-failure.png') });
  throw error;
} finally {
  await browser?.close();
  if (host.exitCode === null) host.kill();
  await exited;
  await writeFile(path.join(output, 'designer-host.log'), hostLog);
  // Only this run's temporary copy is removed; the saved sample lives under samples/.
  await rm(folder, { recursive: true, force: true });
}
